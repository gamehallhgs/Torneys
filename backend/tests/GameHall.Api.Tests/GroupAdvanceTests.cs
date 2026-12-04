using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class GroupAdvanceTests
{
    private static AdvancePlan Plan(int[] sizes, int perGroup = 2, int extra = 0, AdvanceByeMode mode = AdvanceByeMode.BestWinners,
        string[]? manual = null, bool third = false, int seed = 1) =>
        GroupAdvance.Plan(sizes, perGroup, extra, mode, manual, third, false, LegHosting.Manual, seed);

    private static string Text(BracketSlot s) => s.Kind == SlotKind.Team ? s.Team! : $"{s.Kind}{s.Match}";

    [Fact]
    public void Valid_choices_depend_on_the_group_sizes()
    {
        Assert.Equal(new[] { 1, 2, 3 }, GroupAdvance.ValidPerGroup(new[] { 4, 4 }));
        Assert.Equal(new[] { 1, 2 }, GroupAdvance.ValidPerGroup(new[] { 4, 3, 3 }));
        Assert.Equal(new[] { 1 }, GroupAdvance.ValidPerGroup(new[] { 2, 2 }));
        Assert.Empty(GroupAdvance.ValidPerGroup(Array.Empty<int>()));
        // Melhores 3.os: só os grupos com pelo menos 3 equipas têm 3.º.
        Assert.Equal(new[] { 0, 1, 2 }, GroupAdvance.ValidExtra(new[] { 4, 3, 3 }, 2));
        Assert.Equal(new[] { 0 }, GroupAdvance.ValidExtra(new[] { 2, 2, 2 }, 1).Take(1));
    }

    [Fact]
    public void Four_groups_with_two_qualified_cross_the_groups()
    {
        var plan = Plan(new[] { 4, 4, 4, 4 });
        Assert.Equal(8, plan.Qualified);
        Assert.Equal(0, plan.SameGroupFirstRound);
        Assert.Empty(plan.Bracket.Byes);
        var first = plan.Bracket.Rounds[0].Matches.Select(m => (Text(m.Home), Text(m.Away))).ToList();
        Assert.Equal(4, first.Count);
        Assert.Contains(("1.º Grupo A", "2.º Grupo D"), first);
        Assert.Contains(("1.º Grupo D", "2.º Grupo A"), first);
    }

    [Fact]
    public void Three_groups_with_two_qualified_give_byes_to_the_best_winners_and_avoid_same_group_ties()
    {
        var plan = Plan(new[] { 4, 3, 3 });
        Assert.Equal(6, plan.Qualified);
        Assert.Equal(new[] { "1.º Grupo A", "1.º Grupo B" }, plan.Bracket.Byes);
        Assert.Equal(0, plan.SameGroupFirstRound);
        Assert.Equal(2, plan.Bracket.Rounds[0].Matches.Count);
        Assert.Equal(5, plan.Bracket.MatchCount);
    }

    [Fact]
    public void Best_third_placed_teams_join_with_ranked_labels()
    {
        var plan = Plan(new[] { 4, 4, 4, 4, 4, 4 }, 2, 4); // 12 + 4 = 16, sem byes
        Assert.Equal(16, plan.Qualified);
        Assert.Empty(plan.Bracket.Byes);
        Assert.Contains("1.º melhor 3.º", plan.Seeds.Select(s => s.Label));
        Assert.Contains("4.º melhor 3.º", plan.Seeds.Select(s => s.Label));
        Assert.Equal(0, plan.SameGroupFirstRound);
    }

    [Fact]
    public void Bye_modes_random_and_manual()
    {
        var random = Plan(new[] { 4, 3, 3 }, mode: AdvanceByeMode.Random, seed: 9);
        Assert.Equal(2, random.Bracket.Byes.Count);
        Assert.Equal(random.Bracket.Byes, Plan(new[] { 4, 3, 3 }, mode: AdvanceByeMode.Random, seed: 9).Bracket.Byes);

        var manual = Plan(new[] { 4, 3, 3 }, mode: AdvanceByeMode.Manual, manual: new[] { "1.º Grupo C", "2.º Grupo A" });
        Assert.Equal(new[] { "1.º Grupo C", "2.º Grupo A" }, manual.Bracket.Byes.OrderBy(x => x, StringComparer.Ordinal));

        Assert.Equal("wrong_bye_count", Assert.Throws<AdvanceException>(() => Plan(new[] { 4, 3, 3 }, mode: AdvanceByeMode.Manual, manual: new[] { "1.º Grupo C" })).Code);
        Assert.Equal("unknown_bye", Assert.Throws<AdvanceException>(() => Plan(new[] { 4, 3, 3 }, mode: AdvanceByeMode.Manual, manual: new[] { "x", "y" })).Code);
    }

    [Fact]
    public void Invalid_choices_are_refused()
    {
        Assert.Equal("invalid_per_group", Assert.Throws<AdvanceException>(() => Plan(new[] { 2, 2 }, 2)).Code);
        Assert.Equal("invalid_per_group", Assert.Throws<AdvanceException>(() => Plan(new[] { 4, 4 }, 0)).Code);
        Assert.Equal("invalid_extra_best", Assert.Throws<AdvanceException>(() => Plan(new[] { 4, 4 }, 2, 2)).Code);
        Assert.Equal("too_few_qualified", Assert.Throws<AdvanceException>(() => Plan(new[] { 4 }, 1)).Code);
        Assert.Equal("invalid_group_count", Assert.Throws<AdvanceException>(() => Plan(Array.Empty<int>())).Code);
    }

    [Fact]
    public void Properties_hold_for_many_group_counts_and_choices()
    {
        foreach (var groups in Enumerable.Range(1, 26))
        {
            var sizes = Enumerable.Repeat(6, groups).ToArray();
            foreach (var perGroup in new[] { 1, 2, 3 })
            {
                foreach (var extra in Enumerable.Range(0, groups))
                {
                    var q = groups * perGroup + extra;
                    if (q < 2)
                    {
                        continue;
                    }

                    var plan = Plan(sizes, perGroup, extra);
                    var where = $"groups={groups} k={perGroup} extra={extra}";
                    Assert.Equal(q, plan.Qualified);
                    Assert.Equal(q, plan.Seeds.Select(s => s.Label).Distinct().Count());
                    Assert.Equal(KnockoutBracket.SizeFor(q) - q, plan.Bracket.Byes.Count);
                    // Com 2 ou mais grupos nunca se repete um adversário do mesmo grupo na 1.ª ronda.
                    if (groups >= 2)
                    {
                        Assert.True(plan.SameGroupFirstRound == 0, where);
                    }

                    // Cada apurado aparece exatamente uma vez no quadro (ou como bye ou na 1.ª ronda).
                    var inFirst = plan.Bracket.Rounds[0].Matches.SelectMany(m => new[] { m.Home, m.Away }).Where(s => s.Kind == SlotKind.Team).Select(s => s.Team!);
                    var seen = inFirst.Concat(plan.Bracket.Byes).ToList();
                    Assert.True(seen.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(plan.Seeds.Select(s => s.Label).OrderBy(x => x, StringComparer.Ordinal)), where);
                    // Os byes por defeito são os primeiros lugares (melhores 1.os).
                    Assert.Equal(plan.Seeds.Take(plan.Bracket.Byes.Count).Select(s => s.Label).OrderBy(x => x, StringComparer.Ordinal), plan.Bracket.Byes.OrderBy(x => x, StringComparer.Ordinal));
                }
            }
        }
    }
}
