using System.Collections.Concurrent;
using System.Drawing;
using SkiaSharp;

namespace Cloudive.Native;

/// <summary>Takes pictures of the monitors.</summary>
internal sealed class Screen
{
    private const int Quality = 85;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly Wayland _wayland;
    private readonly uint _manager, _memory;
    /// <summary>What the compositor knows each monitor by, by the name Hyprland has for it.</summary>
    private readonly ConcurrentDictionary<string, uint> _outputs = new();
    private readonly HashSet<uint> _known = [];

    public Screen(Wayland wayland)
    {
        _wayland = wayland;
        _manager = wayland.Bind("zwlr_screencopy_manager_v1", 1);
        _memory = wayland.Bind("wl_shm", 1);
        FindOutputs();
        // On another thread, because this one has to read the answers.
        wayland.GlobalsChanged += () => ThreadPool.QueueUserWorkItem(_ => { try { FindOutputs(); } catch (WaylandException) { } });
    }

    private void FindOutputs()
    {
        lock (_known)
        {
            var fresh = new List<(uint Id, string[] Name)>();
            foreach (var name in _wayland.All("wl_output"))
            {
                if (!_known.Add(name)) continue;
                var called = new[] { "" };
                fresh.Add((_wayland.Bind("wl_output", 4, (code, about) => { if (code == 4) Volatile.Write(ref called[0], about.String()); }, name), called));
            }
            // What each is called can arrive before its number is known here, so that's only put together once all of it is in.
            _wayland.Sync();
            foreach (var (id, name) in fresh) _outputs[Volatile.Read(ref name[0])] = id;
        }
    }

    /// <summary>Takes a picture of part of a monitor.</summary>
    /// <param name="region">What part, in the pixels that windows are laid out in, counted from the corner of the monitor.</param>
    /// <exception cref="InvalidOperationException">It can't be seen.</exception>
    public async Task<SKBitmap> GrabAsync(Monitor monitor, Rectangle region, CancellationToken ct)
    {
        const string Trouble = "Couldn't see the screen. It may be locked, or turned off. Deal with that, then say continue.";
        if (!_outputs.TryGetValue(monitor.Name, out var output)) throw new InvalidOperationException(Trouble);
        var (offered, done) = (new TaskCompletionSource<(uint Format, int Wide, int Tall, int Stride)>(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var upsideDown = false;
        void Fail()
        {
            var problem = new InvalidOperationException(Trouble);
            offered.TrySetException(problem);
            done.TrySetException(problem);
        }
        try
        {
            var frame = _wayland.Create(_manager, 1, (request, id) => request.Add(id).Add(0).Add(output).Add(region.X).Add(region.Y).Add(region.Width).Add(region.Height), (code, about) =>
            {
                switch (code)
                {
                    case 0: offered.TrySetResult((about.UInt(), about.Int(), about.Int(), about.Int())); break;
                    case 1: upsideDown = (about.UInt() & 1) != 0; break;
                    case 2: done.TrySetResult(); break;
                    case 3: Fail(); break;
                }
            });
            // Nobody may be waiting for the second when the first goes wrong.
            _ = done.Task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            try
            {
                var (format, wide, tall, stride) = await offered.Task.WaitAsync(Patience, ct);
                using var file = Wayland.NewSharedFile((long)stride * tall);
                var pool = _wayland.Create(_memory, 0, (request, id) => request.Add(id).Add(file).Add(stride * tall));
                var buffer = _wayland.Create(pool, 0, (request, id) => request.Add(id).Add(0).Add(wide).Add(tall).Add(stride).Add(format));
                _wayland.Send(_wayland.To(pool, 1));
                try
                {
                    _wayland.Send(_wayland.To(frame, 0).Add(buffer));
                    await done.Task.WaitAsync(Patience, ct);
                    var pixels = new byte[stride * tall];
                    for (var read = 0; read < pixels.Length;) read += RandomAccess.Read(file, pixels.AsSpan(read), read) is > 0 and var got ? got : throw new InvalidOperationException(Trouble);
                    return Turn(ToPicture(pixels, format, wide, tall, stride), monitor.Turned, upsideDown);
                }
                finally { _wayland.Send(_wayland.To(buffer, 0)); }
            }
            finally { _wayland.Send(_wayland.To(frame, 1)); }
        }
        catch (TimeoutException e) { throw new InvalidOperationException(Trouble, e); }
        catch (WaylandException e) { throw new InvalidOperationException($"Couldn't see the screen. ({e.Message})", e); }
    }

    /// <summary>Reads the kinds of pixels compositors hand out. Those with 10 bits for each color are what HDR and 10-bit monitors have.</summary>
    internal static SKBitmap ToPicture(byte[] pixels, uint format, int wide, int tall, int stride)
    {
        // The four letters each of these goes by, except for the first two, which are older.
        var (kind, swap) = format switch
        {
            0 or 1 => (SKColorType.Bgra8888, false),
            0x34324258 or 0x34324241 => (SKColorType.Rgba8888, false), // XB24, AB24
            0x30334258 or 0x30334241 => (SKColorType.Rgba1010102, false), // XB30, AB30
            0x30335258 or 0x30335241 => (SKColorType.Rgba1010102, true), // XR30, AR30
            _ => throw new InvalidOperationException("This monitor's picture is in a form Cloudive can't read. Try turning off 10-bit color or HDR for it."),
        };
        if (swap)
            for (var i = 0; i + 3 < pixels.Length; i += 4)
            {
                var value = BitConverter.ToUInt32(pixels, i);
                BitConverter.TryWriteBytes(pixels.AsSpan(i), value & 0xC00FFC00 | (value & 0x3FF) << 20 | value >> 20 & 0x3FF);
            }
        var picture = new SKBitmap(new SKImageInfo(wide, tall, SKColorType.Bgra8888, SKAlphaType.Opaque));
        unsafe
        {
            fixed (byte* data = pixels)
            {
                using var given = new SKPixmap(new SKImageInfo(wide, tall, kind, SKAlphaType.Opaque), (nint)data, stride);
                using var pixmap = picture.PeekPixels();
                given.ReadPixels(pixmap);
            }
        }
        return picture;
    }

    /// <summary>Puts a picture the way up that the monitor shows it. The compositor hands it over as the monitor's panel has it.</summary>
    internal static SKBitmap Turn(SKBitmap picture, int turned, bool upsideDown)
    {
        if (turned == 0 && !upsideDown) return picture;
        var sideways = turned % 2 == 1;
        var result = new SKBitmap(new SKImageInfo(sideways ? picture.Height : picture.Width, sideways ? picture.Width : picture.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (picture)
        using (var canvas = new SKCanvas(result))
        {
            canvas.Translate(result.Width / 2f, result.Height / 2f);
            if (turned >= 4) canvas.Scale(-1, 1);
            canvas.RotateDegrees(90 * (turned % 4));
            if (upsideDown) canvas.Scale(1, -1);
            canvas.DrawBitmap(picture, -picture.Width / 2f, -picture.Height / 2f);
        }
        return result;
    }

    public static Shot Encode(SKBitmap picture, int width, int height)
    {
        using var scaled = picture.Width == width && picture.Height == height ? null : picture.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var data = (scaled ?? picture).Encode(SKEncodedImageFormat.Jpeg, Quality);
        return new Shot(data.ToArray(), "image/jpeg", width, height);
    }

    /// <summary>A tiny greyscale copy, for noticing when the screen has stopped changing.</summary>
    /// <param name="ignore">What to leave out, as parts of the picture from 0 to 1.</param>
    public static byte[] Thumbprint(SKBitmap picture, IEnumerable<RectangleF> ignore)
    {
        using var small = picture.Resize(new SKImageInfo(96, 54, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var bytes = new byte[96 * 54];
        var skip = ignore.ToList();
        for (var y = 0; y < 54; y++)
            for (var x = 0; x < 96; x++)
                if (!skip.Exists(area => area.Contains((x + 0.5f) / 96, (y + 0.5f) / 54)))
                    bytes[y * 96 + x] = small.GetPixel(x, y) is var color ? (byte)((Math.Max(color.Red, Math.Max(color.Green, color.Blue)) + Math.Min(color.Red, Math.Min(color.Green, color.Blue))) / 2) : (byte)0;
        return bytes;
    }
}
