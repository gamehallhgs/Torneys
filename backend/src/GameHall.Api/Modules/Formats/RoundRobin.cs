namespace GameHall.Api.Modules.Formats;

public sealed record LeagueMatch(int Number, string Home, string Away);

/// <summary>Uma jornada. <see cref="Rest"/>: a equipa que descansa (só quando o número de equipas é ímpar).</summary>
public sealed record LeagueRound(int Number, int Leg, IReadOnlyList<LeagueMatch> Matches, string? Rest, IReadOnlyList<string>? Resting = null);

/// <summary><paramref name="GameLimit"/>: jogos por equipa quando há limite (null = todos contra todos).</summary>
public sealed record LeaguePlan(int Teams, int Legs, IReadOnlyList<string> Order, IReadOnlyList<LeagueRound> Rounds, int? GameLimit = null)
{
    public int MatchCount => Rounds.Sum(r => r.Matches.Count);

    public int RoundsPerLeg => Rounds.Count / Legs;
}

public sealed class LeagueException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Liga (14b): todos contra todos para qualquer N, pelo método do círculo (tabelas de Berger). Lógica pura, sem base de dados.
/// Com N ímpar, uma equipa descansa em cada jornada. Ida e volta repete as jornadas trocando os campos.
/// Em cada volta, cada equipa joga em casa e fora um número de vezes que difere no máximo em 1.
/// </summary>
public static class RoundRobin
{
    public const int MinTeams = 2;
    public const int MaxTeams = 64;

    public static LeaguePlan Build(IReadOnlyList<string> teams, int legs, PairingMode order, int seed)
    {
        CheckTeams(teams);

        if (legs is not (1 or 2))
        {
            throw new LeagueException("invalid_legs", "As voltas têm de ser 1 (uma volta) ou 2 (ida e volta).");
        }

        var names = order == PairingMode.Random ? KnockoutBracket.Shuffle(teams, seed) : teams;
        var n = names.Count;
        var size = n % 2 == 0 ? n : n + 1; // com N ímpar entra uma equipa «fantasma»: quem joga com ela descansa
        var m = size - 1;

        var rounds = new List<LeagueRound>();
        var number = 0;
        var matchNumber = 0;
        for (var leg = 1; leg <= legs; leg++)
        {
            for (var r = 0; r < m; r++)
            {
                var pairs = new List<(int Home, int Away)> { r % 2 == 0 ? (r, size - 1) : (size - 1, r) };
                for (var k = 1; k < size / 2; k++)
                {
                    var a = (r + k) % m;
                    var b = (((r - k) % m) + m) % m;
                    pairs.Add(k % 2 == 1 ? (a, b) : (b, a));
                }

                number++;
                var matches = new List<LeagueMatch>();
                string? rest = null;
                foreach (var (home, away) in pairs)
                {
                    if (home >= n || away >= n)
                    {
                        rest = names[home >= n ? away : home];
                        continue;
                    }

                    matchNumber++;
                    // Na 2.ª volta os campos trocam.
                    matches.Add(leg == 1
                        ? new LeagueMatch(matchNumber, names[home], names[away])
                        : new LeagueMatch(matchNumber, names[away], names[home]));
                }

                rounds.Add(new LeagueRound(number, leg, matches, rest));
            }
        }

        return new LeaguePlan(n, legs, names, rounds);
    }

    private static void CheckTeams(IReadOnlyList<string> teams)
    {
        if (teams.Count is < MinTeams or > MaxTeams)
        {
            throw new LeagueException("invalid_team_count", $"A liga precisa de entre {MinTeams} e {MaxTeams} equipas.");
        }

        if (teams.Any(string.IsNullOrWhiteSpace))
        {
            throw new LeagueException("empty_team_name", "Há equipas sem nome.");
        }

        if (teams.Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != teams.Count)
        {
            throw new LeagueException("duplicate_team", "Há equipas com o mesmo nome.");
        }
    }

    /// <summary>
    /// Limites de jogos por equipa que existem para N equipas: cada equipa joga <c>p</c> jogos contra <c>p</c> adversários
    /// diferentes. Só é possível quando p ≤ N−1 e N×p é par (os jogos emparelham as equipas). p = N−1 é a liga completa.
    /// </summary>
    public static IReadOnlyList<int> ValidGameLimits(int teams) =>
        teams < MinTeams ? new List<int>() : Enumerable.Range(1, teams - 1).Where(p => teams * p % 2 == 0).ToList();

    /// <summary>
    /// Liga com limite de jogos (14b-2): cada equipa joga exatamente <paramref name="limit"/> jogos contra adversários diferentes,
    /// uma só volta. Os adversários dependem da ordem das equipas (com sorteio, da semente). Casa/fora: diferença ≤ 1 por equipa.
    /// Número de jornadas: N par, <paramref name="limit"/>; N ímpar, no máximo limit + 1 (com equipas a descansar).
    /// </summary>
    public static LeaguePlan BuildLimited(IReadOnlyList<string> teams, int limit, PairingMode order, int seed)
    {
        CheckTeams(teams);
        var n = teams.Count;
        var valid = ValidGameLimits(n);
        if (!valid.Contains(limit))
        {
            throw new LeagueException(
                "invalid_game_limit",
                $"Com {n} equipas, os limites de jogos por equipa possíveis são: {string.Join(", ", valid)}.");
        }

        if (limit == n - 1)
        {
            var full = Build(teams, 1, order, seed);
            return full with { GameLimit = limit };
        }

        var names = order == PairingMode.Random ? KnockoutBracket.Shuffle(teams, seed) : teams;

        // Grafo regular de grau «limit»: N par, as primeiras «limit» jornadas do método do círculo (emparelhamentos perfeitos);
        // N ímpar (limit par), cada equipa joga com os «limit/2» vizinhos de cada lado num anel, e as jornadas saem de uma
        // coloração de arestas com no máximo limit + 1 cores (Misra-Gries).
        var edges = new List<(int A, int B)>();
        var rounds = new List<int>();
        if (n % 2 == 0)
        {
            var m = n - 1;
            for (var r = 0; r < limit; r++)
            {
                edges.Add((r, n - 1));
                rounds.Add(r);
                for (var k = 1; k < n / 2; k++)
                {
                    edges.Add(((r + k) % m, (((r - k) % m) + m) % m));
                    rounds.Add(r);
                }
            }
        }
        else
        {
            for (var d = 1; d <= limit / 2; d++)
            {
                for (var i = 0; i < n; i++)
                {
                    edges.Add((i, (i + d) % n));
                }
            }

            var colors = ColorEdges(n, edges, limit);
            rounds.AddRange(edges.Select(e => colors[e.A, e.B]));
        }

        var oriented = Orient(n, edges);

        var used = rounds.Distinct().OrderBy(x => x).ToList();
        var result = new List<LeagueRound>();
        var matchNumber = 0;
        for (var ri = 0; ri < used.Count; ri++)
        {
            var playing = new HashSet<int>();
            var matches = new List<LeagueMatch>();
            for (var i = 0; i < edges.Count; i++)
            {
                if (rounds[i] != used[ri])
                {
                    continue;
                }

                matchNumber++;
                matches.Add(new LeagueMatch(matchNumber, names[oriented[i].From], names[oriented[i].To]));
                playing.Add(edges[i].A);
                playing.Add(edges[i].B);
            }

            var resting = Enumerable.Range(0, n).Where(t => !playing.Contains(t)).Select(t => names[t]).ToList();
            result.Add(new LeagueRound(ri + 1, 1, matches, null, resting));
        }

        return new LeaguePlan(n, 1, names, result, limit);
    }

    /// <summary>Orienta cada aresta (casa → fora) de modo que cada equipa tenha jogos em casa e fora quase iguais (diferença ≤ 1).</summary>
    private static List<(int From, int To)> Orient(int n, IReadOnlyList<(int A, int B)> edges)
    {
        // Vértice extra (n) ligado aos de grau ímpar: todos os graus ficam pares, e percorrer as arestas em trilhos fechados
        // dá tantas arestas a sair como a entrar em cada vértice.
        var all = new List<(int A, int B)>(edges);
        var degree = new int[n];
        foreach (var (a, b) in edges)
        {
            degree[a]++;
            degree[b]++;
        }

        for (var v = 0; v < n; v++)
        {
            if (degree[v] % 2 == 1)
            {
                all.Add((v, n));
            }
        }

        var adjacent = new List<int>[n + 1];
        for (var v = 0; v <= n; v++)
        {
            adjacent[v] = [];
        }

        for (var i = 0; i < all.Count; i++)
        {
            adjacent[all[i].A].Add(i);
            adjacent[all[i].B].Add(i);
        }

        var done = new bool[all.Count];
        var pointer = new int[n + 1];
        var oriented = new (int From, int To)[all.Count];

        int NextUnused(int vertex)
        {
            while (pointer[vertex] < adjacent[vertex].Count && done[adjacent[vertex][pointer[vertex]]])
            {
                pointer[vertex]++;
            }

            return pointer[vertex] < adjacent[vertex].Count ? adjacent[vertex][pointer[vertex]] : -1;
        }

        for (var start = 0; start <= n; start++)
        {
            while (NextUnused(start) != -1)
            {
                var current = start;
                int id;
                while ((id = NextUnused(current)) != -1)
                {
                    done[id] = true;
                    var other = all[id].A == current ? all[id].B : all[id].A;
                    oriented[id] = (current, other);
                    current = other;
                }
            }
        }

        return oriented.Take(edges.Count).ToList();
    }

    /// <summary>Coloração de arestas com no máximo <c>delta + 1</c> cores (Misra-Gries). Devolve a cor de cada par (u, v).</summary>
    private static int[,] ColorEdges(int n, IReadOnlyList<(int A, int B)> edges, int delta)
    {
        var maxColors = delta + 1;
        var at = new int[n, maxColors]; // at[u, cor] = vizinho (ou -1)
        var color = new int[n, n]; // color[u, v] = cor da aresta (ou -1)
        for (var u = 0; u < n; u++)
        {
            for (var k = 0; k < maxColors; k++)
            {
                at[u, k] = -1;
            }

            for (var v = 0; v < n; v++)
            {
                color[u, v] = -1;
            }
        }

        void Set(int x, int y, int k)
        {
            at[x, k] = y;
            at[y, k] = x;
            color[x, y] = k;
            color[y, x] = k;
        }

        void Unset(int x, int y)
        {
            var k = color[x, y];
            at[x, k] = -1;
            at[y, k] = -1;
            color[x, y] = -1;
            color[y, x] = -1;
        }

        int FreeColor(int x)
        {
            for (var k = 0; k < maxColors; k++)
            {
                if (at[x, k] == -1)
                {
                    return k;
                }
            }

            throw new InvalidOperationException("Sem cor livre.");
        }

        foreach (var (u, v) in edges)
        {
            // Leque (fan) de u a começar em v.
            var fan = new List<int> { v };
            var inFan = new HashSet<int> { v };
            while (true)
            {
                var last = fan[^1];
                var next = -1;
                for (var k = 0; k < maxColors; k++)
                {
                    if (at[last, k] != -1)
                    {
                        continue;
                    }

                    var x = at[u, k];
                    if (x != -1 && !inFan.Contains(x))
                    {
                        next = x;
                        break;
                    }
                }

                if (next == -1)
                {
                    break;
                }

                fan.Add(next);
                inFan.Add(next);
            }

            var c = FreeColor(u);
            var d = FreeColor(fan[^1]);

            // Inverte o caminho c/d que sai de u.
            if (at[u, d] != -1)
            {
                var path = new List<int> { u };
                var current = u;
                var wanted = d;
                while (at[current, wanted] != -1)
                {
                    var nx = at[current, wanted];
                    path.Add(nx);
                    current = nx;
                    wanted = wanted == d ? c : d;
                }

                var old = new List<(int X, int Y, int K)>();
                for (var i = 0; i < path.Count - 1; i++)
                {
                    old.Add((path[i], path[i + 1], color[path[i], path[i + 1]]));
                }

                foreach (var (x, y, _) in old)
                {
                    Unset(x, y);
                }

                foreach (var (x, y, k) in old)
                {
                    Set(x, y, k == d ? c : d);
                }
            }

            var w = -1;
            for (var j = 0; j < fan.Count; j++)
            {
                if (at[fan[j], d] == -1)
                {
                    w = j;
                    break;
                }

                if (j + 1 < fan.Count)
                {
                    var nextColor = color[u, fan[j + 1]];
                    if (nextColor == -1 || at[fan[j], nextColor] != -1)
                    {
                        break;
                    }
                }
            }

            if (w == -1)
            {
                throw new InvalidOperationException("Coloração de arestas falhou.");
            }

            for (var i = 0; i < w; i++)
            {
                var moved = color[u, fan[i + 1]];
                Unset(u, fan[i + 1]);
                Set(u, fan[i], moved);
            }

            Set(u, fan[w], d);
        }

        return color;
    }
}
