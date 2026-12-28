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

/// <summary>Which answers are read out loud without being asked to, outside of Live.</summary>
public enum ReadsAloud { WhenAsked, WhenSpokenTo, Always }

/// <summary>Whether it's light or dark. Black is dark with nothing lit behind the words, which saves some battery on most phones.</summary>
public enum Shades { Phone, Light, Dark, Black }

/// <summary>The color Cloudive has everything in, or whichever goes with the phone's wallpaper.</summary>
public enum Accent { Sky, Violet, Rose, Copper, Meadow, Sea, Slate, Wallpaper }

/// <summary>What the ball of light in Live does while somebody talks to it.</summary>
public enum BallShape { Veils, Rings, Swells, Still }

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
    /// <summary>Whether it answers on the lock screen, within <see cref="Phone.PhoneTools.WhenLocked"/>.</summary>
    public bool AnswersWhenLocked { get; set; } = true;
    /// <summary>Whether chats are saved on the phone, for as long as <see cref="KeepChatsDays"/>.</summary>
    public bool KeepsChats { get; set; } = true;
    /// <summary>Days after which what was said is deleted. 0 keeps it until the person deletes it.</summary>
    public int KeepChatsDays { get; set; } = (int)ChatLog.Usual.TotalDays;
    /// <summary>Minutes without a word after which opening the panel starts a new chat. 0 never does, and less than that always does.</summary>
    public int NewChatAfterMinutes { get; set; } = 30;
    /// <summary>Whether Live says its answers out loud, rather than only showing them.</summary>
    public bool LiveTalks { get; set; } = true;
    /// <summary>Whether Live shows what it hears the person say, as they say it.</summary>
    public bool LiveShowsWords { get; set; } = true;
    /// <summary>Whether Live also listens while it talks, so that talking interrupts it.</summary>
    public bool LiveInterrupts { get; set; }
    /// <summary>Seconds without a word after which Live mutes the microphone. 0 never does.</summary>
    public int LiveMuteSeconds { get; set; }
    /// <summary>Whether Live also mutes the microphone after each answer, until the light is tapped.</summary>
    public bool LiveMutesAfterAnswer { get; set; }
    /// <summary>Minutes without a word after which Live ends. 0 waits for the person to end it.</summary>
    public int LiveEndsAfterMinutes { get; set; } = 1;
    /// <summary>Whether music and videos stay paused for as long as Live is open.</summary>
    public bool LivePausesSounds { get; set; }
    /// <summary>The microphone to listen with, as <see cref="Phone.Mic.Key"/>. Empty lets the phone choose.</summary>
    public string Microphone { get; set; } = "";
    /// <summary>Seconds without a word after which the microphone turns off, outside of Live.</summary>
    public int MicrophoneSeconds { get; set; } = 20;
    /// <summary>Whether the microphone turns off once it has heard one task, outside of Live. Otherwise it stays on during the task.</summary>
    public bool ListensOnce { get; set; }
    public ReadsAloud ReadsAloud { get; set; }
    /// <summary>How fast it talks, as a percentage of the usual speed of the phone's voice.</summary>
    public int TalkingSpeed { get; set; } = 100;
    /// <summary>How many steps a task may take before it stops to ask.</summary>
    public int MostSteps { get; set; } = 100;
    /// <summary>Whether there's light around the screen while the agent works.</summary>
    public bool Glows { get; set; } = true;
    public bool Vibrates { get; set; } = true;
    public Shades Shades { get; set; }
    public Accent Accent { get; set; }
    /// <summary>How round corners are, as a percentage of the usual.</summary>
    public int Corners { get; set; } = 100;
    /// <summary>How large what's asked and answered is written, as a percentage of the usual.</summary>
    public int TextSize { get; set; } = 100;
    /// <summary>How large the ball of light in Live is, likewise.</summary>
    public int BallSize { get; set; } = 100;
    public BallShape BallShape { get; set; }
    /// <summary>How strongly it reacts, as a percentage of the usual. More also shows a quiet voice better.</summary>
    public int BallStrength { get; set; } = 100;
    /// <summary>How fast that turns, likewise.</summary>
    public int BallSpeed { get; set; } = 100;
    /// <summary>Whether to ask GitHub if there's a newer version, once a day at most, when the app is opened.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>When it last did, what it found, and which version the person has had enough of hearing about.</summary>
    public DateTimeOffset? UpdateLooked { get; set; }
    public string UpdateVersion { get; set; } = "";
    public string UpdatePage { get; set; } = "";
    public string UpdateHidden { get; set; } = "";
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
            try { File.Copy(FilePath, FilePath + ".bad", overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            settings = new PhoneSettings();
        }
        if (settings.OpensListening) (settings.Opens, settings.OpensListening) = (OpensAs.Listening, false);
        var presets = ProviderSettings.Presets();
        // Providers added in newer versions go where a new install would have them.
        for (var i = 0; i < presets.Count; i++)
            if (settings.Providers.All(p => p.Id != presets[i].Id)) settings.Providers.Insert(Math.Min(i, settings.Providers.Count), presets[i]);
        return settings;
    }

    /// <returns>Whether it could be saved. If not, such as on a full phone, it still holds until Cloudive is started again.</returns>
    public bool Save()
    {
        lock (this)
        {
            var temporary = FilePath + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
                File.Move(temporary, FilePath, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Android.Util.Log.Warn("Cloudive", $"Couldn't save the settings: {e.Message}");
                return false;
            }
        }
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
