namespace Cloudive.Native;

/// <summary>A point in physical screen pixels (or screenshot pixels, where noted).</summary>
public readonly record struct Px(int X, int Y);

public enum MouseButton { Left, Right, Middle }

public enum UserActivity { Move, Click, Key }

/// <summary>An encoded screenshot. Width and Height are what the model sees, and what its coordinates refer to.</summary>
public sealed record Shot(byte[] Data, string MediaType, int Width, int Height)
{
    public string Base64 => Convert.ToBase64String(Data);
    public string DataUrl => $"data:{MediaType};base64,{Base64}";
}
