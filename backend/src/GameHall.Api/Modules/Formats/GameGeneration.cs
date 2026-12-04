namespace GameHall.Api.Modules.Formats;

/// <summary>
/// Um jogo a gravar (14f-2). <see cref="HomeTeam"/>/<see cref="AwayTeam"/> = id da equipa, ou null enquanto não se sabe;
/// nesse caso <see cref="HomeSource"/>/<see cref="AwaySource"/> diz de onde vem («1.º Grupo A», «Vencedor do jogo 5»).
/// </summary>
public sealed record GeneratedGame(
    int MatchNumber, string Stage, string? GroupName, int RoundNumber, string RoundLabel,
    string? HomeTeam, string? AwayTeam, string? HomeSource, string? AwaySource, int Leg, int? TieNumber);

/// <summary>A escolha do gestor para gerar os jogos. Campos que não se aplicam ao formato são ignorados.</summary>
public sealed record GenerationSpec(
    string Format, int? GroupCount = null, string[][]? ManualGroups = null, int? Legs = null, int? GameLimit = null,
    int? PerGroup = null, int? ExtraBest = null, int? TopK = null, bool ThirdPlace = false, bool TwoLegsKnockout = false,
    string ByeMode = "registration", string[]? ByeTeams = null, string Hosting = "manual", int[]? SwapTies = null,
    string Pairing = "registration", int? Seed = null);

public sealed class GenerationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Transforma o plano de um formato (eliminatória, liga, grupos + eliminatória, liga + eliminatória) na lista de jogos a gravar.
/// Lógica pura, sem base de dados. A eliminatória inteira é gerada de uma vez, incluindo jogos ainda sem equipas.
/// </summary>
public static class GameGeneration
{
    public static readonly string[] Formats = ["knockout", "league", "groups", "league_knockout"];

    public static IReadOnlyList<GeneratedGame> FromLeague(LeaguePlan plan, string stage, string? groupName, int matchOffset, int roundOffset) =>
        plan.Rounds.SelectMany(r => r.Matches.Select(m => new GeneratedGame(
            m.Number + matchOffset, stage, groupName, r.Number + roundOffset, $"Jornada {r.Number}",
            m.Home, m.Away, null, null, 0, null))).ToList();

    /// <param name="real">Os ids das equipas verdadeiras; qualquer outro texto num lugar é um lugar simbólico («1.º Grupo A»).</param>
    public static IReadOnlyList<GeneratedGame> FromKnockout(KnockoutPlan plan, ISet<string> real, int matchOffset, int roundOffset)
    {
        var lastOfTie = new Dictionary<int, int>();
        foreach (var m in plan.Rounds.SelectMany(r => r.Matches))
        {
            lastOfTie[m.Tie] = m.Number + matchOffset;
        }

        (string? Team, string? Source) Side(BracketSlot s)
        {
            switch (s.Kind)
            {
                case SlotKind.Team:
                    return s.Team is { } t && real.Contains(t) ? (t, null) : (null, s.Team);
                case SlotKind.Winner:
                case SlotKind.Loser:
                    var word = s.Kind == SlotKind.Winner ? "Vencedor" : "Perdedor";
                    var tie = s.Match ?? 0;
                    return (null, plan.TwoLegs && IsTwoLegTie(plan, tie)
                        ? $"{word} do confronto {tie}"
                        : $"{word} do jogo {lastOfTie[tie]}");
                default:
                    return (null, null);
            }
        }

        var games = new List<GeneratedGame>();
        foreach (var r in plan.Rounds)
        {
            foreach (var m in r.Matches)
            {
                var (home, homeSource) = Side(m.Home);
                var (away, awaySource) = Side(m.Away);
                games.Add(new GeneratedGame(
                    m.Number + matchOffset, m.ThirdPlace ? "third_place" : "round", null, r.Number + roundOffset,
                    m.ThirdPlace ? "3.º e 4.º lugar" : r.Label, home, away, homeSource, awaySource, m.Leg, m.Tie));
            }
        }

        return games;
    }

    private static bool IsTwoLegTie(KnockoutPlan plan, int tie) =>
        plan.Rounds.SelectMany(r => r.Matches).Count(m => m.Tie == tie) > 1;

    /// <summary>Constrói todos os jogos. <paramref name="teams"/> = ids das equipas confirmadas, pela ordem de inscrição.</summary>
    public static IReadOnlyList<GeneratedGame> Build(IReadOnlyList<string> teams, GenerationSpec spec, int seed)
    {
        try
        {
            var real = teams.ToHashSet(StringComparer.Ordinal);
            var pairing = spec.Pairing == "random" ? PairingMode.Random : PairingMode.Registration;
            var hosting = spec.Hosting == "draw" ? LegHosting.Draw : LegHosting.Manual;
            switch (spec.Format)
            {
                case "knockout":
                {
                    var mode = spec.ByeMode switch { "random" => ByeMode.Random, "manual" => ByeMode.Manual, _ => ByeMode.Registration };
                    var byes = KnockoutBracket.PickByes(teams, mode, spec.ByeTeams, seed);
                    var plan = KnockoutBracket.Build(teams, byes, spec.ThirdPlace, pairing, seed, spec.TwoLegsKnockout, hosting, spec.SwapTies);
                    return FromKnockout(plan, real, 0, 0);
                }

                case "league":
                    return FromLeague(LeaguePlanFor(teams, spec, pairing, seed), "league", null, 0, 0);

                case "league_knockout":
                {
                    var league = LeaguePlanFor(teams, spec, pairing, seed);
                    var adv = LeagueAdvance.Plan(
                        teams.Count, spec.TopK ?? 0, AdvanceMode(spec.ByeMode), spec.ByeTeams, spec.ThirdPlace, spec.TwoLegsKnockout, hosting, seed);
                    var games = FromLeague(league, "league", null, 0, 0).ToList();
                    var rounds = league.Rounds.Count == 0 ? 0 : league.Rounds.Max(r => r.Number);
                    games.AddRange(FromKnockout(adv.Bracket, real, league.MatchCount, rounds));
                    return games;
                }

                case "groups":
                {
                    var legs = spec.Legs ?? 1;
                    if (spec.ManualGroups is { Length: > 0 }
                        && !spec.ManualGroups.SelectMany(g => g).OrderBy(t => t, StringComparer.Ordinal)
                            .SequenceEqual(teams.OrderBy(t => t, StringComparer.Ordinal), StringComparer.Ordinal))
                    {
                        throw new GenerationException("invalid_teams", "Os grupos têm de conter exatamente as equipas confirmadas, cada uma uma só vez.");
                    }

                    var stage = spec.ManualGroups is { Length: > 0 }
                        ? GroupStage.Manual(spec.ManualGroups.Select(g => (IReadOnlyList<string>)g.ToList()).ToList(), legs)
                        : GroupStage.Draw(teams, spec.GroupCount ?? 0, legs, seed);
                    var sizes = stage.Groups.Select(g => g.Teams.Count).ToList();
                    var adv = GroupAdvance.Plan(
                        sizes, spec.PerGroup ?? 0, spec.ExtraBest ?? 0, AdvanceMode(spec.ByeMode), spec.ByeTeams,
                        spec.ThirdPlace, spec.TwoLegsKnockout, hosting, seed);
                    var games = new List<GeneratedGame>();
                    var rounds = 0;
                    foreach (var g in stage.Groups)
                    {
                        // Os jogos dos grupos já vêm numerados de seguida (A, depois B…): não somar deslocamento.
                        games.AddRange(FromLeague(g.League, "group", g.Name, 0, 0));
                        rounds = Math.Max(rounds, g.League.Rounds.Count == 0 ? 0 : g.League.Rounds.Max(r => r.Number));
                    }

                    games.AddRange(FromKnockout(adv.Bracket, real, stage.MatchCount, rounds));
                    return games;
                }

                default:
                    throw new GenerationException("invalid_format", "Formato desconhecido.");
            }
        }
        catch (KnockoutException e)
        {
            throw new GenerationException(e.Code, e.Message);
        }
        catch (LeagueException e)
        {
            throw new GenerationException(e.Code, e.Message);
        }
        catch (GroupException e)
        {
            throw new GenerationException(e.Code, e.Message);
        }
        catch (AdvanceException e)
        {
            throw new GenerationException(e.Code, e.Message);
        }
    }

    private static AdvanceByeMode AdvanceMode(string mode) =>
        mode switch { "random" => AdvanceByeMode.Random, "manual" => AdvanceByeMode.Manual, _ => AdvanceByeMode.BestWinners };

    private static LeaguePlan LeaguePlanFor(IReadOnlyList<string> teams, GenerationSpec spec, PairingMode pairing, int seed)
    {
        if (spec.GameLimit is { } limit)
        {
            if ((spec.Legs ?? 1) != 1)
            {
                throw new GenerationException("limit_with_two_legs", "O limite de jogos por equipa não se combina com ida e volta.");
            }

            return RoundRobin.BuildLimited(teams, limit, pairing, seed);
        }

        return RoundRobin.Build(teams, spec.Legs ?? 1, pairing, seed);
    }
}
