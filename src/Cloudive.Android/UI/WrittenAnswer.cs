using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Cloudive.Agent;

namespace Cloudive.UI;

/// <summary>Shows the little Markdown that answers are written in as headings, lists and the like.</summary>
internal static class WrittenAnswer
{
    /// <summary>What text is set in, in <see cref="Look.Words"/>, for working out how wide a number is.</summary>
    private const float TextSize = 16;

    public static SpannableStringBuilder Written(this Context context, string text)
    {
        var all = new SpannableStringBuilder();
        void Mark(Java.Lang.Object look, int from) => all.SetSpan(look, from, all.Length(), SpanTypes.ExclusiveExclusive);

        using var paint = new Paint { TextSize = Android.Util.TypedValue.ApplyDimension(Android.Util.ComplexUnitType.Sp, context.Reads(TextSize), context.Resources!.DisplayMetrics) };
        AnswerBlock? last = null;
        foreach (var block in AnswerText.Read(text))
        {
            if (last is not null)
            {
                all.Append("\n");
                // An empty line, but not as tall as a whole one.
                var gap = all.Length();
                all.Append("\n");
                Mark(new RelativeSizeSpan(last.Kind == BlockKind.Heading || block.Kind == BlockKind.Item && last.Kind == BlockKind.Item ? 0.25f : block.Kind == BlockKind.Heading ? 0.8f : 0.55f), gap);
            }
            last = block;

            var start = all.Length();
            if (block.Kind == BlockKind.Item) all.Append(block.Marker + " ");
            foreach (var words in block.Words)
            {
                var from = all.Length();
                all.Append(words.Text);
                if (words.Bold || words.Italic) Mark(new StyleSpan(words is { Bold: true, Italic: true } ? TypefaceStyle.BoldItalic : words.Bold ? TypefaceStyle.Bold : TypefaceStyle.Italic), from);
                if (!words.Code) continue;
                Mark(new TypefaceSpan("monospace"), from);
                Mark(new BackgroundColorSpan(context.Paint(Resource.Color.haze)), from);
            }
            if (block.Kind == BlockKind.Heading)
            {
                Mark(new StyleSpan(TypefaceStyle.Bold), start);
                Mark(new RelativeSizeSpan(1.15f), start);
            }
            if (block.Kind != BlockKind.Item) continue;
            // Lines after the first start where its words do.
            var inwards = context.Dp(6 + 18 * block.Level);
            Mark(new LeadingMarginSpanStandard(inwards, inwards + (int)paint.MeasureText(block.Marker + " ")), start);
        }
        return all;
    }
}
