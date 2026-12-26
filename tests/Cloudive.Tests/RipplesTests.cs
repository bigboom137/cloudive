using Cloudive.Phone;

namespace Cloudive.Tests;

public class RipplesTests
{
    /// <summary>Draws 60 times a second, and hears something every 50 milliseconds, as a phone does.</summary>
    private static Ripples After(int milliseconds, Func<int, double?> level, int frame = 16)
    {
        var ripples = new Ripples();
        var told = 0;
        for (var now = 0; now <= milliseconds; now += frame)
        {
            for (; told <= now; told += 50)
                if (level(told) is { } heard) ripples.Hear(heard, 5000 + told);
            ripples.Pass(5000 + now);
        }
        return ripples;
    }

    private static float Loudest(Ripples ripples) => Enumerable.Range(0, 101).Max(i => ripples.Ago(i / 100f));

    [Fact]
    public void Is_still_without_a_voice() => Assert.Equal(0, Loudest(After(3000, _ => null)));

    [Fact]
    public void A_sound_reaches_the_last_veil_a_moment_later()
    {
        double? Clap(int at) => at is >= 1000 and < 1150 ? 0.8 : 0;
        Ripples early = After(1100, Clap), late = After(1300, Clap);
        Assert.True(early.Ago(0) > early.Ago(1) + 0.2, $"{early.Ago(0)} and {early.Ago(1)}");
        Assert.True(late.Ago(1) > late.Ago(0) + 0.1, $"{late.Ago(0)} and {late.Ago(1)}");
        Assert.Equal(early.Ago(0), After(1100 + Ripples.Span, Clap).Ago(1), 0.1);
        Assert.Equal(0, Loudest(After(4000, Clap)), 0.02);
    }

    [Fact]
    public void Moves_with_syllables_without_closing_in_between()
    {
        var heights = Enumerable.Range(0, 60).Select(i => After(3000 + i * 16, at => at % 300 < 150 ? 0.9 : 0.1).Now).ToList();
        Assert.True(heights.Max() - heights.Min() > 0.25, $"{heights.Min()} to {heights.Max()}");
        Assert.True(heights.Min() > 0.2, $"{heights.Min()}");
    }

    [Fact]
    public void A_quiet_voice_shows_too() => Assert.InRange(Loudest(After(1800, at => at % 400 < 200 ? 0.35 : 0.1)), 0.5f, 1);

    [Fact]
    public void A_steady_noise_calms_down()
    {
        Assert.True(Loudest(After(12000, _ => 0.4)) < 0.25);
        // A voice still stands out from it.
        Assert.True(Loudest(After(12300, at => at < 12000 ? 0.4 : 0.8)) > 0.6);
    }

    [Fact]
    public void Doesnt_stay_up_when_the_phone_stops_telling() => Assert.Equal(0, Loudest(After(4000, at => at < 1000 ? 0.8 : null)), 0.02);

    [Fact]
    public void Looks_the_same_however_often_its_drawn()
    {
        double? Voice(int at) => at % 300 < 150 ? 0.9 : 0.3;
        Ripples slow = After(2400, Voice, frame: 24), fast = After(2400, Voice, frame: 8);
        for (var i = 0; i <= 20; i++) Assert.Equal(fast.Ago(i / 20f), slow.Ago(i / 20f), 0.2);
    }

    [Fact]
    public void Carries_on_after_a_long_time()
    {
        var ripples = After(1000, _ => 0.8);
        ripples.Pass(90_000_000);
        Assert.Equal(0, Loudest(ripples), 0.02);
    }
}
