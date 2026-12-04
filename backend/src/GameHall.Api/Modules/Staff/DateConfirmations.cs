using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Notifications;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// 13d-2: confirmações dos líderes depois de uma mudança de datas. Cada equipa que já pagou tem de dizer se continua
/// (prazo por defeito 48 h, ajustável pelo admin). «Não» ou silêncio = reembolso total e a equipa sai do torneio.
/// </summary>
public static class DateConfirmations
{
    public const int DefaultHours = 48;
    public const int MaxHours = 168;

    private sealed class LeaderRow
    {
        public Guid TeamId { get; set; }
        public string Name { get; set; } = "";
        public Guid HostUserId { get; set; }
    }

    /// <summary>Abre uma confirmação por equipa com pagamentos e avisa o líder. As equipas sem pagamentos ficam só com o aviso geral.</summary>
    internal static async Task OpenAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournamentId, string tournamentName,
        DateOnly oldStart, DateOnly oldEnd, DateOnly newStart, DateOnly newEnd, Guid? requestId, DateTime now, CancellationToken ct)
    {
        var leaders = await conn.QueryAsync<LeaderRow>(new CommandDefinition(
            """
            SELECT t.id AS team_id, t.name, t.host_user_id
            FROM teams t
            WHERE t.tournament_id = @T AND NOT t.is_demo AND t.host_user_id IS NOT NULL
              AND EXISTS (SELECT 1 FROM team_members m WHERE m.team_id = t.id AND m.paid_at IS NOT NULL)
            """,
            new { T = tournamentId }, transaction: tx, cancellationToken: ct));
        var deadline = now.AddHours(DefaultHours);
        var before = TournamentDateRules.Range(oldStart, oldEnd);
        var after = TournamentDateRules.Range(newStart, newEnd);
        foreach (var l in leaders)
        {
            var id = Guid.NewGuid();
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO tournament_date_confirmations
                    (id, tournament_id, team_id, team_name, leader_user_id, request_id, old_starts_on, old_ends_on, new_starts_on, new_ends_on, deadline_at, created_at)
                VALUES (@Id, @T, @Team, @Name, @Leader, @Req, @OS, @OE, @NS, @NE, @Deadline, @Now)
                """,
                new { Id = id, T = tournamentId, Team = l.TeamId, l.Name, Leader = l.HostUserId, Req = requestId, OS = oldStart, OE = oldEnd, NS = newStart, NE = newEnd, Deadline = deadline, Now = now },
                transaction: tx, cancellationToken: ct));
            await NotificationStore.InsertInfoAsync(conn, tx, l.HostUserId, NotificationTypes.DatesConfirmation,
                new InfoEventData(tournamentId, tournamentName, null, DateChangeTexts.ConfirmTitle,
                    DateChangeTexts.Confirm(tournamentName, l.Name, before, after, deadline), id));
        }
    }

    private sealed class TeamInfo
    {
        public string Color { get; set; } = "";
        public string Tournament { get; set; } = "";
    }

    internal sealed class Row
    {
        public Guid Id { get; set; }
        public Guid TournamentId { get; set; }
        public Guid? TeamId { get; set; }
        public string TeamName { get; set; } = "";
        public Guid LeaderUserId { get; set; }
        public Guid? RequestId { get; set; }
        public DateTime DeadlineAt { get; set; }
        public string Status { get; set; } = "";
    }

    internal static Task<Row?> LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            """
            SELECT id, tournament_id, team_id, team_name, leader_user_id, request_id, deadline_at, status
            FROM tournament_date_confirmations WHERE id = @Id FOR UPDATE
            """,
            new { Id = id }, transaction: tx, cancellationToken: ct));

    /// <summary>A equipa não continua («declined») ou não respondeu («expired»): reembolso total, aviso aos membros e sai do torneio.</summary>
    internal static async Task LeaveAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Row c, string status, DateTime now, StaffAudit audit, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE tournament_date_confirmations SET status = @S, decided_at = @Now WHERE id = @Id",
            new { Id = c.Id, S = status, Now = now }, transaction: tx, cancellationToken: ct));
        var cents = 0;
        if (c.TeamId is { } teamId)
        {
            var noAnswer = status == "expired";
            cents = await TournamentRefunds.RecordTeamAsync(conn, tx, c.TournamentId, teamId,
                noAnswer ? "Mudança de datas do torneio: o líder não respondeu a tempo" : "Mudança de datas do torneio: o líder não quis continuar",
                c.RequestId, ct);
            var info = await conn.QuerySingleOrDefaultAsync<TeamInfo>(new CommandDefinition(
                "SELECT t.color_hex AS color, x.name AS tournament FROM teams t JOIN tournaments x ON x.id = t.tournament_id WHERE t.id = @T",
                new { T = teamId }, transaction: tx, cancellationToken: ct));
            var members = (await conn.QueryAsync<Guid>(new CommandDefinition(
                "SELECT DISTINCT user_id FROM team_members WHERE team_id = @T", new { T = teamId }, transaction: tx, cancellationToken: ct))).ToList();
            if (info is { } i)
            {
                foreach (var u in members)
                {
                    await NotificationStore.InsertTeamEventAsync(conn, tx, u, NotificationTypes.TeamEliminated,
                        new TeamEventData(teamId, c.TeamName, i.Color, i.Tournament, DateChangeTexts.LeftTitle,
                            DateChangeTexts.Left(i.Tournament, c.TeamName, noAnswer)));
                }
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM teams WHERE id = @T", new { T = teamId }, transaction: tx, cancellationToken: ct));
        }

        await audit.AppendAsync(conn, tx, StaffAudit.System(),
            new AuditEntry("tournament.team_left_after_dates_change", "tournament", c.TournamentId.ToString(),
                After: new { team = c.TeamName, status, refundCents = cents }), ct);
    }
}

public sealed record DateConfirmationAnswer(bool? Continue);

public sealed class DateConfirmationService(NpgsqlDataSource db, StaffAudit audit, TimeProvider clock)
{
    public static readonly ApiError NotFound = new(StatusCodes.Status404NotFound, "confirmation_not_found", "Confirmação não encontrada.");
    public static readonly ApiError AlreadyAnswered = new(StatusCodes.Status409Conflict, "confirmation_answered", "Esta confirmação já foi respondida.");
    public static readonly ApiError Expired = new(StatusCodes.Status409Conflict, "confirmation_expired", "O prazo para responder acabou: a equipa saiu do torneio e o reembolso fica registado.");

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>O líder responde. «Continuar» confirma; «não» tira a equipa e regista o reembolso total.</summary>
    public async Task<ApiError?> AnswerAsync(Guid userId, Guid id, bool? wantsToContinue, CancellationToken ct)
    {
        if (wantsToContinue is null)
        {
            return ApiError.Validation(new Dictionary<string, string[]> { ["continue"] = ["Diz se a equipa continua (sim ou não)."] });
        }

        var now = Now;
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var c = await DateConfirmations.LockAsync(conn, tx, id, ct);
        if (c is null || c.LeaderUserId != userId)
        {
            return NotFound;
        }

        if (c.Status != "pending")
        {
            return AlreadyAnswered;
        }

        if (c.DeadlineAt <= now)
        {
            await DateConfirmations.LeaveAsync(conn, tx, c, "expired", now, audit, ct);
            await tx.CommitAsync(ct);
            return Expired;
        }

        if (wantsToContinue == true)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE tournament_date_confirmations SET status = 'confirmed', decided_at = @Now WHERE id = @Id",
                new { Id = id, Now = now }, transaction: tx, cancellationToken: ct));
        }
        else
        {
            await DateConfirmations.LeaveAsync(conn, tx, c, "declined", now, audit, ct);
        }

        await tx.CommitAsync(ct);
        return null;
    }

    /// <summary>Prazo acabou sem resposta: a equipa sai e o reembolso fica registado. Devolve quantas.</summary>
    public async Task<int> ExpireDueAsync(CancellationToken ct)
    {
        var now = Now;
        await using var conn = await db.OpenConnectionAsync(ct);
        var due = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM tournament_date_confirmations WHERE status = 'pending' AND deadline_at <= @Now",
            new { Now = now }, cancellationToken: ct))).ToList();
        var n = 0;
        foreach (var id in due)
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var c = await DateConfirmations.LockAsync(conn, tx, id, ct);
            if (c is null || c.Status != "pending")
            {
                continue;
            }

            await DateConfirmations.LeaveAsync(conn, tx, c, "expired", now, audit, ct);
            await tx.CommitAsync(ct);
            n++;
        }

        return n;
    }

    public sealed class MineRow
    {
        public Guid Id { get; set; }
        public Guid TournamentId { get; set; }
        public string TournamentName { get; set; } = "";
        public string TeamName { get; set; } = "";
        public DateOnly NewStartsOn { get; set; }
        public DateOnly NewEndsOn { get; set; }
        public DateTime DeadlineAt { get; set; }
        public string Status { get; set; } = "";
    }

    public async Task<IReadOnlyList<MineRow>> MineAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<MineRow>(new CommandDefinition(
            """
            SELECT c.id, c.tournament_id, x.name AS tournament_name, c.team_name, c.new_starts_on, c.new_ends_on, c.deadline_at, c.status
            FROM tournament_date_confirmations c JOIN tournaments x ON x.id = c.tournament_id
            WHERE c.leader_user_id = @U AND c.status = 'pending'
            ORDER BY c.deadline_at
            """,
            new { U = userId }, cancellationToken: ct))).ToList();
    }
}

public static class DateConfirmationEndpoints
{
    public static void MapDateConfirmationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/my/date-confirmations", async (HttpContext ctx, DateConfirmationService svc, CancellationToken ct) =>
            ctx.UserId() is { } uid ? Results.Ok(new { items = await svc.MineAsync(uid, ct) }) : Results.Unauthorized());

        app.MapPost("/api/v1/date-confirmations/{id:guid}/answer", async (
            Guid id, DateConfirmationAnswer req, HttpContext ctx, DateConfirmationService svc, CancellationToken ct) =>
        {
            if (ctx.UserId() is not { } uid)
            {
                return Results.Unauthorized();
            }

            var error = await svc.AnswerAsync(uid, id, req.Continue, ct);
            return error is null ? Results.NoContent() : error.ToResult();
        }).RequireRateLimiting("auth");
    }

    /// <summary>Painel: ver as confirmações de um torneio (admin ou gestor do clube) e o admin ajusta o prazo.</summary>
    public static void MapStaffDateConfirmationEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/club-tournaments/{id:guid}/date-confirmations", async (Guid id, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            var club = role == "admin" ? (Guid?)null : StaffScope.ClubIdOf(ctx.User);
            if (role is not ("admin" or "manager") || (role == "manager" && club is null))
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var items = await conn.QueryAsync<ConfirmationDto>(new CommandDefinition(
                """
                SELECT c.id, c.team_name, c.status, c.deadline_at, c.new_starts_on, c.new_ends_on, c.decided_at
                FROM tournament_date_confirmations c JOIN tournaments x ON x.id = c.tournament_id
                WHERE c.tournament_id = @Id AND (@Club::uuid IS NULL OR x.club_id = @Club)
                ORDER BY c.created_at DESC, c.team_name
                """,
                new { Id = id, Club = club }, cancellationToken: ct));
            return Results.Ok(new { items });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        // O admin dá mais (ou menos) tempo às equipas que ainda não responderam: o prazo conta a partir de agora.
        g.MapPost("/club-tournaments/{id:guid}/date-confirmations/deadline", async (
            Guid id, ConfirmationDeadlineRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (req.Hours is not (>= 1 and <= DateConfirmations.MaxHours))
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["hours"] = [$"Indica entre 1 e {DateConfirmations.MaxHours} horas."] }).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var updated = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE tournament_date_confirmations SET deadline_at = @D WHERE tournament_id = @Id AND status = 'pending'",
                new { Id = id, D = now.AddHours(req.Hours!.Value) }, transaction: tx, cancellationToken: ct));
            if (updated == 0)
            {
                return DateConfirmationService.NotFound.ToResult();
            }

            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.date_confirmation_deadline", "tournament", id.ToString(), After: new { hours = req.Hours, teams = updated }), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { updated });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");
    }

    public sealed record ConfirmationDeadlineRequest(int? Hours);

    public sealed class ConfirmationDto
    {
        public Guid Id { get; set; }
        public string TeamName { get; set; } = "";
        public string Status { get; set; } = "";
        public DateTime DeadlineAt { get; set; }
        public DateOnly NewStartsOn { get; set; }
        public DateOnly NewEndsOn { get; set; }
        public DateTime? DecidedAt { get; set; }
    }
}
