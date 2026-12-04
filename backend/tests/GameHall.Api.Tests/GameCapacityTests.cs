using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class GameCapacityTests
{
    [Fact]
    public void A_game_slot_is_two_parts_plus_interval_plus_margin()
    {
        Assert.Equal(85, GameCapacity.SlotMinutes(GameCapacity.PartMinutes("f7")!.Value, 20));
        Assert.Equal(95, GameCapacity.SlotMinutes(GameCapacity.PartMinutes("f9")!.Value, 20));
        Assert.Equal(125, GameCapacity.SlotMinutes(GameCapacity.PartMinutes("f11")!.Value, 20));
        Assert.Equal(75, GameCapacity.SlotMinutes(GameCapacity.PartMinutes("futsal")!.Value, 20));
        Assert.Equal(65, GameCapacity.SlotMinutes(25, 0));
        Assert.Null(GameCapacity.PartMinutes("padel"));
        Assert.Null(GameCapacity.PartMinutes(null));
    }

    [Fact]
    public void Games_per_field_round_down_the_available_minutes()
    {
        Assert.Equal(6, GameCapacity.GamesPerField(540, 85));
        Assert.Equal(0, GameCapacity.GamesPerField(84, 85));
        Assert.Equal(1, GameCapacity.GamesPerField(85, 85));
        Assert.Equal(0, GameCapacity.GamesPerField(0, 85));
        Assert.Equal(0, GameCapacity.GamesPerField(-10, 85));
    }

    [Fact]
    public void Times_are_read_as_hh_mm()
    {
        Assert.True(GameCapacity.TryParseTime("09:30", out var m));
        Assert.Equal(570, m);
        Assert.True(GameCapacity.TryParseTime("00:00", out var zero));
        Assert.Equal(0, zero);
        Assert.False(GameCapacity.TryParseTime("25:00", out _));
        Assert.False(GameCapacity.TryParseTime("9:30", out _));
        Assert.False(GameCapacity.TryParseTime("09:60", out _));
        Assert.False(GameCapacity.TryParseTime("", out _));
        Assert.False(GameCapacity.TryParseTime(null, out _));
        Assert.False(GameCapacity.TryParseTime("ab:cd", out _));
    }
}
