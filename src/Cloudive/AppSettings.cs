using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Providers;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive;

/// <summary>An instruction to use again.</summary>
public sealed class SavedTask
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>What to call it in a list, which is how it starts if it has no name.</summary>
    [JsonIgnore] public string Title => Shorten(Name) is { Length: > 0 } name ? name : Shorten(Text) is { Length: > 0 } text ? text : "New saved task";

    /// <summary>As much as fits on a line.</summary>
    internal static string Shorten(string text, int most = 48)
    {
        var words = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return words.Length <= most ? words : words[..(most - 1)].TrimEnd() + "…";
    }
}

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    /// <summary>Set CLOUDIVE_DATA to keep settings somewhere else, such as next to a portable copy.</summary>
    private static string? OwnFolder => Environment.GetEnvironmentVariable("CLOUDIVE_DATA") is { Length: > 0 } folder ? folder : null;
    /// <summary>Where everything the person has here is kept.</summary>
    internal static string Folder => OwnFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cloudive");
    private static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>What to call the things only one copy can have. A copy with its own settings can run next to the usual one.</summary>
    public static string InstanceName => OwnFolder is null
        ? "Cloudive"
        : $"Cloudive-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(OwnFolder).ToLowerInvariant())))[..16]}";

    public string ActiveProvider { get; set; } = "claude-plan";
    public List<ProviderSettings> Providers { get; set; } = ProviderSettings.Presets();
    public Speed Speed { get; set; } = Speed.Balanced;
    public string CustomInstructions { get; set; } = "";
    public string AskBefore { get; set; } = RiskGuard.DefaultAskBefore;
    /// <summary>The built-in words when this was last saved, so that a newer version can tell which ones the person took out.</summary>
    public string? AskBeforeOffered { get; set; }
    /// <summary>Seconds of stillness before the agent carries on after the person takes over. 0 waits for them to press Resume.</summary>
    public int ResumeAfterSeconds { get; set; }
    /// <summary>Opens the bar listening.</summary>
    public string Shortcut { get; set; } = "Ctrl+Space";
    /// <summary>Opens the bar to type in, with the microphone off.</summary>
    public string TypeShortcut { get; set; } = "Ctrl+Shift+Space";
    public Appearance Appearance { get; set; }
    public SpeechQuality SpeechQuality { get; set; } = SpeechModel.Suggested;
    /// <summary>What the microphone to listen with is called. Empty for the one Windows uses.</summary>
    public string Microphone { get; set; } = "";
    /// <summary>Where the bar sits. Once it has been dragged, this is only which way it grows.</summary>
    public BarPlace BarPlace { get; set; }
    /// <summary>
    /// Where the edges that stay put were dragged to. Empty if it hasn't been. Versions before 0.3 kept this under
    /// other names, for a bar with another shape, so those are left behind.
    /// </summary>
    public double? BarX { get; set; }
    public double? BarY { get; set; }
    /// <summary>The scaling of the monitor those were measured on. Empty if it was dragged there by an older version.</summary>
    public double? BarScale { get; set; }
    /// <summary>How big the bar and the captions are, as a percentage of their usual size.</summary>
    public int BarSize { get; set; } = 100;
    /// <summary>How many days questions and answers are kept on this PC. 0 doesn't keep them.</summary>
    public int KeepHistoryDays { get; set; } = 30;
    /// <summary>Whether opening the bar starts a new task, rather than going on with the last one.</summary>
    public bool NewTaskEachTime { get; set; }
    public ReadAloud ReadAloud { get; set; }
    /// <summary>Whether to ask GitHub once a day if there's a newer version.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>The last version the person was told about, so that it's only once.</summary>
    public string UpdateAnnounced { get; set; } = "";
    /// <summary>Instructions the person uses often.</summary>
    public List<SavedTask> SavedTasks { get; set; } = [];

    /// <summary>The phones that can use this PC's Claude Code.</summary>
    public PhoneLinkSettings PhoneLink { get; set; } = new();

    [JsonIgnore] public ProviderSettings Provider => Providers.FirstOrDefault(p => p.Id == ActiveProvider) ?? Providers[0];

    /// <summary>Whether there's enough set up to run a task.</summary>
    [JsonIgnore] public bool Ready => Provider is { } p && p.Model.Length > 0 && (p.Protocol == Protocol.ClaudeCode
        ? ClaudeCode.Find() is not null
        : p.BaseUrl.Length > 0 && (!p.NeedsKey || GetKey(p).Length > 0));

    public static AppSettings Load()
    {
        AppSettings settings;
        try { settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { settings = new AppSettings(); }
        catch (JsonException)
        {
            // Keep the unreadable file rather than overwriting it on the next save.
            File.Copy(FilePath, FilePath + ".bad", overwrite: true);
            settings = new AppSettings();
        }

        // Providers added in newer versions go where a new install would have them.
        var presets = ProviderSettings.Presets();
        foreach (var provider in settings.Providers)
            if (presets.Find(p => p.Id == provider.Id) is { } preset) provider.Name = preset.Name;
        for (var i = 0; i < presets.Count; i++)
            if (settings.Providers.All(p => p.Id != presets[i].Id)) settings.Providers.Insert(Math.Min(i, settings.Providers.Count), presets[i]);
        settings.AddNewWords();
        return settings;
    }

    /// <summary>Adds words that are new in this version to the person's own list, leaving the rest of it alone.</summary>
    private void AddNewWords()
    {
        static IEnumerable<string> Words(string list) => list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        // An empty list means they don't want any of this.
        if (AskBefore.Trim().Length > 0)
        {
            var known = Words(AskBeforeOffered ?? RiskGuard.FirstAskBefore).Concat(Words(AskBefore)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = Words(RiskGuard.DefaultAskBefore).Where(word => !known.Contains(word)).ToList();
            if (added.Count > 0) AskBefore = $"{AskBefore.Trim().TrimEnd(',')}, {string.Join(", ", added)}";
        }
        AskBeforeOffered = RiskGuard.DefaultAskBefore;
    }

    /// <summary>Keeps these for next time. Returns false if that isn't possible, such as with a full disk. They still count until Cloudive closes.</summary>
    public bool Save()
    {
        var temporary = FilePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            using (var file = File.Create(temporary))
            {
                JsonSerializer.Serialize(file, this, Json);
                // Otherwise, losing power right after this could leave an empty file in place of the old one.
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, FilePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The same settings, to try changes on.</summary>
    internal AppSettings Copy() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;

    public static string GetKey(ProviderSettings provider) => Unprotect(provider.ProtectedKey);

    public static void SetKey(ProviderSettings provider, string key) => provider.ProtectedKey = key.Length == 0 ? null : Protect(key);

    /// <summary>Encrypts something so that only this Windows account can read it.</summary>
    internal static string Protect(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser));

    /// <summary>Empty if there's nothing to read, or if it was encrypted on another PC or account.</summary>
    internal static string Unprotect(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }
}
