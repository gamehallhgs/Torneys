using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class GroupRankingTests
{
    private static GameResult R(string h, string a, int hg, int ag) => new(h, a, hg, ag);

    [Fact]
    public void Table_orders_by_points_then_goal_difference_then_goals_for_then_name()
    {
        var table = GroupRanking.Table(
            new[] { "A", "B", "C" },
            new[] { R("A", "B", 1, 0), R("B", "C", 2, 0), R("C", "A", 1, 0) });
        Assert.Equal(new[] { "B", "A", "C" }, table.Select(s => s.Team)); // todos com 3 pontos: desempata a diferença de golos (B +1, A 0, C −1)
        Assert.Equal(new[] { 3, 3, 3 }, table.Select(s => s.Points));
        Assert.Equal(new[] { 2, 2, 2 }, table.Select(s => s.Played));
    }

    [Fact]
    public void Draws_give_one_point_each()
    {
        var table = GroupRanking.Table(new[] { "A", "B" }, new[] { R("A", "B", 2, 2) });
        Assert.All(table, s => Assert.Equal(1, s.Points));
        Assert.Equal("A", table[0].Team); // empate total: pelo nome
    }

    [Fact]
    public void Unknown_team_is_refused()
    {
        Assert.Throws<ArgumentException>(() => GroupRanking.Table(new[] { "A", "B" }, new[] { R("A", "Z", 1, 0) }));
    }

    [Fact]
    public void Comparing_groups_of_different_sizes_ignores_games_against_the_last_of_the_larger_group()
    {
        // Grupo A (4 equipas): A1 ganha 3–0 ao último (A4); A2 é 2.º. Grupo B (3 equipas): B2 é 2.º.
        var a = new GroupResults("Grupo A", new[] { "A1", "A2", "A3", "A4" }, new[]
        {
            R("A1", "A2", 1, 0), R("A1", "A3", 1, 0), R("A1", "A4", 3, 0),
            R("A2", "A3", 2, 0), R("A2", "A4", 5, 0), R("A3", "A4", 1, 0),
        });
        var b = new GroupResults("Grupo B", new[] { "B1", "B2", "B3" }, new[]
        {
            R("B1", "B2", 1, 0), R("B1", "B3", 1, 0), R("B2", "B3", 1, 0),
        });

        var second = GroupRanking.Compare(new[] { a, b }, 2);
        var a2 = second.Single(e => e.Standing.Team == "A2").Standing;
        // Sem o jogo 5–0 contra A4: 2 jogos, 3 pontos (ganhou a A3), golos 2–1 (perdeu 0–1 com A1).
        Assert.Equal(2, a2.Played);
        Assert.Equal(3, a2.Points);
        Assert.Equal(2, a2.GoalsFor);
        Assert.Equal(1, a2.GoalsAgainst);
        var b2 = second.Single(e => e.Standing.Team == "B2").Standing;
        Assert.Equal(2, b2.Played); // o grupo mais pequeno não perde jogos
        Assert.Equal(3, b2.Points);
        // A2 (+1) e B2 (0): A2 fica à frente com os mesmos pontos.
        Assert.Equal(new[] { "A2", "B2" }, second.Select(e => e.Standing.Team));
    }

    [Fact]
    public void Same_sized_groups_keep_all_games_and_positions_beyond_the_group_size_are_skipped()
    {
        var a = new GroupResults("Grupo A", new[] { "A1", "A2" }, new[] { R("A1", "A2", 1, 0) });
        var b = new GroupResults("Grupo B", new[] { "B1", "B2" }, new[] { R("B1", "B2", 3, 0) });
        var first = GroupRanking.Compare(new[] { a, b }, 1);
        Assert.Equal(new[] { "B1", "A1" }, first.Select(e => e.Standing.Team));
        Assert.Equal(1, first.Last().Standing.Played);
        Assert.Empty(GroupRanking.Compare(new[] { a, b }, 3));
    }
}
