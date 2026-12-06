using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Teams;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Decisão das contestações de equipas excluídas (15c-1). Só admins. A decisão precisa de DOIS admins diferentes, ambos
/// com reautenticação: um propõe (aceitar/rejeitar + resposta escrita), o outro confirma ou contraria (a contestação volta a
/// ficar pendente). Aceitar NÃO repõe a equipa nem os jogos: a equipa fica fora do torneio e regista-se o reembolso do que pagou.
/// </summary>
public static class TeamContestStaffEndpoints
{
    public sealed record ProposeRequest(string? Decision, string? Note);

    public sealed record OpposeRequest(string? Note);

    private static readonly ApiError NotFound = new(StatusCodes.Status404NotFound, "contest_not_found", "Contestação não encontrada.");

    private static readonly ApiError WrongStatus = new(StatusCodes.Status409Conflict, "contest_wrong_status",
        "Esta contestação não está no estado certo para essa ação.");

    private static readonly ApiError SameAdmin = new(StatusCodes.Status403Forbidden, "contest_same_admin",
        "A decisão precisa de dois administradores diferentes: quem propôs não pode confirmar nem contrariar.");

    private sealed class Row
    {
        public Guid Id { get; set; }
        public string Status { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public string Message { get; set; } = "";
        public Guid TeamId { get; set; }
        public string TeamName { get; set; } = "";
        public Guid TournamentId { get; set; }
        public string TournamentName { get; set; } = "";
        public Guid? ClubId { get; set; }
        public string? ClubName { get; set; }
        public string? LeaderName { get; set; }
        public string? ExclusionReason { get; set; }
        public string? ExclusionRule { get; set; }
        public DateTime? ExcludedAt { get; set; }
        public int RefundCents { get; set; }
        public string? ProposalDecision { get; set; }
        public Guid? ProposalBy { get; set; }
        public string? ProposalByName { get; set; }
        public string? ProposalNote { get; set; }
        public DateTime? ProposedAt { get; set; }
        public string? DecisionNote { get; set; }
        public DateTime? DecidedAt { get; set; }
        public int RecordedRefundCents { get; set; }
    }

    private const string Select =
        """
        SELECT c.id, c.status, c.created_at, c.message, c.team_id, x.name AS team_name, c.tournament_id, tr.name AS tournament_name,
               tr.club_id, cl.name AS club_name, u.display_name AS leader_name,
               x.withdrawn_reason AS exclusion_reason, x.excluded_rule AS exclusion_rule, x.withdrawn_at AS excluded_at,
               (CASE WHEN x.payment_mode = 'total' THEN COALESCE(x.share_cents, 0)
                     ELSE COALESCE(x.share_cents, 0) * (SELECT count(*)::int FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL)
                END) AS refund_cents,
               c.proposal_decision, c.proposal_by, pb.display_name AS proposal_by_name, c.proposal_note, c.proposed_at,
               c.decision_note, c.decided_at, c.refund_cents AS recorded_refund_cents
        FROM team_contests c
        JOIN teams x ON x.id = c.team_id
        JOIN tournaments tr ON tr.id = c.tournament_id
        LEFT JOIN clubs cl ON cl.id = tr.club_id
        LEFT JOIN users u ON u.id = c.opened_by
        LEFT JOIN staff_users pb ON pb.id = c.proposal_by
        """;

    private static object Dto(Row r, Guid me) => new
    {
        r.Id,
        r.Status,
        r.CreatedAt,
        r.Message,
        team = new { id = r.TeamId, name = r.TeamName },
        tournament = new { id = r.TournamentId, name = r.TournamentName },
        club = r.ClubName,
        leader = r.LeaderName,
        exclusion = new { reason = r.ExclusionReason, rule = r.ExclusionRule, at = r.ExcludedAt },
        refundCents = r.Status == "accepted" ? r.RecordedRefundCents : r.RefundCents,
        proposal = r.ProposalDecision is null
            ? null
            : new { decision = r.ProposalDecision, note = r.ProposalNote, by = r.ProposalByName, at = r.ProposedAt },
        canConfirm = r.Status == "proposed" && r.ProposalBy != me,
        canPropose = r.Status == "pending",
        decision = r.DecidedAt is null ? null : new { note = r.DecisionNote, at = r.DecidedAt, accepted = r.Status == "accepted" },
    };

    private static bool Reauthed(StaffSessionContext s, StaffSettings cfg, DateTime now) =>
        s.ReauthAt is { } at && now - at <= TimeSpan.FromMinutes(cfg.ReauthMinutes);

    public static void MapTeamContestStaffEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/team-contests", async (string? status, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            string[] known = ["pending", "proposed", "accepted", "rejected", "open"];
            var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
            if (wanted is not null && !known.Contains(wanted))
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["status"] = ["Estado desconhecido."] }).ToResult();
            }

            var me = StaffSessionContext.From(ctx.User).StaffId;
            await using var conn = await db.OpenConnectionAsync(ct);
            var rows = await conn.QueryAsync<Row>(new CommandDefinition(
                Select + """

                WHERE (@S::text IS NULL OR c.status = @S OR (@S = 'open' AND c.status IN ('pending', 'proposed')))
                ORDER BY (c.status IN ('pending', 'proposed')) DESC, c.created_at DESC
                LIMIT 100
                """,
                new { S = wanted }, cancellationToken: ct));
            return Results.Ok(new { items = rows.Select(r => Dto(r, me)) });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);

        // 1.º admin: propõe aceitar ou rejeitar (com resposta escrita para a equipa).
        g.MapPost("/team-contests/{id:guid}/propose", async (
            Guid id, ProposeRequest req, HttpContext ctx, NpgsqlDataSource db, StaffSettingsProvider settings, StaffAudit audit,
            IEmailSender email, ILoggerFactory logs, TimeProvider clock, CancellationToken ct) =>
        {
            var s = StaffSessionContext.From(ctx.User);
            var now = clock.GetUtcNow().UtcDateTime;
            if (!Reauthed(s, await settings.GetAsync(ct), now))
            {
                return MfaErrors.ReauthRequired.ToResult();
            }

            var fields = new Dictionary<string, string[]>();
            if (req.Decision is not ("accept" or "reject"))
            {
                fields["decision"] = ["Escolhe aceitar ou rejeitar."];
            }

            var note = (req.Note ?? "").Trim();
            if (note.Length is < 1 or > 1000)
            {
                fields["note"] = ["Escreve a resposta para a equipa (até 1000 caracteres)."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = await LockAsync(conn, tx, id, ct);
            if (row is null)
            {
                return NotFound.ToResult();
            }

            if (row.Status != "pending")
            {
                return WrongStatus.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE team_contests SET status = 'proposed', proposal_decision = @D, proposal_by = @By, proposal_note = @Note, proposed_at = @Now
                WHERE id = @Id
                """,
                new { Id = id, D = req.Decision, By = s.StaffId, Note = note, Now = now }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("team.contest_proposed", "team", row.TeamId.ToString(),
                    Before: new { status = "pending" },
                    After: new { status = "proposed", decision = req.Decision, team = row.TeamName, tournament = row.TournamentName },
                    Reason: note, ClubId: row.ClubId), ct);
            await tx.CommitAsync(ct);

            await TeamContestMail.ToAdminsAsync(db, email, logs.CreateLogger("TeamContests"), s.StaffId,
                name => EmailTemplates.TeamContestProposed(name, s.Name, row.TeamName, row.TournamentName, req.Decision == "accept"), ct);
            return Results.Ok(new { id, status = "proposed" });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");

        // 2.º admin (diferente): confirma e a decisão fica tomada.
        g.MapPost("/team-contests/{id:guid}/confirm", async (
            Guid id, HttpContext ctx, NpgsqlDataSource db, StaffSettingsProvider settings, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var s = StaffSessionContext.From(ctx.User);
            var now = clock.GetUtcNow().UtcDateTime;
            if (!Reauthed(s, await settings.GetAsync(ct), now))
            {
                return MfaErrors.ReauthRequired.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = await LockAsync(conn, tx, id, ct);
            if (row is null)
            {
                return NotFound.ToResult();
            }

            if (row.Status != "proposed" || row.ProposalDecision is null || row.ProposalNote is null)
            {
                return WrongStatus.ToResult();
            }

            if (row.ProposalBy == s.StaffId)
            {
                return SameAdmin.ToResult();
            }

            var accepted = row.ProposalDecision == "accept";
            var cents = 0;
            if (accepted)
            {
                cents = await TournamentRefunds.RecordTeamAsync(conn, tx, row.TournamentId, row.TeamId,
                    $"Contestação aceite: {row.ProposalNote}", null, ct);
            }

            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE team_contests SET status = @St, decided_by = @By, decision_note = proposal_note, decided_at = @Now, refund_cents = @Cents
                WHERE id = @Id
                """,
                new { Id = id, St = accepted ? "accepted" : "rejected", By = s.StaffId, Now = now, Cents = cents },
                transaction: tx, cancellationToken: ct));

            // Resposta a todos os membros da equipa (push, app e email).
            var members = await conn.QueryAsync<Guid>(new CommandDefinition(
                "SELECT DISTINCT user_id FROM team_members WHERE team_id = @T", new { T = row.TeamId }, transaction: tx, cancellationToken: ct));
            var text = accepted
                ? ContestTexts.Accepted(row.TournamentName, row.TeamName, cents, row.ProposalNote)
                : ContestTexts.Rejected(row.TournamentName, row.TeamName, row.ProposalNote);
            var data = new InfoEventData(row.TournamentId, row.TournamentName, null, ContestTexts.Title, text, TeamId: row.TeamId);
            foreach (var u in members)
            {
                await NotificationStore.InsertInfoAsync(conn, tx, u, NotificationTypes.TeamContestDecided, data);
            }

            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry(accepted ? "team.contest_accepted" : "team.contest_rejected", "team", row.TeamId.ToString(),
                    Before: new { status = "proposed", proposedBy = row.ProposalByName },
                    After: new { status = accepted ? "accepted" : "rejected", team = row.TeamName, tournament = row.TournamentName, refundCents = cents },
                    Reason: row.ProposalNote, ClubId: row.ClubId), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { id, status = accepted ? "accepted" : "rejected", refundCents = cents });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");

        // 2.º admin (diferente): contraria a proposta; a contestação volta a ficar pendente para outro admin propor.
        g.MapPost("/team-contests/{id:guid}/oppose", async (
            Guid id, OpposeRequest? req, HttpContext ctx, NpgsqlDataSource db, StaffSettingsProvider settings, StaffAudit audit,
            TimeProvider clock, CancellationToken ct) =>
        {
            var s = StaffSessionContext.From(ctx.User);
            var now = clock.GetUtcNow().UtcDateTime;
            if (!Reauthed(s, await settings.GetAsync(ct), now))
            {
                return MfaErrors.ReauthRequired.ToResult();
            }

            var note = (req?.Note ?? "").Trim();
            if (note.Length > 1000)
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["note"] = ["No máximo 1000 caracteres."] }).ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = await LockAsync(conn, tx, id, ct);
            if (row is null)
            {
                return NotFound.ToResult();
            }

            if (row.Status != "proposed")
            {
                return WrongStatus.ToResult();
            }

            if (row.ProposalBy == s.StaffId)
            {
                return SameAdmin.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE team_contests SET status = 'pending', proposal_decision = NULL, proposal_by = NULL, proposal_note = NULL, proposed_at = NULL WHERE id = @Id",
                new { Id = id }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("team.contest_proposal_opposed", "team", row.TeamId.ToString(),
                    Before: new { status = "proposed", decision = row.ProposalDecision, proposedBy = row.ProposalByName },
                    After: new { status = "pending", team = row.TeamName, tournament = row.TournamentName },
                    Reason: note.Length > 0 ? note : null, ClubId: row.ClubId), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { id, status = "pending" });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");
    }

    private sealed class Locked
    {
        public string Status { get; set; } = "";
        public Guid TeamId { get; set; }
        public string TeamName { get; set; } = "";
        public Guid TournamentId { get; set; }
        public string TournamentName { get; set; } = "";
        public Guid? ClubId { get; set; }
        public string? ProposalDecision { get; set; }
        public Guid? ProposalBy { get; set; }
        public string? ProposalByName { get; set; }
        public string? ProposalNote { get; set; }
    }

    private static Task<Locked?> LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<Locked>(new CommandDefinition(
            """
            SELECT c.status, c.team_id, x.name AS team_name, c.tournament_id, tr.name AS tournament_name, tr.club_id,
                   c.proposal_decision, c.proposal_by, pb.display_name AS proposal_by_name, c.proposal_note
            FROM team_contests c
            JOIN teams x ON x.id = c.team_id
            JOIN tournaments tr ON tr.id = c.tournament_id
            LEFT JOIN staff_users pb ON pb.id = c.proposal_by
            WHERE c.id = @Id
            FOR UPDATE OF c
            """,
            new { Id = id }, transaction: tx, cancellationToken: ct));
}
