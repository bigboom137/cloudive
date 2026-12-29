using System.Security.Cryptography;
using System.Text;
using Cloudive.Providers;

namespace Cloudive.Tests;

/// <summary>API keys and the like, which are encrypted before they're saved.</summary>
[Collection(SavesSettings.Name)]
public class SecretTests
{
    /// <summary>Runs something as another copy of Cloudive, which has a key of its own.</summary>
    private static void AsAnotherCopy(Action test)
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-secrets");
        OwnData.Set(folder.FullName);
        try { test(); }
        finally
        {
            File.Delete(OwnKey.File);
            OwnData.Set(OwnData.Folder);
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("sk-ant-api03-abc")]
    [InlineData("pässwörd 日本語 😀\n")]
    [InlineData(" ")]
    public void Comes_back_as_it_was(string secret)
    {
        var saved = AppSettings.Protect(secret);
        Assert.Equal(secret, AppSettings.Unprotect(saved));
        if (secret != " ") Assert.DoesNotContain(secret.Trim(), Encoding.UTF8.GetString(Convert.FromBase64String(saved)));
    }

    [Fact]
    public void Long_ones_do_too()
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(20_000));
        Assert.Equal(secret, AppSettings.Unprotect(AppSettings.Protect(secret)));
        Assert.Equal("", AppSettings.Unprotect(AppSettings.Protect("")));
    }

    [Fact]
    public void The_same_one_never_looks_the_same_twice() => Assert.Equal(50, Enumerable.Range(0, 50).Select(_ => AppSettings.Protect("same")).Distinct().Count());

    [Fact]
    public void One_that_was_changed_is_not_read()
    {
        var saved = Convert.FromBase64String(AppSettings.Protect("secret"));
        for (var i = 0; i < saved.Length; i++)
        {
            var changed = (byte[])saved.Clone();
            changed[i] ^= 1;
            Assert.Equal("", AppSettings.Unprotect(Convert.ToBase64String(changed)));
        }
        for (var length = 0; length < saved.Length; length++) Assert.Equal("", AppSettings.Unprotect(Convert.ToBase64String(saved[..length])));
        Assert.Equal("", AppSettings.Unprotect(Convert.ToBase64String([.. saved, 0])));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    // What the Windows app would have saved.
    [InlineData("AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAAuXkLm0nQ8kGm2nHk3Zk0nwAAAAACAAAAAAAQZgAAAAEAACAAAAA=")]
    public void Anything_else_is_empty(string? saved) => Assert.Equal("", AppSettings.Unprotect(saved));

    [Fact]
    public void Another_copy_cannot_read_it()
    {
        var saved = AppSettings.Protect("secret");
        AsAnotherCopy(() => Assert.Equal("", AppSettings.Unprotect(saved)));
        Assert.Equal("secret", AppSettings.Unprotect(saved));
    }

    [Fact]
    public void A_lost_or_broken_key_only_loses_what_it_was_for() => AsAnotherCopy(() =>
    {
        var saved = AppSettings.Protect("secret");
        File.Delete(OwnKey.File);
        Assert.Equal("", AppSettings.Unprotect(saved));
        // Written while the disk was full.
        File.WriteAllBytes(OwnKey.File, new byte[5]);
        Assert.Equal("", AppSettings.Unprotect(saved));
        Assert.Equal("new", AppSettings.Unprotect(AppSettings.Protect("new")));
        Assert.Equal(32, new FileInfo(OwnKey.File).Length);
    });

    /// <summary>The first time, there's no key yet, and a phone can connect just as the person saves their settings.</summary>
    // Windows doesn't let anybody read a file while it's being moved into place, and Linux does.
    [LinuxFact]
    public void The_first_ones_can_be_saved_at_the_same_time()
    {
        for (var round = 0; round < 20; round++)
            AsAnotherCopy(() =>
            {
                var saved = new string[8];
                using var start = new Barrier(saved.Length);
                var problems = new System.Collections.Concurrent.ConcurrentBag<Exception>();
                var threads = Enumerable.Range(0, saved.Length).Select(i => new Thread(() =>
                {
                    start.SignalAndWait();
                    try { saved[i] = AppSettings.Protect($"secret {i}"); }
                    catch (Exception e) { problems.Add(e); }
                })).ToList();
                threads.ForEach(thread => thread.Start());
                threads.ForEach(thread => thread.Join());
                Assert.Empty(problems);
                Assert.All(Enumerable.Range(0, saved.Length), i => Assert.Equal($"secret {i}", AppSettings.Unprotect(saved[i])));
            });
    }

    [Fact]
    public void A_providers_key_is_not_in_the_settings_as_it_is()
    {
        var provider = ProviderSettings.Presets()[0];
        AppSettings.SetKey(provider, "sk-ant-secret");
        Assert.DoesNotContain("sk-ant", provider.ProtectedKey);
        Assert.Equal("sk-ant-secret", AppSettings.GetKey(provider));
        AppSettings.SetKey(provider, "");
        Assert.Null(provider.ProtectedKey);
        Assert.Equal("", AppSettings.GetKey(provider));
    }

#pragma warning disable CA1416 // Only run on Linux.
    [LinuxFact]
    public void Only_the_person_themselves_can_read_them() => AsAnotherCopy(() =>
    {
        const UnixFileMode mine = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        AppSettings.Protect("secret");
        Assert.Equal(mine, File.GetUnixFileMode(OwnKey.File));
        File.SetUnixFileMode(AppSettings.Folder, mine | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        AppSettings.ProtectFolder();
        Assert.Equal(mine | UnixFileMode.UserExecute, File.GetUnixFileMode(AppSettings.Folder));
    });
#pragma warning restore CA1416
}
