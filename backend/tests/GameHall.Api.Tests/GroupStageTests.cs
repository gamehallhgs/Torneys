using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class GroupStageTests
{
    private static List<string> Teams(int n) => Enumerable.Range(1, n).Select(i => $"T{i}").ToList();

    [Fact]
    public void Sizes_differ_by_at_most_one_and_the_bigger_groups_come_first()
    {
        Assert.Equal(new[] { 4, 3, 3 }, GroupStage.Sizes(10, 3));
        Assert.Equal(new[] { 4, 4 }, GroupStage.Sizes(8, 2));
        Assert.Equal(new[] { 4, 3 }, GroupStage.Sizes(7, 2));
        Assert.Equal(new[] { 5 }, GroupStage.Sizes(5, 1));
        Assert.Equal("Grupo A", GroupStage.GroupName(0));
        Assert.Equal("Grupo Z", GroupStage.GroupName(25));
    }

    [Fact]
    public void Valid_group_counts_keep_at_least_two_teams_per_group()
    {
        Assert.Equal(new[] { 1, 2, 3 }, GroupStage.ValidGroupCounts(7));
        Assert.Equal(new[] { 1 }, GroupStage.ValidGroupCounts(3));
        Assert.Empty(GroupStage.ValidGroupCounts(1));
        Assert.Equal(26, GroupStage.ValidGroupCounts(64).Count);
    }

    [Fact]
    public void Ten_teams_in_three_groups_play_the_expected_games()
    {
        var plan = GroupStage.Draw(Teams(10), 3, 1, 7);
        Assert.Equal(new[] { 4, 3, 3 }, plan.Groups.Select(g => g.Teams.Count));
        Assert.Equal(new[] { 6, 3, 3 }, plan.Groups.Select(g => g.League.MatchCount));
        Assert.Equal(12, plan.MatchCount);
        Assert.Equal(new[] { "Grupo A", "Grupo B", "Grupo C" }, plan.Groups.Select(g => g.Name));
        // Os jogos numeram-se de seguida de grupo em grupo.
        Assert.Equal(Enumerable.Range(1, 12), plan.Groups.SelectMany(g => g.League.Rounds).SelectMany(r => r.Matches).Select(m => m.Number));
    }

    [Fact]
    public void Draw_is_repeatable_and_depends_on_the_seed()
    {
        string Key(GroupStagePlan p) => string.Join("/", p.Groups.Select(g => string.Join(",", g.Teams)));
        var a = GroupStage.Draw(Teams(12), 3, 1, 5);
        Assert.Equal(Key(a), Key(GroupStage.Draw(Teams(12), 3, 1, 5)));
        Assert.Contains(Enumerable.Range(6, 15), seed => Key(GroupStage.Draw(Teams(12), 3, 1, seed)) != Key(a));
    }

    [Fact]
    public void Manual_groups_keep_the_managers_choice_and_are_validated()
    {
        var plan = GroupStage.Manual([["T3", "T1", "T6"], ["T2", "T5", "T4"]], 2);
        Assert.Equal(new[] { "T3", "T1", "T6" }, plan.Groups[0].Teams);
        Assert.Equal(12, plan.MatchCount);
        Assert.Equal(2, plan.Legs);

        Assert.Equal("unbalanced_groups", Assert.Throws<GroupException>(() => GroupStage.Manual([["A", "B", "C", "D"], ["E", "F"]], 1)).Code);
        Assert.Equal("group_too_small", Assert.Throws<GroupException>(() => GroupStage.Manual([["A", "B"], ["C"]], 1)).Code);
        Assert.Equal("duplicate_team", Assert.Throws<GroupException>(() => GroupStage.Manual([["A", "B"], ["a", "C"]], 1)).Code);
        Assert.Equal("empty_team_name", Assert.Throws<GroupException>(() => GroupStage.Manual([["A", "B"], [" ", "C"]], 1)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<GroupException>(() => GroupStage.Manual([], 1)).Code);
    }

    [Fact]
    public void Invalid_inputs_are_refused()
    {
        Assert.Equal("invalid_group_count", Assert.Throws<GroupException>(() => GroupStage.Draw(Teams(5), 3, 1, 1)).Code);
        Assert.Equal("invalid_group_count", Assert.Throws<GroupException>(() => GroupStage.Draw(Teams(8), 0, 1, 1)).Code);
        Assert.Equal("invalid_group_count", Assert.Throws<GroupException>(() => GroupStage.Draw(Teams(64), 27, 1, 1)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<GroupException>(() => GroupStage.Draw(Teams(1), 1, 1, 1)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<GroupException>(() => GroupStage.Draw(Teams(65), 2, 1, 1)).Code);
        Assert.Throws<LeagueException>(() => GroupStage.Draw(Teams(8), 2, 3, 1));
    }

    [Fact]
    public void Properties_hold_for_every_team_count_and_every_valid_number_of_groups()
    {
        foreach (var n in Enumerable.Range(2, 63))
        {
            foreach (var groups in GroupStage.ValidGroupCounts(n))
            {
                foreach (var legs in new[] { 1, 2 })
                {
                    Check(GroupStage.Draw(Teams(n), groups, legs, n + groups), n, groups, legs);
                }
            }
        }
    }

    private static void Check(GroupStagePlan plan, int n, int groups, int legs)
    {
        var where = $"n={n} groups={groups} legs={legs}";
        Assert.Equal(groups, plan.Groups.Count);
        Assert.Equal(GroupStage.Sizes(n, groups), plan.Groups.Select(g => g.Teams.Count));
        Assert.True(plan.Groups.Max(g => g.Teams.Count) - plan.Groups.Min(g => g.Teams.Count) <= 1, where);

        // Cada equipa está em exatamente um grupo.
        var all = plan.Groups.SelectMany(g => g.Teams).ToList();
        Assert.Equal(n, all.Count);
        Assert.Equal(n, all.Distinct().Count());

        // Em cada grupo todos jogam contra todos, nada entre grupos, e os números dos jogos são seguidos.
        var expected = plan.Groups.Sum(g => g.Teams.Count * (g.Teams.Count - 1) / 2 * legs);
        Assert.Equal(expected, plan.MatchCount);
        var numbers = plan.Groups.SelectMany(g => g.League.Rounds).SelectMany(r => r.Matches).Select(m => m.Number).ToList();
        Assert.Equal(Enumerable.Range(1, expected), numbers);
        foreach (var g in plan.Groups)
        {
            var inGroup = g.Teams.ToHashSet();
            var matches = g.League.Rounds.SelectMany(r => r.Matches).ToList();
            Assert.All(matches, m => Assert.True(inGroup.Contains(m.Home) && inGroup.Contains(m.Away) && m.Home != m.Away, where));
            var pairs = matches.GroupBy(m => string.Join("|", new[] { m.Home, m.Away }.OrderBy(x => x, StringComparer.Ordinal))).ToList();
            Assert.Equal(g.Teams.Count * (g.Teams.Count - 1) / 2, pairs.Count);
            Assert.All(pairs, p => Assert.Equal(legs, p.Count()));
        }
    }
}
