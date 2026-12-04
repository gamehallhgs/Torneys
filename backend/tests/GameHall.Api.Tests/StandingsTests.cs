using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class StandingsTests
{
    private static GameResult G(string h, string a, int hg, int ag, int hy = 0, int hr = 0, int ay = 0, int ar = 0) =>
        new(h, a, hg, ag, hy, hr, ay, ar);

    private static int Pos(IReadOnlyList<TableRow> rows, string team) => rows.Single(r => r.Team == team).Position;

    [Fact]
    public void Points_then_goal_difference_then_goals_scored()
    {
        var gd = Standings.Compute(new[] { "X", "Y", "Z" }, new[] { G("X", "Z", 2, 0), G("Y", "Z", 1, 0) });
        Assert.Equal(new[] { "X", "Y", "Z" }, gd.Select(r => r.Team));

        var gf = Standings.Compute(new[] { "X", "Y", "Z" }, new[] { G("Y", "Z", 2, 0), G("X", "Z", 3, 1) });
        Assert.Equal(new[] { "X", "Y", "Z" }, gf.Select(r => r.Team)); // ambos 3 pontos e +2; X marcou 3, Y marcou 2
        Assert.Equal(3, gf[0].GoalsFor);
    }

    [Fact]
    public void Away_goals_only_count_when_the_field_is_not_neutral()
    {
        var teams = new[] { "X", "Y", "P", "Q" };
        var games = new[] { G("X", "P", 2, 1), G("Q", "Y", 1, 2) };

        var neutral = Standings.Compute(teams, games, neutral: true);
        Assert.Equal(1, neutral.Single(r => r.Team == "X").Rank);
        Assert.Equal(1, neutral.Single(r => r.Team == "Y").Rank);
        Assert.True(neutral.Single(r => r.Team == "X").Tied);

        var real = Standings.Compute(teams, games, neutral: false);
        Assert.Equal(new[] { "Y", "X" }, real.Take(2).Select(r => r.Team)); // Y marcou 2 fora
        Assert.False(real.Single(r => r.Team == "Y").Tied);
        Assert.Equal(2, real.Single(r => r.Team == "Y").AwayGoalsFor);
    }

    [Fact]
    public void More_wins_beat_more_draws_with_the_same_points_goal_difference_and_goals()
    {
        var teams = new[] { "X", "Y", "P", "Q", "R" };
        var games = new[]
        {
            G("X", "P", 2, 0), G("Q", "X", 2, 0),
            G("Y", "P", 1, 1), G("Y", "Q", 0, 0), G("Y", "R", 1, 1),
        };
        var rows = Standings.Compute(teams, games);
        var x = rows.Single(r => r.Team == "X");
        var y = rows.Single(r => r.Team == "Y");
        Assert.Equal((3, 0, 2), (x.Points, x.GoalDifference, x.GoalsFor));
        Assert.Equal((3, 0, 2), (y.Points, y.GoalDifference, y.GoalsFor));
        Assert.True(x.Position < y.Position);
        Assert.False(x.Tied);
    }

    [Fact]
    public void Opponents_strength_breaks_the_tie_before_fair_play()
    {
        // A e B ganham 1–0 mas B ganhou a uma equipa (P) que depois ganhou 3–0 a R; A ganhou a Q, que não pontuou.
        var teams = new[] { "A", "B", "P", "Q", "R" };
        var games = new[] { G("B", "P", 1, 0), G("A", "Q", 1, 0), G("P", "R", 3, 0) };
        var rows = Standings.Compute(teams, games);
        Assert.Equal(new[] { "P", "B", "A" }, rows.Take(3).Select(r => r.Team));
        Assert.Equal(3, rows.Single(r => r.Team == "B").OpponentPoints);
        Assert.Equal(0, rows.Single(r => r.Team == "A").OpponentPoints);
        Assert.False(rows.Single(r => r.Team == "B").Tied);
    }

    [Fact]
    public void Fair_play_is_the_last_criterion_and_fewer_points_is_better()
    {
        var teams = new[] { "X", "Y", "P", "Q" };
        var games = new[] { G("X", "P", 1, 0, hy: 1, hr: 1), G("Y", "Q", 1, 0) };
        var rows = Standings.Compute(teams, games);
        Assert.Equal(4, rows.Single(r => r.Team == "X").FairPlay); // 1 amarelo + 1 vermelho = 1 + 3
        Assert.True(Pos(rows, "Y") < Pos(rows, "X"));
        Assert.False(rows.Single(r => r.Team == "Y").Tied);
    }

    [Fact]
    public void Total_tie_shares_the_rank_and_needs_a_manual_decision()
    {
        var rows = Standings.Compute(new[] { "X", "Y", "P", "Q" }, new[] { G("X", "P", 1, 0), G("Y", "Q", 1, 0) });
        Assert.Equal(new[] { 1, 1, 3, 3 }, rows.Select(r => r.Rank));
        Assert.All(rows, r => Assert.True(r.Tied));
        Assert.Equal(new[] { "X", "Y", "P", "Q" }, rows.Select(r => r.Team)); // dentro de um empate a ordem mostrada é só alfabética
    }

    [Fact]
    public void Invalid_games_are_refused_and_criteria_labels_follow_the_neutral_flag()
    {
        var teams = new[] { "A", "B" };
        Assert.Throws<ArgumentException>(() => Standings.Compute(teams, new[] { G("A", "Z", 1, 0) }));
        Assert.Throws<ArgumentException>(() => Standings.Compute(teams, new[] { G("A", "A", 1, 0) }));
        Assert.Throws<ArgumentException>(() => Standings.Compute(teams, new[] { G("A", "B", -1, 0) }));
        Assert.Equal(Standings.CriteriaLabels(true).Count + 2, Standings.CriteriaLabels(false).Count);
        Assert.DoesNotContain("Vitórias fora de casa", Standings.CriteriaLabels(true));
    }

    [Fact]
    public void Properties_hold_for_random_seasons_and_do_not_depend_on_game_order()
    {
        var rnd = new Random(12345);
        for (var round = 0; round < 200; round++)
        {
            var n = rnd.Next(2, 13);
            var teams = Enumerable.Range(1, n).Select(i => $"T{i:00}").ToList();
            var games = new List<GameResult>();
            for (var i = 0; i < rnd.Next(1, 40); i++)
            {
                var a = rnd.Next(n);
                var b = (a + 1 + rnd.Next(n - 1)) % n;
                games.Add(G(teams[a], teams[b], rnd.Next(0, 5), rnd.Next(0, 5), rnd.Next(0, 3), rnd.Next(0, 2), rnd.Next(0, 3), rnd.Next(0, 2)));
            }

            foreach (var neutral in new[] { true, false })
            {
                var rows = Standings.Compute(teams, games, neutral);
                Assert.Equal(n, rows.Count);
                Assert.Equal(Enumerable.Range(1, n), rows.Select(r => r.Position));
                Assert.Equal(rows.Sum(r => r.GoalsFor), rows.Sum(r => r.GoalsAgainst));
                Assert.Equal(games.Count * 2, rows.Sum(r => r.Played));
                Assert.All(rows, r =>
                {
                    Assert.Equal((3 * r.Won) + r.Drawn, r.Points);
                    Assert.Equal(r.Played, r.Won + r.Drawn + r.Lost);
                    Assert.True(r.Rank <= r.Position);
                });
                for (var i = 1; i < rows.Count; i++)
                {
                    Assert.True(Standings.CompareKeys(Standings.Key(rows[i - 1], neutral), Standings.Key(rows[i], neutral)) <= 0);
                    Assert.Equal(
                        Standings.CompareKeys(Standings.Key(rows[i - 1], neutral), Standings.Key(rows[i], neutral)) == 0,
                        rows[i].Rank == rows[i - 1].Rank);
                }

                var shuffled = games.OrderBy(_ => rnd.Next()).ToList();
                Assert.Equal(rows, Standings.Compute(teams, shuffled, neutral));
            }
        }
    }
}
