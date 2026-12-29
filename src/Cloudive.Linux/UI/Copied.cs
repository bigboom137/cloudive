using System.Runtime.InteropServices;

namespace Cloudive.UI;

/// <summary>Takes pictures and files out of what was copied or dropped, which the library for GTK doesn't cover.</summary>
internal static class Copied
{
    private const string Library = "libgtk-4.so.1";

    private delegate void Ready(nint source, nint result, nint data);
    // Kept here, or it would be gone by the time GTK calls it.
    private static readonly Dictionary<nint, (TaskCompletionSource<byte[]> Done, Gdk.Clipboard From)> Waiting = [];
    private static readonly Ready OnReady = Finish;
    private static nint _last;

    public static Task<byte[]> PictureAsync(Gdk.Clipboard clipboard)
    {
        var done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Ui.Post(() =>
        {
            Waiting[++_last] = (done, clipboard);
            gdk_clipboard_read_texture_async(clipboard.Handle.DangerousGetHandle(), 0, OnReady, _last);
        });
        return done.Task;
    }

    private static void Finish(nint source, nint result, nint data)
    {
        if (!Waiting.Remove(data, out var asked)) return;
        var texture = gdk_clipboard_read_texture_finish(source, result, 0);
        if (texture == 0)
        {
            asked.Done.SetException(new IOException("That isn't a picture."));
            return;
        }
        var bytes = gdk_texture_save_to_png_bytes(texture);
        var start = g_bytes_get_data(bytes, out var size);
        var picture = new byte[(int)size];
        Marshal.Copy(start, picture, 0, picture.Length);
        g_bytes_unref(bytes);
        g_object_unref(texture);
        asked.Done.SetResult(picture);
    }

    private static readonly Dictionary<nint, TaskCompletionSource<IReadOnlyList<string>>> WaitingForFiles = [];
    private static readonly Ready OnFilesReady = (source, result, data) =>
    {
        if (!WaitingForFiles.Remove(data, out var asked)) return;
        var value = gdk_clipboard_read_value_finish(source, result, 0);
        asked.SetResult(value == 0 ? [] : Files(value));
    };

    /// <summary>Where the files are that were copied. Has to be called on the main thread.</summary>
    public static Task<IReadOnlyList<string>> FilesAsync(Gdk.Clipboard clipboard)
    {
        var done = WaitingForFiles[++_last] = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        gdk_clipboard_read_value_async(clipboard.Handle.DangerousGetHandle(), gdk_file_list_get_type(), 0, 0, OnFilesReady, _last);
        return done.Task;
    }

    /// <summary>Where the files are that were dropped.</summary>
    public static IReadOnlyList<string> Files(GObject.Value value) => Files(value.Handle.DangerousGetHandle());

    private static IReadOnlyList<string> Files(nint value)
    {
        var paths = new List<string>();
        var list = gdk_file_list_get_files(g_value_get_boxed(value));
        for (var at = list; at != 0; at = Marshal.ReadIntPtr(at, nint.Size))
        {
            var path = g_file_get_path(Marshal.ReadIntPtr(at));
            if (path == 0) continue;
            paths.Add(Marshal.PtrToStringUTF8(path)!);
            g_free(path);
        }
        g_slist_free(list);
        return paths;
    }

    [DllImport(Library)] private static extern void gdk_clipboard_read_texture_async(nint clipboard, nint cancellable, Ready callback, nint data);
    [DllImport(Library)] private static extern nint gdk_clipboard_read_texture_finish(nint clipboard, nint result, nint error);
    [DllImport(Library)] private static extern nuint gdk_file_list_get_type();
    [DllImport(Library)] private static extern void gdk_clipboard_read_value_async(nint clipboard, nuint type, int priority, nint cancellable, Ready callback, nint data);
    [DllImport(Library)] private static extern nint gdk_clipboard_read_value_finish(nint clipboard, nint result, nint error);
    [DllImport(Library)] private static extern nint gdk_texture_save_to_png_bytes(nint texture);
    [DllImport(Library)] private static extern nint gdk_file_list_get_files(nint list);
    [DllImport("libgobject-2.0.so.0")] private static extern nint g_value_get_boxed(nint value);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_unref(nint thing);
    [DllImport("libgio-2.0.so.0")] private static extern nint g_file_get_path(nint file);
    [DllImport("libglib-2.0.so.0")] private static extern nint g_bytes_get_data(nint bytes, out nuint size);
    [DllImport("libglib-2.0.so.0")] private static extern void g_bytes_unref(nint bytes);
    [DllImport("libglib-2.0.so.0")] private static extern void g_free(nint memory);
    [DllImport("libglib-2.0.so.0")] private static extern void g_slist_free(nint list);
}
