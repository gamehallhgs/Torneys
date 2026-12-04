using Dapper;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Teams;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Cancelar um torneio COM pagamentos: regista o que há a devolver a cada equipa, devolve as reservas por pagar à formação,
/// limpa a suspensão/espera de decisão, audita e avisa os jogadores. Partilhado pelo «reembolsar» (torneio suspenso), pelo
/// pedido de cancelamento do gestor e pelo cancelamento automático ao fim de 7 dias. Quem chama já trancou o torneio e já
/// validou o estado; o dinheiro só mexe na fase dos pagamentos (aqui só fica registado).
/// </summary>
internal static class TournamentRefunds
{
    public sealed record Result(int Count, int Cents);

    private sealed class DueRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public int Cents { get; set; }
    }

    public static async Task<Result> CancelAndRecordAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournamentId, string statusBefore, bool wasSuspended, string reason,
        Guid? requestId, Guid? requestedBy, string via, StaffActor actor, StaffAudit audit, DateTime now, CancellationToken ct)
    {
        // Valores a devolver (antes de mexer nas reservas, que não têm pagamentos cobrados).
        var due = (await conn.QueryAsync<DueRow>(new CommandDefinition(
            """
            SELECT x.id, x.name,
                   CASE WHEN x.payment_mode = 'total' THEN COALESCE(x.share_cents, 0)
                        ELSE COALESCE(x.share_cents, 0) * (SELECT count(*)::int FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL)
                   END AS cents
            FROM teams x
            WHERE x.tournament_id = @Id AND NOT x.is_demo
              AND EXISTS (SELECT 1 FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL)
            """,
            new { Id = tournamentId }, transaction: tx, cancellationToken: ct))).Where(d => d.Cents > 0).ToList();
        foreach (var d in due)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO refunds_due (id, tournament_id, team_id, team_name, amount_cents, reason, request_id)
                VALUES (@Id, @T, @Team, @Name, @Cents, @Reason, @Req)
                """,
                new { Id = Guid.NewGuid(), T = tournamentId, Team = d.Id, d.Name, d.Cents, Reason = reason, Req = requestId },
                transaction: tx, cancellationToken: ct));
        }

        var reserved = (await conn.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT id FROM teams
            WHERE tournament_id = @Id AND reserved_at IS NOT NULL AND confirmed_at IS NULL AND NOT is_demo
            FOR UPDATE
            """,
            new { Id = tournamentId }, transaction: tx, cancellationToken: ct))).ToArray();
        foreach (var teamId in reserved)
        {
            await ReservationAllocator.ResetToFormingAsync(conn, tx, teamId);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments
            SET status = 'cancelled', suspended_at = NULL, suspended_by = NULL, suspension_reason = NULL,
                awaiting_decision_at = NULL, decision_warned_day3_at = NULL, decision_warned_day6_at = NULL, updated_at = @Now
            WHERE id = @Id
            """,
            new { Id = tournamentId, Now = now }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, actor,
            new AuditEntry("tournament.cancelled", "tournament", tournamentId.ToString(),
                Before: new { status = statusBefore, suspended = wasSuspended },
                After: new { via, requestId, requestedBy, refundsDue = due.Count, refundsDueCents = due.Sum(d => d.Cents) },
                Reason: reason), ct);
        await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, tournamentId, NotificationTypes.TournamentCancelled,
            SuspensionTexts.CancelledTitle, name => SuspensionTexts.Cancelled(name, reason), ct);
        return new Result(due.Count, due.Sum(d => d.Cents));
    }

    /// <summary>
    /// Regista o reembolso total de UMA equipa (o que os seus jogadores realmente pagaram). Devolve os cêntimos (0 = nada pago).
    /// Quem chama trata de tirar a equipa do torneio.
    /// </summary>
    public static async Task<int> RecordTeamAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournamentId, Guid teamId, string reason, Guid? requestId, CancellationToken ct)
    {
        var d = await conn.QuerySingleOrDefaultAsync<DueRow>(new CommandDefinition(
            """
            SELECT x.id, x.name,
                   CASE WHEN x.payment_mode = 'total' THEN COALESCE(x.share_cents, 0)
                        ELSE COALESCE(x.share_cents, 0) * (SELECT count(*)::int FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL)
                   END AS cents
            FROM teams x
            WHERE x.id = @Team AND x.tournament_id = @T AND NOT x.is_demo
              AND EXISTS (SELECT 1 FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL)
            """,
            new { Team = teamId, T = tournamentId }, transaction: tx, cancellationToken: ct));
        if (d is null || d.Cents <= 0)
        {
            return 0;
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO refunds_due (id, tournament_id, team_id, team_name, amount_cents, reason, request_id)
            VALUES (@Id, @T, @Team, @Name, @Cents, @Reason, @Req)
            ON CONFLICT DO NOTHING
            """,
            new { Id = Guid.NewGuid(), T = tournamentId, Team = d.Id, d.Name, d.Cents, Reason = reason, Req = requestId },
            transaction: tx, cancellationToken: ct));
        return d.Cents;
    }
}
