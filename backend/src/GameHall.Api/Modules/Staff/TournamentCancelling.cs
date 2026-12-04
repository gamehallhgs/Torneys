using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Teams;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Cancelar um torneio ANTES do 1.º pagamento (13c-5): é como apagá-lo. Fica «cancelado» (fora das listas dos jogadores,
/// mantém-se no painel e na auditoria), as reservas por pagar voltam à formação e quem tinha equipa recebe o aviso.
/// Não há reembolsos, porque ninguém pagou. Usado pelo admin e pela cascata da suspensão do clube.
/// </summary>
internal static class TournamentCanceller
{
    public enum Outcome { Cancelled, NotFound, NotCancellable, HasPayments }

    private static readonly string[] Cancellable = ["registration_open", "registration_closed", "ongoing"];

    public static async Task<Outcome> CancelUnpaidAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournamentId, string reason, string via, Func<string, string> message,
        StaffActor actor, StaffAudit audit, DateTime now, Guid? viaClubId, CancellationToken ct)
    {
        // Tranca o torneio: um 1.º pagamento ao mesmo tempo espera por este pedido (e depois já não se cancela).
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            "SELECT status, suspended_at, registration_closes_at, club_id, first_payment_at FROM tournaments WHERE id = @Id FOR UPDATE",
            new { Id = tournamentId }, transaction: tx, cancellationToken: ct));
        if (t is null || t.Status == "draft")
        {
            return Outcome.NotFound;
        }

        if (!Cancellable.Contains(t.Status))
        {
            return Outcome.NotCancellable;
        }

        if (t.FirstPaymentAt is not null)
        {
            return Outcome.HasPayments;
        }

        var reserved = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM teams WHERE tournament_id = @Id AND reserved_at IS NOT NULL AND confirmed_at IS NULL AND NOT is_demo FOR UPDATE",
            new { Id = tournamentId }, transaction: tx, cancellationToken: ct))).ToArray();
        foreach (var teamId in reserved)
        {
            await ReservationAllocator.ResetToFormingAsync(conn, tx, teamId);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments
            SET status = 'cancelled', suspended_at = NULL, suspended_by = NULL, suspension_reason = NULL, updated_at = @Now
            WHERE id = @Id
            """,
            new { Id = tournamentId, Now = now }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, actor,
            new AuditEntry("tournament.cancelled", "tournament", tournamentId.ToString(),
                Before: new { status = t.Status, suspended = t.SuspendedAt is not null },
                After: new { via, status = "cancelled", clubId = viaClubId }, Reason: reason, ClubId: t.ClubId), ct);
        await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, tournamentId, NotificationTypes.TournamentRemoved,
            SuspensionTexts.CancelledTitle, message, ct);
        return Outcome.Cancelled;
    }
}

public static class TournamentAdminCancelEndpoints
{
    public static void MapTournamentAdminCancelEndpoints(this RouteGroupBuilder g)
    {
        // O admin cancela logo (sem pedido), só antes do 1.º pagamento: depois disso é suspender e reembolsar.
        g.MapPost("/tournaments/{id:guid}/cancel", async (
            Guid id, CancelTournamentRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var reason = req.Reason?.Trim() ?? "";
            if (reason.Length is < 5 or > 500)
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["reason"] = ["Indica o motivo (entre 5 e 500 caracteres)."] }).ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var outcome = await TournamentCanceller.CancelUnpaidAsync(conn, tx, id, reason, "admin",
                name => SuspensionTexts.Removed(name, reason), audit.ActorOf(ctx), audit, clock.GetUtcNow().UtcDateTime, null, ct);
            if (outcome != TournamentCanceller.Outcome.Cancelled)
            {
                return outcome switch
                {
                    TournamentCanceller.Outcome.NotFound => DraftErrors.NotFound.ToResult(),
                    TournamentCanceller.Outcome.HasPayments => EditErrors.HasPaymentsAdmin.ToResult(),
                    _ => EditErrors.NotCancellable.ToResult(),
                };
            }

            await tx.CommitAsync(ct);
            return Results.Ok(new { cancelled = true });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");
    }
}
