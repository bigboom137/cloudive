using Cloudive.Native;
using SkiaSharp;

namespace Cloudive.UI;

/// <summary>Makes what the person pastes or drops into a picture to send to the AI.</summary>
internal static class Pictures
{
    private const int Quality = 88;

    /// <summary>Reads any usual kind of picture. It can take a while, and can be done on any thread.</summary>
    /// <param name="most">The longest side it may have.</param>
    /// <exception cref="IOException">It isn't one.</exception>
    public static Shot Read(byte[] file, int most)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data) ?? throw new IOException("That isn't a picture.");
        using var picture = SKBitmap.Decode(codec) ?? throw new IOException("That picture can't be read.");
        // Phones save photos the way the sensor was held, and note which way is up.
        var origin = codec.EncodedOrigin;
        var sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (wide, tall) = sideways ? (picture.Height, picture.Width) : (picture.Width, picture.Height);
        var share = Math.Min(1, most / (double)Math.Max(wide, tall));
        // A thin line mustn't shrink to nothing.
        var (width, height) = (Math.Max(1, (int)Math.Round(wide * share)), Math.Max(1, (int)Math.Round(tall * share)));

        using var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(result))
        {
            // What's see-through goes on white.
            canvas.Clear(SKColors.White);
            canvas.Scale(width / (float)wide, height / (float)tall);
            canvas.Translate(wide / 2f, tall / 2f);
            var (turn, mirrored) = origin switch
            {
                SKEncodedOrigin.TopRight => (0, true),
                SKEncodedOrigin.BottomRight => (180, false),
                SKEncodedOrigin.BottomLeft => (180, true),
                SKEncodedOrigin.LeftTop => (270, true),
                SKEncodedOrigin.RightTop => (90, false),
                SKEncodedOrigin.RightBottom => (90, true),
                SKEncodedOrigin.LeftBottom => (270, false),
                _ => (0, false),
            };
            canvas.RotateDegrees(turn);
            if (mirrored) canvas.Scale(-1, 1);
            using var image = SKImage.FromBitmap(picture);
            canvas.DrawImage(image, -picture.Width / 2f, -picture.Height / 2f, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var encoded = result.Encode(SKEncodedImageFormat.Jpeg, Quality);
        return new Shot(encoded.ToArray(), "image/jpeg", width, height);
    }

    /// <summary>The same, no larger than an AI takes that was chosen since.</summary>
    public static Shot Fit(Shot picture, int most) => Math.Max(picture.Width, picture.Height) <= most ? picture : Read(picture.Data, most);
}
