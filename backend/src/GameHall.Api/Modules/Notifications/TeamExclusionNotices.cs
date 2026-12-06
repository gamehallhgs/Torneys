using Dapper;
using Npgsql;

namespace GameHall.Api.Modules.Notifications;

/// <summary>Textos do aviso de exclusão de uma equipa (15b).</summary>
public static class ExclusionTexts
{
    public const string Title = "Equipa excluída";

    public static string TeamExcluded(string tournamentName, string teamName, string reason, string? rule)
    {
        var text = $"A equipa «{teamName}» foi excluída do torneio «{tournamentName}» pela organização por violação das regras. Motivo: {reason.Trim()}.";
        if (!string.IsNullOrWhiteSpace(rule))
        {
            text += $" Regra violada: {rule.Trim()}.";
        }

        return text + " Se quiseres contestar, contacta a GameHall.";
    }
}

/// <summary>Textos da resposta à contestação (15c).</summary>
public static class ContestTexts
{
    public const string Title = "Contestação decidida";

    public static string Money(int cents) => $"{cents / 100},{cents % 100:00} €";

    public static string Accepted(string tournament, string team, int refundCents, string note) =>
        $"A contestação da exclusão da equipa «{team}» do torneio «{tournament}» foi aceite: reconhecemos que a exclusão não se justificava. "
        + "A equipa não regressa ao torneio, mas vai ser reembolsada"
        + (refundCents > 0 ? $" ({Money(refundCents)})" : "")
        + $". Resposta da GameHall: {note.Trim()}";

    public static string Rejected(string tournament, string team, string note) =>
        $"A contestação da exclusão da equipa «{team}» do torneio «{tournament}» foi rejeitada. A exclusão mantém-se. Resposta da GameHall: {note.Trim()}";
}

/// <summary>
/// Dá os avisos de exclusão aos membros da equipa quando acaba a janela em que o gestor ainda pode desfazer (15b).
/// Cada equipa é avisada uma única vez (<c>exclusion_notified_at</c>); o push e o email saem depois, pelo dispatcher.
/// </summary>
public static class TeamExclusionNotices
{
    /// <summary>Segundos em que o gestor pode desfazer a exclusão (decidido pelo Hugo: 30 s).</summary>
    public const int UndoSeconds = 30;

    private sealed class Due
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public Guid TournamentId { get; set; }
        public string TournamentName { get; set; } = "";
        public string Reason { get; set; } = "";
        public string? Rule { get; set; }
        public bool IsDemo { get; set; }
    }

    /// <summary>Devolve quantas equipas foram avisadas.</summary>
    public static async Task<int> NotifyDueAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var due = (await conn.QueryAsync<Due>(new CommandDefinition(
            """
            SELECT t.id, t.name, t.tournament_id, tr.name AS tournament_name, t.withdrawn_reason AS reason,
                   t.excluded_rule AS rule, t.is_demo
            FROM teams t JOIN tournaments tr ON tr.id = t.tournament_id
            WHERE t.withdrawn_kind = 'excluded' AND t.exclusion_notified_at IS NULL
              AND t.withdrawn_at <= now() - make_interval(secs => @Secs)
            FOR UPDATE OF t SKIP LOCKED
            """,
            new { Secs = UndoSeconds }, transaction: tx, cancellationToken: ct))).ToList();

        foreach (var d in due)
        {
            if (!d.IsDemo)
            {
                var users = await conn.QueryAsync<Guid>(new CommandDefinition(
                    "SELECT DISTINCT user_id FROM team_members WHERE team_id = @T",
                    new { T = d.Id }, transaction: tx, cancellationToken: ct));
                var data = new InfoEventData(
                    d.TournamentId, d.TournamentName, null, ExclusionTexts.Title,
                    ExclusionTexts.TeamExcluded(d.TournamentName, d.Name, d.Reason, d.Rule),
                    TeamId: d.Id);
                foreach (var u in users)
                {
                    await NotificationStore.InsertInfoAsync(conn, tx, u, NotificationTypes.TeamExcluded, data);
                }
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE teams SET exclusion_notified_at = now(), exclusion_undo = NULL WHERE id = @T",
                new { T = d.Id }, transaction: tx, cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
        return due.Count;
    }
}
