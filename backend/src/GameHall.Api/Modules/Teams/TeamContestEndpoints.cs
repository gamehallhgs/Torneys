using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Modules.Staff;
using Npgsql;

namespace GameHall.Api.Modules.Teams;

/// <summary>
/// Contestação da exclusão de uma equipa, do lado do jogador (15c). Só o líder contesta (ou diz que não vai contestar),
/// só exclusões por violação das regras, só se alguém da equipa pagou, uma vez por equipa e em 7 dias.
/// A decisão (dois admins) está em <c>Staff/TeamContests.cs</c>.
/// </summary>
public static class TeamContestEndpoints
{
    /// <summary>Dias que o líder tem, desde a exclusão, para contestar.</summary>
    public const int ContestDays = 7;

    public sealed record ContestRequest(string? Message);

    internal static readonly ApiError NotFound = new(StatusCodes.Status404NotFound, "team_not_found", "Equipa não encontrada.");

    internal static readonly ApiError NotLeader = new(StatusCodes.Status403Forbidden, "contest_not_leader",
        "Só o líder da equipa pode contestar.");

    internal static readonly ApiError NotAllowed = new(StatusCodes.Status409Conflict, "contest_not_allowed",
        "Esta exclusão já não se pode contestar (prazo terminado, já contestada, sem pagamentos ou já decidiu não contestar).");

    private sealed class TeamState
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public Guid TournamentId { get; set; }
        public string TournamentName { get; set; } = "";
        public Guid? ClubId { get; set; }
        public Guid? HostUserId { get; set; }
        public string? Kind { get; set; }
        public DateTime? WithdrawnAt { get; set; }
        public string? Reason { get; set; }
        public string? Rule { get; set; }
        public DateTime? Notified { get; set; }
        public DateTime? Declined { get; set; }
        public bool HasPayments { get; set; }
        public bool IsMember { get; set; }
        public Guid? ContestId { get; set; }
        public string? ContestStatus { get; set; }
        public string? ContestMessage { get; set; }
        public string? ContestDecision { get; set; }
        public DateTime? ContestDecidedAt { get; set; }
    }

    private static Task<TeamState?> LoadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid teamId, Guid userId, bool lockRow, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<TeamState>(new CommandDefinition(
            $"""
            SELECT t.id, t.name, t.tournament_id, tr.name AS tournament_name, tr.club_id, t.host_user_id,
                   t.withdrawn_kind AS kind, t.withdrawn_at, t.withdrawn_reason AS reason, t.excluded_rule AS rule,
                   t.exclusion_notified_at AS notified, t.contest_declined_at AS declined,
                   EXISTS (SELECT 1 FROM team_members m WHERE m.team_id = t.id AND m.paid_at IS NOT NULL) AS has_payments,
                   EXISTS (SELECT 1 FROM team_members m WHERE m.team_id = t.id AND m.user_id = @U) AS is_member,
                   c.id AS contest_id, c.status AS contest_status, c.message AS contest_message,
                   CASE WHEN c.status IN ('accepted', 'rejected') THEN c.decision_note END AS contest_decision,
                   c.decided_at AS contest_decided_at
            FROM teams t
            JOIN tournaments tr ON tr.id = t.tournament_id
            LEFT JOIN team_contests c ON c.team_id = t.id
            WHERE t.id = @T AND NOT t.is_demo
            {(lockRow ? "FOR UPDATE OF t" : "")}
            """,
            new { T = teamId, U = userId }, transaction: tx, cancellationToken: ct));

    private static bool CanContest(TeamState s, Guid userId, DateTime now) =>
        s.HostUserId == userId && s.Kind == "excluded" && s.WithdrawnAt is { } at && s.Notified is not null && s.HasPayments
        && s.ContestId is null && s.Declined is null && now <= at.AddDays(ContestDays);

    public static void MapTeamContestEndpoints(this IEndpointRouteBuilder app)
    {
        // Estado da exclusão e da contestação (qualquer membro; a app usa-o para o aviso fixo do líder).
        app.MapGet("/api/v1/teams/{teamId:guid}/exclusion", async (
            Guid teamId, HttpContext ctx, NpgsqlDataSource db, TimeProvider clock, CancellationToken ct) =>
        {
            if (ctx.UserId() is not { } uid)
            {
                return Results.Unauthorized();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var s = await LoadAsync(conn, null, teamId, uid, false, ct);
            if (s is null || !s.IsMember || s.Kind != "excluded" || s.Notified is null)
            {
                return NotFound.ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var deadline = s.WithdrawnAt!.Value.AddDays(ContestDays);
            return Results.Ok(new
            {
                teamId = s.Id,
                teamName = s.Name,
                tournamentId = s.TournamentId,
                tournamentName = s.TournamentName,
                reason = s.Reason,
                rule = s.Rule,
                isLeader = s.HostUserId == uid,
                hasPayments = s.HasPayments,
                canContest = CanContest(s, uid, now),
                deadline,
                declined = s.Declined is not null,
                // Aviso fixo do líder: enquanto pode contestar e enquanto espera a decisão. Sai se recusar, passados os 7 dias
                // sem contestar, ou quando a decisão (aceite ou rejeitada) já lhe chegou.
                pinned = s.HostUserId == uid && s.Declined is null && s.HasPayments
                         && (s.ContestId is not null ? s.ContestStatus is "pending" or "proposed" : now <= deadline),
                contest = s.ContestId is null
                    ? null
                    : new { status = s.ContestStatus, message = s.ContestMessage, decisionNote = s.ContestDecision, decidedAt = s.ContestDecidedAt },
            });
        });

        app.MapPost("/api/v1/teams/{teamId:guid}/contest", async (
            Guid teamId, ContestRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, IEmailSender email,
            ILoggerFactory logs, TimeProvider clock, CancellationToken ct) =>
        {
            if (ctx.UserId() is not { } uid)
            {
                return Results.Unauthorized();
            }

            var message = (req.Message ?? "").Trim();
            if (message.Length is < 20 or > 1000)
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["message"] = ["Explica a contestação com 20 a 1000 caracteres."] }).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var s = await LoadAsync(conn, tx, teamId, uid, true, ct);
            if (s is null || !s.IsMember || s.Kind != "excluded")
            {
                return NotFound.ToResult();
            }

            if (s.HostUserId != uid)
            {
                return NotLeader.ToResult();
            }

            if (!CanContest(s, uid, now))
            {
                return NotAllowed.ToResult();
            }

            var id = Guid.NewGuid();
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO team_contests (id, tournament_id, team_id, opened_by, message, created_at) VALUES (@Id, @T, @Team, @U, @Msg, @Now)",
                new { Id = id, T = s.TournamentId, Team = teamId, U = uid, Msg = message, Now = now }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, StaffAudit.System(),
                new AuditEntry("team.contested", "team", teamId.ToString(),
                    After: new { contestId = id, team = s.Name, tournament = s.TournamentName, leader = uid },
                    Reason: message, ClubId: s.ClubId), ct);
            var leader = await conn.ExecuteScalarAsync<string>(new CommandDefinition(
                "SELECT display_name FROM users WHERE id = @U", new { U = uid }, transaction: tx, cancellationToken: ct)) ?? "O líder";
            await tx.CommitAsync(ct);

            await TeamContestMail.ToAdminsAsync(db, email, logs.CreateLogger("TeamContests"), null,
                (name) => EmailTemplates.TeamContestOpened(name, s.Name, s.TournamentName, leader, message), ct);
            return Results.Created($"/api/v1/teams/{teamId}/exclusion", new { contestId = id, status = "pending" });
        }).RequireRateLimiting("auth");

        app.MapPost("/api/v1/teams/{teamId:guid}/contest/decline", async (
            Guid teamId, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (ctx.UserId() is not { } uid)
            {
                return Results.Unauthorized();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var s = await LoadAsync(conn, tx, teamId, uid, true, ct);
            if (s is null || !s.IsMember || s.Kind != "excluded")
            {
                return NotFound.ToResult();
            }

            if (s.HostUserId != uid)
            {
                return NotLeader.ToResult();
            }

            if (s.Notified is null || s.ContestId is not null || s.Declined is not null)
            {
                return NotAllowed.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE teams SET contest_declined_at = @Now WHERE id = @T", new { Now = now, T = teamId }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, StaffAudit.System(),
                new AuditEntry("team.contest_declined", "team", teamId.ToString(),
                    After: new { team = s.Name, tournament = s.TournamentName, leader = uid }, ClubId: s.ClubId), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { declined = true });
        }).RequireRateLimiting("auth");
    }
}

/// <summary>Emails aos administradores ativos (falhar não parte nada: só fica no registo).</summary>
internal static class TeamContestMail
{
    private sealed class Admin
    {
        public string Email { get; set; } = "";
        public string DisplayName { get; set; } = "";
    }

    public static async Task ToAdminsAsync(
        NpgsqlDataSource db, IEmailSender email, ILogger log, Guid? except, Func<string, (string Subject, string Body)> build, CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var admins = (await conn.QueryAsync<Admin>(new CommandDefinition(
                "SELECT email, display_name FROM staff_users WHERE role = 'admin' AND status = 'active' AND (@Except::uuid IS NULL OR id <> @Except)",
                new { Except = except }, cancellationToken: ct))).ToList();
            foreach (var a in admins)
            {
                var (subject, body) = build(a.DisplayName);
                try
                {
                    await email.SendAsync(a.Email, subject, body, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Não foi possível avisar um admin por email da contestação.");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Não foi possível avisar os admins da contestação.");
        }
    }
}
