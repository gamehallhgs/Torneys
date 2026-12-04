namespace GameHall.Api.Modules.Formats;

public enum SlotKind { Team, Winner, Loser }

/// <summary>Um lado de um jogo: uma equipa, o vencedor ou o derrotado de um confronto (<see cref="Match"/> = número do confronto).</summary>
public sealed record BracketSlot(SlotKind Kind, string? Team, int? Match);

/// <summary>
/// Um jogo. <see cref="Tie"/>: o confronto a que pertence. <see cref="Leg"/>: 0 = jogo único, 1 = ida, 2 = volta.
/// Em jogo único (e na final e no 3.º lugar) o confronto tem um só jogo.
/// </summary>
public sealed record BracketMatch(int Number, int Round, BracketSlot Home, BracketSlot Away, bool ThirdPlace, int Tie = 0, int Leg = 0);

public sealed record BracketRound(int Number, string Label, IReadOnlyList<BracketMatch> Matches);

public sealed record KnockoutPlan(int Size, int Teams, IReadOnlyList<string> Byes, IReadOnlyList<BracketRound> Rounds, bool TwoLegs = false)
{
    public int MatchCount => Rounds.Sum(r => r.Matches.Count);
}

public sealed class KnockoutException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public enum ByeMode { Registration, Random, Manual }

public enum PairingMode { Registration, Random }

/// <summary>Em ida e volta, quem recebe a 1.ª mão: o gestor escolhe confronto a confronto, ou sorteio equilibrado por ronda.</summary>
public enum LegHosting { Manual, Draw }

/// <summary>
/// Eliminatória (14a): lógica pura, sem base de dados. Recebe as equipas pela ordem de inscrição e devolve o quadro.
/// Regra do Hugo (2026-11-28): se o número de equipas não é potência de 2, quem passa direto («bye») é escolhido pelo gestor
/// (por ordem de inscrição, ao acaso ou à mão); o sistema não decide sozinho.
/// </summary>
public static class KnockoutBracket
{
    public const int MinTeams = 2;
    public const int MaxTeams = 128;

    public static int SizeFor(int teams)
    {
        var size = 1;
        while (size < teams)
        {
            size *= 2;
        }

        return size;
    }

    /// <summary>Escolhe as equipas com bye. Manual: a lista do gestor tem de ter exatamente o número certo.</summary>
    public static IReadOnlyList<string> PickByes(
        IReadOnlyList<string> teams, ByeMode mode, IReadOnlyList<string>? manual, int seed)
    {
        CheckTeams(teams);
        var count = SizeFor(teams.Count) - teams.Count;
        switch (mode)
        {
            case ByeMode.Registration:
                return teams.Take(count).ToList();
            case ByeMode.Random:
                return Shuffle(teams, seed).Take(count).ToList();
            default:
                var picked = (manual ?? []).Select(t => t.Trim()).ToList();
                if (picked.Count != count)
                {
                    throw new KnockoutException("wrong_bye_count", $"Tens de escolher exatamente {count} equipa(s) para passar(em) direto.");
                }

                if (picked.Distinct(StringComparer.OrdinalIgnoreCase).Count() != picked.Count)
                {
                    throw new KnockoutException("duplicate_bye", "Há equipas repetidas na escolha de quem passa direto.");
                }

                var names = teams.Select(t => t.Trim()).ToList();
                foreach (var p in picked)
                {
                    if (!names.Contains(p, StringComparer.OrdinalIgnoreCase))
                    {
                        throw new KnockoutException("unknown_bye", $"«{p}» não é uma das equipas.");
                    }
                }

                // Devolve com a grafia das equipas.
                return picked.Select(p => teams.First(t => string.Equals(t.Trim(), p, StringComparison.OrdinalIgnoreCase))).ToList();
        }
    }

    /// <summary>
    /// Constrói o quadro. As equipas com bye ficam nas melhores posições; as restantes seguem a ordem (ou sorteio).
    /// <paramref name="twoLegs"/>: todas as rondas menos a final e o 3.º lugar são em ida e volta. Quem recebe a 1.ª mão:
    /// <see cref="LegHosting.Manual"/> (a 1.ª equipa do confronto, exceto nos confrontos de <paramref name="swapTies"/>) ou
    /// <see cref="LegHosting.Draw"/> (sorteio equilibrado por ronda, com a semente).
    /// </summary>
    public static KnockoutPlan Build(
        IReadOnlyList<string> teams, IReadOnlyList<string> byeTeams, bool thirdPlace, PairingMode pairing, int seed,
        bool twoLegs = false, LegHosting hosting = LegHosting.Manual, IReadOnlyCollection<int>? swapTies = null)
    {
        CheckTeams(teams);
        var n = teams.Count;
        var size = SizeFor(n);
        var byeCount = size - n;
        if (byeTeams.Count != byeCount || byeTeams.Distinct(StringComparer.Ordinal).Count() != byeCount
            || byeTeams.Any(b => !teams.Contains(b, StringComparer.Ordinal)))
        {
            throw new KnockoutException("wrong_bye_count", $"Tem de haver exatamente {byeCount} equipa(s) a passar direto.");
        }

        var others = teams.Where(t => !byeTeams.Contains(t, StringComparer.Ordinal)).ToList();
        if (pairing == PairingMode.Random)
        {
            others = Shuffle(others, seed).ToList();
        }

        var order = byeTeams.Concat(others).ToList();

        // Posições do quadro pela ordem padrão de sementes (1 contra o último, etc.); sementes > n são «bye».
        var leaves = SeedOrder(size).Select(s => s <= n ? new Node(order[s - 1], null) : Node.Bye).ToList();

        // 1.º passo: os confrontos (cada um ainda sem dizer quantos jogos tem).
        var tieRounds = new List<(int Number, string Label, List<Tie> Ties)>();
        var tieNumber = 0;
        var roundNumber = 0;
        var current = leaves;
        while (current.Count > 1)
        {
            roundNumber++;
            var ties = new List<Tie>();
            var next = new List<Node>();
            for (var i = 0; i < current.Count; i += 2)
            {
                var a = current[i];
                var b = current[i + 1];
                if (b.IsBye)
                {
                    next.Add(a);
                }
                else if (a.IsBye)
                {
                    next.Add(b);
                }
                else
                {
                    tieNumber++;
                    ties.Add(new Tie(tieNumber, a.Slot(), b.Slot()));
                    next.Add(new Node(null, tieNumber));
                }
            }

            tieRounds.Add((roundNumber, LabelFor(current.Count), ties));
            current = next;
        }

        Tie? third = null;
        if (thirdPlace)
        {
            var final = tieRounds[^1].Ties.Single();
            if (tieRounds.Count < 2 || final.Home.Kind != SlotKind.Winner || final.Away.Kind != SlotKind.Winner)
            {
                throw new KnockoutException(
                    "third_place_unavailable",
                    "O jogo do 3.º lugar só existe quando as duas meias-finais são confrontos (não há bye nas meias-finais).");
            }

            third = new Tie(
                tieNumber + 1,
                new BracketSlot(SlotKind.Loser, null, final.Home.Match), new BracketSlot(SlotKind.Loser, null, final.Away.Match));
        }

        var legTies = twoLegs
            ? tieRounds.Take(tieRounds.Count - 1).SelectMany(r => r.Ties.Select(t => t.Number)).ToHashSet()
            : new HashSet<int>();
        var swaps = (swapTies ?? []).ToHashSet();
        if (swaps.Any(t => !legTies.Contains(t)) && twoLegs && hosting == LegHosting.Manual)
        {
            throw new KnockoutException("invalid_swap", "Só se pode trocar o campo de confrontos em ida e volta.");
        }

        // 2.º passo: os jogos, pela ordem em que se jogam (numa ronda em ida e volta: todas as idas, depois todas as voltas).
        var rounds = new List<BracketRound>();
        var matchNumber = 0;
        for (var ri = 0; ri < tieRounds.Count; ri++)
        {
            var (number, label, ties) = tieRounds[ri];
            var matches = new List<BracketMatch>();
            if (ri == tieRounds.Count - 1)
            {
                if (third is not null)
                {
                    matches.Add(new BracketMatch(++matchNumber, number, third.Home, third.Away, true, third.Number));
                }

                matches.Add(new BracketMatch(++matchNumber, number, ties[0].Home, ties[0].Away, false, ties[0].Number));
            }
            else if (!twoLegs)
            {
                matches.AddRange(ties.Select(t => new BracketMatch(++matchNumber, number, t.Home, t.Away, false, t.Number)));
            }
            else
            {
                var flipped = hosting == LegHosting.Draw
                    ? DrawFlips(ties.Count, seed, number)
                    : ties.Select(t => swaps.Contains(t.Number)).ToArray();
                for (var i = 0; i < ties.Count; i++)
                {
                    var t = ties[i];
                    matches.Add(flipped[i]
                        ? new BracketMatch(++matchNumber, number, t.Away, t.Home, false, t.Number, 1)
                        : new BracketMatch(++matchNumber, number, t.Home, t.Away, false, t.Number, 1));
                }

                for (var i = 0; i < ties.Count; i++)
                {
                    var t = ties[i];
                    matches.Add(flipped[i]
                        ? new BracketMatch(++matchNumber, number, t.Home, t.Away, false, t.Number, 2)
                        : new BracketMatch(++matchNumber, number, t.Away, t.Home, false, t.Number, 2));
                }
            }

            rounds.Add(new BracketRound(number, label, matches));
        }

        return new KnockoutPlan(size, n, byeTeams, rounds, twoLegs);
    }

    /// <summary>
    /// Sorteio equilibrado do campo da 1.ª mão numa ronda: metade dos confrontos tem a 2.ª equipa a receber a 1.ª mão
    /// (com um número ímpar de confrontos, a diferença é de 1). Determinístico para a mesma semente.
    /// </summary>
    public static bool[] DrawFlips(int ties, int seed, int round)
    {
        var half = ties / 2;
        var flags = new List<string>();
        flags.AddRange(Enumerable.Repeat("flip", half));
        flags.AddRange(Enumerable.Repeat("keep", half));
        if (ties % 2 == 1)
        {
            flags.Add(Shuffle(["flip", "keep"], unchecked(seed ^ (round * 7919)))[0]);
        }

        return Shuffle(flags, unchecked(seed + (round * 31))).Select(f => f == "flip").ToArray();
    }

    /// <summary>Ordem padrão das sementes num quadro de potência de 2 (1,8,4,5,2,7,3,6 para 8).</summary>
    public static IReadOnlyList<int> SeedOrder(int size)
    {
        var order = new List<int> { 1 };
        for (var s = 2; s <= size; s *= 2)
        {
            order = order.SelectMany(x => new[] { x, s + 1 - x }).ToList();
        }

        return order;
    }

    public static string LabelFor(int teamsInRound) => teamsInRound switch
    {
        2 => "Final",
        4 => "Meias-finais",
        8 => "Quartos de final",
        16 => "Oitavos de final",
        _ => $"Ronda de {teamsInRound}",
    };

    /// <summary>Mistura determinística (mesma semente, mesmo resultado, em qualquer versão do .NET).</summary>
    public static IReadOnlyList<string> Shuffle(IReadOnlyList<string> items, int seed)
    {
        var list = items.ToList();
        var state = unchecked((uint)seed) ^ 0x9E3779B9u;
        if (state == 0)
        {
            state = 1;
        }

        for (var i = list.Count - 1; i > 0; i--)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            var j = (int)(state % (uint)(i + 1));
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    private static void CheckTeams(IReadOnlyList<string> teams)
    {
        if (teams.Count is < MinTeams or > MaxTeams)
        {
            throw new KnockoutException("invalid_team_count", $"A eliminatória precisa de entre {MinTeams} e {MaxTeams} equipas.");
        }

        if (teams.Any(string.IsNullOrWhiteSpace))
        {
            throw new KnockoutException("empty_team_name", "Há equipas sem nome.");
        }

        if (teams.Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != teams.Count)
        {
            throw new KnockoutException("duplicate_team", "Há equipas com o mesmo nome.");
        }
    }

    private sealed record Tie(int Number, BracketSlot Home, BracketSlot Away);

    private sealed record Node(string? Team, int? Match)
    {
        public static readonly Node Bye = new(null, null);

        public bool IsBye => Team is null && Match is null;

        public BracketSlot Slot() =>
            Team is not null ? new BracketSlot(SlotKind.Team, Team, null) : new BracketSlot(SlotKind.Winner, null, Match);
    }
}
