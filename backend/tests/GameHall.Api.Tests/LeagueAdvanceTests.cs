using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class LeagueAdvanceTests
{
    private static LeagueAdvancePlan Plan(int teams, int k, AdvanceByeMode mode = AdvanceByeMode.BestWinners, string[]? manual = null,
        bool third = false, int seed = 1) =>
        LeagueAdvance.Plan(teams, k, mode, manual, third, false, LegHosting.Manual, seed);

    private static string Text(BracketSlot s) => s.Kind == SlotKind.Team ? s.Team! : $"{s.Kind}{s.Match}";

    [Fact]
    public void Valid_top_k_goes_from_two_to_the_number_of_teams()
    {
        Assert.Equal(new[] { 2, 3, 4, 5 }, LeagueAdvance.ValidTopK(5));
        Assert.Empty(LeagueAdvance.ValidTopK(1));
    }

    [Fact]
    public void Eight_qualified_play_first_against_last()
    {
        var plan = Plan(10, 8);
        Assert.Empty(plan.Bracket.Byes);
        var first = plan.Bracket.Rounds[0].Matches.Select(m => (Text(m.Home), Text(m.Away))).ToList();
        Assert.Contains(("1.º classificado", "8.º classificado"), first);
        Assert.Contains(("4.º classificado", "5.º classificado"), first);
        Assert.Equal(7, plan.Bracket.MatchCount);
    }

    [Fact]
    public void Six_qualified_give_byes_to_the_two_best()
    {
        var plan = Plan(12, 6);
        Assert.Equal(new[] { "1.º classificado", "2.º classificado" }, plan.Bracket.Byes);
        Assert.Equal(5, plan.Bracket.MatchCount);
        var first = plan.Bracket.Rounds[0].Matches.Select(m => (Text(m.Home), Text(m.Away))).ToList();
        Assert.Contains(("3.º classificado", "6.º classificado"), first);
        Assert.Contains(("4.º classificado", "5.º classificado"), first);
    }

    [Fact]
    public void Random_and_manual_byes_and_errors()
    {
        Assert.Equal(2, Plan(12, 6, AdvanceByeMode.Random, seed: 5).Bracket.Byes.Count);
        var manual = Plan(12, 6, AdvanceByeMode.Manual, new[] { "3.º classificado", "6.º classificado" });
        Assert.Equal(new[] { "3.º classificado", "6.º classificado" }, manual.Bracket.Byes);
        Assert.Equal("wrong_bye_count", Assert.Throws<AdvanceException>(() => Plan(12, 6, AdvanceByeMode.Manual, new[] { "3.º classificado" })).Code);
        Assert.Equal("invalid_top_k", Assert.Throws<AdvanceException>(() => Plan(8, 1)).Code);
        Assert.Equal("invalid_top_k", Assert.Throws<AdvanceException>(() => Plan(8, 9)).Code);
        Assert.Equal("third_place_unavailable", Assert.Throws<AdvanceException>(() => Plan(8, 3, third: true)).Code);
        Assert.Equal(4, Plan(8, 4, third: true).Bracket.MatchCount);
    }

    [Fact]
    public void Properties_hold_for_every_team_count_and_top_k()
    {
        foreach (var teams in Enumerable.Range(2, 63))
        {
            foreach (var k in LeagueAdvance.ValidTopK(teams))
            {
                var plan = Plan(teams, k);
                var where = $"teams={teams} k={k}";
                Assert.Equal(k, plan.Qualified);
                Assert.Equal(KnockoutBracket.SizeFor(k) - k, plan.Bracket.Byes.Count);
                Assert.Equal(k - 1, plan.Bracket.MatchCount);
                var inFirst = plan.Bracket.Rounds[0].Matches.SelectMany(m => new[] { m.Home, m.Away }).Where(s => s.Kind == SlotKind.Team).Select(s => s.Team!);
                var seen = inFirst.Concat(plan.Bracket.Byes).OrderBy(x => x, StringComparer.Ordinal).ToList();
                Assert.True(seen.SequenceEqual(plan.Seeds.OrderBy(x => x, StringComparer.Ordinal)), where);
                // Os byes são os melhores classificados.
                Assert.Equal(plan.Seeds.Take(plan.Bracket.Byes.Count), plan.Bracket.Byes);
            }
        }
    }
}
