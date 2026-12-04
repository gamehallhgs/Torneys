using GameHall.Api.Modules.Formats;

namespace GameHall.Api.Modules.Games;

public sealed record StandingTeam(Guid Id, string Name, string ColorHex);

/// <summary>Resultado de um jogo terminado.</summary>
public sealed record StandingGame(Guid HomeId, Guid AwayId, int HomeGoals, int AwayGoals);

/// <summary>
/// Classificação de uma liga ou de um grupo (14i-2): usa o motor <see cref="Standings"/> (14d) com a ordem de critérios do torneio
/// (por defeito, a ordem fixa da 14d; o gestor pode personalizá-la) e o interruptor «campo neutro».
/// Vitória 3 pontos, empate 1, derrota 0. Fair play: amarelo 1, vermelho 3 (menos é melhor).
/// Sem confronto direto e sem sorteio: se continuar tudo igual, as equipas ficam com <see cref="StandingRowDto.Tied"/> = true
/// (o gestor decide) e mostram-se por ordem alfabética.
/// </summary>
public static class StandingsCalculator
{
    public const int RedCardFairPlayPoints = Standings.RedPoints;

    public static IReadOnlyList<StandingRowDto> Compute(
        IReadOnlyList<StandingTeam> teams,
        IReadOnlyList<StandingGame> games,
        IReadOnlyDictionary<Guid, (int Yellow, int Red)> cards,
        IReadOnlyList<string> tiebreakers,
        bool neutral = true,
        IReadOnlyList<IReadOnlyList<Guid>>? decisions = null)
    {
        var byId = teams.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        var ids = byId.Keys.Select(k => k.ToString()).ToList();
        var results = games
            .Where(g => g.HomeId != g.AwayId && byId.ContainsKey(g.HomeId) && byId.ContainsKey(g.AwayId))
            .Select(g => new GameResult(g.HomeId.ToString(), g.AwayId.ToString(), g.HomeGoals, g.AwayGoals))
            .ToList();
        var fairPlay = cards
            .Where(c => byId.ContainsKey(c.Key))
            .ToDictionary(c => c.Key.ToString(), c => (c.Value.Yellow * Standings.YellowPoints) + (c.Value.Red * Standings.RedPoints));

        var rows = Standings.Compute(ids, results, neutral, tiebreakers, fairPlay);

        // Entre equipas com o mesmo lugar (empate total) ordena-se por nome, sem acentos.
        var ordered = rows
            .Select(r => (Row: r, Team: byId[Guid.Parse(r.Team)]))
            .OrderBy(x => x.Row.Rank)
            .ThenBy(x => SortKey(x.Team.Name), StringComparer.Ordinal)
            .ToList();

        // Empate total: as equipas com o mesmo lugar formam um conjunto. Se o gestor decidiu exatamente esse conjunto, vale a ordem dele.
        var final = new List<(TableRow Row, StandingTeam Team, int? TieGroup, bool Tied, bool Decided)>();
        var nextTie = 0;
        foreach (var rankGroup in ordered.GroupBy(x => x.Row.Rank))
        {
            var members = rankGroup.ToList();
            if (members.Count == 1)
            {
                final.Add((members[0].Row, members[0].Team, null, members[0].Row.Tied, false));
                continue;
            }

            var set = members.Select(m => m.Team.Id).ToHashSet();
            var decision = decisions?.FirstOrDefault(d => d.Count == set.Count && set.SetEquals(d));
            if (decision is not null)
            {
                foreach (var m in members.OrderBy(m => decision.ToList().IndexOf(m.Team.Id)))
                {
                    final.Add((m.Row, m.Team, null, false, true));
                }

                continue;
            }

            var tieGroup = nextTie++;
            foreach (var m in members)
            {
                final.Add((m.Row, m.Team, tieGroup, true, false));
            }
        }

        return final
            .Select((x, i) =>
            {
                cards.TryGetValue(x.Team.Id, out var c);
                return new StandingRowDto(
                    i + 1, x.Team.Id, x.Team.Name, x.Team.ColorHex, x.Row.Played, x.Row.Won, x.Row.Drawn, x.Row.Lost,
                    x.Row.GoalsFor, x.Row.GoalsAgainst, x.Row.GoalDifference, x.Row.Points, c.Yellow, c.Red, x.Tied, x.TieGroup, x.Decided);
            })
            .ToList();
    }

    /// <summary>Nome sem acentos e em minúsculas, para ordenar "Águias" junto do A (e não depois do Z).</summary>
    internal static string SortKey(string name)
    {
        var decomposed = name.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Monta os grupos a partir dos jogos: liga (e liga + eliminatórias) = um só grupo (sem nome) com todas as equipas;
    /// fase de grupos = um grupo por nome; outros formatos não têm tabela.
    /// Só contam jogos terminados com golos registados (os anulados não contam).
    /// </summary>
    public static IReadOnlyList<StandingsGroupDto> BuildGroups(
        string format,
        IReadOnlyList<StandingTeam> allTeams,
        IReadOnlyList<StandingsGameRow> games,
        IReadOnlyDictionary<Guid, (int Yellow, int Red)> cards,
        IReadOnlyList<string> tiebreakers,
        bool neutral = true,
        IReadOnlyList<TieDecisionRow>? decisions = null)
    {
        static StandingGame? Result(StandingsGameRow g) =>
            g is { Status: "finished", HomeTeamId: { } h, AwayTeamId: { } a, HomeGoals: { } hg, AwayGoals: { } ag }
                ? new StandingGame(h, a, hg, ag)
                : null;

        if (format is "league" or "league_knockout")
        {
            var results = games.Select(Result).OfType<StandingGame>().ToList();
            return [new StandingsGroupDto(
                null, Compute(allTeams, results, cards, tiebreakers, neutral, DecisionsOf(decisions, TieDecisions.TableScope(null))), IsComplete(games))];
        }

        if (format != "groups_knockout")
        {
            return [];
        }

        var teamsById = allTeams.ToDictionary(t => t.Id);
        var groups = new List<StandingsGroupDto>();
        foreach (var byGroup in games.Where(g => g.GroupName is not null)
                     .GroupBy(g => g.GroupName!)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var ids = byGroup
                .SelectMany(g => new[] { g.HomeTeamId, g.AwayTeamId })
                .OfType<Guid>()
                .Distinct();
            var teams = ids.Where(teamsById.ContainsKey).Select(id => teamsById[id]).ToList();
            var results = byGroup.Select(Result).OfType<StandingGame>().ToList();
            groups.Add(new StandingsGroupDto(
                byGroup.Key,
                Compute(teams, results, cards, tiebreakers, neutral, DecisionsOf(decisions, TieDecisions.TableScope(byGroup.Key))),
                IsComplete(byGroup)));
        }

        return groups;
    }

    private static IReadOnlyList<IReadOnlyList<Guid>>? DecisionsOf(IReadOnlyList<TieDecisionRow>? all, string scope) =>
        all?.Where(d => d.Scope == scope).Select(d => d.TeamIds).ToList();

    /// <summary>Todos os jogos terminaram (ou foram anulados) e pelo menos um foi jogado.</summary>
    private static bool IsComplete(IEnumerable<StandingsGameRow> games)
    {
        var list = games.ToList();
        return list.Any(g => g.Status == "finished") && list.All(g => g.Status is "finished" or "cancelled");
    }

    /// <summary>
    /// Tabela dos melhores N-ésimos classificados (ex.: melhores 3.os): um por grupo, comparados com os mesmos critérios.
    /// Nos grupos maiores que o menor, não contam os jogos contra a última classificada do grupo (decisão do Hugo, 2026-11-29).
    /// Só existe em «grupos + eliminatória» com vagas extra; <paramref name="groups"/> são as tabelas já com as decisões dos grupos.
    /// </summary>
    public static BestStandingsDto? BuildBest(
        string format,
        IReadOnlyList<StandingsGroupDto> groups,
        IReadOnlyList<StandingsGameRow> games,
        IReadOnlyDictionary<Guid, (int Yellow, int Red)> cards,
        IReadOnlyList<string> tiebreakers,
        bool neutral,
        int perGroup,
        int extraBest,
        IReadOnlyList<TieDecisionRow>? decisions = null)
    {
        if (format != "groups_knockout" || perGroup < 1 || extraBest < 1 || groups.Count < 2)
        {
            return null;
        }

        var position = perGroup + 1;
        var smallest = groups.Min(g => g.Rows.Count);
        var fair = cards.ToDictionary(
            c => c.Key.ToString(), c => (c.Value.Yellow * Standings.YellowPoints) + (c.Value.Red * Standings.RedPoints));
        var entries = new List<(string Group, StandingRowDto Source, TableRow Row)>();
        foreach (var g in groups)
        {
            if (g.Rows.Count < position)
            {
                continue;
            }

            var picked = g.Rows[position - 1];
            var last = g.Rows[^1].TeamId;
            var ignoreLast = g.Rows.Count > smallest && picked.TeamId != last;
            var ids = g.Rows.Select(r => r.TeamId.ToString()).ToList();
            var results = games
                .Where(x => x.GroupName == g.Name && x.Status == "finished"
                    && x.HomeTeamId is not null && x.AwayTeamId is not null && x.HomeGoals is not null && x.AwayGoals is not null)
                .Where(x => !ignoreLast || (x.HomeTeamId != last && x.AwayTeamId != last))
                .Select(x => new GameResult(x.HomeTeamId!.Value.ToString(), x.AwayTeamId!.Value.ToString(), x.HomeGoals!.Value, x.AwayGoals!.Value))
                .ToList();
            var row = Standings.Compute(ids, results, neutral, tiebreakers, fair).First(r => r.Team == picked.TeamId.ToString());
            entries.Add((g.Name ?? "", picked, row));
        }

        var sorted = entries
            .OrderBy(e => e, Comparer<(string Group, StandingRowDto Source, TableRow Row)>.Create((x, y) =>
            {
                var c = Standings.CompareKeys(Standings.Key(x.Row, neutral, tiebreakers), Standings.Key(y.Row, neutral, tiebreakers));
                return c != 0 ? c : string.CompareOrdinal(x.Group, y.Group);
            }))
            .ToList();

        var scopeDecisions = DecisionsOf(decisions, TieDecisions.BestScope);
        var final = new List<(string Group, StandingRowDto Source, TableRow Row, int? TieGroup, bool Tied, bool Decided)>();
        var nextTie = 0;
        var i = 0;
        while (i < sorted.Count)
        {
            var key = Standings.Key(sorted[i].Row, neutral, tiebreakers);
            var j = i + 1;
            while (j < sorted.Count && Standings.Key(sorted[j].Row, neutral, tiebreakers).SequenceEqual(key))
            {
                j++;
            }

            var run = sorted.GetRange(i, j - i);
            if (run.Count == 1)
            {
                final.Add((run[0].Group, run[0].Source, run[0].Row, null, run[0].Source.Tied, false));
            }
            else
            {
                var set = run.Select(r => r.Source.TeamId).ToHashSet();
                var decision = scopeDecisions?.FirstOrDefault(d => d.Count == set.Count && set.SetEquals(d));
                if (decision is not null)
                {
                    foreach (var r in run.OrderBy(r => decision.ToList().IndexOf(r.Source.TeamId)))
                    {
                        final.Add((r.Group, r.Source, r.Row, null, r.Source.Tied, true));
                    }
                }
                else
                {
                    var tg = nextTie++;
                    foreach (var r in run)
                    {
                        final.Add((r.Group, r.Source, r.Row, tg, true, false));
                    }
                }
            }

            i = j;
        }

        var rows = final
            .Select((x, n) => new BestRowDto(
                n + 1, x.Group, x.Source.TeamId, x.Source.Name, x.Source.ColorHex, x.Row.Played, x.Row.Won, x.Row.Drawn, x.Row.Lost,
                x.Row.GoalsFor, x.Row.GoalsAgainst, x.Row.GoalDifference, x.Row.Points, n < extraBest, x.Tied, x.TieGroup, x.Decided))
            .ToList();
        return new BestStandingsDto(position, extraBest, groups.All(g => g.Complete), rows);
    }
}
