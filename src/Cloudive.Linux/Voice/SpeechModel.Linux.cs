using System.Globalization;
using System.Runtime.InteropServices;
using Cloudive.Native;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Cloudive.Voice;

internal sealed partial class SpeechModel
{
    /// <summary>What Linux says when a file can't get any bigger.</summary>
    internal const int DiskFull = 28;

    /// <summary>
    /// Has to be called once, before anything else here. Whisper loads the build of itself that suits the PC, but on Linux .NET doesn't
    /// notice that it's there already, and looks for it where it isn't.
    /// </summary>
    public static void FindLibraries() => NativeLibrary.SetDllImportResolver(typeof(WhisperFactory).Assembly, (name, _, _) =>
    {
        var kind = $"linux-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
        var folder = Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan ? Path.Combine("vulkan", kind) : kind);
        return NativeLibrary.TryLoad(Path.Combine(folder, $"lib{name}.so"), out var library) ? library : 0;
    });

    /// <summary>How much memory the best graphics card has, in bytes.</summary>
    private static long GraphicsMemory() => Memory.Value;

    // Only looked up once, because every copy of the settings asks for it.
    private static readonly Lazy<long> Memory = new(FindMemory);

    private static long FindMemory()
    {
        long most = 0;
        try
        {
            // AMD's driver says so here. Intel's doesn't, and those share the PC's own memory.
            foreach (var card in Directory.Exists("/sys/class/drm") ? Directory.GetDirectories("/sys/class/drm", "card?") : [])
                if (File.Exists($"{card}/device/mem_info_vram_total") && long.TryParse(File.ReadAllText($"{card}/device/mem_info_vram_total").Trim(), out var bytes)) most = Math.Max(most, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (most > 0 || !Programs.Has("nvidia-smi")) return most;
        return (Task.Run(() => Programs.AskAsync("nvidia-smi", "--query-gpu=memory.total", "--format=csv,noheader,nounits")).GetAwaiter().GetResult() ?? "").Split('\n')
            .Select(line => long.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var megabytes) ? megabytes << 20 : 0).DefaultIfEmpty().Max();
    }
}
