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
    private static float Where(Ripples ripples) => Enumerable.Range(0, 101).MaxBy(i => ripples.Ago(i / 100f)) / 100f;

    [Fact]
    public void Is_still_without_a_voice() => Assert.Equal(0, Loudest(After(3000, _ => null)));

    [Fact]
    public void A_sound_travels_from_one_end_to_the_other()
    {
        double? Clap(int at) => at is >= 1000 and < 1150 ? 0.8 : 0;
        float soon = Where(After(1200, Clap)), later = Where(After(1500, Clap)), last = Where(After(1800, Clap));
        Assert.True(soon < 0.2, $"{soon}");
        Assert.Equal(300.0 / Ripples.Span, later - soon, 0.05);
        Assert.Equal(300.0 / Ripples.Span, last - later, 0.05);
        Assert.Equal(0, Loudest(After(3000, Clap)), 0.02);
    }

    [Fact]
    public void Syllables_are_waves_of_their_own()
    {
        var ripples = After(3000, at => at % 300 < 150 ? 0.9 : 0.3);
        var edge = Enumerable.Range(0, 101).Select(i => ripples.Ago(i / 100f)).ToList();
        Assert.InRange(Enumerable.Range(1, 99).Count(i => edge[i] > edge[i - 1] && edge[i] >= edge[i + 1]), 2, 4);
        Assert.True(edge.Max() - edge.Min() > 0.4, $"{edge.Min()} to {edge.Max()}");
    }

    [Fact]
    public void A_quiet_voice_shows_too() => Assert.InRange(Loudest(After(2000, at => at % 400 < 200 ? 0.35 : 0.1)), 0.5f, 1);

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
