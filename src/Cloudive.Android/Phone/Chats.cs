using Android.Graphics;
using Cloudive.Agent;

namespace Cloudive.Phone;

/// <summary>The chat that's going on, and the ones before it. Everything here has to be called on the main thread.</summary>
internal static class Chats
{
    private static readonly ChatLog Log = new(System.IO.Path.Combine(Android.App.Application.Context.FilesDir!.AbsolutePath, "chats"), () => DateTimeOffset.Now,
        () => PhoneSettings.Current.KeepChatsDays is > 0 and var days ? TimeSpan.FromDays(days) : null);

    /// <summary>Empty until something is said in it.</summary>
    public static Chat Current { get; private set; } = new();
    /// <summary>Something was added, or it's another chat now.</summary>
    public static event Action? Changed;

    private static void Try(Action write)
    {
        try { write(); }
        // Such as a full phone. It shouldn't get in the way of the chat itself.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Android.Util.Log.Warn("Cloudive", $"Couldn't save the chat: {e.Message}"); }
    }

    /// <summary>Changes something about a chat, whether or not it's the one that's open.</summary>
    /// <param name="chat">One from <see cref="All"/>. More may have been said in it since.</param>
    public static void Change(Chat chat, Action<Chat> change)
    {
        if ((chat.Id == Current.Id ? Current : All().Find(c => c.Id == chat.Id)) is not { } now) return;
        change(now);
        Log.Trim(now);
        if (PhoneSettings.Current.KeepsChats) Try(() => Log.Save(now));
        Changed?.Invoke();
    }

    /// <summary>What unpinning it would throw away.</summary>
    public static bool HasOld(Chat chat) => Log.HasOld(chat);

    public static void Add(From from, string text, string? look = null, Bitmap? picture = null)
    {
        Current.Turns.Add(new Turn(from, text, DateTimeOffset.Now, look, picture is null ? null : Small(picture)));
        if (PhoneSettings.Current.KeepsChats) Try(() => Log.Save(Current));
        Changed?.Invoke();
    }

    private static byte[] Small(Bitmap picture)
    {
        const float Most = 480;
        var share = Math.Min(1, Most / Math.Max(picture.Width, picture.Height));
        using var small = Bitmap.CreateScaledBitmap(picture, Math.Max(1, (int)(picture.Width * share)), Math.Max(1, (int)(picture.Height * share)), true)!;
        using var stream = new MemoryStream();
        small.Compress(Bitmap.CompressFormat.Jpeg!, 80, stream);
        return stream.ToArray();
    }

    public static void Open(Chat chat)
    {
        Current = chat;
        Changed?.Invoke();
    }

    public static List<Chat> All()
    {
        var all = new List<Chat>();
        Try(() => all = Log.All());
        return all;
    }

    private static long _tidied = long.MinValue / 2;

    /// <summary>Throws away what's too old, in the chat that's open too.</summary>
    /// <param name="again">Whether to go through all of them even if that was done within the hour. With hundreds of chats, it takes a moment.</param>
    public static void Tidy(bool again = true)
    {
        var now = Android.OS.SystemClock.ElapsedRealtime();
        if (again || now - _tidied > 60 * 60 * 1000)
        {
            _tidied = now;
            Try(() => Log.All());
        }
        if (Log.Trim(Current)) Changed?.Invoke();
    }

    public static void Delete(Chat chat)
    {
        Try(() => Log.Delete(chat));
        if (chat.Id == Current.Id) Open(new Chat());
    }

    public static void Clear()
    {
        Try(Log.Clear);
        Open(new Chat());
    }
}
