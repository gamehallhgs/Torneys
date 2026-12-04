namespace GameHall.Api.Modules.Formats;

public sealed record Standing(string Team, int Played, int Points, int GoalsFor, int GoalsAgainst)
{
    public int GoalDifference => GoalsFor - GoalsAgainst;
}

public sealed record GroupResults(string Name, IReadOnlyList<string> Teams, IReadOnlyList<GameResult> Results);

/// <summary><see cref="Tied"/>: continua tudo igual depois de todos os critérios (o gestor decide à mão).</summary>
public sealed record CrossEntry(string Group, Standing Standing, TableRow Row, bool Tied);

/// <summary>
/// Classificações (14c-2/14d), lógica pura. A tabela de um grupo usa <see cref="Standings"/> (critérios da 14d).
/// Comparação entre grupos de tamanhos diferentes (decisão do Hugo, 2026-11-29): nos grupos maiores ignoram-se os jogos
/// contra a equipa que ficou em último lugar. Os grupos não jogaram entre si, por isso aplicam-se os mesmos critérios.
/// </summary>
public static class GroupRanking
{
    public static IReadOnlyList<Standing> Table(IReadOnlyList<string> teams, IEnumerable<GameResult> results, bool neutral = true) =>
        Standings.Compute(teams, results, neutral)
            .Select(r => new Standing(r.Team, r.Played, r.Points, r.GoalsFor, r.GoalsAgainst))
            .ToList();

    /// <summary>
    /// As equipas que ficaram em <paramref name="position"/> (1 = primeiros) em cada grupo, ordenadas entre si. Nos grupos
    /// maiores que o menor, os números da equipa não contam os jogos contra a última classificada do seu grupo.
    /// </summary>
    public static IReadOnlyList<CrossEntry> Compare(IReadOnlyList<GroupResults> groups, int position, bool neutral = true)
    {
        var smallest = groups.Min(g => g.Teams.Count);
        var entries = new List<(string Group, TableRow Row, bool GroupTied)>();
        foreach (var g in groups)
        {
            if (position < 1 || position > g.Teams.Count)
            {
                continue;
            }

            var full = Standings.Compute(g.Teams, g.Results, neutral);
            var picked = full[position - 1];
            var last = full[^1].Team;
            var results = g.Results;
            // Se a equipa for ela própria a última (posição = tamanho do grupo), não há nada a ignorar.
            if (g.Teams.Count > smallest && picked.Team != last)
            {
                results = g.Results.Where(r => r.Home != last && r.Away != last).ToList();
            }

            var row = Standings.Compute(g.Teams, results, neutral).First(s => s.Team == picked.Team);
            entries.Add((g.Name, row, picked.Tied));
        }

        var sorted = entries
            .OrderBy(e => e, Comparer<(string Group, TableRow Row, bool GroupTied)>.Create((x, y) =>
            {
                var c = Standings.CompareKeys(Standings.Key(x.Row, neutral), Standings.Key(y.Row, neutral));
                return c != 0 ? c : string.CompareOrdinal(x.Group, y.Group);
            }))
            .ToList();

        var result = new List<CrossEntry>();
        for (var i = 0; i < sorted.Count; i++)
        {
            var key = Standings.Key(sorted[i].Row, neutral);
            var tiedWithNeighbour =
                (i > 0 && Standings.Key(sorted[i - 1].Row, neutral).SequenceEqual(key))
                || (i < sorted.Count - 1 && Standings.Key(sorted[i + 1].Row, neutral).SequenceEqual(key));
            var r = sorted[i].Row;
            result.Add(new CrossEntry(
                sorted[i].Group, new Standing(r.Team, r.Played, r.Points, r.GoalsFor, r.GoalsAgainst), r, tiedWithNeighbour || sorted[i].GroupTied));
        }

        return result;
    }
}
