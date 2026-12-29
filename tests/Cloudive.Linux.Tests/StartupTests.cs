using System.Globalization;
using Cloudive.Agent;

namespace Cloudive.Tests;

public sealed class StartupTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cloudive-startup");
    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Starts_when_the_person_signs_in_only_when_asked_to()
    {
        // Not every desktop has made this folder.
        var folder = Path.Combine(_folder.FullName, "config", "autostart");
        var startup = new Startup(folder);
        Assert.False(startup.On);
        startup.Set(true);
        Assert.True(startup.On);
        startup.Set(true);

        // It has to be a file that desktops can make sense of, and to open without its window.
        var file = Assert.Single(Directory.GetFiles(folder));
        var app = DesktopApps.Read(Path.GetFileName(file), file, File.ReadAllLines(file), "Hyprland", CultureInfo.InvariantCulture);
        Assert.Equal(("Cloudive", "cloudive"), (app!.Name, app.Program));
        Assert.Contains("Exec=cloudive background", File.ReadAllLines(file));
        // Once it has been uninstalled, this keeps desktops from trying.
        Assert.Contains("TryExec=cloudive", File.ReadAllLines(file));
        Assert.DoesNotContain("\r", File.ReadAllText(file));

        // What else starts is none of our business.
        File.WriteAllText(Path.Combine(folder, "other.desktop"), "");
        startup.Set(false);
        Assert.False(startup.On);
        Assert.Equal("other.desktop", Path.GetFileName(Assert.Single(Directory.GetFiles(folder))));
        startup.Set(false);
    }

    [Fact]
    public void Turning_off_what_was_never_on_is_fine()
    {
        var startup = new Startup(Path.Combine(_folder.FullName, "isn't there"));
        startup.Set(false);
        Assert.False(startup.On);
        Assert.Empty(_folder.GetFileSystemInfos());
    }
}
