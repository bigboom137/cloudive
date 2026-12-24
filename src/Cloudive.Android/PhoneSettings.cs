using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Android.Security.Keystore;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Providers;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace Cloudive;

public enum OpensAs { Typing, Listening, Circle, Live }

public sealed class PhoneSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static string FilePath => Path.Combine(Android.App.Application.Context.FilesDir!.AbsolutePath, "settings.json");
    private static PhoneSettings? _current;

    /// <summary>The settings screen and the service run in the same process, so they share one copy.</summary>
    public static PhoneSettings Current => _current ??= Load();

    public string ActiveProvider { get; set; } = "claude-pc";
    public List<ProviderSettings> Providers { get; set; } = ProviderSettings.Presets();
    public Speed Speed { get; set; } = Speed.Balanced;
    public string CustomInstructions { get; set; } = "";
    public string AskBefore { get; set; } = RiskGuard.DefaultAskBefore;
    /// <summary>The built-in words when this was last saved, so that a newer version can tell which ones the person took out.</summary>
    public string? AskBeforeOffered { get; set; } = RiskGuard.DefaultAskBefore;
    /// <summary>Seconds without a touch before the agent carries on after the person takes over. 0 waits for them to say so.</summary>
    public int ResumeAfterSeconds { get; set; }
    /// <summary>How far down the screen the pill is while the agent works, from 0 to 1. 0 is below the status bar.</summary>
    public double PillHeight { get; set; }
    /// <summary>What the shortcut and holding the power button open.</summary>
    public OpensAs Opens { get; set; }
    /// <summary>Whether chats are saved on the phone, for as long as <see cref="Phone.ChatLog.Keeps"/>.</summary>
    public bool KeepsChats { get; set; } = true;
    /// <summary>Minutes without a word after which opening the panel starts a new chat. 0 never does.</summary>
    public int NewChatAfterMinutes { get; set; } = 30;
    /// <summary>What <see cref="Opens"/> was before 0.8.0. Only read.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool OpensListening { get; set; }

    [JsonIgnore] public ProviderSettings Provider => Providers.FirstOrDefault(p => p.Id == ActiveProvider) ?? Providers[0];

    /// <summary>Whether there's enough set up to run a task.</summary>
    [JsonIgnore] public bool Ready => Provider is { } p && p.Model.Length > 0 && (p.BaseUrl.Length > 0 || p.Protocol == Protocol.ClaudeCode) && (!p.NeedsKey || GetKey(p).Length > 0);

    private static PhoneSettings Load()
    {
        PhoneSettings settings;
        try { settings = JsonSerializer.Deserialize<PhoneSettings>(File.ReadAllText(FilePath), Json) ?? new PhoneSettings(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { settings = new PhoneSettings(); }
        catch (JsonException)
        {
            // Keep the unreadable file rather than overwriting it on the next save.
            File.Copy(FilePath, FilePath + ".bad", overwrite: true);
            settings = new PhoneSettings();
        }
        if (settings.OpensListening) (settings.Opens, settings.OpensListening) = (OpensAs.Listening, false);
        var presets = ProviderSettings.Presets();
        // Providers added in newer versions go where a new install would have them.
        for (var i = 0; i < presets.Count; i++)
            if (settings.Providers.All(p => p.Id != presets[i].Id)) settings.Providers.Insert(Math.Min(i, settings.Providers.Count), presets[i]);
        return settings;
    }

    public void Save()
    {
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, FilePath, overwrite: true);
    }

    /// <summary>Remembers the PC this phone is paired with. Can be called from any thread.</summary>
    internal void Keep(ProviderSettings provider, PcLink? pc)
    {
        lock (this)
        {
            SetKey(provider, pc?.Write() ?? "");
            Save();
        }
    }

    // ----- API keys, encrypted with a key that never leaves the phone's secure hardware

    private const string KeyName = "cloudive-api-keys", Method = "AES/GCM/NoPadding";
    private const int NonceLength = 12;

    private static IKey SecretKey()
    {
        var store = KeyStore.GetInstance("AndroidKeyStore")!;
        store.Load(null);
        if (store.GetKey(KeyName, null) is { } existing) return existing;
        var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
        generator.Init(new KeyGenParameterSpec.Builder(KeyName, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm).SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone).Build());
        return generator.GenerateKey()!;
    }

    public static string GetKey(ProviderSettings provider)
    {
        if (string.IsNullOrEmpty(provider.ProtectedKey)) return "";
        try
        {
            var data = Convert.FromBase64String(provider.ProtectedKey);
            var cipher = Cipher.GetInstance(Method)!;
            cipher.Init(CipherMode.DecryptMode, SecretKey(), new GCMParameterSpec(128, data[..NonceLength]));
            return Encoding.UTF8.GetString(cipher.DoFinal(data[NonceLength..])!);
        }
        // The phone can lose its keys, such as after a restore. The API key has to be entered again.
        catch (Exception e) when (e is GeneralSecurityException or FormatException or ArgumentException) { return ""; }
    }

    public static void SetKey(ProviderSettings provider, string key)
    {
        if (key.Length == 0)
        {
            provider.ProtectedKey = null;
            return;
        }
        var cipher = Cipher.GetInstance(Method)!;
        cipher.Init(CipherMode.EncryptMode, SecretKey());
        provider.ProtectedKey = Convert.ToBase64String([.. cipher.GetIV()!, .. cipher.DoFinal(Encoding.UTF8.GetBytes(key))!]);
    }
}
