namespace GameHall.Api.Modules.Formats;

/// <summary>Um apurado: <see cref="Group"/> = índice do grupo (−1 se ainda não se sabe, ex. «melhor 3.º»), <see cref="Position"/> = lugar no grupo.</summary>
public sealed record Qualifier(string Label, int Group, int Position);

public sealed record AdvancePlan(
    int Qualified, int PerGroup, int ExtraBest, IReadOnlyList<Qualifier> Seeds, int SameGroupFirstRound, KnockoutPlan Bracket);

public sealed class AdvanceException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Quem recebe bye quando o nº de apurados não é potência de 2. Por defeito: os melhores 1.º classificados dos grupos.</summary>
public enum AdvanceByeMode { BestWinners, Random, Manual }

/// <summary>
/// Apuramento dos grupos para a eliminatória (14c-2), lógica pura. Cada grupo apura <c>perGroup</c> equipas e, opcionalmente,
/// as <c>extraBest</c> melhores equipas do lugar seguinte (ex.: melhores 3.os). O quadro usa lugares simbólicos («1.º Grupo A»);
/// a classificação real só existe depois dos jogos, por isso a ordem dos grupos A, B, C… faz de classificação fictícia no exemplo.
/// Emparelhamento cruzado: tenta que ninguém apanhe, na 1.ª ronda, um adversário do próprio grupo.
/// </summary>
public static class GroupAdvance
{
    /// <summary>Equipas que cada grupo pode apurar: de 1 até (menor grupo − 1).</summary>
    public static IReadOnlyList<int> ValidPerGroup(IReadOnlyList<int> sizes) =>
        sizes.Count == 0 ? new List<int>() : Enumerable.Range(1, Math.Max(0, sizes.Min() - 1)).ToList();

    /// <summary>Quantas «melhores do lugar seguinte» se podem juntar: de 0 até (grupos com esse lugar − 1).</summary>
    public static IReadOnlyList<int> ValidExtra(IReadOnlyList<int> sizes, int perGroup) =>
        Enumerable.Range(0, sizes.Count(s => s > perGroup)).ToList();

    public static AdvancePlan Plan(
        IReadOnlyList<int> sizes, int perGroup, int extraBest, AdvanceByeMode byeMode, IReadOnlyList<string>? manualByes,
        bool thirdPlace, bool twoLegs, LegHosting hosting, int seed)
    {
        if (sizes.Count == 0)
        {
            throw new AdvanceException("invalid_group_count", "São precisos grupos.");
        }

        if (!ValidPerGroup(sizes).Contains(perGroup))
        {
            throw new AdvanceException("invalid_per_group", $"Cada grupo pode apurar de 1 a {sizes.Min() - 1} equipas.");
        }

        if (!ValidExtra(sizes, perGroup).Contains(extraBest))
        {
            throw new AdvanceException("invalid_extra_best", $"Só se podem juntar de 0 a {Math.Max(0, sizes.Count(s => s > perGroup) - 1)} melhores equipas do lugar seguinte.");
        }

        var seeds = new List<Qualifier>();
        for (var p = 1; p <= perGroup; p++)
        {
            for (var g = 0; g < sizes.Count; g++)
            {
                seeds.Add(new Qualifier($"{p}.º {GroupStage.GroupName(g)}", g, p));
            }
        }

        for (var i = 1; i <= extraBest; i++)
        {
            seeds.Add(new Qualifier($"{i}.º melhor {perGroup + 1}.º", -1, perGroup + 1));
        }

        var q = seeds.Count;
        if (q < KnockoutBracket.MinTeams)
        {
            throw new AdvanceException("too_few_qualified", "É preciso apurar pelo menos 2 equipas.");
        }

        if (q > KnockoutBracket.MaxTeams)
        {
            throw new AdvanceException("too_many_qualified", $"No máximo {KnockoutBracket.MaxTeams} equipas apuradas.");
        }

        var size = KnockoutBracket.SizeFor(q);
        var labels = seeds.Select(s => s.Label).ToList();
        IReadOnlyList<string> byeLabels;
        try
        {
            byeLabels = KnockoutBracket.PickByes(
                labels,
                byeMode switch { AdvanceByeMode.Random => ByeMode.Random, AdvanceByeMode.Manual => ByeMode.Manual, _ => ByeMode.Registration },
                manualByes,
                seed);
        }
        catch (KnockoutException e)
        {
            throw new AdvanceException(e.Code, e.Message);
        }

        var byeSet = byeLabels.ToHashSet(StringComparer.Ordinal);
        var byes = seeds.Where(s => byeSet.Contains(s.Label)).ToList();
        var others = Untangle(byes, seeds.Where(s => !byeSet.Contains(s.Label)).ToList(), size);
        var ordered = byes.Concat(others).ToList();

        try
        {
            var bracket = KnockoutBracket.Build(
                ordered.Select(s => s.Label).ToList(), byes.Select(s => s.Label).ToList(), thirdPlace, PairingMode.Registration,
                seed, twoLegs, hosting, null);
            return new AdvancePlan(q, perGroup, extraBest, ordered, Conflicts(ordered, size), bracket);
        }
        catch (KnockoutException e)
        {
            throw new AdvanceException(e.Code, e.Message);
        }
    }

    /// <summary>Jogos da 1.ª ronda entre duas equipas do mesmo grupo.</summary>
    public static int Conflicts(IReadOnlyList<Qualifier> ordered, int size)
    {
        var leaves = KnockoutBracket.SeedOrder(size).Select(s => s <= ordered.Count ? ordered[s - 1] : null).ToList();
        var count = 0;
        for (var i = 0; i < leaves.Count; i += 2)
        {
            var a = leaves[i];
            var b = leaves[i + 1];
            if (a is not null && b is not null && a.Group >= 0 && a.Group == b.Group)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Trocas (primeiro dentro do mesmo lugar, depois quaisquer) enquanto reduzirem os confrontos do mesmo grupo.</summary>
    private static List<Qualifier> Untangle(List<Qualifier> byes, List<Qualifier> others, int size)
    {
        var best = others.ToList();
        int Cost() => Conflicts(byes.Concat(best).ToList(), size);
        var cost = Cost();
        foreach (var sameTierOnly in new[] { true, false })
        {
            var improved = true;
            while (improved && cost > 0)
            {
                improved = false;
                for (var i = 0; i < best.Count && cost > 0; i++)
                {
                    for (var j = i + 1; j < best.Count && cost > 0; j++)
                    {
                        if (sameTierOnly && best[i].Position != best[j].Position)
                        {
                            continue;
                        }

                        (best[i], best[j]) = (best[j], best[i]);
                        var c = Cost();
                        if (c < cost)
                        {
                            cost = c;
                            improved = true;
                        }
                        else
                        {
                            (best[i], best[j]) = (best[j], best[i]);
                        }
                    }
                }
            }
        }

        return best;
    }
}
