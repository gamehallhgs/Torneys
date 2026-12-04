using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class KnockoutBracketTests
{
    private static List<string> Teams(int n) => Enumerable.Range(1, n).Select(i => $"T{i}").ToList();

    private static KnockoutPlan Plan(int n, ByeMode bye = ByeMode.Registration, PairingMode pairing = PairingMode.Registration, int seed = 7, bool third = false)
    {
        var teams = Teams(n);
        return KnockoutBracket.Build(teams, KnockoutBracket.PickByes(teams, bye, null, seed), third, pairing, seed);
    }

    [Fact]
    public void Seed_order_is_the_standard_one()
    {
        Assert.Equal(new[] { 1, 8, 4, 5, 2, 7, 3, 6 }, KnockoutBracket.SeedOrder(8));
        Assert.Equal(new[] { 1, 2 }, KnockoutBracket.SeedOrder(2));
    }

    [Fact]
    public void Eight_teams_pair_one_with_eight_and_close_with_one_champion()
    {
        var plan = Plan(8);
        var r1 = plan.Rounds[0].Matches;
        Assert.Equal(new[] { "T1-T8", "T4-T5", "T2-T7", "T3-T6" }, r1.Select(m => $"{m.Home.Team}-{m.Away.Team}"));
        Assert.Equal("Quartos de final", plan.Rounds[0].Label);
        Assert.Equal("Meias-finais", plan.Rounds[1].Label);
        Assert.Equal("Final", plan.Rounds[2].Label);
        Assert.Equal(7, plan.MatchCount);
        Assert.Empty(plan.Byes);
    }

    [Fact]
    public void Six_teams_give_the_byes_to_the_first_two_in_registration_order()
    {
        var plan = Plan(6);
        Assert.Equal(new[] { "T1", "T2" }, plan.Byes);
        Assert.Equal(new[] { "T4-T5", "T3-T6" }, plan.Rounds[0].Matches.Select(m => $"{m.Home.Team}-{m.Away.Team}"));
        var semis = plan.Rounds[1].Matches;
        Assert.Equal(SlotKind.Team, semis[0].Home.Kind);
        Assert.Equal("T1", semis[0].Home.Team);
        Assert.Equal(SlotKind.Winner, semis[0].Away.Kind);
        Assert.Equal(1, semis[0].Away.Match);
        Assert.Equal(5, plan.MatchCount);
    }

    [Fact]
    public void Manual_byes_are_respected_and_validated()
    {
        var teams = Teams(6);
        var byes = KnockoutBracket.PickByes(teams, ByeMode.Manual, ["T5", "t6"], 1);
        Assert.Equal(new[] { "T5", "T6" }, byes);
        var plan = KnockoutBracket.Build(teams, byes, false, PairingMode.Registration, 1);
        Assert.DoesNotContain(plan.Rounds[0].Matches, m => m.Home.Team is "T5" or "T6" || m.Away.Team is "T5" or "T6");

        Assert.Equal("wrong_bye_count", Assert.Throws<KnockoutException>(() => KnockoutBracket.PickByes(teams, ByeMode.Manual, ["T5"], 1)).Code);
        Assert.Equal("duplicate_bye", Assert.Throws<KnockoutException>(() => KnockoutBracket.PickByes(teams, ByeMode.Manual, ["T5", "T5"], 1)).Code);
        Assert.Equal("unknown_bye", Assert.Throws<KnockoutException>(() => KnockoutBracket.PickByes(teams, ByeMode.Manual, ["T5", "X"], 1)).Code);
    }

    [Fact]
    public void Third_place_needs_both_semifinals_to_be_games()
    {
        var withThird = Plan(8, third: true);
        var third = withThird.Rounds[^1].Matches[0];
        Assert.True(third.ThirdPlace);
        Assert.Equal(SlotKind.Loser, third.Home.Kind);
        Assert.Equal(SlotKind.Loser, third.Away.Kind);
        Assert.Equal(8, withThird.MatchCount);

        Assert.Equal("third_place_unavailable", Assert.Throws<KnockoutException>(() => Plan(3, third: true)).Code);
        Assert.Equal("third_place_unavailable", Assert.Throws<KnockoutException>(() => Plan(2, third: true)).Code);
        Assert.NotNull(Plan(6, third: true));
    }

    [Fact]
    public void Same_seed_gives_the_same_draw_and_other_seeds_differ()
    {
        var a = KnockoutBracket.Shuffle(Teams(16), 42);
        Assert.Equal(a, KnockoutBracket.Shuffle(Teams(16), 42));
        Assert.NotEqual(a, KnockoutBracket.Shuffle(Teams(16), 43));
        Assert.Equal(Teams(16).OrderBy(x => x), a.OrderBy(x => x));
    }

    [Fact]
    public void Invalid_inputs_are_refused()
    {
        Assert.Equal("invalid_team_count", Assert.Throws<KnockoutException>(() => Plan(1)).Code);
        Assert.Equal("invalid_team_count", Assert.Throws<KnockoutException>(() => KnockoutBracket.PickByes(Teams(129), ByeMode.Registration, null, 1)).Code);
        Assert.Equal("duplicate_team", Assert.Throws<KnockoutException>(() =>
            KnockoutBracket.Build(["A", "a"], [], false, PairingMode.Registration, 1)).Code);
        Assert.Equal("empty_team_name", Assert.Throws<KnockoutException>(() =>
            KnockoutBracket.Build(["A", " "], [], false, PairingMode.Registration, 1)).Code);
    }

    [Fact]
    public void Properties_hold_for_every_team_count_from_2_to_64_and_every_mode()
    {
        foreach (var n in Enumerable.Range(2, 63))
        {
            foreach (var bye in new[] { ByeMode.Registration, ByeMode.Random })
            {
                foreach (var pairing in new[] { PairingMode.Registration, PairingMode.Random })
                {
                    foreach (var seed in new[] { 1, 99 })
                    {
                        var plan = Plan(n, bye, pairing, seed);
                        Check(plan, n);
                    }
                }
            }
        }
    }

    private static void Check(KnockoutPlan plan, int n)
    {
        var size = KnockoutBracket.SizeFor(n);
        var where = $"n={n}";
        Assert.True(size >= n && size / 2 < n, where);
        Assert.Equal(size - n, plan.Byes.Count);
        Assert.Equal(n - 1, plan.MatchCount);

        var all = plan.Rounds.SelectMany(r => r.Matches).ToList();
        Assert.Equal(Enumerable.Range(1, n - 1), all.Select(m => m.Number));

        // Todas as equipas aparecem uma única vez como equipa (a entrada no quadro); ninguém joga contra si.
        var teamSlots = all.SelectMany(m => new[] { m.Home, m.Away }).Where(s => s.Kind == SlotKind.Team).Select(s => s.Team!).ToList();
        Assert.True(teamSlots.Count == n && teamSlots.Distinct().Count() == n, where);
        foreach (var m in all)
        {
            Assert.False(m.Home.Kind == SlotKind.Team && m.Away.Kind == SlotKind.Team && m.Home.Team == m.Away.Team, where);
        }

        // As equipas com bye não jogam na 1.ª ronda e entram na 2.ª; as outras jogam na 1.ª.
        var firstRound = plan.Rounds[0].Matches.SelectMany(m => new[] { m.Home.Team, m.Away.Team }).ToList();
        foreach (var b in plan.Byes)
        {
            Assert.DoesNotContain(b, firstRound);
        }

        Assert.Equal(n - plan.Byes.Count, firstRound.Count);

        // Cada «vencedor de» aponta para um jogo de uma ronda anterior e é usado uma só vez; sobra um só jogo final.
        var used = all.SelectMany(m => new[] { m.Home, m.Away }).Where(s => s.Kind == SlotKind.Winner).Select(s => s.Match!.Value).ToList();
        Assert.Equal(used.Count, used.Distinct().Count());
        foreach (var m in all)
        {
            foreach (var w in new[] { m.Home, m.Away }.Where(x => x.Kind == SlotKind.Winner))
            {
                Assert.True(all.Single(x => x.Number == w.Match).Round < m.Round, where);
            }
        }

        Assert.Single(plan.Rounds[^1].Matches);
        Assert.Equal(n - 2, used.Count);
        Assert.Equal(plan.Rounds[^1].Matches[0].Number, all.Select(x => x.Number).Except(used).Single());
    }

    [Fact]
    public void Third_place_adds_exactly_one_game_when_available()
    {
        foreach (var n in new[] { 4, 5, 7, 8, 12, 16, 17, 32 })
        {
            var plan = Plan(n, third: true);
            Assert.Equal(n, plan.MatchCount);
            Assert.Single(plan.Rounds.SelectMany(r => r.Matches).Where(m => m.ThirdPlace));
        }
    }

    // ----- Ida e volta (14a-2) -----

    private static KnockoutPlan TwoLegs(
        int n, LegHosting hosting = LegHosting.Manual, bool third = false, int seed = 7, IReadOnlyCollection<int>? swaps = null,
        PairingMode pairing = PairingMode.Registration)
    {
        var teams = Teams(n);
        return KnockoutBracket.Build(teams, KnockoutBracket.PickByes(teams, ByeMode.Registration, null, seed), third, pairing, seed, true, hosting, swaps);
    }

    private static string Pair(BracketMatch m) => $"{m.Home.Team}-{m.Away.Team}";

    [Fact]
    public void Two_legs_with_eight_teams_play_all_first_legs_then_all_second_legs_and_keep_a_single_final()
    {
        var plan = TwoLegs(8);
        Assert.True(plan.TwoLegs);
        var r1 = plan.Rounds[0].Matches;
        Assert.Equal(new[] { "T1-T8", "T4-T5", "T2-T7", "T3-T6", "T8-T1", "T5-T4", "T7-T2", "T6-T3" }, r1.Select(Pair));
        Assert.Equal(new[] { 1, 2, 3, 4, 1, 2, 3, 4 }, r1.Select(m => m.Tie));
        Assert.Equal(new[] { 1, 1, 1, 1, 2, 2, 2, 2 }, r1.Select(m => m.Leg));
        Assert.Equal(Enumerable.Range(1, 8), r1.Select(m => m.Number));

        var semis = plan.Rounds[1].Matches;
        Assert.Equal(new[] { 5, 6, 5, 6 }, semis.Select(m => m.Tie));
        Assert.Equal(1, semis[0].Home.Match);
        Assert.Equal(2, semis[0].Away.Match);
        Assert.Equal(2, semis[2].Home.Match);
        Assert.Equal(1, semis[2].Away.Match);

        var final = Assert.Single(plan.Rounds[2].Matches);
        Assert.Equal(0, final.Leg);
        Assert.Equal(13, final.Number);
        Assert.Equal(13, plan.MatchCount);
    }

    [Fact]
    public void Third_place_stays_a_single_game_in_two_legs()
    {
        var plan = TwoLegs(8, third: true);
        var last = plan.Rounds[^1].Matches;
        Assert.Equal(2, last.Count);
        Assert.True(last[0].ThirdPlace);
        Assert.Equal(0, last[0].Leg);
        Assert.Equal(0, last[1].Leg);
        Assert.Equal(14, plan.MatchCount);
        Assert.Equal(13, last[0].Number);
        Assert.Equal(14, last[1].Number);
    }

    [Fact]
    public void Manual_hosting_swaps_only_the_chosen_ties_and_rejects_ties_without_two_legs()
    {
        var plan = TwoLegs(8, swaps: [2]);
        var r1 = plan.Rounds[0].Matches;
        Assert.Equal(new[] { "T1-T8", "T5-T4", "T2-T7", "T3-T6", "T8-T1", "T4-T5", "T7-T2", "T6-T3" }, r1.Select(Pair));

        Assert.Equal("invalid_swap", Assert.Throws<KnockoutException>(() => TwoLegs(8, swaps: [7])).Code);
        Assert.Equal("invalid_swap", Assert.Throws<KnockoutException>(() => TwoLegs(8, swaps: [99])).Code);

        // Sem ida e volta, trocas são ignoradas.
        var teams = Teams(8);
        var single = KnockoutBracket.Build(teams, [], false, PairingMode.Registration, 1, false, LegHosting.Manual, [2]);
        Assert.False(single.TwoLegs);
        Assert.Equal(7, single.MatchCount);
    }

    [Fact]
    public void Drawn_hosting_is_balanced_per_round_and_repeatable()
    {
        foreach (var ties in Enumerable.Range(1, 16))
        {
            foreach (var seed in new[] { 1, 2, 3, 50 })
            {
                var flips = KnockoutBracket.DrawFlips(ties, seed, 1).Count(f => f);
                Assert.True(flips == ties / 2 || flips == (ties + 1) / 2, $"ties={ties} seed={seed} flips={flips}");
                Assert.Equal(KnockoutBracket.DrawFlips(ties, seed, 1), KnockoutBracket.DrawFlips(ties, seed, 1));
            }
        }

        var patterns = Enumerable.Range(1, 20).Select(s => string.Join("", KnockoutBracket.DrawFlips(8, s, 1).Select(f => f ? "1" : "0"))).Distinct();
        Assert.True(patterns.Count() > 1);

        var a = TwoLegs(16, LegHosting.Draw, seed: 4);
        var b = TwoLegs(16, LegHosting.Draw, seed: 4);
        Assert.Equal(a.Rounds.SelectMany(r => r.Matches).Select(Pair), b.Rounds.SelectMany(r => r.Matches).Select(Pair));
        // 16 equipas, sem byes: na 1.ª ronda a equipa de número mais baixo é a «primeira» do confronto; 4 de 8 confrontos são trocados.
        var swapped = a.Rounds[0].Matches.Count(m => m.Leg == 1 && int.Parse(m.Home.Team![1..]) > int.Parse(m.Away.Team![1..]));
        Assert.Equal(4, swapped);
    }

    [Fact]
    public void Two_legs_properties_hold_for_every_team_count_from_2_to_64()
    {
        foreach (var n in Enumerable.Range(2, 63))
        {
            foreach (var hosting in new[] { LegHosting.Manual, LegHosting.Draw })
            {
                foreach (var pairing in new[] { PairingMode.Registration, PairingMode.Random })
                {
                    CheckTwoLegs(TwoLegs(n, hosting, seed: n + 1, pairing: pairing), n);
                }
            }
        }
    }

    private static void CheckTwoLegs(KnockoutPlan plan, int n)
    {
        var where = $"n={n}";
        var all = plan.Rounds.SelectMany(r => r.Matches).ToList();
        Assert.Equal((2 * n) - 3, all.Count);
        Assert.Equal(Enumerable.Range(1, all.Count), all.Select(m => m.Number));

        // O último jogo é a final, em jogo único; todos os outros confrontos têm ida e volta com os campos trocados.
        var final = all[^1];
        Assert.Equal(0, final.Leg);
        Assert.Equal(plan.Rounds[^1].Matches[^1], final);
        var legged = all.Where(m => m.Leg != 0).GroupBy(m => m.Tie).ToList();
        Assert.Equal(n - 2, legged.Count);
        foreach (var g in legged)
        {
            Assert.Equal(new[] { 1, 2 }, g.Select(m => m.Leg).OrderBy(x => x));
            var first = g.Single(m => m.Leg == 1);
            var second = g.Single(m => m.Leg == 2);
            Assert.Equal(first.Home, second.Away);
            Assert.Equal(first.Away, second.Home);
            Assert.Equal(first.Round, second.Round);
            Assert.True(first.Number < second.Number, where);
        }

        // Os «vencedores de» apontam para confrontos de rondas anteriores, cada um usado uma só vez.
        var tieRound = all.GroupBy(m => m.Tie).ToDictionary(g => g.Key, g => g.First().Round);
        var used = legged.SelectMany(g => new[] { g.First().Home, g.First().Away })
            .Concat(new[] { final.Home, final.Away })
            .Where(s => s.Kind == SlotKind.Winner).Select(s => s.Match!.Value).ToList();
        Assert.Equal(used.Count, used.Distinct().Count());
        Assert.Equal(n - 2, used.Count);
        foreach (var t in used)
        {
            Assert.True(tieRound.ContainsKey(t), where);
        }

        // Todas as equipas aparecem; as com bye não jogam na 1.ª ronda.
        var teams = all.SelectMany(m => new[] { m.Home, m.Away }).Where(s => s.Kind == SlotKind.Team).Select(s => s.Team!).Distinct().ToList();
        Assert.Equal(n, teams.Count);
        var firstRound = plan.Rounds[0].Matches.SelectMany(m => new[] { m.Home.Team, m.Away.Team }).ToList();
        foreach (var b in plan.Byes)
        {
            Assert.DoesNotContain(b, firstRound);
        }
    }
}
