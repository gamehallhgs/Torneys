using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class WithdrawalTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();
    private static readonly Guid D = Guid.NewGuid();

    private static WithdrawalGame Group(int n, string group, Guid h, Guid a, string status = "scheduled", bool annulled = false) =>
        new(Guid.NewGuid(), "group", group, n, null, 0, h, a, status, null, null, annulled);

    private static WithdrawalGame Ko(int n, int? tie, int leg, Guid? h, Guid? a, string? hs = null, string? aws = null,
        string status = "scheduled", string stage = "round") =>
        new(Guid.NewGuid(), stage, null, n, tie, leg, h, a, status, hs, aws, false);

    [Fact]
    public void Group_games_of_the_withdrawn_team_are_annulled_and_the_group_goes_on()
    {
        var g1 = Group(1, "A", A, B, "finished");
        var g2 = Group(2, "A", C, A);
        var g3 = Group(3, "A", B, C);
        var plan = Withdrawal.Plan(new[] { g1, g2, g3 }, A, new HashSet<Guid>());

        Assert.Equal(new[] { g1.Id, g2.Id }, plan.Changes.Select(c => c.GameId).ToArray());
        Assert.All(plan.Changes, c => Assert.Equal("annul", c.Kind));
        Assert.Empty(plan.Fills);
        Assert.Contains("Grupo A: restam 2 equipas", plan.Notes.Single());
    }

    [Fact]
    public void Already_annulled_group_games_are_not_annulled_twice()
    {
        var g1 = Group(1, "A", A, B, "cancelled", annulled: true);
        var plan = Withdrawal.Plan(new[] { g1 }, A, new HashSet<Guid>());
        Assert.Empty(plan.Changes);
    }

    [Fact]
    public void Single_leg_knockout_gives_the_opponent_a_win_and_fills_the_next_round()
    {
        var semi = Ko(5, 5, 0, A, B);
        var final = Ko(7, 7, 0, null, C, hs: "Vencedor do jogo 5");
        var plan = Withdrawal.Plan(new[] { semi, final }, A, new HashSet<Guid>());

        var change = Assert.Single(plan.Changes);
        Assert.Equal(("admin_win", semi.Id, (Guid?)B), (change.Kind, change.GameId, change.Winner));
        var fill = Assert.Single(plan.Fills);
        Assert.Equal((final.Id, "home", B), (fill.GameId, fill.Side, fill.TeamId));
    }

    [Fact]
    public void Two_leg_tie_skips_the_unplayed_leg_and_fills_by_tie_number()
    {
        var leg1 = Ko(1, 1, 1, A, B, status: "finished");
        var leg2 = Ko(2, 1, 2, B, A);
        var next = Ko(9, 9, 0, null, null, hs: "Vencedor do confronto 1", aws: "Vencedor do confronto 2");
        var plan = Withdrawal.Plan(new[] { leg1, leg2, next }, A, new HashSet<Guid>());

        var change = Assert.Single(plan.Changes);
        Assert.Equal(("admin_skip", leg2.Id, (Guid?)B), (change.Kind, change.GameId, change.Winner));
        var fill = Assert.Single(plan.Fills);
        Assert.Equal((next.Id, "home", B), (fill.GameId, fill.Side, fill.TeamId));
    }

    [Fact]
    public void The_withdrawn_team_does_not_take_the_third_place_slot()
    {
        var semi = Ko(5, 5, 0, A, B);
        var third = Ko(8, 8, 0, null, null, hs: "Perdedor do jogo 5", aws: "Perdedor do jogo 6", stage: "third_place");
        var plan = Withdrawal.Plan(new[] { semi, third }, A, new HashSet<Guid>());

        Assert.Empty(plan.Fills);
        Assert.Contains(plan.Notes, n => n.Contains("3.º lugar"));
    }

    [Fact]
    public void Opponent_not_defined_yet_leaves_a_note_and_no_changes()
    {
        var game = Ko(7, 7, 0, A, null, aws: "Vencedor do jogo 6");
        var plan = Withdrawal.Plan(new[] { game }, A, new HashSet<Guid>());
        Assert.Empty(plan.Changes);
        Assert.Contains(plan.Notes, n => n.Contains("ainda não está definido"));
    }

    [Fact]
    public void When_both_teams_are_out_the_game_is_ignored()
    {
        var game = Ko(5, 5, 0, A, B);
        var final = Ko(7, 7, 0, null, C, hs: "Vencedor do jogo 5");
        var plan = Withdrawal.Plan(new[] { game, final }, A, new HashSet<Guid> { B });

        var change = Assert.Single(plan.Changes);
        Assert.Equal(("annul", game.Id), (change.Kind, change.GameId));
        Assert.Empty(plan.Fills);
    }

    [Fact]
    public void A_tie_that_is_already_finished_is_left_alone()
    {
        var game = Ko(5, 5, 0, A, B, status: "finished");
        var plan = Withdrawal.Plan(new[] { game }, A, new HashSet<Guid>());
        Assert.Empty(plan.Changes);
    }

    [Fact]
    public void A_team_without_games_gives_an_empty_plan()
    {
        var plan = Withdrawal.Plan(new[] { Group(1, "A", B, C) }, D, new HashSet<Guid>());
        Assert.Empty(plan.Changes);
        Assert.Empty(plan.Fills);
        Assert.Empty(plan.Notes);
    }

    [Fact]
    public void Deciding_a_tie_by_hand_fills_winner_and_loser()
    {
        var semi = Ko(5, 5, 0, A, B);
        var final = Ko(7, 7, 0, null, null, hs: "Vencedor do jogo 5", aws: "Vencedor do jogo 6");
        var third = Ko(8, 8, 0, null, null, hs: "Perdedor do jogo 5", aws: "Perdedor do jogo 6", stage: "third_place");
        var (changes, fills) = Withdrawal.DecideTie(new[] { semi, final, third }, semi, A);

        Assert.Equal("admin_win", Assert.Single(changes).Kind);
        Assert.Contains(fills, f => f.GameId == final.Id && f.Side == "home" && f.TeamId == A);
        Assert.Contains(fills, f => f.GameId == third.Id && f.Side == "home" && f.TeamId == B);
        Assert.Equal(2, fills.Count);
    }
}
