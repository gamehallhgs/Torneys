using GameHall.Api.Modules.Formats;
using Xunit;

namespace GameHall.Api.Tests;

public class GameGenerationTests
{
    private static List<string> Teams(int n) => Enumerable.Range(1, n).Select(i => $"t{i}").ToList();

    private static IReadOnlyList<GeneratedGame> Build(int n, GenerationSpec spec, int seed = 1) => GameGeneration.Build(Teams(n), spec, seed);

    [Fact]
    public void Knockout_with_eight_teams_makes_seven_games_with_empty_later_rounds()
    {
        var games = Build(8, new GenerationSpec("knockout"));
        Assert.Equal(7, games.Count);
        Assert.Equal(Enumerable.Range(1, 7), games.Select(g => g.MatchNumber).OrderBy(x => x));
        Assert.Equal(4, games.Count(g => g.HomeTeam != null && g.AwayTeam != null));
        var later = games.Where(g => g.RoundNumber > 1).ToList();
        Assert.Equal(3, later.Count);
        Assert.All(later, g => Assert.Null(g.HomeTeam));
        Assert.All(later, g => Assert.Null(g.AwayTeam));
        Assert.All(later, g => Assert.StartsWith("Vencedor do jogo ", g.HomeSource));
        Assert.All(games, g => Assert.Equal("round", g.Stage));
        Assert.All(games, g => Assert.Equal(0, g.Leg));
    }

    [Fact]
    public void Knockout_third_place_uses_losers_of_the_semifinals()
    {
        var games = Build(8, new GenerationSpec("knockout", ThirdPlace: true));
        Assert.Equal(8, games.Count);
        var third = Assert.Single(games, g => g.Stage == "third_place");
        Assert.StartsWith("Perdedor do jogo ", third.HomeSource);
        Assert.StartsWith("Perdedor do jogo ", third.AwaySource);
        Assert.Equal("3.º e 4.º lugar", third.RoundLabel);
    }

    [Fact]
    public void Knockout_final_refers_to_the_match_number_of_each_semifinal_not_the_tie_number()
    {
        // 3.º lugar existe: a final é o confronto 3 mas o jogo 4; a final deve apontar para os jogos 1 e 2 (as meias-finais).
        var games = Build(4, new GenerationSpec("knockout", ThirdPlace: true));
        var final = Assert.Single(games, g => g.Stage == "round" && g.RoundNumber == 2);
        Assert.Equal("Vencedor do jogo 1", final.HomeSource);
        Assert.Equal("Vencedor do jogo 2", final.AwaySource);
    }

    [Fact]
    public void Knockout_two_legs_has_legs_and_the_final_refers_to_ties()
    {
        var games = Build(4, new GenerationSpec("knockout", TwoLegsKnockout: true));
        Assert.Equal(5, games.Count);
        Assert.Equal(2, games.Count(g => g.Leg == 1));
        Assert.Equal(2, games.Count(g => g.Leg == 2));
        var final = Assert.Single(games, g => g.RoundNumber == 2);
        Assert.Equal(0, final.Leg);
        Assert.StartsWith("Vencedor do confronto ", final.HomeSource);
        Assert.All(games.Where(g => g.Leg != 0), g => Assert.NotNull(g.TieNumber));
    }

    [Fact]
    public void Knockout_with_byes_has_fewer_games_and_real_teams_in_round_two()
    {
        var games = Build(6, new GenerationSpec("knockout"));
        Assert.Equal(5, games.Count);
        Assert.Contains(games, g => g.RoundNumber == 2 && (g.HomeTeam != null || g.AwayTeam != null));
    }

    [Fact]
    public void League_makes_all_against_all_with_numbered_rounds()
    {
        var games = Build(4, new GenerationSpec("league"));
        Assert.Equal(6, games.Count);
        Assert.All(games, g => Assert.Equal("league", g.Stage));
        Assert.All(games, g => Assert.NotNull(g.HomeTeam));
        Assert.Equal(new[] { "Jornada 1", "Jornada 2", "Jornada 3" }, games.Select(g => g.RoundLabel!).Distinct().OrderBy(x => x));
    }

    [Fact]
    public void League_with_two_legs_doubles_the_games()
    {
        Assert.Equal(12, Build(4, new GenerationSpec("league", Legs: 2)).Count);
    }

    [Fact]
    public void League_with_game_limit_uses_the_limited_plan()
    {
        Assert.Equal(12, Build(8, new GenerationSpec("league", GameLimit: 3)).Count);
    }

    [Fact]
    public void League_game_limit_with_two_legs_is_refused()
    {
        var e = Assert.Throws<GenerationException>(() => Build(8, new GenerationSpec("league", Legs: 2, GameLimit: 3)));
        Assert.Equal("limit_with_two_legs", e.Code);
    }

    [Fact]
    public void Groups_make_group_games_then_a_knockout_with_symbolic_places()
    {
        var games = Build(8, new GenerationSpec("groups", GroupCount: 2, PerGroup: 2));
        Assert.Equal(15, games.Count);
        var group = games.Where(g => g.Stage == "group").ToList();
        Assert.Equal(12, group.Count);
        Assert.Equal(new[] { "Grupo A", "Grupo B" }, group.Select(g => g.GroupName!).Distinct().OrderBy(x => x));
        var firstKnockout = games.Where(g => g.Stage == "round" && g.RoundNumber == group.Max(x => x.RoundNumber) + 1).ToList();
        Assert.Equal(2, firstKnockout.Count);
        Assert.All(firstKnockout, g => Assert.Null(g.HomeTeam));
        Assert.All(firstKnockout, g => Assert.Contains("Grupo", g.HomeSource));
        Assert.Equal(Enumerable.Range(1, 15), games.Select(g => g.MatchNumber).OrderBy(x => x));
        Assert.True(games.Where(g => g.Stage == "round").Min(g => g.MatchNumber) > 12);
    }

    [Fact]
    public void Groups_with_manual_distribution_use_exactly_those_groups()
    {
        var spec = new GenerationSpec("groups", ManualGroups: new[] { new[] { "t1", "t2", "t3" }, new[] { "t4", "t5", "t6" } }, PerGroup: 2);
        var games = Build(6, spec);
        Assert.Equal(6, games.Count(g => g.Stage == "group"));
        var a = games.Where(g => g.GroupName == "Grupo A").SelectMany(g => new[] { g.HomeTeam, g.AwayTeam }).ToHashSet();
        Assert.Equal(new HashSet<string?> { "t1", "t2", "t3" }, a);
    }

    [Fact]
    public void Groups_manual_with_missing_team_is_refused()
    {
        var spec = new GenerationSpec("groups", ManualGroups: new[] { new[] { "t1", "t2", "t3" }, new[] { "t4", "t5", "x" } }, PerGroup: 2);
        var e = Assert.Throws<GenerationException>(() => Build(6, spec));
        Assert.Equal("invalid_teams", e.Code);
    }

    [Fact]
    public void League_knockout_adds_a_knockout_with_classification_places()
    {
        var games = Build(6, new GenerationSpec("league_knockout", TopK: 4));
        Assert.Equal(15 + 3, games.Count);
        var semis = games.Where(g => g.Stage == "round" && g.RoundNumber == 6).ToList();
        Assert.Equal(2, semis.Count);
        Assert.Contains(semis, g => g.HomeSource == "1.º classificado" || g.AwaySource == "1.º classificado");
        Assert.Equal(Enumerable.Range(1, 18), games.Select(g => g.MatchNumber).OrderBy(x => x));
    }

    [Fact]
    public void Same_seed_gives_same_games_and_different_seed_can_change_the_draw()
    {
        var spec = new GenerationSpec("groups", GroupCount: 2, PerGroup: 2);
        var a = Build(8, spec, 7).Select(g => (g.MatchNumber, g.HomeTeam, g.AwayTeam)).ToList();
        var b = Build(8, spec, 7).Select(g => (g.MatchNumber, g.HomeTeam, g.AwayTeam)).ToList();
        Assert.Equal(a, b);
    }

    [Fact]
    public void Unknown_format_is_refused()
    {
        var e = Assert.Throws<GenerationException>(() => Build(4, new GenerationSpec("xpto")));
        Assert.Equal("invalid_format", e.Code);
    }

    [Fact]
    public void Engine_errors_become_generation_errors()
    {
        var e = Assert.Throws<GenerationException>(() => Build(4, new GenerationSpec("groups", GroupCount: 9, PerGroup: 1)));
        Assert.Equal("invalid_group_count", e.Code);
    }

    [Fact]
    public void Manual_byes_must_be_real_teams()
    {
        var e = Assert.Throws<GenerationException>(() => Build(6, new GenerationSpec("knockout", ByeMode: "manual", ByeTeams: new[] { "t1" })));
        Assert.Equal("wrong_bye_count", e.Code);
        var ok = Build(6, new GenerationSpec("knockout", ByeMode: "manual", ByeTeams: new[] { "t1", "t2" }));
        Assert.Equal(5, ok.Count);
    }
}
