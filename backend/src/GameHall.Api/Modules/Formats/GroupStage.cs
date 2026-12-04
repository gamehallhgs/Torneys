namespace GameHall.Api.Modules.Formats;

/// <summary>Um grupo: as equipas pela ordem do sorteio (ou da escolha manual) e o seu calendário todos contra todos.</summary>
public sealed record GroupPlan(string Name, IReadOnlyList<string> Teams, LeaguePlan League);

public sealed record GroupStagePlan(int Teams, int Legs, IReadOnlyList<GroupPlan> Groups)
{
    public int MatchCount => Groups.Sum(g => g.League.MatchCount);
}

public sealed class GroupException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Fase de grupos (14c-1): distribui N equipas por G grupos (tamanhos a diferir no máximo em 1) e gera o calendário de cada grupo
/// (todos contra todos, 1 ou 2 voltas). Lógica pura, sem base de dados. Distribuição: sorteio com semente ou manual.
/// </summary>
public static class GroupStage
{
    public const int MinTeams = 2;
    public const int MaxTeams = 64;
    public const int MaxGroups = 26;

    /// <summary>Tamanhos dos grupos: os primeiros (N mod G) ficam com mais uma equipa.</summary>
    public static IReadOnlyList<int> Sizes(int teams, int groups)
    {
        var baseSize = teams / groups;
        var extra = teams % groups;
        return Enumerable.Range(0, groups).Select(i => i < extra ? baseSize + 1 : baseSize).ToList();
    }

    /// <summary>Números de grupos possíveis para N equipas (cada grupo com pelo menos 2 equipas; 1 grupo é uma liga).</summary>
    public static IReadOnlyList<int> ValidGroupCounts(int teams) =>
        teams < MinTeams ? new List<int>() : Enumerable.Range(1, Math.Min(MaxGroups, teams / 2)).ToList();

    public static string GroupName(int index) => $"Grupo {(char)('A' + index)}";

    /// <summary>Sorteio: baralha as equipas com a semente e distribui-as pelos grupos com os tamanhos equilibrados.</summary>
    public static GroupStagePlan Draw(IReadOnlyList<string> teams, int groupCount, int legs, int seed)
    {
        CheckTeams(teams);
        CheckGroupCount(teams.Count, groupCount);
        var shuffled = KnockoutBracket.Shuffle(teams, seed);
        var groups = new List<IReadOnlyList<string>>();
        var next = 0;
        foreach (var size in Sizes(teams.Count, groupCount))
        {
            groups.Add(shuffled.Skip(next).Take(size).ToList());
            next += size;
        }

        return Build(groups, legs);
    }

    /// <summary>Distribuição manual: o gestor diz as equipas de cada grupo (pela ordem dos grupos A, B, C…).</summary>
    public static GroupStagePlan Manual(IReadOnlyList<IReadOnlyList<string>> groups, int legs)
    {
        var all = groups.SelectMany(g => g).ToList();
        CheckTeams(all);
        if (groups.Any(g => g.Count < 2))
        {
            throw new GroupException("group_too_small", "Cada grupo precisa de pelo menos 2 equipas.");
        }

        CheckGroupCount(all.Count, groups.Count);

        if (groups.Max(g => g.Count) - groups.Min(g => g.Count) > 1)
        {
            throw new GroupException("unbalanced_groups", "Os grupos têm de ter tamanhos que diferem no máximo em 1 equipa.");
        }

        return Build(groups.Select(g => (IReadOnlyList<string>)g.Select(t => t.Trim()).ToList()).ToList(), legs);
    }

    private static GroupStagePlan Build(IReadOnlyList<IReadOnlyList<string>> groups, int legs)
    {
        var plans = new List<GroupPlan>();
        var offset = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            var league = RoundRobin.Build(groups[i], legs, PairingMode.Registration, 0);
            var shift = offset;
            // Os jogos numeram-se de seguida em todos os grupos (grupo A primeiro, depois B…).
            league = league with
            {
                Rounds = league.Rounds
                    .Select(r => r with { Matches = r.Matches.Select(m => m with { Number = m.Number + shift }).ToList() })
                    .ToList(),
            };
            offset += league.MatchCount;
            plans.Add(new GroupPlan(GroupName(i), groups[i], league));
        }

        return new GroupStagePlan(groups.Sum(g => g.Count), legs, plans);
    }

    private static void CheckGroupCount(int teams, int groupCount)
    {
        if (groupCount < 1 || groupCount > MaxGroups || teams < groupCount * 2)
        {
            var valid = ValidGroupCounts(teams);
            throw new GroupException(
                "invalid_group_count",
                valid.Count == 0
                    ? $"São precisas pelo menos {MinTeams} equipas."
                    : $"Com {teams} equipas, o número de grupos pode ser de 1 a {valid[^1]} (cada grupo com pelo menos 2 equipas).");
        }
    }

    private static void CheckTeams(IReadOnlyList<string> teams)
    {
        if (teams.Count is < MinTeams or > MaxTeams)
        {
            throw new GroupException("invalid_team_count", $"A fase de grupos precisa de entre {MinTeams} e {MaxTeams} equipas.");
        }

        if (teams.Any(string.IsNullOrWhiteSpace))
        {
            throw new GroupException("empty_team_name", "Há equipas sem nome.");
        }

        if (teams.Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != teams.Count)
        {
            throw new GroupException("duplicate_team", "Há equipas com o mesmo nome.");
        }
    }
}
