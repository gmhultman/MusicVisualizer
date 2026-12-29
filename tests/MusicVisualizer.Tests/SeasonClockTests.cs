using MusicVisualizer.Visuals.Seasons;

namespace MusicVisualizer.Tests;

public class SeasonClockTests
{
    [Fact]
    public void Late_November_afternoon_is_late_fall_in_daylight()
    {
        var s = SeasonClock.Compute(new DateTime(2026, 11, 29, 14, 0, 0, DateTimeKind.Local));
        Assert.InRange(s.LeafCover, 0.3f, 0.7f);   // colourful trees, thinning
        Assert.True(s.LeafAutumn > 0.9f);
        Assert.True(s.GroundLeaves > 0.8f);
        Assert.Equal(0f, s.Snow);
        Assert.True(s.Daylight > 0.5f);
        Assert.Equal(0f, s.Fireflies);
    }

    [Fact]
    public void January_night_has_snow_ice_and_northern_lights()
    {
        var s = SeasonClock.Compute(new DateTime(2027, 1, 20, 23, 0, 0, DateTimeKind.Local));
        Assert.Equal(1f, s.Snow);
        Assert.Equal(1f, s.Ice);
        Assert.True(s.Night > 0.9f);
        Assert.True(s.Aurora > 0.9f);
        Assert.Equal(0f, s.LeafCover);
    }

    [Fact]
    public void January_noon_has_no_aurora()
    {
        var s = SeasonClock.Compute(new DateTime(2027, 1, 20, 12, 30, 0, DateTimeKind.Local));
        Assert.True(s.Daylight > 0.9f);
        Assert.True(s.Aurora < 0.01f);
    }

    [Fact]
    public void Late_April_has_melting_snow_and_flowers_coming_up()
    {
        var s = SeasonClock.Compute(new DateTime(2027, 4, 5, 12, 0, 0, DateTimeKind.Local));
        Assert.InRange(s.Snow, 0.01f, 0.5f);
        var later = SeasonClock.Compute(new DateTime(2027, 4, 25, 12, 0, 0, DateTimeKind.Local));
        Assert.Equal(0f, later.Snow);
        Assert.True(later.Bloom > 0.5f);
        Assert.InRange(later.LeafCover, 0.05f, 0.7f);
        Assert.True(later.LeafFresh > 0.9f);
    }

    [Fact]
    public void July_dusk_has_fireflies_and_summer_noon_is_bright()
    {
        var dusk = SeasonClock.Compute(new DateTime(2027, 7, 10, 21, 50, 0, DateTimeKind.Local));
        Assert.True(dusk.Fireflies > 0.5f);
        var noon = SeasonClock.Compute(new DateTime(2027, 7, 10, 13, 0, 0, DateTimeKind.Local));
        Assert.True(noon.Daylight > 0.99f);
        Assert.Equal(1f, noon.LeafCover);
        Assert.True(noon.Fireflies < 0.01f);
    }

    [Fact]
    public void Summer_days_are_longer_than_winter_days()
    {
        // 18:30: still daylight in June, already dark in December.
        Assert.True(SeasonClock.Compute(new DateTime(2027, 6, 21, 18, 30, 0, DateTimeKind.Local)).Daylight > 0.5f);
        Assert.True(SeasonClock.Compute(new DateTime(2027, 12, 21, 18, 30, 0, DateTimeKind.Local)).Night > 0.5f);
    }

    [Theory]
    [InlineData(SeasonOverride.Winter)]
    [InlineData(SeasonOverride.Spring)]
    [InlineData(SeasonOverride.Summer)]
    [InlineData(SeasonOverride.Fall)]
    public void Season_override_ignores_the_date(SeasonOverride season)
    {
        var a = SeasonClock.Compute(new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Local), season);
        var b = SeasonClock.Compute(new DateTime(2027, 9, 1, 12, 0, 0, DateTimeKind.Local), season);
        Assert.Equal(a.LeafCover, b.LeafCover);
        Assert.Equal(a.Snow, b.Snow);
        Assert.Equal(SeasonClock.OverrideDay(season), a.Day);
    }

    [Fact]
    public void Season_overrides_show_their_season()
    {
        var noon = new DateTime(2027, 7, 1, 12, 0, 0, DateTimeKind.Local);
        Assert.Equal(1f, SeasonClock.Compute(noon, SeasonOverride.Winter).Snow);
        Assert.True(SeasonClock.Compute(noon, SeasonOverride.Fall).LeafAutumn > 0.9f);
        Assert.True(SeasonClock.Compute(noon, SeasonOverride.Spring).Bloom > 0.8f);
        Assert.True(SeasonClock.Compute(new DateTime(2027, 1, 1, 22, 0, 0, DateTimeKind.Local), SeasonOverride.Summer).Fireflies > 0.9f);
    }

    [Fact]
    public void Time_override_ignores_the_clock()
    {
        var morning = new DateTime(2027, 1, 20, 9, 0, 0, DateTimeKind.Local);
        Assert.True(SeasonClock.Compute(morning, time: TimeOverride.Night).Aurora > 0.9f);
        Assert.True(SeasonClock.Compute(morning, time: TimeOverride.Day).Daylight > 0.9f);
        var dusk = SeasonClock.Compute(morning, time: TimeOverride.Dusk);
        Assert.True(dusk.Twilight > 0.5f);
        Assert.True(dusk.Evening);
    }

    [Fact]
    public void Dawn_override_is_morning_twilight_and_time_lapse_uses_the_given_hour()
    {
        var dawn = SeasonClock.Compute(new DateTime(2027, 7, 10, 15, 0, 0, DateTimeKind.Local), time: TimeOverride.Dawn);
        Assert.True(dawn.Twilight > 0.5f);
        Assert.False(dawn.Evening);

        var date = new DateTime(2027, 1, 20, 12, 0, 0, DateTimeKind.Local);
        Assert.True(SeasonClock.Compute(date, time: TimeOverride.TimeLapse, lapseHour: 23.5f).Aurora > 0.9f);
        Assert.True(SeasonClock.Compute(date, time: TimeOverride.TimeLapse, lapseHour: 12.5f).Daylight > 0.9f);
    }

    [Fact]
    public void Nothing_jumps_from_one_day_to_the_next()
    {
        var start = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Local);
        var prev = SeasonClock.Compute(start);
        for (int d = 1; d <= 366; d++)
        {
            var s = SeasonClock.Compute(start.AddDays(d));
            foreach (var (a, b, name) in new[]
            {
                (prev.LeafCover, s.LeafCover, "LeafCover"), (prev.LeafAutumn, s.LeafAutumn, "LeafAutumn"),
                (prev.Snow, s.Snow, "Snow"), (prev.Bloom, s.Bloom, "Bloom"), (prev.GrassGreen, s.GrassGreen, "GrassGreen"),
                (prev.GroundLeaves, s.GroundLeaves, "GroundLeaves"), (prev.Ice, s.Ice, "Ice"), (prev.LeafBrown, s.LeafBrown, "LeafBrown"),
            })
                Assert.True(MathF.Abs(a - b) < 0.12f, $"{name} jumps from {a} to {b} on {start.AddDays(d):MMM d}");
            prev = s;
        }
    }

    [Fact]
    public void Nothing_jumps_from_one_minute_to_the_next()
    {
        var start = new DateTime(2027, 6, 21, 0, 0, 0, DateTimeKind.Local);
        var prev = SeasonClock.Compute(start);
        for (int m = 5; m <= 24 * 60; m += 5)
        {
            var s = SeasonClock.Compute(start.AddMinutes(m));
            Assert.True(MathF.Abs(prev.Daylight - s.Daylight) < 0.1f, $"Daylight jumps at {start.AddMinutes(m):t}");
            Assert.True(MathF.Abs(prev.SunElevation - s.SunElevation) < 0.1f, $"Sun jumps at {start.AddMinutes(m):t}");
            prev = s;
        }
    }
}
