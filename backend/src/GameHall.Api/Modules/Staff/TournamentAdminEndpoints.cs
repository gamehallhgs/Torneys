using Dapper;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

public sealed class AdminTournamentRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string OrganizerName { get; set; } = "";
    public Guid ClubId { get; set; }
    public string? District { get; set; }
    public string? Municipality { get; set; }
    public string Status { get; set; } = "";
    public bool Suspended { get; set; }
    public DateTime? SuspendedAt { get; set; }
    public string? SuspensionReason { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public DateTime? RegistrationOpensAt { get; set; }
    public DateTime RegistrationClosesAt { get; set; }
    public int TeamsRegistered { get; set; }
    public bool HasPayments { get; set; }
    public bool ClubSuspended { get; set; }
}

public sealed class RefundDueRow
{
    public Guid Id { get; set; }
    public Guid TournamentId { get; set; }
    public string TournamentName { get; set; } = "";
    public string TeamName { get; set; } = "";
    public int AmountCents { get; set; }
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

/// <summary>Lista de torneios para o admin (fase 12c-1): serve para escolher o que suspender ou retomar.</summary>
public static class TournamentAdminEndpoints
{
    public static void MapTournamentAdminEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/tournaments", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var rows = await conn.QueryAsync<AdminTournamentRow>(new CommandDefinition(
                """
                SELECT t.id, t.name, c.name AS organizer_name, t.club_id, t.district, t.municipality, t.status, (t.suspended_at IS NOT NULL) AS suspended, t.suspended_at,
                       t.suspension_reason, t.starts_on, t.ends_on, t.registration_opens_at, t.registration_closes_at,
                       (SELECT count(*)::int FROM teams x WHERE x.tournament_id = t.id) AS teams_registered,
                       (t.first_payment_at IS NOT NULL) AS has_payments, (c.status = 'suspended') AS club_suspended
                FROM tournaments t JOIN clubs c ON c.id = t.club_id
                WHERE t.status <> 'draft'
                ORDER BY t.starts_on DESC, t.name, t.id
                """,
                cancellationToken: ct));
            return Results.Ok(new { items = rows });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);

        // Reembolsos por fazer (fase 12c-3): só consulta; o dinheiro só mexe na fase dos pagamentos.
        g.MapGet("/refunds", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var rows = (await conn.QueryAsync<RefundDueRow>(new CommandDefinition(
                """
                SELECT r.id, r.tournament_id, t.name AS tournament_name, r.team_name, r.amount_cents, r.reason, r.status, r.created_at
                FROM refunds_due r JOIN tournaments t ON t.id = r.tournament_id
                ORDER BY r.created_at DESC, r.team_name, r.id
                LIMIT 500
                """,
                cancellationToken: ct))).ToList();
            return Results.Ok(new { items = rows, pendingCents = rows.Where(r => r.Status == "pending").Sum(r => (long)r.AmountCents) });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);
    }
}
