using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Cloudive.Native;

/// <summary>The numbers and words that come with an event, in the order the protocol lists them.</summary>
internal ref struct WaylandEvent(ReadOnlySpan<byte> data)
{
    private ReadOnlySpan<byte> _data = data;

    public uint UInt()
    {
        var value = BinaryPrimitives.ReadUInt32LittleEndian(_data);
        _data = _data[4..];
        return value;
    }

    public int Int() => (int)UInt();

    public string String()
    {
        var length = (int)UInt();
        // It comes with a zero at the end, and is filled up to four bytes.
        var text = length == 0 ? "" : Encoding.UTF8.GetString(_data[..(length - 1)]);
        _data = _data[((length + 3) & ~3)..];
        return text;
    }
}

/// <summary>Puts together the bytes of one request.</summary>
internal sealed class WaylandRequest(uint target, ushort code)
{
    private readonly List<byte> _data = [.. BitConverter.GetBytes(target), 0, 0, 0, 0];

    public SafeHandle? File { get; private set; }

    public WaylandRequest Add(uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        _data.AddRange(bytes);
        return this;
    }

    public WaylandRequest Add(int value) => Add((uint)value);

    /// <summary>A number with a fraction, which is sent in 256ths.</summary>
    public WaylandRequest AddFixed(double value) => Add((int)Math.Round(value * 256));

    public WaylandRequest Add(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Add((uint)bytes.Length + 1);
        _data.AddRange(bytes);
        _data.Add(0);
        while (_data.Count % 4 != 0) _data.Add(0);
        return this;
    }

    /// <summary>An open file goes along with the message rather than in it.</summary>
    public WaylandRequest Add(SafeHandle file)
    {
        File = file;
        return this;
    }

    public byte[] Finish()
    {
        var bytes = _data.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)bytes.Length << 16 | code);
        return bytes;
    }
}

/// <summary>What the compositor did not like, after which it no longer talks to us.</summary>
internal sealed class WaylandException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A connection of our own to the compositor, next to the one GTK has. It's for what GTK doesn't offer: taking screenshots,
/// moving the mouse, typing, and hearing about shortcuts and about the person using their own mouse and keyboard.
/// </summary>
internal sealed class Wayland : IDisposable
{
    public delegate void Handler(ushort code, WaylandEvent about);

    private readonly record struct Global(uint Name, uint Version);

    private readonly Socket _socket;
    private readonly object _writing = new();
    private readonly ConcurrentDictionary<uint, Handler> _handlers = new();
    private readonly List<(string Interface, Global Global)> _globals = [];
    private readonly Stack<uint> _free = new();
    private uint _registry, _last = 1;
    private volatile bool _closed;

    /// <summary>Why it stopped working, if it did.</summary>
    public string? Problem { get; private set; }

    /// <summary>A screen, mouse or the like that wasn't there before, or is gone. Raised on the thread that reads.</summary>
    public event Action? GlobalsChanged;
    public event Action? Lost;

    public Wayland()
    {
        var display = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } name ? name : "wayland-0";
        var path = Path.IsPathRooted(display) ? display : Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/run/user/1000", display);
        _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { _socket.Connect(new UnixDomainSocketEndPoint(path)); }
        catch (SocketException e) { throw new WaylandException("There's no Wayland session to connect to.", e); }

        _handlers[1] = OnDisplay;
        _registry = New(OnRegistry);
        Send(new WaylandRequest(1, 1).Add(_registry));
        new Thread(Read) { IsBackground = true, Name = "Wayland", Priority = ThreadPriority.AboveNormal }.Start();
        Sync();
    }

    // ----- objects

    /// <summary>Makes up a number for an object that a request is about to create.</summary>
    private uint New(Handler? handler = null)
    {
        lock (_writing)
        {
            var id = _free.TryPop(out var used) ? used : ++_last;
            _handlers[id] = handler ?? ((_, _) => { });
            return id;
        }
    }

    /// <summary>
    /// Sends a request that creates an object, and returns that object's number. The compositor has to hear about new numbers in the
    /// order they were made up in, whichever thread it was, or it hangs up.
    /// </summary>
    /// <param name="fill">Adds the rest to the request, with the new number in its place.</param>
    public uint Create(uint target, ushort code, Func<WaylandRequest, uint, WaylandRequest> fill, Handler? handler = null)
    {
        lock (_writing)
        {
            var id = New(handler);
            Send(fill(To(target, code), id));
            return id;
        }
    }

    public bool Has(string kind, uint version = 1)
    {
        lock (_globals) return _globals.Exists(g => g.Interface == kind && g.Global.Version >= version);
    }

    /// <summary>Everything there is of a kind, such as each of the screens, by the compositor's own numbers.</summary>
    public IReadOnlyList<uint> All(string kind)
    {
        lock (_globals) return [.. _globals.Where(g => g.Interface == kind).Select(g => g.Global.Name)];
    }

    /// <summary>Starts using something the compositor offers.</summary>
    /// <param name="version">The newest version we know how to talk to.</param>
    /// <exception cref="WaylandException">It doesn't offer that.</exception>
    public uint Bind(string kind, uint version, Handler? handler = null, uint? name = null)
    {
        Global global;
        lock (_globals)
        {
            var found = _globals.Where(g => g.Interface == kind && (name is null || g.Global.Name == name)).Select(g => (Global?)g.Global).FirstOrDefault();
            global = found ?? throw new WaylandException($"This compositor doesn't offer {kind}, which Cloudive needs.");
        }
        return Create(_registry, 0, (request, id) => request.Add(global.Name).Add(kind).Add(Math.Min(version, global.Version)).Add(id), handler);
    }

    private void OnDisplay(ushort code, WaylandEvent about)
    {
        if (code == 1)
        {
            // Done with. Its number can be used again.
            var id = about.UInt();
            _handlers.TryRemove(id, out _);
            lock (_writing) _free.Push(id);
            return;
        }
        about.UInt();
        about.UInt();
        Problem = about.String();
    }

    private void OnRegistry(ushort code, WaylandEvent about)
    {
        var name = about.UInt();
        lock (_globals)
        {
            if (code == 0) _globals.Add((about.String(), new Global(name, about.UInt())));
            else _globals.RemoveAll(g => g.Global.Name == name);
        }
        GlobalsChanged?.Invoke();
    }

    // ----- talking

    public WaylandRequest To(uint target, ushort code) => new(target, code);

    public unsafe void Send(WaylandRequest request)
    {
        var bytes = request.Finish();
        lock (_writing)
        {
            if (_closed) throw new WaylandException(Problem ?? "Lost contact with the compositor.");
            try
            {
                if (request.File is null) for (var sent = 0; sent < bytes.Length;) sent += _socket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
                else SendWithFile(bytes, request.File);
            }
            catch (SocketException e) { throw new WaylandException(Problem ?? "Lost contact with the compositor.", e); }
        }
    }

    /// <summary>Waits until the compositor has dealt with everything sent before this, and its answers have been read. Not for use in a handler.</summary>
    public void Sync()
    {
        using var done = new ManualResetEventSlim();
        Create(1, 0, (request, id) => request.Add(id), (_, _) => done.Set());
        for (var waited = 0; !done.Wait(100); waited += 100)
            if (_closed || waited > 5000) throw new WaylandException(Problem ?? "The compositor doesn't answer.");
    }

    private void Read()
    {
        var buffer = new byte[1 << 16];
        var have = 0;
        try
        {
            while (true)
            {
                var got = _socket.Receive(buffer, have, buffer.Length - have, SocketFlags.None);
                if (got == 0) break;
                have += got;
                var at = 0;
                while (have - at >= 8)
                {
                    var target = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at));
                    var about = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 4));
                    var length = (int)(about >> 16);
                    if (have - at < length) break;
                    if (_handlers.TryGetValue(target, out var handler)) handler((ushort)about, new WaylandEvent(buffer.AsSpan(at + 8, length - 8)));
                    at += length;
                }
                buffer.AsSpan(at, have - at).CopyTo(buffer);
                have -= at;
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        if (_closed) return;
        _closed = true;
        Lost?.Invoke();
    }

    public void Dispose()
    {
        _closed = true;
        _socket.Dispose();
    }

    // ----- sending an open file, which .NET has no way to do

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Piece { public byte* Base; public nuint Length; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Message { public void* Name; public uint NameLength; public Piece* Pieces; public nuint Count; public void* Control; public nuint ControlLength; public int Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Control { public nuint Length; public int Level, Type, File, Padding; }

    [DllImport("libc", SetLastError = true)] private static extern unsafe nint sendmsg(int socket, Message* message, int flags);

    private unsafe void SendWithFile(byte[] bytes, SafeHandle file)
    {
        const int Quietly = 0x4000; // MSG_NOSIGNAL
        fixed (byte* data = bytes)
        {
            var piece = new Piece { Base = data, Length = (nuint)bytes.Length };
            // SOL_SOCKET and SCM_RIGHTS.
            var control = new Control { Length = 20, Level = 1, Type = 1, File = (int)file.DangerousGetHandle() };
            var message = new Message { Pieces = &piece, Count = 1, Control = &control, ControlLength = 24 };
            if (sendmsg((int)_socket.Handle, &message, Quietly) != bytes.Length) throw new WaylandException("Couldn't hand a file to the compositor.");
        }
    }

    /// <summary>A file in memory that only we and whoever it's sent to can see.</summary>
    public static Microsoft.Win32.SafeHandles.SafeFileHandle NewSharedFile(long size)
    {
        var path = Path.Combine("/dev/shm", $"cloudive-{Guid.NewGuid():N}");
        var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
        // It stays for as long as somebody has it open.
        File.Delete(path);
        RandomAccess.SetLength(file, size);
        return file;
    }
}
