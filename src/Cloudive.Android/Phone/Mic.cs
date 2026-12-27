using System.Buffers.Binary;

namespace Cloudive.Phone;

/// <summary>A microphone the person can choose.</summary>
/// <param name="Kind">Android's number for what sort of device it is.</param>
/// <param name="Name">What it's called. Empty if there's only ever one of its kind.</param>
internal readonly record struct Mic(int Kind, string Name)
{
    private const int Wired = 3, Bluetooth = 7, Own = 15, LowEnergy = 26;
    private static readonly int[] Usb = [11, 12, 22];

    /// <summary>Null for what isn't a microphone to talk into, such as a phone call or the radio.</summary>
    public static Mic? From(int kind, string? name) => kind is Own or Wired
        // Android gives these the name of the phone.
        ? new Mic(kind, "")
        : kind is Bluetooth or LowEnergy || Usb.Contains(kind) ? new Mic(kind, name?.Trim() ?? "") : null;

    /// <summary>What to remember it by. Android's own number for it changes each time it's connected.</summary>
    public string Key => $"{Kind}|{Name}";

    public static Mic? Read(string key) =>
        key.IndexOf('|') is > 0 and var at && int.TryParse(key[..at], out var kind) ? From(kind, key[(at + 1)..]) : null;

    public bool Wireless => Kind is Bluetooth or LowEnergy;

    public string Title => Kind switch
    {
        Own => "This phone's microphone",
        Wired => "Wired headset",
        Bluetooth or LowEnergy => Name.Length > 0 ? $"{Name} (Bluetooth)" : "Bluetooth headset",
        _ => Name.Length > 0 ? $"{Name} (USB)" : "USB microphone",
    };

    /// <summary>What there is to choose from: what to remember, and what to show for it.</summary>
    /// <param name="there">The ones that are connected.</param>
    /// <param name="keep">Keys of ones that stay in the list even if they aren't.</param>
    public static List<(string Key, string Title)> Choices(IEnumerable<Mic> there, params string[] keep)
    {
        List<(string Key, string Title)> choices = [("", "Whichever the phone chooses"), .. there.OrderBy(m => m.Kind == Own ? 0 : 1).Select(m => (m.Key, m.Title)).DistinctBy(m => m.Key)];
        foreach (var key in keep)
            if (choices.All(c => c.Key != key)) choices.Add((key, $"{Read(key)?.Title ?? "Another microphone"} (not connected)"));
        return choices;
    }

    /// <summary>How loud 16-bit sound is, from 0 for a quiet room to 1 for speaking up, evenly spaced to the ear.</summary>
    public static double Loudness(ReadOnlySpan<byte> sound)
    {
        var sum = 0.0;
        for (var i = 0; i + 1 < sound.Length; i += 2)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(sound[i..]) / 32768.0;
            sum += sample * sample;
        }
        // Phones record more quietly for speech recognition than a PC does.
        return sum == 0 ? 0 : Math.Clamp((10 * Math.Log10(sum / (sound.Length / 2)) + 58) / 35, 0, 1);
    }
}
