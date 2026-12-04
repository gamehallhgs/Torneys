using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class FormatProposalsTests
{
    private static List<string> Teams(int n) => Enumerable.Range(1, n).Select(i => $"T{i}").ToList();

    [Fact]
    public void Knockout_offers_single_game_and_two_legs()
    {
        var p = FormatProposals.Generate(8, ProposalFormat.Knockout);
        Assert.Equal(new[] { "knockout/1", "knockout/2" }, p.Select(x => x.Key));
        Assert.Equal((7, 100, 0), (p[0].TotalGames, p[0].Score, p[0].Byes));
        Assert.Equal((13, 98), (p[1].TotalGames, p[1].Score));

        var six = FormatProposals.Generate(6, ProposalFormat.Knockout);
        Assert.Equal((5, 90, 2), (six[0].TotalGames, six[0].Score, six[0].Byes));
        Assert.Equal(9, six[1].TotalGames);
        Assert.Contains(six[0].Warnings, w => w.Contains("bye"));
    }

    [Fact]
    public void League_offers_full_two_legs_and_limited_and_capacity_changes_the_order()
    {
        var p = FormatProposals.Generate(6, ProposalFormat.League);
        Assert.Equal(new[] { "league/full/1", "league/full/2", "league/limit/4" }.OrderBy(x => x), p.Select(x => x.Key).OrderBy(x => x));
        Assert.Equal("league/full/1", p[0].Key);
        Assert.Equal(15, p[0].TotalGames);

        var tight = FormatProposals.Generate(6, ProposalFormat.League, capacity: 20);
        // A ida e volta (30 jogos) não cabe e deixa de aparecer; o limite de jogos ajusta-se ao que cabe (4 e 3 jogos por equipa).
        Assert.Equal(new[] { "league/full/1", "league/limit/4", "league/limit/3" }, tight.Select(x => x.Key));
        Assert.All(tight, x => Assert.DoesNotContain(x.Warnings, w => w.Contains("só cabem")));
    }

    [Fact]
    public void League_with_little_capacity_only_offers_what_fits_and_hints_when_nothing_does()
    {
        var p = FormatProposals.Generate(12, ProposalFormat.League, capacity: 20);
        Assert.Equal(new[] { "league/limit/3", "league/limit/2" }, p.Select(x => x.Key));
        Assert.Equal(18, p[0].TotalGames);
        Assert.Equal(3, p[0].MinGamesPerTeam);
        Assert.Contains(p[1].Warnings, w => w.Contains("menos de 3"));
        Assert.All(p, x => Assert.DoesNotContain(x.Warnings, w => w.Contains("só cabem")));

        var none = FormatProposals.Generate(12, ProposalFormat.League, capacity: 5);
        Assert.NotEmpty(none);
        Assert.All(none, x => Assert.Contains(x.Warnings, w => w.Contains("aumenta os dias")));
    }

    [Fact]
    public void Groups_and_league_knockout_return_at_most_three_ordered_proposals()
    {
        var g = FormatProposals.Generate(12, ProposalFormat.GroupsKnockout);
        Assert.InRange(g.Count, 1, 3);
        Assert.All(g, x => Assert.Contains("grupos", x.Title));
        Assert.Equal(g.OrderByDescending(x => x.Score).Select(x => x.Key), g.Select(x => x.Key));

        var lk = FormatProposals.Generate(10, ProposalFormat.LeagueKnockout);
        Assert.InRange(lk.Count, 1, 3);
        Assert.All(lk, x => Assert.NotNull(x.Config.TopK));
    }

    [Fact]
    public void Too_few_or_too_many_teams_are_refused_and_tiny_groups_have_no_proposals()
    {
        Assert.Equal("invalid_team_count", Assert.Throws<ProposalException>(() => FormatProposals.Generate(1, ProposalFormat.League)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<ProposalException>(() => FormatProposals.Generate(65, ProposalFormat.League)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<ProposalException>(() => FormatProposals.Generate(129, ProposalFormat.Knockout)).Code);
        Assert.NotEmpty(FormatProposals.Generate(128, ProposalFormat.Knockout));
        Assert.Empty(FormatProposals.Generate(3, ProposalFormat.GroupsKnockout));
    }

    [Fact]
    public void Capacity_warns_when_the_games_do_not_fit()
    {
        var p = FormatProposals.Generate(8, ProposalFormat.Knockout, capacity: 5);
        Assert.All(p, x => Assert.Contains(x.Warnings, w => w.Contains("só cabem 5")));
        Assert.Equal(50, p[0].Score);
    }

    [Fact]
    public void Totals_match_the_real_builders_for_every_team_count_and_format()
    {
        foreach (var n in Enumerable.Range(2, 127))
        {
            var knock = FormatProposals.Generate(n, ProposalFormat.Knockout);
            Assert.Equal(n - 1, knock.Single(x => x.Key == "knockout/1").TotalGames);
            if (n >= 3)
            {
                Assert.Equal((2 * (n - 1)) - 1, knock.Single(x => x.Key == "knockout/2").TotalGames);
            }

            if (n > GroupStage.MaxTeams)
            {
                continue;
            }

            var teams = Teams(n);
            foreach (var format in new[] { ProposalFormat.League, ProposalFormat.GroupsKnockout, ProposalFormat.LeagueKnockout })
            {
                var list = FormatProposals.Generate(n, format);
                var where = $"n={n} {format}";
                Assert.True(list.Count <= 3, where);
                for (var i = 1; i < list.Count; i++)
                {
                    Assert.True(list[i - 1].Score >= list[i].Score, where);
                }

                foreach (var p in list)
                {
                    var c = p.Config;
                    if (format == ProposalFormat.GroupsKnockout)
                    {
                        var plan = GroupStage.Draw(teams, c.GroupCount!.Value, c.Legs, 1);
                        var adv = GroupAdvance.Plan(
                            plan.Groups.Select(g => g.Teams.Count).ToList(), c.PerGroup!.Value, c.ExtraBest!.Value, AdvanceByeMode.BestWinners,
                            null, false, false, LegHosting.Manual, 1);
                        Assert.True(p.TotalGames == plan.MatchCount + adv.Bracket.MatchCount, $"{where} {p.Key}");
                        Assert.Equal(adv.Bracket.Byes.Count, p.Byes);
                        Assert.Equal((plan.Groups.Min(g => g.Teams.Count) - 1) * c.Legs, p.MinGamesPerTeam);
                    }
                    else
                    {
                        var league = c.GameLimit is { } limit
                            ? RoundRobin.BuildLimited(teams, limit, PairingMode.Registration, 1)
                            : RoundRobin.Build(teams, c.Legs, PairingMode.Registration, 1);
                        var knockout = format == ProposalFormat.LeagueKnockout ? c.TopK!.Value - 1 : 0;
                        Assert.True(p.TotalGames == league.MatchCount + knockout, $"{where} {p.Key}");
                    }
                }
            }
        }
    }
}
