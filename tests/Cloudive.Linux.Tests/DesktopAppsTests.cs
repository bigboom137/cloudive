using System.Globalization;
using Cloudive.Agent;

namespace Cloudive.Tests;

/// <summary>Reading the files that say what's in the app launcher, some of them as they really come with Ubuntu.</summary>
public sealed class DesktopAppsTests : IDisposable
{
    private static readonly CultureInfo English = new("en-US");
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cloudive-apps");
    public void Dispose() => _folder.Delete(recursive: true);

    private static DesktopApp? Read(string text, string desktop = "Hyprland", string language = "en-US") => DesktopApps.Read("a.desktop", "/x/a.desktop", text.Split('\n'), desktop, new CultureInfo(language));

    private string Folder(string name, params (string File, string Text)[] files)
    {
        var folder = Path.Combine(_folder.FullName, name);
        foreach (var (file, text) in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return folder;
    }

    private static string Entry(string name, string more = "", string command = "app") => $"[Desktop Entry]\nType=Application\nName={name}\nExec={command}\n{more}";

    private const string Firefox = """
        # Made by the snap.
        [Desktop Entry]
        Version=1.0
        Name=Firefox Web Browser
        Name[de]=Firefox-Webbrowser
        Name[pt]=Navegador Firefox
        Name[pt_BR]=Navegador Web Firefox
        Comment=Browse the World Wide Web
        GenericName=Web Browser
        Exec=env BAMF_DESKTOP_FILE_HINT=/var/lib/snapd/desktop/applications/firefox_firefox.desktop /snap/bin/firefox %u
        Terminal=false
        Type=Application
        StartupWMClass=firefox
        Actions=new-window;new-private-window;

        [Desktop Action new-window]
        Name=Open a New Window
        Exec=/snap/bin/firefox --new-window

        [Desktop Action new-private-window]
        Name=Open a New Private Window
        Exec=/snap/bin/firefox --private-window
        NoDisplay=true
        """;

    [Fact]
    public void Reads_an_app()
    {
        Assert.Equal(new DesktopApp("a.desktop", "/x/a.desktop", "Firefox Web Browser", "firefox", "firefox"), Read(Firefox));
        // Also when it was written on another kind of PC, or with spaces around.
        Assert.Equal(Read(Firefox), Read(Firefox.ReplaceLineEndings("\r\n")));
        Assert.Equal("Notes", Read("[Desktop Entry]\nType = Application\nName = Notes\nExec = notes")!.Name);
    }

    [Theory]
    [InlineData("de-AT", "Firefox-Webbrowser")]
    [InlineData("pt-BR", "Navegador Web Firefox")]
    [InlineData("pt-PT", "Navegador Firefox")]
    [InlineData("fr-FR", "Firefox Web Browser")]
    [InlineData("", "Firefox Web Browser")]
    public void Calls_it_what_the_launcher_does_in_that_language(string language, string name) => Assert.Equal(name, Read(Firefox, language: language)!.Name);

    [Theory]
    [InlineData("NoDisplay=true", false)]
    [InlineData("Hidden=true", false)]
    [InlineData("NoDisplay=false", true)]
    [InlineData("OnlyShowIn=GNOME;Unity;", false)]
    [InlineData("OnlyShowIn=GNOME;Hyprland;", true)]
    [InlineData("OnlyShowIn=Hyprland", true)]
    [InlineData("NotShowIn=GNOME;", true)]
    [InlineData("NotShowIn=KDE;Hyprland;", false)]
    public void Leaves_out_what_the_launcher_would(string more, bool shown) => Assert.Equal(shown, Read(Entry("Thing", more)) is not null);

    [Fact]
    public void A_desktop_can_go_by_several_names_or_none()
    {
        Assert.NotNull(Read(Entry("Files", "OnlyShowIn=GNOME;"), desktop: "ubuntu:GNOME"));
        Assert.Null(Read(Entry("Files", "NotShowIn=GNOME;"), desktop: "ubuntu:GNOME"));
        // Set, but to nothing. That mustn't hide every app there is.
        Assert.NotNull(Read(Entry("Files"), desktop: ""));
        Assert.NotNull(Read(Entry("Files"), desktop: "Hyprland:"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[Desktop Entry]\nType=Link\nName=Docs\nURL=https://example.com")]
    [InlineData("[Desktop Entry]\nType=Application\nName=No command")]
    [InlineData("[Desktop Entry]\nType=Application\nExec=nameless")]
    [InlineData("[Something Else]\nType=Application\nName=X\nExec=x")]
    [InlineData("just some words = and more\n====\n[")]
    public void Ignores_files_that_describe_no_app(string text) => Assert.Null(Read(text));

    [Theory]
    [InlineData("/usr/bin/gnome-calculator", "gnome-calculator")]
    [InlineData("nautilus --new-window %U", "nautilus")]
    [InlineData("\"/opt/My App/my app\" --flag %f", "my app")]
    [InlineData("/opt/My\\ App/run", "run")]
    [InlineData("env NAME=value OTHER=/usr/x /usr/lib/slack/slack %U", "slack")]
    [InlineData("/usr/bin/env -i code %F", "code")]
    [InlineData("/usr/bin/flatpak run --branch=stable --arch=x86_64 --command=Telegram --file-forwarding org.telegram.desktop -- @@u %u @@", "telegram")]
    [InlineData("flatpak run com.spotify.Client", "spotify")]
    [InlineData("flatpak run org.gimp.GIMP", "GIMP")]
    [InlineData("flatpak update", "flatpak")]
    [InlineData("env", "env")]
    [InlineData("", "")]
    // It's the game that opens, and not a window of Steam's.
    [InlineData("steam steam://rungameid/105600", "")]
    public void Knows_which_program_it_starts(string command, string program) => Assert.Equal(program, DesktopApps.Program(command));

    [Theory]
    [InlineData("org.telegram.desktop", "telegram")]
    [InlineData("com.spotify.Client", "spotify")]
    [InlineData("com.mitchellh.ghostty", "ghostty")]
    [InlineData("org.gnome.Nautilus", "Nautilus")]
    [InlineData("firefox", "firefox")]
    [InlineData("code-url-handler", "code-url-handler")]
    [InlineData("example.com", "example.com")]
    [InlineData("", "")]
    public void Takes_the_plain_name_out_of_a_long_one(string name, string plain) => Assert.Equal(plain, DesktopApps.PlainName(name));

    [Fact]
    public void The_persons_own_files_come_before_the_systems()
    {
        var own = Folder("own", ("code.desktop", Entry("My Code")), ("ugly.desktop", Entry("Ugly", "Hidden=true")), ("empty.desktop", ""));
        var system = Folder("system", ("code.desktop", Entry("Code")), ("ugly.desktop", Entry("Ugly")), ("empty.desktop", Entry("Empty")), ("zed.desktop", Entry("Zed")), ("alpha.desktop", Entry("alpha")), ("notes.txt", Entry("Notes")));
        var apps = DesktopApps.Read([own, Path.Combine(_folder.FullName, "isn't there"), system], "Hyprland", English);
        Assert.Equal(["alpha", "My Code", "Zed"], apps.Select(app => app.Name));
        // It's opened by this.
        Assert.Equal(Path.Combine(own, "code.desktop"), apps[1].File);
        // The other way around, there's nothing to hide them.
        Assert.Equal(["alpha", "Code", "Empty", "Ugly", "Zed"], DesktopApps.Read([system, own], "Hyprland", English).Select(app => app.Name));
    }

    [Fact]
    public void Files_in_a_folder_of_their_own_are_told_apart()
    {
        var folder = Folder("system", ("kde/okular.desktop", Entry("Okular")), ("okular.desktop", Entry("Other")));
        Assert.Equal(["kde-okular.desktop", "okular.desktop"], DesktopApps.Read([folder], "Hyprland", English).Select(app => app.Id));
    }

    private static DesktopApp App(string id, string program, string windowClass = "") => new(id, "/x/" + id, "Name", program, windowClass);

    [Theory]
    [InlineData("firefox_firefox.desktop", "firefox", "firefox", "firefox", true)]
    [InlineData("org.gnome.Nautilus.desktop", "nautilus", "", "org.gnome.Nautilus", true)]
    [InlineData("org.telegram.desktop.desktop", "telegram", "", "org.telegram.desktop", true)]
    [InlineData("spotify.desktop", "spotify", "", "Spotify", true)]
    [InlineData("com.spotify.Client.desktop", "spotify", "spotify", "Spotify", true)]
    [InlineData("com.mitchellh.ghostty.desktop", "ghostty", "", "com.mitchellh.ghostty", true)]
    [InlineData("code.desktop", "code", "Code", "code-url-handler", false)]
    [InlineData("firefox.desktop", "firefox", "", "", false)]
    // A game that Steam starts doesn't say what its window is called.
    [InlineData("Terraria.desktop", "", "", "steam", false)]
    public void Knows_its_own_windows(string id, string program, string says, string windowClass, bool owns) => Assert.Equal(owns, DesktopApps.Owns(App(id, program, says), windowClass));

    /// <summary>Sites that Chrome was asked to make an app of are started by Chrome, but its other windows aren't theirs.</summary>
    [Fact]
    public void A_site_made_into_an_app_does_not_own_the_whole_browser()
    {
        var app = App("chrome-cinhimbnkkaeohfgghhklpknlkffjgod-Default.desktop", DesktopApps.Program("/opt/google/chrome/google-chrome --profile-directory=Default --app-id=cinhimbnkkaeohfgghhklpknlkffjgod"), "crx_cinhimbnkkaeohfgghhklpknlkffjgod");
        Assert.True(DesktopApps.Owns(app, "crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
        Assert.True(DesktopApps.Owns(app, "chrome-cinhimbnkkaeohfgghhklpknlkffjgod-Default"));
        Assert.False(DesktopApps.Owns(app, "google-chrome"));
    }

    [Fact]
    public void Looks_everywhere_apps_are_kept_and_nowhere_twice()
    {
        var folders = DesktopApps.Folders();
        Assert.All(folders, folder => Assert.EndsWith("/applications", folder));
        Assert.Equal(folders.Count, folders.Distinct().Count());
        foreach (var folder in new[] { "/usr/share/applications", "/usr/local/share/applications", "/var/lib/snapd/desktop/applications", "/var/lib/flatpak/exports/share/applications" }) Assert.Contains(folder, folders);
        Assert.True(folders.ToList().IndexOf("/usr/local/share/applications") < folders.ToList().IndexOf("/usr/share/applications"));
    }
}
