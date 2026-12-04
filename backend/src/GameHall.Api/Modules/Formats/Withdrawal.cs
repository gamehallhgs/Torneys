namespace GameHall.Api.Modules.Formats;

/// <summary>Um jogo tal como a retirada de equipas o vê. <see cref="Annulled"/> = estado «cancelado» com <c>annulled_at</c>.</summary>
public sealed record WithdrawalGame(
    Guid Id, string Stage, string? GroupName, int MatchNumber, int? TieNumber, int Leg,
    Guid? Home, Guid? Away, string Status, string? HomeSource, string? AwaySource, bool Annulled);

/// <summary>
/// Uma alteração a um jogo. <see cref="Kind"/>: «annul» (anulado), «admin_win» (jogo único decidido 1–0 para <see cref="Winner"/>),
/// «admin_skip» (jogo por jogar de um confronto de ida e volta que ficou decidido sem ele).
/// </summary>
public sealed record WithdrawalChange(Guid GameId, string Kind, Guid? Winner);

/// <summary>Põe a equipa no lado («home» ou «away») de um jogo futuro (o vencedor ou o derrotado de um confronto).</summary>
public sealed record SlotFill(Guid GameId, string Side, Guid TeamId);

public sealed record WithdrawalPlan(
    IReadOnlyList<WithdrawalChange> Changes, IReadOnlyList<SlotFill> Fills, IReadOnlyList<string> Notes);

/// <summary>
/// Equipa que se retira (14i), lógica pura. Regras decididas (FORMATOS_TORNEIO 6d):
/// grupos e fase de liga: anulam-se todos os jogos da equipa (os resultados dela deixam de contar) e o grupo continua com as restantes;
/// eliminatória: o adversário passa à fase seguinte, haja ou não 2.ª mão (jogo único 1–0; jogos por jogar de uma ida e volta anulam-se);
/// se as duas equipas saem, o jogo é ignorado e o lugar seguinte fica por decidir.
/// </summary>
public static class Withdrawal
{
    public static bool IsKnockout(string stage) => stage is "round" or "third_place";

    /// <summary>Todos os jogos do confronto de <paramref name="game"/> (ida e volta), por ordem.</summary>
    public static IReadOnlyList<WithdrawalGame> TieOf(IReadOnlyList<WithdrawalGame> all, WithdrawalGame game)
    {
        if (game.TieNumber is not { } tie || !IsKnockout(game.Stage))
        {
            return new List<WithdrawalGame> { game };
        }

        return all.Where(x => IsKnockout(x.Stage) && x.TieNumber == tie)
            .OrderBy(x => x.Leg).ThenBy(x => x.MatchNumber).ToList();
    }

    private static List<Guid> TeamsOf(IReadOnlyList<WithdrawalGame> tie) =>
        tie.SelectMany(x => new[] { x.Home, x.Away })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();

    /// <summary>
    /// Decide um confronto a favor de <paramref name="winner"/>: os jogos por jogar ficam decididos/anulados e o vencedor
    /// (e o derrotado, para o 3.º lugar) ocupam os lugares seguintes.
    /// </summary>
    public static (List<WithdrawalChange> Changes, List<SlotFill> Fills) DecideTie(
        IReadOnlyList<WithdrawalGame> all, WithdrawalGame game, Guid winner)
    {
        var tie = TieOf(all, game);
        var changes = new List<WithdrawalChange>();
        var fills = new List<SlotFill>();
        var open = tie.Where(x => x.Status != "finished" && !x.Annulled).ToList();
        foreach (var leg in open)
        {
            changes.Add(new WithdrawalChange(leg.Id, tie.Count == 1 ? "admin_win" : "admin_skip", winner));
        }

        var teams = TeamsOf(tie);
        var loser = teams.Where(x => x != winner).Select(x => (Guid?)x).FirstOrDefault();
        var last = tie[tie.Count - 1];
        var words = new List<string> { $"jogo {last.MatchNumber}" };
        if (game.TieNumber is { } tn)
        {
            words.Add($"confronto {tn}");
        }

        var tieIds = tie.Select(x => x.Id).ToHashSet();
        foreach (var next in all.Where(x => !tieIds.Contains(x.Id)))
        {
            foreach (var w in words)
            {
                AddFill(fills, next, $"Vencedor do {w}", winner);
                if (loser is { } l)
                {
                    AddFill(fills, next, $"Perdedor do {w}", l);
                }
            }
        }

        return (changes, fills);
    }

    private static void AddFill(List<SlotFill> fills, WithdrawalGame next, string text, Guid team)
    {
        if (next.Home is null && next.HomeSource == text)
        {
            fills.Add(new SlotFill(next.Id, "home", team));
        }

        if (next.Away is null && next.AwaySource == text)
        {
            fills.Add(new SlotFill(next.Id, "away", team));
        }
    }

    /// <param name="alreadyOut">Equipas que já tinham saído antes (o adversário pode já não estar).</param>
    public static WithdrawalPlan Plan(IReadOnlyList<WithdrawalGame> all, Guid team, IReadOnlySet<Guid> alreadyOut)
    {
        var changes = new List<WithdrawalChange>();
        var fills = new List<SlotFill>();
        var notes = new List<string>();

        // Grupos e fase de liga: anulam-se os jogos da equipa.
        var groupGames = all.Where(g => !IsKnockout(g.Stage) && (g.Home == team || g.Away == team)).ToList();
        foreach (var g in groupGames.Where(g => !g.Annulled))
        {
            changes.Add(new WithdrawalChange(g.Id, "annul", null));
        }

        foreach (var grp in groupGames.Select(g => g.GroupName).Distinct())
        {
            var left = all.Where(g => !IsKnockout(g.Stage) && g.GroupName == grp)
                .SelectMany(g => new[] { g.Home, g.Away })
                .Where(x => x.HasValue && x.Value != team && !alreadyOut.Contains(x.Value))
                .Select(x => x!.Value).Distinct().Count();
            notes.Add(grp is null
                ? $"Restam {left} equipas na liga."
                : $"Grupo {grp}: restam {left} equipas. Se só restarem as necessárias para passar, passam todas: escolhe quem ocupa as vagas.");
        }

        // Eliminatória: o adversário passa.
        var seen = new HashSet<string>();
        foreach (var g in all.Where(g => IsKnockout(g.Stage) && (g.Home == team || g.Away == team) && !g.Annulled))
        {
            var key = g.TieNumber is { } t ? "t" + t : "g" + g.Id;
            if (!seen.Add(key))
            {
                continue;
            }

            var tie = TieOf(all, g);
            if (tie.All(x => x.Status == "finished" || x.Annulled))
            {
                continue;
            }

            var opponents = TeamsOf(tie).Where(x => x != team).ToList();
            if (opponents.Count != 1)
            {
                notes.Add($"O adversário do jogo {g.MatchNumber} ainda não está definido: decide o confronto quando estiver.");
                continue;
            }

            if (alreadyOut.Contains(opponents[0]))
            {
                foreach (var leg in tie.Where(x => x.Status != "finished" && !x.Annulled))
                {
                    changes.Add(new WithdrawalChange(leg.Id, "annul", null));
                }

                notes.Add($"As duas equipas do jogo {g.MatchNumber} saíram: o jogo é ignorado e o lugar seguinte fica por decidir.");
                continue;
            }

            var (c, f) = DecideTie(all, g, opponents[0]);
            changes.AddRange(c);
            var usable = f.Where(x => x.TeamId != team && !alreadyOut.Contains(x.TeamId)).ToList();
            if (usable.Count < f.Count)
            {
                notes.Add("A equipa que saiu não ocupa o lugar do derrotado (3.º lugar): esse jogo fica à espera de decisão do gestor.");
            }

            fills.AddRange(usable);
        }

        return new WithdrawalPlan(changes, fills, notes);
    }
}
