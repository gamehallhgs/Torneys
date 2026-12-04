using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class MatchDurationsTests
{
    [Theory]
    [InlineData("football7", 25, 5)]
    [InlineData("football9", 30, 5)]
    [InlineData("football11", 45, 15)]
    [InlineData("futsal", 20, 5)]
    public void Fallback_follows_the_documented_defaults(string sport, int part, int extra)
    {
        var d = MatchDurations.Fallback(sport, true);
        Assert.Equal(part, d.PartMinutes);
        Assert.Equal(15, d.BreakMinutes);
        Assert.Equal(extra, d.ExtraPartMinutes);
        Assert.Equal(5, d.ExtraPauseMinutes);
        Assert.True(d.ExtraTimeEnabled);
        Assert.Empty(MatchDurations.Validate(d));
    }

    [Fact]
    public void Validate_accepts_the_limits_and_refuses_outside_them()
    {
        Assert.Empty(MatchDurations.Validate(new Durations(5, 0, true, 1, 0)));
        Assert.Empty(MatchDurations.Validate(new Durations(60, 30, true, 30, 30)));
        Assert.Contains("partMinutes", MatchDurations.Validate(new Durations(4, 15, false, 5, 5)).Keys);
        Assert.Contains("partMinutes", MatchDurations.Validate(new Durations(61, 15, false, 5, 5)).Keys);
        Assert.Contains("breakMinutes", MatchDurations.Validate(new Durations(25, 31, false, 5, 5)).Keys);
        Assert.Contains("breakMinutes", MatchDurations.Validate(new Durations(25, -1, false, 5, 5)).Keys);
        Assert.Contains("extraPartMinutes", MatchDurations.Validate(new Durations(25, 15, true, 31, 5)).Keys);
        Assert.Contains("extraPauseMinutes", MatchDurations.Validate(new Durations(25, 15, true, 5, 31)).Keys);
    }

    [Fact]
    public void Extra_time_needs_at_least_one_minute_only_when_it_is_on()
    {
        Assert.Contains("extraPartMinutes", MatchDurations.Validate(new Durations(25, 15, true, 0, 5)).Keys);
        Assert.Empty(MatchDurations.Validate(new Durations(25, 15, false, 0, 5)));
    }

    [Fact]
    public void Several_errors_are_reported_together()
    {
        var errors = MatchDurations.Validate(new Durations(1, 99, true, 99, 99));
        Assert.Equal(4, errors.Count);
    }

    [Fact]
    public void Extra_time_is_two_periods_plus_the_pause_or_zero_when_off()
    {
        Assert.Equal(15, MatchDurations.ExtraTimeMinutes(new Durations(25, 15, true, 5, 5)));
        Assert.Equal(35, MatchDurations.ExtraTimeMinutes(new Durations(45, 15, true, 15, 5)));
        Assert.Equal(0, MatchDurations.ExtraTimeMinutes(new Durations(45, 15, false, 15, 5)));
    }

    [Fact]
    public void Slot_is_two_parts_plus_break_plus_margin_and_ignores_extra_time()
    {
        Assert.Equal(85, MatchDurations.SlotMinutes(new Durations(25, 15, true, 5, 5), 20));
        Assert.Equal(85, MatchDurations.SlotMinutes(new Durations(25, 15, false, 5, 5), 20));
        Assert.Equal(100, MatchDurations.SlotMinutes(new Durations(25, 30, false, 5, 5), 20));
        Assert.Equal(85, GameCapacity.SlotMinutes(25, 15, 20));
    }

    [Fact]
    public void Sport_names_and_knockout_presence()
    {
        Assert.Equal("football7", MatchDurations.SportOf("f7"));
        Assert.Equal("football11", MatchDurations.SportOf("f11"));
        Assert.Equal("futsal", MatchDurations.SportOf("futsal"));
        Assert.Null(MatchDurations.SportOf("padel"));
        Assert.Null(MatchDurations.SportOf(null));
        Assert.False(MatchDurations.FormatHasKnockout("league"));
        Assert.True(MatchDurations.FormatHasKnockout("single_elimination"));
        Assert.True(MatchDurations.FormatHasKnockout("groups_knockout"));
        Assert.True(MatchDurations.FormatHasKnockout("league_knockout"));
    }
}
