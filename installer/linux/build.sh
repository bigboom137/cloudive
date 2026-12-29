#!/bin/bash
# Builds dist/Cloudive-Linux-amd64.deb, on Ubuntu. The build workflow runs it like this:
#   bash installer/linux/build.sh
# With arm64 after that, it builds the one for ARM PCs. It needs the .NET SDK, and patchelf from the package of that name.
set -euo pipefail
umask 022
cd "$(dirname "$0")/../.."

architecture=${1:-amd64}
case $architecture in
  amd64) runtime=linux-x64 ;;
  arm64) runtime=linux-arm64 ;;
  *) echo "Usage: $0 [amd64|arm64]" >&2; exit 2 ;;
esac
command -v patchelf > /dev/null || { echo "This needs patchelf. Install it with: sudo apt install patchelf" >&2; exit 1; }
version=$(grep -oP '(?<=<Version>)[0-9.]+' src/Cloudive/Cloudive.csproj)
package=dist/Cloudive-Linux-$architecture.deb

# Laid out the way it's going to be on the PC.
root=dist/linux-$architecture
app=$root/usr/lib/cloudive
doc=$root/usr/share/doc/cloudive
rm -rf "$root" "$package"
mkdir -p "$app" "$doc" "$root/DEBIAN" "$root/usr/bin"
dotnet publish src/Cloudive.Linux -c Release -r "$runtime" --self-contained -o "$app"

# Whisper.net brings its libraries for every system there is, and looks for them in these two folders.
find "$app/runtimes" -mindepth 1 -maxdepth 1 ! -name "$runtime" ! -name vulkan -exec rm -r {} +
find "$app/runtimes/vulkan" -mindepth 1 -maxdepth 1 ! -name "$runtime" -exec rm -r {} +
# These are for Macs.
rm -rf "$app/kernels" "$app"/ggml-*.h
# Only for tracing .NET itself, with a library that Ubuntu no longer has.
rm -f "$app/libcoreclrtraceptprovider.so"
for folder in "$app/runtimes/$runtime" "$app/runtimes/vulkan/$runtime"; do
  for library in "$folder"/*.so; do
    # They'd otherwise look for each other in the folder they were built in, and then in whichever one Cloudive is started from.
    patchelf --set-rpath '$ORIGIN' "$library"
    ln -s "$(basename "$library")" "$library.1"
  done
done
find "$app" -type d -exec chmod 755 {} +
find "$app" -type f -exec chmod 644 {} +
chmod 755 "$app/cloudive" "$app/createdump"

ln -s ../lib/cloudive/cloudive "$root/usr/bin/cloudive"
# Named after the application, which is how desktops find out what its windows and notifications belong to.
install -Dm644 installer/linux/app.cloudive.Cloudive.desktop -t "$root/usr/share/applications"
install -Dm644 assets/icon.svg "$root/usr/share/icons/hicolor/scalable/apps/cloudive.svg"

# The licenses of .NET and Skia come from the very packages they were taken from.
packages=${NUGET_PACKAGES:-$HOME/.nuget/packages}
dotnet=$(grep -oP '(?<="version": ")[0-9.]+' "$app/cloudive.runtimeconfig.json" | head -1)
skia=$(grep -oP '(?<="SkiaSharp.NativeAssets.Linux.NoDependencies" Version=")[^"]+' src/Cloudive.Linux/Cloudive.Linux.csproj)
install -m644 installer/linux/copyright installer/licenses/*.txt -t "$doc"
install -m644 "$packages/microsoft.netcore.app.runtime.$runtime/$dotnet/LICENSE.TXT" "$doc/dotnet-LICENSE.txt"
install -m644 "$packages/microsoft.netcore.app.runtime.$runtime/$dotnet/THIRD-PARTY-NOTICES.TXT" "$doc/dotnet-ThirdPartyNotices.txt"
install -m644 "$packages/skiasharp.nativeassets.linux.nodependencies/$skia/THIRD-PARTY-NOTICES.txt" "$doc/skiasharp-ThirdPartyNotices.txt"

# .NET and Whisper. .NET takes any version of ICU, and Ubuntu has another one every year or so.
needs="libc6 (>= 2.38), libgcc-s1, libstdc++6 (>= 13), zlib1g, libgomp1 (>= 6), libssl3t64, libicu78 | libicu79 | libicu80 | libicu76, ca-certificates, tzdata"
# The windows, for which GTK brings Cairo, Pango and the like, and keyboard layouts.
needs+=", libgtk-4-1, libgtk4-layer-shell0, libxkbcommon0, xkb-data"
# What apps say their buttons are called comes through this. Without it, the check before clicking one would do nothing.
needs+=", at-spi2-core"
# Programs that it runs: gio and gsettings, pactl and parec, setsid and setpriv, and xdg-open.
needs+=", libglib2.0-bin, pulseaudio-utils, util-linux (>= 2.33), xdg-utils"
# How "cloudive talk" reaches the copy that's already running.
needs+=", default-dbus-session-bus | dbus-session-bus"
# Without one of these, there's something it can't do, such as read out loud. Hyprland is only recommended because the person may
# have a newer one that didn't come from Ubuntu.
likes="hyprland, speech-dispatcher, libnotify-bin, libvulkan1, gsettings-desktop-schemas, pipewire-pulse | pulseaudio"
cat > "$root/DEBIAN/control" <<CONTROL
Package: cloudive
Version: $version
Architecture: $architecture
Maintainer: notethan <122181602+bigboom137@users.noreply.github.com>
Section: utils
Priority: optional
Homepage: https://github.com/bigboom137/cloudive
Installed-Size: $(du -sk "$root/usr" | cut -f1)
Depends: $needs
Recommends: $likes
Description: Tell your PC what to do, and an AI does it
 Cloudive does what you ask with your mouse and keyboard while you watch. You
 can type or talk to it, and it works with Claude, OpenAI, Gemini, Ollama and
 other AIs.
 .
 It needs Hyprland. It doesn't work under other desktops, such as GNOME.
CONTROL
(cd "$root" && find usr -type f -print0 | sort -z | xargs -0 md5sum > DEBIAN/md5sums)

dpkg-deb --root-owner-group --build "$root" "$package"
ls -l "$package"
