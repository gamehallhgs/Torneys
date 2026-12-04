namespace GameHall.Api.Modules.Formats;

/// <summary>Um jogo já jogado. Cartões opcionais (fair play): amarelos e vermelhos de cada equipa.</summary>
public sealed record GameResult(
    string Home, string Away, int HomeGoals, int AwayGoals, int HomeYellow = 0, int HomeRed = 0, int AwayYellow = 0, int AwayRed = 0);

/// <summary>
/// Uma linha da classificação. <see cref="Rank"/> é partilhado por equipas empatadas em todos os critérios
/// (<see cref="Tied"/> = true: o gestor decide à mão; a ordem mostrada entre elas é só alfabética).
/// </summary>
public sealed record TableRow(
    string Team, int Played, int Won, int Drawn, int Lost, int Points, int GoalsFor, int GoalsAgainst, int AwayGoalsFor, int AwayWins,
    int OpponentPoints, int OpponentGoalDifference, int OpponentGoalsFor, int FairPlay, int Position, int Rank, bool Tied)
{
    public int GoalDifference => GoalsFor - GoalsAgainst;
}

/// <summary>
/// Classificação de liga/grupo (14d), lógica pura. Critérios por esta ordem (decisão do Hugo, 2026-11-30):
/// pontos (3/1/0), diferença de golos, golos marcados, golos marcados fora de casa, vitórias, vitórias fora de casa,
/// desempenho dos adversários enfrentados (pontos, depois diferença de golos, depois golos marcados deles) e fair play
/// (amarelo 1, vermelho 3; menos é melhor). Sem confronto direto e sem sorteio: se continuar tudo igual, as equipas partilham o
/// <see cref="TableRow.Rank"/> e o gestor decide. Com campo neutro (<c>neutral</c>) os critérios «fora de casa» não se aplicam.
/// </summary>
public static class Standings
{
    public const int YellowPoints = 1;
    public const int RedPoints = 3;

    /// <summary>Catálogo e ordem por defeito dos critérios de desempate (14i-2). «Pontos» é sempre o primeiro.</summary>
    public static readonly IReadOnlyList<string> DefaultCriteria = new[]
    {
        "points", "goal_difference", "goals_for", "away_goals_for", "wins", "away_wins", "opponents", "fair_play",
    };

    /// <summary>Só critérios do catálogo, sem repetições e com os pontos à frente; vazio/nulo = ordem por defeito.</summary>
    public static IReadOnlyList<string> NormalizeCriteria(IReadOnlyList<string>? criteria)
    {
        var list = (criteria is { Count: > 0 } ? criteria : DefaultCriteria).Where(DefaultCriteria.Contains).Distinct().ToList();
        list.Remove("points");
        list.Insert(0, "points");
        return list;
    }

    public static IReadOnlyList<string> CriteriaLabels(bool neutral)
    {
        var list = new List<string> { "Pontos", "Diferença de golos", "Golos marcados" };
        if (!neutral)
        {
            list.Add("Golos marcados fora de casa");
        }

        list.Add("Vitórias");
        if (!neutral)
        {
            list.Add("Vitórias fora de casa");
        }

        list.Add("Desempenho dos adversários enfrentados (pontos, diferença de golos, golos marcados)");
        list.Add("Fair play");
        return list;
    }

    private sealed class Acc
    {
        public int Played, Won, Drawn, Lost, Points, GoalsFor, GoalsAgainst, AwayGoalsFor, AwayWins, Fair;
        public readonly List<string> Opponents = new();
    }

    public static IReadOnlyList<TableRow> Compute(
        IReadOnlyList<string> teams, IEnumerable<GameResult> results, bool neutral = true,
        IReadOnlyList<string>? criteria = null, IReadOnlyDictionary<string, int>? fairPlay = null)
    {
        var acc = teams.ToDictionary(t => t, _ => new Acc(), StringComparer.Ordinal);
        foreach (var r in results)
        {
            if (!acc.TryGetValue(r.Home, out var h) || !acc.TryGetValue(r.Away, out var a))
            {
                throw new ArgumentException($"Jogo com equipa desconhecida: {r.Home} – {r.Away}.");
            }

            if (r.Home == r.Away)
            {
                throw new ArgumentException($"Uma equipa não joga contra si própria: {r.Home}.");
            }

            if (r.HomeGoals < 0 || r.AwayGoals < 0 || r.HomeYellow < 0 || r.HomeRed < 0 || r.AwayYellow < 0 || r.AwayRed < 0)
            {
                throw new ArgumentException("Golos e cartões não podem ser negativos.");
            }

            h.Played++;
            a.Played++;
            h.GoalsFor += r.HomeGoals;
            h.GoalsAgainst += r.AwayGoals;
            a.GoalsFor += r.AwayGoals;
            a.GoalsAgainst += r.HomeGoals;
            a.AwayGoalsFor += r.AwayGoals;
            h.Fair += (r.HomeYellow * YellowPoints) + (r.HomeRed * RedPoints);
            a.Fair += (r.AwayYellow * YellowPoints) + (r.AwayRed * RedPoints);
            h.Opponents.Add(r.Away);
            a.Opponents.Add(r.Home);
            if (r.HomeGoals > r.AwayGoals)
            {
                h.Won++;
                h.Points += 3;
                a.Lost++;
            }
            else if (r.HomeGoals < r.AwayGoals)
            {
                a.Won++;
                a.AwayWins++;
                a.Points += 3;
                h.Lost++;
            }
            else
            {
                h.Drawn++;
                a.Drawn++;
                h.Points++;
                a.Points++;
            }
        }

        if (fairPlay is not null)
        {
            foreach (var (team, value) in fairPlay)
            {
                if (acc.TryGetValue(team, out var x))
                {
                    x.Fair = value;
                }
            }
        }

        var rows = new List<TableRow>();
        foreach (var (team, x) in acc)
        {
            var oppPoints = 0;
            var oppGd = 0;
            var oppGf = 0;
            foreach (var o in x.Opponents)
            {
                var y = acc[o];
                oppPoints += y.Points;
                oppGd += y.GoalsFor - y.GoalsAgainst;
                oppGf += y.GoalsFor;
            }

            rows.Add(new TableRow(
                team, x.Played, x.Won, x.Drawn, x.Lost, x.Points, x.GoalsFor, x.GoalsAgainst, x.AwayGoalsFor, x.AwayWins,
                oppPoints, oppGd, oppGf, x.Fair, 0, 0, false));
        }

        var sorted = rows.OrderBy(r => r, new RowComparer(neutral, criteria)).ToList();
        var result = new List<TableRow>();
        var rank = 0;
        for (var i = 0; i < sorted.Count; i++)
        {
            if (i == 0 || !Key(sorted[i], neutral, criteria).SequenceEqual(Key(sorted[i - 1], neutral, criteria)))
            {
                rank = i + 1;
            }

            result.Add(sorted[i] with { Position = i + 1, Rank = rank });
        }

        return result
            .Select(r => r with { Tied = result.Count(o => o.Rank == r.Rank) > 1 })
            .ToList();
    }

    /// <summary>Valores comparados, do mais importante para o menos (maior é melhor; no fair play, o sinal está trocado).</summary>
    public static int[] Key(TableRow r, bool neutral, IReadOnlyList<string>? criteria = null)
    {
        var keys = new List<int>();
        foreach (var c in NormalizeCriteria(criteria))
        {
            switch (c)
            {
                case "points":
                    keys.Add(r.Points);
                    break;
                case "goal_difference":
                    keys.Add(r.GoalDifference);
                    break;
                case "goals_for":
                    keys.Add(r.GoalsFor);
                    break;
                case "away_goals_for":
                    keys.Add(neutral ? 0 : r.AwayGoalsFor);
                    break;
                case "wins":
                    keys.Add(r.Won);
                    break;
                case "away_wins":
                    keys.Add(neutral ? 0 : r.AwayWins);
                    break;
                case "opponents":
                    keys.Add(r.OpponentPoints);
                    keys.Add(r.OpponentGoalDifference);
                    keys.Add(r.OpponentGoalsFor);
                    break;
                case "fair_play":
                    keys.Add(-r.FairPlay);
                    break;
            }
        }

        return keys.ToArray();
    }

    public static int CompareKeys(int[] a, int[] b)
    {
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return b[i].CompareTo(a[i]); // maior primeiro
            }
        }

        return 0;
    }

    private sealed class RowComparer(bool neutral, IReadOnlyList<string>? criteria) : IComparer<TableRow>
    {
        public int Compare(TableRow? x, TableRow? y)
        {
            var c = CompareKeys(Key(x!, neutral, criteria), Key(y!, neutral, criteria));
            return c != 0 ? c : string.CompareOrdinal(x!.Team, y!.Team);
        }
    }
}
