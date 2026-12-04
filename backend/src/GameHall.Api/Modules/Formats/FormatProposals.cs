namespace GameHall.Api.Modules.Formats;

public enum ProposalFormat { Knockout, League, GroupsKnockout, LeagueKnockout }

public sealed record ProposalConfig(
    int? GroupCount, int? PerGroup, int? ExtraBest, int? TopK, int Legs, int? GameLimit, bool TwoLegsKnockout);

public sealed record Proposal(
    string Key, string Title, string Summary, int TotalGames, int MinGamesPerTeam, int Byes, int Score,
    IReadOnlyList<string> Warnings, ProposalConfig Config);

public sealed class ProposalException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Propostas de estrutura (14f-1), lógica pura: dado o formato escolhido pelo gestor e o número de equipas confirmadas, gera
/// as 2 ou 3 melhores configurações desse formato (decisão do Hugo, 2026-11-30). Pontuação (maior é melhor), começando em 100:
/// −40 se alguma equipa tem menos de 3 jogos garantidos (liga e grupos); −10 por grupos de tamanhos diferentes; −5 por bye;
/// −20 se passam mais de metade das equipas; −50 se os jogos não cabem na capacidade (dias × campos × jogos por campo e dia,
/// quando indicada); −2 por ida e volta; −10 por liga com limite de jogos (nem todos jogam contra todos). Empates: menos jogos.
/// </summary>
public static class FormatProposals
{
    public const int MinGuaranteedGames = 3;
    public const int MaxProposals = 3;

    private sealed record Candidate(string Key, string Title, string Summary, int Total, int MinGames, int Byes, int Score, List<string> Warnings, ProposalConfig Config, bool Fits);

    public static int KnockoutGames(int teams, bool twoLegs)
    {
        var labels = Enumerable.Range(1, teams).Select(i => $"T{i}").ToList();
        var byes = KnockoutBracket.PickByes(labels, ByeMode.Registration, null, 0);
        return KnockoutBracket.Build(labels, byes, false, PairingMode.Registration, 0, twoLegs).MatchCount;
    }

    public static IReadOnlyList<Proposal> Generate(int teams, ProposalFormat format, int? capacity = null)
    {
        var max = format == ProposalFormat.Knockout ? KnockoutBracket.MaxTeams : GroupStage.MaxTeams;
        if (teams < 2 || teams > max)
        {
            throw new ProposalException("invalid_team_count", $"Este formato precisa de entre 2 e {max} equipas.");
        }

        var candidates = format switch
        {
            ProposalFormat.Knockout => KnockoutCandidates(teams, capacity),
            ProposalFormat.League => LeagueCandidates(teams, capacity),
            ProposalFormat.GroupsKnockout => GroupCandidates(teams, capacity),
            _ => LeagueKnockoutCandidates(teams, capacity),
        };

        // Se alguma proposta cabe na capacidade, as que não cabem deixam de aparecer; se nenhuma couber, mostram-se as mais próximas com aviso.
        if (capacity is not null && candidates.Any(c => c.Fits))
        {
            candidates = candidates.Where(c => c.Fits).ToList();
        }

        var ordered = candidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Total)
            .ThenBy(c => c.Key, StringComparer.Ordinal)
            .ToList();

        // Variedade: primeiro uma proposta por número de grupos (ou de apurados), depois as restantes.
        var chosen = new List<Candidate>();
        var seen = new HashSet<string>();
        foreach (var c in ordered)
        {
            var diversity = $"{c.Config.GroupCount}/{c.Config.TopK}/{c.Config.GameLimit is null}";
            if (chosen.Count < MaxProposals && seen.Add(diversity))
            {
                chosen.Add(c);
            }
        }

        foreach (var c in ordered)
        {
            if (chosen.Count >= MaxProposals)
            {
                break;
            }

            if (!chosen.Contains(c))
            {
                chosen.Add(c);
            }
        }

        return chosen
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Total)
            .ThenBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => new Proposal(c.Key, c.Title, c.Summary, c.Total, c.MinGames, c.Byes, c.Score, c.Warnings, c.Config))
            .ToList();
    }

    private static Candidate Make(
        string key, string title, string summary, int total, int minGames, int byes, int score, List<string> warnings,
        ProposalConfig config, int? capacity)
    {
        var fits = true;
        if (capacity is { } cap && total > cap)
        {
            fits = false;
            score -= 50;
            warnings.Add($"Precisa de {total} jogos e só cabem {cap} (aumenta os dias, os campos ou o horário).");
        }

        return new Candidate(key, title, summary, total, minGames, byes, score, warnings, config, fits);
    }

    private static List<Candidate> KnockoutCandidates(int teams, int? capacity)
    {
        var byes = KnockoutBracket.SizeFor(teams) - teams;
        var list = new List<Candidate>();
        foreach (var twoLegs in new[] { false, true })
        {
            if (twoLegs && teams < 3)
            {
                continue; // com 2 equipas só há a final
            }

            var warnings = new List<string>();
            var score = 100 - (byes * 5) - (twoLegs ? 2 : 0);
            if (byes > 0)
            {
                warnings.Add($"{byes} equipa(s) passam direto na 1.ª ronda (bye).");
            }

            list.Add(Make(
                $"knockout/{(twoLegs ? 2 : 1)}",
                twoLegs ? "Eliminatória em ida e volta" : "Eliminatória em jogo único",
                twoLegs ? "Todas as rondas em ida e volta, menos a final e o 3.º lugar." : "Todas as rondas em jogo único.",
                KnockoutGames(teams, twoLegs), twoLegs ? 2 : 1, byes, score, warnings,
                new ProposalConfig(null, null, null, null, 1, null, twoLegs), capacity));
        }

        return list;
    }

    /// <summary>
    /// Variantes de liga. Com <paramref name="budget"/> (jogos que cabem na liga), os limites de jogos por equipa são os dois maiores
    /// que cabem; sem ele, 4, 6 e 8 jogos por equipa.
    /// </summary>
    private static IEnumerable<(string Key, string Title, int Games, int MinGames, int Score, ProposalConfig Config)> LeagueVariants(int teams, int? budget)
    {
        yield return ("full/1", "Liga, uma volta", teams * (teams - 1) / 2, teams - 1, 100, new ProposalConfig(null, null, null, null, 1, null, false));
        yield return ("full/2", "Liga, ida e volta", teams * (teams - 1), (teams - 1) * 2, 98, new ProposalConfig(null, null, null, null, 2, null, false));

        var limits = budget is { } b
            ? RoundRobin.ValidGameLimits(teams).Where(p => p < teams - 1 && (teams * p / 2) <= b).OrderByDescending(p => p).Take(2).ToList()
            : RoundRobin.ValidGameLimits(teams).Where(p => p < teams - 1 && p is 4 or 6 or 8).ToList();
        for (var i = 0; i < limits.Count; i++)
        {
            var p = limits[i];
            var score = budget is null ? 90 : 90 - (2 * i);
            yield return ($"limit/{p}", $"Liga, {p} jogos por equipa", teams * p / 2, p, score, new ProposalConfig(null, null, null, null, 1, p, false));
        }
    }

    private static List<Candidate> LeagueCandidates(int teams, int? capacity)
    {
        var list = new List<Candidate>();
        foreach (var v in LeagueVariants(teams, capacity))
        {
            var warnings = new List<string>();
            var score = v.Score;
            if (v.MinGames < MinGuaranteedGames)
            {
                score -= 40;
                warnings.Add($"Há equipas com só {v.MinGames} jogo(s) garantido(s) (menos de {MinGuaranteedGames}).");
            }

            if (v.Config.GameLimit is not null)
            {
                warnings.Add("Cada equipa joga só contra alguns adversários (sorteados).");
            }

            list.Add(Make(
                $"league/{v.Key}", v.Title, $"{teams} equipas, {v.Games} jogos.", v.Games, v.MinGames, 0, score, warnings, v.Config, capacity));
        }

        return list;
    }

    private static List<Candidate> GroupCandidates(int teams, int? capacity)
    {
        var list = new List<Candidate>();
        var keys = new HashSet<string>();
        foreach (var groups in GroupStage.ValidGroupCounts(teams).Where(g => g >= 2))
        {
            var sizes = GroupStage.Sizes(teams, groups);
            foreach (var legs in new[] { 1, 2 })
            {
                var groupGames = sizes.Sum(s => s * (s - 1) / 2 * legs);
                var minGames = (sizes.Min() - 1) * legs;
                foreach (var perGroup in GroupAdvance.ValidPerGroup(sizes))
                {
                    var base0 = groups * perGroup;
                    var fill = KnockoutBracket.SizeFor(Math.Max(2, base0)) - base0;
                    foreach (var extra in new[] { 0, fill }.Distinct())
                    {
                        if (!GroupAdvance.ValidExtra(sizes, perGroup).Contains(extra))
                        {
                            continue;
                        }

                        var q = base0 + extra;
                        if (q < 2 || q > KnockoutBracket.MaxTeams)
                        {
                            continue;
                        }

                        var key = $"groups/{groups}/{perGroup}/{extra}/{legs}";
                        if (!keys.Add(key))
                        {
                            continue;
                        }

                        var byes = KnockoutBracket.SizeFor(q) - q;
                        var warnings = new List<string>();
                        var score = 100 - (byes * 5) - (legs == 2 ? 2 : 0);
                        if (minGames < MinGuaranteedGames)
                        {
                            score -= 40;
                            warnings.Add($"Há equipas com só {minGames} jogo(s) garantido(s) na fase de grupos (menos de {MinGuaranteedGames}).");
                        }

                        if (sizes.Min() != sizes.Max())
                        {
                            score -= 10;
                            warnings.Add($"Grupos de tamanhos diferentes ({sizes.Min()} e {sizes.Max()} equipas).");
                        }

                        if (q * 2 > teams)
                        {
                            score -= 20;
                            warnings.Add($"Passam {q} de {teams} equipas (mais de metade).");
                        }

                        if (byes > 0)
                        {
                            warnings.Add($"{byes} equipa(s) passam direto na 1.ª ronda (bye).");
                        }

                        var extraText = extra > 0 ? $" + {extra} melhor(es) {perGroup + 1}.º" : string.Empty;
                        list.Add(Make(
                            key,
                            $"{groups} grupos, passam {perGroup} por grupo{extraText}",
                            $"Grupos de {string.Join(" / ", sizes.Distinct().OrderDescending())} equipas, {(legs == 2 ? "ida e volta" : "uma volta")}; {q} apuradas; eliminatória de {KnockoutBracket.SizeFor(q)}.",
                            groupGames + KnockoutGames(q, false), minGames, byes, score, warnings,
                            new ProposalConfig(groups, perGroup, extra, null, legs, null, false), capacity));
                    }
                }
            }
        }

        return list;
    }

    private static List<Candidate> LeagueKnockoutCandidates(int teams, int? capacity)
    {
        var list = new List<Candidate>();
        var topKs = new[] { 2, 4, 8, 16, 32 }.Where(k => k <= teams && (k * 2 <= teams || (k == 2))).ToList();
        foreach (var k in topKs)
        {
            foreach (var v in LeagueVariants(teams, capacity is { } c0 ? c0 - (k - 1) : null))
            {
                var byes = 0;
                var warnings = new List<string>();
                var score = v.Score;
                if (v.MinGames < MinGuaranteedGames)
                {
                    score -= 40;
                    warnings.Add($"Há equipas com só {v.MinGames} jogo(s) garantido(s) na liga (menos de {MinGuaranteedGames}).");
                }

                if (v.Config.GameLimit is not null)
                {
                    warnings.Add("Cada equipa joga só contra alguns adversários (sorteados).");
                }

                if (k * 2 > teams)
                {
                    score -= 20;
                    warnings.Add($"Passam {k} de {teams} equipas (mais de metade).");
                }

                list.Add(Make(
                    $"leagueko/{v.Key}/{k}",
                    $"{v.Title} + eliminatória dos {k} primeiros",
                    $"{teams} equipas, {v.Games} jogos na liga; os {k} primeiros jogam {k - 1} jogos de eliminatória.",
                    v.Games + KnockoutGames(k, false), v.MinGames, byes, score, warnings,
                    v.Config with { TopK = k }, capacity));
            }
        }

        return list;
    }
}
