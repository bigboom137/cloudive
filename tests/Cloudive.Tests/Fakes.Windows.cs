namespace Cloudive.Tests;

/// <summary>A registry with nothing in it, that only this test can see.</summary>
internal sealed class FakeRegistry : IRegistry
{
    public Dictionary<(string Key, string Name), object> Values { get; } = [];
    public bool Locked { get; set; }
    public object? Read(string key, string name) => Values.GetValueOrDefault((key, name));
    public void Write(string key, string name, string value) => Values[Locked ? throw new UnauthorizedAccessException() : (key, name)] = value;
    public void Delete(string key, string name) => Values.Remove(Locked ? throw new UnauthorizedAccessException() : (key, name));
}
