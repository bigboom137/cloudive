using Android.Content;
using Android.Database;
using Android.Graphics;
using Android.OS;
using Android.Provider;
using Cloudive.Native;
using Rectangle = System.Drawing.Rectangle;
using Uri = Android.Net.Uri;

namespace Cloudive.Phone;

/// <summary>Makes pictures into something to send to the AI.</summary>
internal static class Pictures
{
    /// <summary>Reads a picture someone chose, turned the right way up and no larger than it has to be.</summary>
    public static Bitmap Read(Context context, Uri from, int most) =>
        ImageDecoder.DecodeBitmap(ImageDecoder.CreateSource(context.ContentResolver!, from), new Smaller(most));

    private sealed class Smaller(int most) : Java.Lang.Object, ImageDecoder.IOnHeaderDecodedListener
    {
        public void OnHeaderDecoded(ImageDecoder decoder, ImageDecoder.ImageInfo info, ImageDecoder.Source source)
        {
            // One on the graphics chip can't be drawn into another.
            decoder.Allocator = ImageDecoderAllocator.Software;
            var share = Math.Min(1.0, most / (double)Math.Max(info.Size.Width, info.Size.Height));
            decoder.SetTargetSize(Math.Max(1, (int)(info.Size.Width * share)), Math.Max(1, (int)(info.Size.Height * share)));
        }
    }

    public static Shot Encode(Bitmap picture)
    {
        using var stream = new MemoryStream();
        picture.Compress(Bitmap.CompressFormat.Jpeg!, 88, stream);
        return new Shot(stream.ToArray(), "image/jpeg", picture.Width, picture.Height);
    }

    public static Bitmap Cut(Bitmap screen, Rectangle part)
    {
        part.Intersect(new Rectangle(0, 0, screen.Width, screen.Height));
        var cut = Bitmap.CreateBitmap(screen, part.X, part.Y, Math.Max(1, part.Width), Math.Max(1, part.Height))!;
        // All of it is the same picture again, and whoever lets go of this one mustn't take the other along.
        return cut.Handle == screen.Handle ? screen.Copy(Bitmap.Config.Argb8888!, false)! : cut;
    }

    /// <summary>The whole screen with a part of it marked, and next to that the part close up, in one picture.</summary>
    public static Shot Marked(Bitmap screen, Rectangle part, int most)
    {
        part.Intersect(new Rectangle(0, 0, screen.Width, screen.Height));
        var tall = Math.Min(1000, most);
        var share = Math.Min(tall / (float)screen.Height, most * 0.45f / screen.Width);
        int across = (int)(screen.Width * share), down = (int)(screen.Height * share), gap = 16;
        var close = Math.Min(Math.Min((most - across - gap) / (float)part.Width, tall / (float)part.Height), 3);
        int wide = Math.Max(1, (int)(part.Width * close)), high = Math.Max(1, (int)(part.Height * close));

        using var all = Bitmap.CreateBitmap(across + gap + wide, Math.Max(down, high), Bitmap.Config.Argb8888!)!;
        using var canvas = new Canvas(all);
        using var paint = new Paint(PaintFlags.FilterBitmap | PaintFlags.AntiAlias);
        canvas.DrawColor(Color.White);
        canvas.DrawBitmap(screen, null, new Rect(0, 0, across, down), paint);
        canvas.DrawBitmap(screen, new Rect(part.Left, part.Top, part.Right, part.Bottom), new Rect(across + gap, 0, across + gap + wide, high), paint);
        paint.SetStyle(Paint.Style.Stroke);
        paint.StrokeWidth = 4;
        paint.Color = Color.Red;
        canvas.DrawRect(part.Left * share, part.Top * share, part.Right * share, part.Bottom * share, paint);
        return Encode(all);
    }
}

/// <summary>Where pictures wait for another app: for the camera to put one in, and for the app it's shared with to pick one up. Only an app that's handed the address can get at it.</summary>
[ContentProvider([Authority], Name = "app.cloudive.android.Shelf", Exported = false, GrantUriPermissions = true)]
public sealed class Shelf : ContentProvider
{
    private const string Authority = "app.cloudive.android.shelf";

    private static string Folder(Context context) => Directory.CreateDirectory(System.IO.Path.Combine(context.CacheDir!.AbsolutePath, "shelf")).FullName;

    /// <summary>A new place for a picture. Whatever was there before is thrown away.</summary>
    internal static Uri Clear(Context context)
    {
        foreach (var old in Directory.EnumerateFiles(Folder(context))) File.Delete(old);
        return Uri.Parse($"content://{Authority}/{Guid.NewGuid():N}.jpg")!;
    }

    internal static Uri Put(Context context, Bitmap picture)
    {
        var place = Clear(context);
        File.WriteAllBytes(System.IO.Path.Combine(Folder(context), place.LastPathSegment!), Pictures.Encode(picture).Data);
        return place;
    }

    private string? PathOf(Uri place) => place.LastPathSegment is { } name && System.IO.Path.GetFileName(name) == name ? System.IO.Path.Combine(Folder(Context!), name) : null;

    public override bool OnCreate() => true;
    public override string GetType(Uri uri) => "image/jpeg";

    public override ParcelFileDescriptor? OpenFile(Uri uri, string mode) =>
        PathOf(uri) is { } path ? ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileDescriptor.ParseMode(mode)) : throw new Java.IO.FileNotFoundException();

    public override ICursor? Query(Uri uri, string[]? projection, string? selection, string[]? selectionArgs, string? sortOrder)
    {
        var columns = projection ?? [IOpenableColumns.DisplayName, IOpenableColumns.Size];
        var answer = new MatrixCursor(columns);
        var row = answer.NewRow()!;
        foreach (var column in columns)
            row.Add(column == IOpenableColumns.DisplayName ? "picture.jpg" : column == IOpenableColumns.Size && PathOf(uri) is { } path && File.Exists(path) ? Java.Lang.Long.ValueOf(new FileInfo(path).Length) : null);
        return answer;
    }

    public override Uri? Insert(Uri uri, ContentValues? values) => null;
    public override int Delete(Uri uri, string? selection, string[]? selectionArgs) => 0;
    public override int Update(Uri uri, ContentValues? values, string? selection, string[]? selectionArgs) => 0;
}
