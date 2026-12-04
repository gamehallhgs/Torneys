using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class RoundRobinTests
{
    private static List<string> Teams(int n) => Enumerable.Range(1, n).Select(i => $"T{i}").ToList();

    private static LeaguePlan Plan(int n, int legs = 1, PairingMode order = PairingMode.Registration, int seed = 3) =>
        RoundRobin.Build(Teams(n), legs, order, seed);

    private static string Show(LeagueRound r) => string.Join(" ", r.Matches.Select(m => $"{m.Home}-{m.Away}")) + (r.Rest is null ? "" : $" (descansa {r.Rest})");

    [Fact]
    public void Four_teams_follow_the_circle_method()
    {
        var plan = Plan(4);
        Assert.Equal(new[] { "T1-T4 T2-T3", "T4-T2 T3-T1", "T3-T4 T1-T2" }, plan.Rounds.Select(Show));
        Assert.Equal(6, plan.MatchCount);
        Assert.Equal(3, plan.RoundsPerLeg);
    }

    [Fact]
    public void Three_teams_rest_one_per_round()
    {
        var plan = Plan(3);
        Assert.Equal(new[] { "T2-T3 (descansa T1)", "T3-T1 (descansa T2)", "T1-T2 (descansa T3)" }, plan.Rounds.Select(Show));
    }

    [Fact]
    public void Two_legs_repeat_the_rounds_with_swapped_venues()
    {
        var plan = Plan(4, legs: 2);
        Assert.Equal(6, plan.Rounds.Count);
        Assert.Equal(12, plan.MatchCount);
        Assert.Equal(new[] { "T4-T1 T3-T2", "T2-T4 T1-T3", "T4-T3 T2-T1" }, plan.Rounds.Skip(3).Select(Show));
        Assert.All(plan.Rounds.Take(3), r => Assert.Equal(1, r.Leg));
        Assert.All(plan.Rounds.Skip(3), r => Assert.Equal(2, r.Leg));
    }

    [Fact]
    public void Random_order_uses_the_seed_and_keeps_all_teams()
    {
        var a = Plan(9, order: PairingMode.Random, seed: 11);
        Assert.Equal(Show(a.Rounds[0]), Show(Plan(9, order: PairingMode.Random, seed: 11).Rounds[0]));
        Assert.Equal(Teams(9).OrderBy(x => x), a.Order.OrderBy(x => x));
        Assert.NotEqual(Teams(9), a.Order);
    }

    [Fact]
    public void Invalid_inputs_are_refused()
    {
        Assert.Equal("invalid_team_count", Assert.Throws<LeagueException>(() => Plan(1)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<LeagueException>(() => Plan(65)).Code);
        Assert.Equal("invalid_legs", Assert.Throws<LeagueException>(() => Plan(4, legs: 3)).Code);
        Assert.Equal("duplicate_team", Assert.Throws<LeagueException>(() => RoundRobin.Build(["A", "a"], 1, PairingMode.Registration, 1)).Code);
        Assert.Equal("empty_team_name", Assert.Throws<LeagueException>(() => RoundRobin.Build(["A", " "], 1, PairingMode.Registration, 1)).Code);
    }

    [Fact]
    public void Properties_hold_for_every_team_count_from_2_to_64()
    {
        foreach (var n in Enumerable.Range(2, 63))
        {
            foreach (var legs in new[] { 1, 2 })
            {
                foreach (var order in new[] { PairingMode.Registration, PairingMode.Random })
                {
                    Check(Plan(n, legs, order, seed: n), n, legs);
                }
            }
        }
    }

    private static void Check(LeaguePlan plan, int n, int legs)
    {
        var where = $"n={n} legs={legs}";
        var perLeg = n % 2 == 0 ? n - 1 : n;
        Assert.Equal(perLeg * legs, plan.Rounds.Count);
        Assert.Equal(n * (n - 1) / 2 * legs, plan.MatchCount);
        Assert.Equal(Enumerable.Range(1, plan.Rounds.Count), plan.Rounds.Select(r => r.Number));
        Assert.Equal(Enumerable.Range(1, plan.MatchCount), plan.Rounds.SelectMany(r => r.Matches).Select(m => m.Number));

        foreach (var r in plan.Rounds)
        {
            // Cada equipa joga no máximo uma vez por jornada; com N ímpar descansa exatamente uma; com N par ninguém descansa.
            var playing = r.Matches.SelectMany(m => new[] { m.Home, m.Away }).ToList();
            Assert.Equal(playing.Count, playing.Distinct().Count());
            Assert.All(r.Matches, m => Assert.NotEqual(m.Home, m.Away));
            if (n % 2 == 0)
            {
                Assert.Null(r.Rest);
                Assert.Equal(n, playing.Count);
            }
            else
            {
                Assert.NotNull(r.Rest);
                Assert.DoesNotContain(r.Rest!, playing);
                Assert.Equal(n - 1, playing.Count);
            }
        }

        // Cada par joga exatamente «legs» vezes; com ida e volta, uma vez em cada campo.
        var all = plan.Rounds.SelectMany(r => r.Matches).ToList();
        var byPair = all.GroupBy(m => string.Join("|", new[] { m.Home, m.Away }.OrderBy(x => x, StringComparer.Ordinal)));
        Assert.Equal(n * (n - 1) / 2, byPair.Count());
        foreach (var g in byPair)
        {
            Assert.Equal(legs, g.Count());
            if (legs == 2)
            {
                Assert.NotEqual(g.First().Home, g.Last().Home);
            }
        }

        // Campos equilibrados: em cada volta a diferença casa/fora de cada equipa é no máximo 1 (zero com ida e volta).
        foreach (var t in plan.Order)
        {
            var home = all.Count(m => m.Home == t);
            var away = all.Count(m => m.Away == t);
            Assert.True(Math.Abs(home - away) <= (legs == 1 ? 1 : 0), $"{where} {t}");
        }

        // Quem descansa: com N ímpar cada equipa descansa exatamente «legs» vezes.
        if (n % 2 == 1)
        {
            foreach (var t in plan.Order)
            {
                Assert.Equal(legs, plan.Rounds.Count(r => r.Rest == t));
            }
        }
    }

    // ----- Limite de jogos por equipa (14b-2) -----

    [Fact]
    public void Valid_game_limits_need_an_even_number_of_team_slots_and_never_exceed_the_full_league()
    {
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7 }, RoundRobin.ValidGameLimits(8));
        Assert.Equal(new[] { 2, 4, 6 }, RoundRobin.ValidGameLimits(7));
        Assert.Equal(new[] { 2, 4, 6, 8 }, RoundRobin.ValidGameLimits(9));
        Assert.Equal(new[] { 1 }, RoundRobin.ValidGameLimits(2));
        Assert.Equal(new[] { 2 }, RoundRobin.ValidGameLimits(3));
        Assert.Empty(RoundRobin.ValidGameLimits(1));
        foreach (var n in Enumerable.Range(2, 63))
        {
            Assert.Contains(n - 1, RoundRobin.ValidGameLimits(n));
        }
    }

    [Fact]
    public void An_impossible_limit_is_refused_and_lists_the_alternatives()
    {
        var e = Assert.Throws<LeagueException>(() => RoundRobin.BuildLimited(Teams(7), 3, PairingMode.Registration, 1));
        Assert.Equal("invalid_game_limit", e.Code);
        Assert.Contains("2, 4, 6", e.Message);
        Assert.Equal("invalid_game_limit", Assert.Throws<LeagueException>(() => RoundRobin.BuildLimited(Teams(8), 0, PairingMode.Registration, 1)).Code);
        Assert.Equal("invalid_game_limit", Assert.Throws<LeagueException>(() => RoundRobin.BuildLimited(Teams(8), 8, PairingMode.Registration, 1)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<LeagueException>(() => RoundRobin.BuildLimited(Teams(1), 1, PairingMode.Registration, 1)).Code);
    }

    [Fact]
    public void The_full_league_limit_is_the_normal_league()
    {
        var limited = RoundRobin.BuildLimited(Teams(6), 5, PairingMode.Registration, 1);
        var full = Plan(6);
        Assert.Equal(full.Rounds.Select(Show), limited.Rounds.Select(Show));
        Assert.Equal(5, limited.GameLimit);
    }

    [Fact]
    public void Four_games_each_with_six_teams_use_four_rounds_and_nobody_rests()
    {
        var plan = RoundRobin.BuildLimited(Teams(6), 4, PairingMode.Registration, 1);
        Assert.Equal(4, plan.Rounds.Count);
        Assert.Equal(12, plan.MatchCount);
        Assert.All(plan.Rounds, r => Assert.Equal(3, r.Matches.Count));
    }

    [Fact]
    public void Limited_league_draw_is_repeatable_and_depends_on_the_seed()
    {
        string Key(LeaguePlan p) => string.Join("|", p.Rounds.Select(Show));
        var a = RoundRobin.BuildLimited(Teams(10), 3, PairingMode.Random, 5);
        Assert.Equal(Key(a), Key(RoundRobin.BuildLimited(Teams(10), 3, PairingMode.Random, 5)));
        Assert.Contains(Enumerable.Range(6, 15), seed => Key(RoundRobin.BuildLimited(Teams(10), 3, PairingMode.Random, seed)) != Key(a));
    }

    [Fact]
    public void Limited_league_properties_hold_for_every_team_count_and_every_valid_limit()
    {
        foreach (var n in Enumerable.Range(2, 63))
        {
            foreach (var limit in RoundRobin.ValidGameLimits(n))
            {
                foreach (var order in new[] { PairingMode.Registration, PairingMode.Random })
                {
                    CheckLimited(RoundRobin.BuildLimited(Teams(n), limit, order, n + limit), n, limit);
                }
            }
        }
    }

    private static void CheckLimited(LeaguePlan plan, int n, int limit)
    {
        var where = $"n={n} limit={limit}";
        Assert.Equal(limit, plan.GameLimit);
        Assert.Equal(n * limit / 2, plan.MatchCount);
        Assert.Equal(Enumerable.Range(1, plan.Rounds.Count), plan.Rounds.Select(r => r.Number));
        Assert.Equal(Enumerable.Range(1, plan.MatchCount), plan.Rounds.SelectMany(r => r.Matches).Select(m => m.Number));
        if (limit != n - 1)
        {
            Assert.True(plan.Rounds.Count <= (n % 2 == 0 ? limit : limit + 1), where);
        }

        var all = plan.Rounds.SelectMany(r => r.Matches).ToList();
        Assert.All(all, m => Assert.NotEqual(m.Home, m.Away));

        // Cada equipa joga exatamente «limit» jogos contra adversários diferentes (nenhum par repete).
        var pairs = all.Select(m => string.Join("|", new[] { m.Home, m.Away }.OrderBy(x => x, StringComparer.Ordinal))).ToList();
        Assert.Equal(pairs.Count, pairs.Distinct().Count());
        foreach (var t in plan.Order)
        {
            Assert.Equal(limit, all.Count(m => m.Home == t || m.Away == t));
            Assert.True(Math.Abs(all.Count(m => m.Home == t) - all.Count(m => m.Away == t)) <= (limit % 2 == 0 ? 0 : 1), $"{where} {t}");
        }

        // Em cada jornada ninguém joga duas vezes; quem não joga está em «descansa» (ou em «rest» na liga completa).
        foreach (var r in plan.Rounds)
        {
            var playing = r.Matches.SelectMany(m => new[] { m.Home, m.Away }).ToList();
            Assert.Equal(playing.Count, playing.Distinct().Count());
            var resting = r.Resting ?? (r.Rest is null ? new List<string>() : new List<string> { r.Rest });
            Assert.Equal(n, playing.Count + resting.Count);
            Assert.Empty(playing.Intersect(resting));
        }
    }
}
