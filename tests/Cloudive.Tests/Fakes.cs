using Cloudive.Voice;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;

namespace Cloudive.Tests;

/// <summary>Stands in for a provider: plays back scripted replies and keeps every request it got.</summary>
internal sealed class FakeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<(int Status, string Body)> _replies = new();

    public string Url { get; }
    public List<(string Path, JsonNode? Body, WebHeaderCollection Headers)> Requests { get; } = [];

    public FakeServer(params string[] replies)
    {
        foreach (var reply in replies) Reply(reply);
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Url = $"http://localhost:{port}";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = ServeAsync();
    }

    public void Reply(string body, int status = 200) => _replies.Enqueue((status, body));

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            using var reader = new StreamReader(context.Request.InputStream);
            var text = await reader.ReadToEndAsync();
            lock (Requests) Requests.Add((context.Request.Url!.AbsolutePath, text.Length > 0 ? JsonNode.Parse(text) : null, (WebHeaderCollection)context.Request.Headers));
            var (status, body) = _replies.TryDequeue(out var r) ? r : (500, """{"error":{"message":"script ran out"}}""");
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body));
            context.Response.Close();
        }
    }

    public void Dispose() => _listener.Close();
}

internal sealed class FakeDesktop : IDesktop
{
    public List<ComputerAction> Performed { get; } = [];
    public ActionTarget Target { get; set; } = new("notepad", "");
    public Func<ComputerAction, CancellationToken, Task>? OnPerform { get; set; }
    public Func<Task>? OnSettle { get; set; }
    public int Releases { get; private set; }

    public ScreenView View { get; } = new(new Rectangle(0, 0, 200, 100), 1920);
    public Px Cursor => new(5, 6);
    public void SelectScreen() { }
    private static Shot Picture => new([1, 2, 3], "image/jpeg", 200, 100);
    public Func<Shot>? OnCapture { get; set; }
    public Task<Shot> CaptureAsync(CancellationToken ct) => Task.FromResult(OnCapture?.Invoke() ?? Picture);
    public Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct) => Task.FromResult(Picture);
    public async Task<Shot> CaptureSettledAsync(CancellationToken ct)
    {
        if (OnSettle is not null) await OnSettle();
        return Picture;
    }
    public Task<ActionTarget> InspectAsync(ComputerAction action) => Task.FromResult(Target);
    public void ReleaseAll() => Releases++;

    public Func<ComputerAction, string>? OnSystem { get; set; }
    public Task<string> UseSystemAsync(ComputerAction action, CancellationToken ct) => Task.FromResult(OnSystem!(action));

    public async Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct)
    {
        if (OnPerform is not null) await OnPerform(action, ct);
        Performed.Add(action);
    }
}

internal sealed class FakeUi : IAgentUi
{
    public List<string> Said { get; } = [];
    public List<string> Answers { get; } = [];
    public List<string> Failures { get; } = [];
    public List<string> Questions { get; } = [];
    public List<(Px At, string Label)> Pointed { get; } = [];
    public ConcurrentQueue<AgentStatus> Statuses { get; } = new();
    public bool Approve { get; set; } = true;

    public void Status(AgentStatus status) => Statuses.Enqueue(status);
    public void Say(string text) => Said.Add(text);
    public void Answer(string text) => Answers.Add(text);
    public void Fail(string message) => Failures.Add(message);
    public void Point(Px at, string label) => Pointed.Add((at, label));
    public void ClearPointer() { }
    public Task<bool> ConfirmAsync(string question, CancellationToken ct)
    {
        Questions.Add(question);
        return Task.FromResult(Approve);
    }

    public async Task WaitForAsync(AgentPhase phase)
    {
        for (var i = 0; i < 300; i++)
        {
            if (Statuses.Any(s => s.Phase == phase)) return;
            await Task.Delay(10);
        }
        Assert.Fail($"Never reached {phase}.");
    }
}

/// <summary>A model that follows a script, for testing the loop without any wire format.</summary>
internal sealed class FakeConversation(params Func<CancellationToken, Task<ModelTurn>>[] turns) : IConversation
{
    private int _next;
    public List<string> UserMessages { get; } = [];
    public List<Shot?> UserPictures { get; } = [];
    public List<IReadOnlyList<ToolOutcome>> Results { get; } = [];
    /// <summary>The screen as it was sent along with each of those.</summary>
    public List<Shot?> Screens { get; } = [];

    public void AddUser(string text, Shot? screenshot)
    {
        UserMessages.Add(text);
        UserPictures.Add(screenshot);
    }

    public void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current)
    {
        Results.Add(outcomes);
        Screens.Add(current);
    }

    public Task<ModelTurn> NextAsync(CancellationToken ct) => turns[_next++](ct);

    public static Func<CancellationToken, Task<ModelTurn>> Calls(params ComputerAction[] actions) =>
        _ => Task.FromResult(new ModelTurn("", actions.Select((a, i) => new ToolCall($"c{i}", "computer", [a])).ToList()));
    public static Func<CancellationToken, Task<ModelTurn>> Says(string text) => _ => Task.FromResult(new ModelTurn(text, []));
    public static async Task<ModelTurn> Hang(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException();
    }
}

/// <summary>Talks until it's told that it's finished, without a sound.</summary>
internal sealed class FakeVoice : IVoice
{
    public List<string> Said { get; } = [];
    public TaskCompletionSource Finish { get; private set; } = new();
    public Task SayAsync(IReadOnlyList<string> pieces, CancellationToken ct)
    {
        Said.Add(string.Join("|", pieces));
        Finish = new();
        return Finish.Task.WaitAsync(ct);
    }
}

/// <summary>A registry with nothing in it, that only this test can see.</summary>
internal sealed class FakeRegistry : IRegistry
{
    public Dictionary<(string Key, string Name), object> Values { get; } = [];
    public bool Locked { get; set; }
    public object? Read(string key, string name) => Values.GetValueOrDefault((key, name));
    public void Write(string key, string name, string value) => Values[Locked ? throw new UnauthorizedAccessException() : (key, name)] = value;
    public void Delete(string key, string name) => Values.Remove(Locked ? throw new UnauthorizedAccessException() : (key, name));
}
