using GameHall.Api.Modules.Formats;
using GameHall.Api.Modules.Games;
using Xunit;

namespace GameHall.Api.Tests;

public class StandingsCriteriaTests
{
    private static GameResult G(string h, string a, int hg, int ag) => new(h, a, hg, ag);

    private static readonly IReadOnlyDictionary<Guid, (int Yellow, int Red)> NoCards = new Dictionary<Guid, (int Yellow, int Red)>();

    [Fact]
    public void Criteria_are_normalised_with_points_first_and_no_unknown_or_repeated_ones()
    {
        Assert.Equal(Standings.DefaultCriteria, Standings.NormalizeCriteria(null));
        Assert.Equal(Standings.DefaultCriteria, Standings.NormalizeCriteria(Array.Empty<string>()));
        Assert.Equal(new[] { "points", "wins", "fair_play" },
            Standings.NormalizeCriteria(new[] { "wins", "head_to_head", "points", "wins", "fair_play" }));
        Assert.Equal("points", Standings.DefaultCriteria[0]);
        Assert.Equal(8, Standings.DefaultCriteria.Count);
    }

    [Fact]
    public void A_custom_order_changes_who_is_ahead()
    {
        var teams = new[] { "X", "Y", "P", "Q" };
        var games = new[] { G("X", "P", 3, 0), G("Y", "Q", 5, 4) };

        var fixedOrder = Standings.Compute(teams, games);
        Assert.Equal("X", fixedOrder[0].Team); // mesma pontuação; X tem +3 contra +1

        var custom = Standings.Compute(teams, games, true, new[] { "points", "goals_for" });
        Assert.Equal("Y", custom[0].Team); // Y marcou 5 contra 3
    }

    [Fact]
    public void Removing_criteria_leaves_the_tie_to_the_manager()
    {
        var teams = new[] { "X", "Y", "P", "Q" };
        var games = new[] { G("X", "P", 3, 0), G("Y", "Q", 5, 4) };

        var onlyPoints = Standings.Compute(teams, games, true, new[] { "points" });
        Assert.All(onlyPoints.Where(r => r.Points == 3), r => Assert.True(r.Tied));
        Assert.Equal(1, onlyPoints.Single(r => r.Team == "X").Rank);
        Assert.Equal(1, onlyPoints.Single(r => r.Team == "Y").Rank);
    }

    [Fact]
    public void Fair_play_can_come_from_outside_and_less_is_better()
    {
        var teams = new[] { "X", "Y" };
        var games = new[] { G("X", "Y", 1, 1) };
        var tied = Standings.Compute(teams, games);
        Assert.True(tied[0].Tied);

        var fair = Standings.Compute(teams, games, true, null, new Dictionary<string, int> { ["X"] = 3, ["Y"] = 1 });
        Assert.Equal("Y", fair[0].Team);
        Assert.False(fair[0].Tied);
    }

    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();

    private static StandingTeam T(Guid id, string name) => new(id, name, "#000000");

    private static StandingsGameRow Row(Guid h, Guid a, int hg, int ag, string status = "finished", string? group = null) =>
        new() { HomeTeamId = h, AwayTeamId = a, HomeGoals = hg, AwayGoals = ag, Status = status, GroupName = group };

    [Fact]
    public void Teams_that_are_tied_in_everything_are_flagged_and_sorted_by_name_without_accents()
    {
        var teams = new[] { T(A, "Bravos"), T(B, "Águias"), T(C, "Cometas") };
        var rows = StandingsCalculator.Compute(teams, Array.Empty<StandingGame>(), NoCards, Standings.DefaultCriteria);

        Assert.Equal(new[] { "Águias", "Bravos", "Cometas" }, rows.Select(r => r.Name));
        Assert.All(rows, r => Assert.True(r.Tied));
        Assert.Equal(new[] { 1, 2, 3 }, rows.Select(r => r.Position));
    }

    [Fact]
    public void Cards_decide_through_fair_play_and_are_reported()
    {
        var teams = new[] { T(A, "Águias"), T(B, "Bravos") };
        var cards = new Dictionary<Guid, (int Yellow, int Red)> { [A] = (0, 1), [B] = (2, 0) };
        var rows = StandingsCalculator.Compute(teams, new[] { new StandingGame(A, B, 1, 1) }, cards, Standings.DefaultCriteria);

        Assert.Equal("Bravos", rows[0].Name); // 2 amarelos (2) contra 1 vermelho (3)
        Assert.False(rows[0].Tied);
        Assert.Equal((2, 0), (rows[0].YellowCards, rows[0].RedCards));
    }

    [Fact]
    public void Away_goals_only_count_when_the_field_is_not_neutral()
    {
        var teams = new[] { T(A, "Águias"), T(B, "Bravos"), T(C, "Cometas") };
        var games = new[] { new StandingGame(A, C, 1, 0), new StandingGame(C, B, 0, 1) };
        var order = new[] { "points", "away_goals_for" };

        var neutral = StandingsCalculator.Compute(teams, games, NoCards, order, neutral: true);
        Assert.True(neutral.Single(r => r.Name == "Bravos").Tied);

        var notNeutral = StandingsCalculator.Compute(teams, games, NoCards, order, neutral: false);
        Assert.Equal("Bravos", notNeutral[0].Name); // marcou 1 golo fora
        Assert.False(notNeutral[0].Tied);
    }

    [Fact]
    public void League_with_knockout_gets_a_single_table_and_annulled_games_do_not_count()
    {
        var teams = new[] { T(A, "Águias"), T(B, "Bravos") };
        var rows = new List<StandingsGameRow> { Row(A, B, 2, 0), Row(B, A, 5, 0, status: "cancelled") };

        var groups = StandingsCalculator.BuildGroups("league_knockout", teams, rows, NoCards, Standings.DefaultCriteria);
        var group = Assert.Single(groups);
        Assert.Null(group.Name);
        Assert.Equal(3, group.Rows.Single(r => r.Name == "Águias").Points);
        Assert.Equal(0, group.Rows.Single(r => r.Name == "Bravos").Points);
        Assert.Equal(0, StandingsCalculator.BuildGroups("single_elimination", teams, rows, NoCards, Standings.DefaultCriteria).Count);
    }
}
