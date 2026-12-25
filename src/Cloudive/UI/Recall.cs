namespace Cloudive.UI;

/// <summary>
/// Earlier messages, to go through with Up and Down like in a terminal. What's typed over one of them, and the
/// half-typed message at the end, are still there on the way back, until something is sent.
/// </summary>
internal sealed class Recall
{
    private const int Most = 200;
    private readonly List<string> _said = [];
    private List<string>? _lines;
    private int _at;

    public void Add(string text)
    {
        _lines = null;
        if (_said.Count > 0 && _said[^1] == text) return;
        _said.Add(text);
        if (_said.Count > Most) _said.RemoveAt(0);
    }

    /// <summary>Puts messages from before Cloudive was opened ahead of the ones since, the oldest first.</summary>
    public void Before(IEnumerable<string> texts)
    {
        string? last = null;
        _said.InsertRange(0, texts.Where(text => text != last && (last = text) is not null).TakeLast(Most - _said.Count).ToList());
    }

    /// <param name="texts">Which ones, or null for all of them.</param>
    public void Forget(IEnumerable<string>? texts = null)
    {
        _lines = null;
        if (texts?.ToHashSet() is { } gone) _said.RemoveAll(gone.Contains);
        else _said.Clear();
    }

    /// <summary>What's one earlier (-1) or later (1) than what's there now, or null if there's nothing.</summary>
    public string? Move(int by, string now)
    {
        if (_lines is null) (_lines, _at) = ([.. _said, now], _said.Count);
        var to = _at + by;
        if (to < 0 || to >= _lines.Count) return null;
        _lines[_at] = now;
        return _lines[_at = to];
    }
}
