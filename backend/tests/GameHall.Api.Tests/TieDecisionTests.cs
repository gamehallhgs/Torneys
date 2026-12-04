using GameHall.Api.Modules.Games;
using Xunit;

namespace GameHall.Api.Tests;

public class TieDecisionTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();
    private static readonly IReadOnlyDictionary<Guid, (int Yellow, int Red)> NoCards = new Dictionary<Guid, (int Yellow, int Red)>();
    private static readonly string[] Order = ["points", "goal_difference", "goals_for"];

    private static StandingTeam T(Guid id, string name) => new(id, name, "#000000");

    private static StandingsGameRow Row(Guid h, Guid a, int hg, int ag, string status = "finished", string? group = null) =>
        new() { HomeTeamId = h, AwayTeamId = a, HomeGoals = hg, AwayGoals = ag, Status = status, GroupName = group };

    private static TieDecisionRow Decision(string scope, params Guid[] order) => new(Guid.NewGuid(), scope, order, "motivo", DateTime.UtcNow);

    /// <summary>A vence B, B vence C, C vence A, todos por 1–0: empate total entre as três.</summary>
    private static (StandingTeam[] Teams, List<StandingsGameRow> Rows) Cycle() =>
        (new[] { T(A, "Águias"), T(B, "Bravos"), T(C, "Cometas") },
            new List<StandingsGameRow> { Row(A, B, 1, 0), Row(B, C, 1, 0), Row(C, A, 1, 0) });

    [Fact]
    public void A_total_tie_is_open_until_the_manager_decides_and_then_follows_his_order()
    {
        var (teams, rows) = Cycle();

        var open = StandingsCalculator.BuildGroups("league", teams, rows, NoCards, Order).Single();
        Assert.All(open.Rows, r => Assert.True(r.Tied));
        Assert.All(open.Rows, r => Assert.Equal(0, r.TieGroup));
        Assert.True(open.Complete);

        var decided = StandingsCalculator.BuildGroups("league", teams, rows, NoCards, Order, true, [Decision(TieDecisions.TableScope(null), C, A, B)]).Single();
        Assert.Equal(new[] { "Cometas", "Águias", "Bravos" }, decided.Rows.Select(r => r.Name));
        Assert.All(decided.Rows, r => Assert.False(r.Tied));
        Assert.All(decided.Rows, r => Assert.True(r.Decided));
        Assert.All(decided.Rows, r => Assert.Null(r.TieGroup));
    }

    [Fact]
    public void A_decision_for_other_teams_or_another_group_has_no_effect()
    {
        var (teams, rows) = Cycle();

        var onlyTwo = StandingsCalculator.BuildGroups("league", teams, rows, NoCards, Order, true, [Decision(TieDecisions.TableScope(null), C, A)]).Single();
        Assert.All(onlyTwo.Rows, r => Assert.True(r.Tied));

        var otherScope = StandingsCalculator.BuildGroups("league", teams, rows, NoCards, Order, true, [Decision(TieDecisions.TableScope("Grupo B"), C, A, B)]).Single();
        Assert.All(otherScope.Rows, r => Assert.True(r.Tied));
    }

    [Fact]
    public void When_a_result_changes_the_tie_the_decision_stops_applying()
    {
        var (teams, rows) = Cycle();
        var decisions = new[] { Decision(TieDecisions.TableScope(null), C, A, B) };
        rows[0] = Row(A, B, 3, 0); // A passa a ter melhor diferença de golos: já não há empate total

        var group = StandingsCalculator.BuildGroups("league", teams, rows, NoCards, Order, true, decisions).Single();
        Assert.Equal("Águias", group.Rows[0].Name);
        Assert.All(group.Rows, r => Assert.False(r.Decided));
    }

    [Fact]
    public void A_group_is_only_complete_when_every_game_is_finished_or_annulled_and_one_was_played()
    {
        var teams = new[] { T(A, "Águias"), T(B, "Bravos") };

        Assert.True(StandingsCalculator.BuildGroups("league", teams, [Row(A, B, 1, 0), Row(B, A, 0, 0, "cancelled")], NoCards, Order).Single().Complete);
        Assert.False(StandingsCalculator.BuildGroups("league", teams, [Row(A, B, 1, 0), Row(B, A, 0, 0, "scheduled")], NoCards, Order).Single().Complete);
        Assert.False(StandingsCalculator.BuildGroups("league", teams, [Row(A, B, 0, 0, "cancelled")], NoCards, Order).Single().Complete);
    }

    private static readonly Guid[] G1 = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
    private static readonly Guid[] G2 = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    private static (StandingTeam[] Teams, List<StandingsGameRow> Rows) TwoGroups(int secondGroupLoss)
    {
        var teams = new List<StandingTeam>();
        for (var i = 0; i < 3; i++)
        {
            teams.Add(T(G1[i], $"A{i + 1}"));
            teams.Add(T(G2[i], $"B{i + 1}"));
        }

        // Grupo A: 1.º 2–0 sobre o 2.º; o 2.º ganha 1–0 ao 3.º. Grupo B: igual, mas o 1.º ganha por <secondGroupLoss>–0.
        var rows = new List<StandingsGameRow>
        {
            Row(G1[0], G1[1], 2, 0, group: "Grupo A"), Row(G1[0], G1[2], 1, 0, group: "Grupo A"), Row(G1[1], G1[2], 1, 0, group: "Grupo A"),
            Row(G2[0], G2[1], secondGroupLoss, 0, group: "Grupo B"), Row(G2[0], G2[2], 1, 0, group: "Grupo B"), Row(G2[1], G2[2], 1, 0, group: "Grupo B"),
        };
        return (teams.ToArray(), rows);
    }

    [Fact]
    public void The_best_second_placed_team_is_ranked_across_groups_and_only_the_slots_qualify()
    {
        var (teams, rows) = TwoGroups(1);
        var groups = StandingsCalculator.BuildGroups("groups_knockout", teams, rows, NoCards, Order);
        var best = StandingsCalculator.BuildBest("groups_knockout", groups, rows, NoCards, Order, true, 1, 1);

        Assert.NotNull(best);
        Assert.Equal(2, best!.GroupPosition);
        Assert.True(best.Complete);
        Assert.Equal(new[] { "B2", "A2" }, best.Rows.Select(r => r.Name)); // B2 perdeu 0–1 (DG 0); A2 perdeu 0–2 (DG −1)
        Assert.Equal(new[] { true, false }, best.Rows.Select(r => r.Qualifies));
        Assert.All(best.Rows, r => Assert.False(r.Tied));
    }

    [Fact]
    public void A_tie_between_the_best_placed_teams_is_decided_with_the_best_scope()
    {
        var (teams, rows) = TwoGroups(2);
        var groups = StandingsCalculator.BuildGroups("groups_knockout", teams, rows, NoCards, Order);
        var open = StandingsCalculator.BuildBest("groups_knockout", groups, rows, NoCards, Order, true, 1, 1)!;
        Assert.All(open.Rows, r => Assert.True(r.Tied));
        Assert.True(TieDecisions.OpenSets(groups, open).ContainsKey((TieDecisions.BestScope, TieDecisions.SetKey(new[] { G1[1], G2[1] }))));

        var decided = StandingsCalculator.BuildBest(
            "groups_knockout", groups, rows, NoCards, Order, true, 1, 1, [Decision(TieDecisions.BestScope, G2[1], G1[1])])!;
        Assert.Equal(new[] { "B2", "A2" }, decided.Rows.Select(r => r.Name));
        Assert.True(decided.Rows[0].Qualifies);
        Assert.All(decided.Rows, r => Assert.True(r.Decided));
    }

    [Fact]
    public void There_is_no_best_table_without_extra_slots_or_outside_groups_with_knockout()
    {
        var (teams, rows) = TwoGroups(1);
        var groups = StandingsCalculator.BuildGroups("groups_knockout", teams, rows, NoCards, Order);

        Assert.Null(StandingsCalculator.BuildBest("groups_knockout", groups, rows, NoCards, Order, true, 1, 0));
        Assert.Null(StandingsCalculator.BuildBest("league", groups, rows, NoCards, Order, true, 1, 1));
    }
}
