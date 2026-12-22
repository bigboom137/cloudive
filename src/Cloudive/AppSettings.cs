using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cloudive.Agent;
using Cloudive.Providers;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive;

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    /// <summary>Set CLOUDIVE_DATA to keep settings somewhere else, such as next to a portable copy.</summary>
    private static string FilePath => Path.Combine(
        Environment.GetEnvironmentVariable("CLOUDIVE_DATA") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cloudive"),
        "settings.json");

    public string ActiveProvider { get; set; } = "claude-plan";
    public List<ProviderSettings> Providers { get; set; } = ProviderSettings.Presets();
    public Speed Speed { get; set; } = Speed.Balanced;
    public string CustomInstructions { get; set; } = "";
    public string AskBefore { get; set; } = RiskGuard.DefaultAskBefore;
    /// <summary>Seconds of stillness before the agent carries on after the person takes over. 0 waits for them to press Resume.</summary>
    public int ResumeAfterSeconds { get; set; }
    public string Shortcut { get; set; } = "Ctrl+Space";
    public Appearance Appearance { get; set; }
    public SpeechQuality SpeechQuality { get; set; } = SpeechModel.Suggested;
    public double? BarCenterX { get; set; }
    public double? BarBottom { get; set; }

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
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, FilePath, overwrite: true);
    }

    public static string GetKey(ProviderSettings provider)
    {
        if (string.IsNullOrEmpty(provider.ProtectedKey)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(provider.ProtectedKey), null, DataProtectionScope.CurrentUser)); }
        // Settings copied from another PC or account can't be decrypted. The key has to be entered again.
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }

    public static void SetKey(ProviderSettings provider, string key) => provider.ProtectedKey = key.Length == 0
        ? null
        : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
}
