using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Cloudive.Native;

namespace Cloudive.Tests;

/// <summary>What's said to the compositor, byte by byte, and a whole conversation with one that's made up.</summary>
public class WaylandTests
{
    [Fact]
    public void A_request_starts_with_who_its_for_and_how_long_it_is()
    {
        // An example from the book: wl_registry.bind for wl_shm, written out by hand.
        var bytes = new WaylandRequest(2, 0).Add(1u).Add("wl_shm").Add(1u).Add(3u).Finish();
        Assert.Equal("0200000000002000" + "01000000" + "07000000" + "776C5F73686D0000" + "01000000" + "03000000", Convert.ToHexString(bytes));
        Assert.Equal("0700000005000800", Convert.ToHexString(new WaylandRequest(7, 5).Finish()));
    }

    [Theory]
    // The length counts the zero at the end, but not what it's filled up with.
    [InlineData("", "0100000000000000")]
    [InlineData("abc", "0400000061626300")]
    [InlineData("abcd", "050000006162636400000000")]
    [InlineData("é", "03000000C3A90000")]
    public void Words_are_filled_up_to_four_bytes(string text, string expected) => Assert.Equal(expected, Convert.ToHexString(new WaylandRequest(1, 0).Add(text).Finish()[8..]));

    [Theory]
    [InlineData(1, "00010000")]
    [InlineData(-15, "00F1FFFF")]
    [InlineData(0.5, "80000000")]
    [InlineData(-0.00390625, "FFFFFFFF")]
    public void Fractions_are_sent_in_256ths(double value, string expected) => Assert.Equal(expected, Convert.ToHexString(new WaylandRequest(1, 0).AddFixed(value).Finish()[8..]));

    [Fact]
    public void Reads_back_what_was_written()
    {
        var bytes = new WaylandRequest(1, 0).Add("").Add(-5).Add("DP-1").Add("日本語").Add(uint.MaxValue).Add("abc").Add(8u).Finish();
        var about = new WaylandEvent(bytes.AsSpan(8));
        Assert.Equal("", about.String());
        Assert.Equal(-5, about.Int());
        Assert.Equal("DP-1", about.String());
        Assert.Equal("日本語", about.String());
        Assert.Equal(uint.MaxValue, about.UInt());
        Assert.Equal("abc", about.String());
        Assert.Equal(8u, about.UInt());
    }

    [Fact]
    public void A_missing_word_is_an_empty_one()
    {
        // No length at all is how the protocol says there's none, and then no bytes come after it.
        var about = new WaylandEvent([0, 0, 0, 0, 9, 0, 0, 0]);
        Assert.Equal("", about.String());
        Assert.Equal(9u, about.UInt());
    }

    /// <summary>Stands in for a compositor, and is as strict about numbers for new objects as a real one.</summary>
    private sealed class FakeCompositor : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"wl-{Guid.NewGuid():N}"[..12]);
        private readonly Socket _door = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private Socket? _client;
        private uint _highest = 1, _registry;
        private readonly HashSet<uint> _free = [];
        public List<(uint Target, ushort Code, byte[] Data)> Requests { get; } = [];
        /// <summary>What a real one would have hung up over.</summary>
        public string? Broken { get; private set; }

        public FakeCompositor()
        {
            _door.Bind(new UnixDomainSocketEndPoint(_path));
            _door.Listen();
            new Thread(Serve) { IsBackground = true }.Start();
        }

        public Wayland Connect()
        {
            var before = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", _path);
            try { return new Wayland(); }
            finally { Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", before); }
        }

        public void Tell(byte[] bytes) { lock (_door) _client!.Send(bytes); }
        public void Add(uint name, string kind, uint version) => Tell(new WaylandRequest(_registry, 0).Add(name).Add(kind).Add(version).Finish());
        public void Remove(uint name) => Tell(new WaylandRequest(_registry, 1).Add(name).Finish());

        private void New(uint id)
        {
            if (!_free.Remove(id) && id != ++_highest) Broken ??= $"New object {id}, when {_highest} should have been next.";
            _highest = Math.Max(_highest, id);
        }

        private void Serve()
        {
            try
            {
                _client = _door.Accept();
                using var stream = new NetworkStream(_client);
                var head = new byte[8];
                while (true)
                {
                    stream.ReadExactly(head);
                    var (target, about) = (BinaryPrimitives.ReadUInt32LittleEndian(head), BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)));
                    var data = new byte[(about >> 16) - 8];
                    stream.ReadExactly(data);
                    lock (Requests) Requests.Add((target, (ushort)about, data));
                    if (target == 1 && (ushort)about == 1)
                    {
                        New(_registry = BinaryPrimitives.ReadUInt32LittleEndian(data));
                        Add(1, "wl_shm", 1);
                        Add(2, "wl_output", 4);
                        Add(3, "wl_output", 4);
                        Add(4, "wl_seat", 9);
                    }
                    else if (target == 1)
                    {
                        var done = BinaryPrimitives.ReadUInt32LittleEndian(data);
                        New(done);
                        _free.Add(done);
                        Tell([.. new WaylandRequest(done, 0).Add(0u).Finish(), .. new WaylandRequest(1, 1).Add(done).Finish()]);
                    }
                    else if (target == _registry && (ushort)about == 0) New(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(data.Length - 4)));
                }
            }
            catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException) { }
        }

        public void HangUp() => _client!.Shutdown(SocketShutdown.Send);

        public void Dispose()
        {
            _client?.Dispose();
            _door.Dispose();
            File.Delete(_path);
        }
    }

    [Fact]
    public void Finds_out_what_the_compositor_offers()
    {
        using var compositor = new FakeCompositor();
        using var wayland = compositor.Connect();
        Assert.True(wayland.Has("wl_seat"));
        Assert.True(wayland.Has("wl_seat", 9));
        Assert.False(wayland.Has("wl_seat", 10));
        Assert.Equal([2u, 3u], wayland.All("wl_output"));
        Assert.Contains("zwlr_screencopy", Assert.Throws<WaylandException>(() => wayland.Bind("zwlr_screencopy_manager_v1", 1)).Message);

        // It takes the newest version that both of them know.
        var seat = wayland.Bind("wl_seat", 5);
        wayland.Bind("wl_shm", 3);
        wayland.Bind("wl_output", 4, name: 3);
        wayland.Sync();
        Assert.Null(compositor.Broken);
        lock (compositor.Requests)
        {
            var binds = compositor.Requests.Where(r => r.Target == 2 && r.Code == 0).ToList();
            Assert.Equal(new WaylandRequest(2, 0).Add(4u).Add("wl_seat").Add(5u).Add(seat).Finish()[8..], binds[0].Data);
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(binds[1].Data.AsSpan(^8)));
            Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(binds[2].Data));
        }

        var changes = 0;
        wayland.GlobalsChanged += () => Interlocked.Increment(ref changes);
        compositor.Remove(2);
        compositor.Add(9, "wl_output", 4);
        wayland.Sync();
        Assert.Equal([3u, 9u], wayland.All("wl_output"));
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Messages_can_come_in_pieces_and_many_at_once()
    {
        using var compositor = new FakeCompositor();
        using var wayland = compositor.Connect();
        var (heard, all) = (new List<string>(), new TaskCompletionSource());
        var output = wayland.Bind("wl_output", 4, (code, about) =>
        {
            heard.Add($"{code} {about.String()}");
            if (heard.Count == 300) all.SetResult();
        });
        var bytes = Enumerable.Range(0, 300).SelectMany(i => new WaylandRequest(output, 4).Add(new string('x', i % 90) + i).Finish()).ToArray();
        for (var at = 0; at < bytes.Length; at += 1013) compositor.Tell(bytes[at..Math.Min(bytes.Length, at + 1013)]);
        await all.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Enumerable.Range(0, 300).Select(i => $"4 {new string('x', i % 90)}{i}"), heard);
    }

    [Fact]
    public async Task Says_what_the_compositor_did_not_like()
    {
        using var compositor = new FakeCompositor();
        using var wayland = compositor.Connect();
        var lost = new TaskCompletionSource();
        wayland.Lost += lost.SetResult;
        compositor.Tell(new WaylandRequest(1, 0).Add(5u).Add(2u).Add("invalid stride").Finish());
        compositor.HangUp();
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("invalid stride", wayland.Problem);
        Assert.Equal("invalid stride", Assert.Throws<WaylandException>(wayland.Sync).Message);
    }

    /// <summary>A real compositor hangs up when a new object's number isn't the next one, so they have to be sent in the order they were given out.</summary>
    [Fact]
    public async Task New_objects_arrive_in_order_whoever_makes_them()
    {
        using var compositor = new FakeCompositor();
        using var wayland = compositor.Connect();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => { for (var i = 0; i < 400; i++) wayland.Bind("wl_shm", 1); })));
        wayland.Sync();
        Assert.Null(compositor.Broken);
    }

    [Fact]
    public void Says_so_without_a_session()
    {
        var before = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", Path.Combine(Path.GetTempPath(), "no-such-display"));
        try { Assert.Throws<WaylandException>(() => new Wayland()); }
        finally { Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", before); }
    }
}
