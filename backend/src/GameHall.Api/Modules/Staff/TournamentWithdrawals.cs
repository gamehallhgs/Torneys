using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Formats;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

public sealed record WithdrawRequest(string? Kind, string? Reason, bool? Preview);

public sealed record GameReasonRequest(string? Reason);

public sealed record AdministrativeRequest(Guid? WinnerTeamId, string? Reason);

public sealed record SlotRequest(string? Side, Guid? TeamId);

public static class WithdrawalErrors
{
    public static readonly ApiError WrongStatus = new(StatusCodes.Status409Conflict, "withdrawal_wrong_status",
        "Só se mexe nos jogos e nas equipas com as inscrições fechadas ou com o torneio a decorrer.");

    public static readonly ApiError Suspended = new(StatusCodes.Status409Conflict, "withdrawal_suspended",
        "O torneio está suspenso.");

    public static readonly ApiError TeamNotFound = new(StatusCodes.Status404NotFound, "team_not_found",
        "Equipa não encontrada neste torneio.");

    public static readonly ApiError AlreadyWithdrawn = new(StatusCodes.Status409Conflict, "team_already_withdrawn",
        "Esta equipa já saiu do torneio.");

    public static readonly ApiError GameNotFound = new(StatusCodes.Status404NotFound, "game_not_found", "Jogo não encontrado neste torneio.");

    public static readonly ApiError AlreadyAnnulled = new(StatusCodes.Status409Conflict, "game_already_annulled",
        "Este jogo já está anulado. Repõe-no primeiro, se for preciso.");

    public static readonly ApiError NotAnnulled = new(StatusCodes.Status409Conflict, "game_not_annulled", "Este jogo não está anulado.");

    public static readonly ApiError CannotRestore = new(StatusCodes.Status409Conflict, "game_cannot_restore",
        "Este jogo foi decidido administrativamente ou tem uma equipa que saiu: não se pode repor.");

    public static readonly ApiError HasResult = new(StatusCodes.Status409Conflict, "game_has_result",
        "O jogo já tem resultado. Anula-o primeiro, se for preciso.");

    public static readonly ApiError Running = new(StatusCodes.Status409Conflict, "game_running", "O jogo está a decorrer.");

    public static readonly ApiError TeamsUnknown = new(StatusCodes.Status409Conflict, "game_teams_unknown",
        "O jogo ainda não tem as duas equipas definidas.");

    public static readonly ApiError SlotNotOpen = new(StatusCodes.Status409Conflict, "slot_not_open",
        "Esse lugar do jogo já tem equipa fixa ou o jogo já não está por jogar.");

    public static readonly ApiError SlotInvalidTeam = new(StatusCodes.Status409Conflict, "slot_invalid_team",
        "Essa equipa não pode ocupar o lugar (não está confirmada, já saiu ou é a outra equipa do jogo).");

    public const string RefundNotice =
        "Se o motivo não for válido, a equipa tem direito a reembolso e és tu que tens de a reembolsar. "
        + "Se a equipa contestar junto da GameHall e a contestação for justa, o reembolso faz-se nessa altura.";
}

/// <summary>
/// Equipa que se retira e alterações manuais aos jogos (14i). Só o gestor do clube mexe; o admin só vê a lista de equipas.
/// </summary>
public static class TournamentWithdrawalEndpoints
{
    private sealed class TInfo
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public bool Suspended { get; set; }
    }

    private sealed class GRow
    {
        public Guid Id { get; set; }
        public string Stage { get; set; } = "";
        public string? GroupName { get; set; }
        public int MatchNumber { get; set; }
        public int? TieNumber { get; set; }
        public int Leg { get; set; }
        public Guid? HomeTeamId { get; set; }
        public Guid? AwayTeamId { get; set; }
        public string Status { get; set; } = "";
        public string? HomeSource { get; set; }
        public string? AwaySource { get; set; }
        public bool Annulled { get; set; }
        public bool DecidedAdministratively { get; set; }
        public int? HomeGoals { get; set; }
        public int? AwayGoals { get; set; }
    }

    private sealed class TeamRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public bool Confirmed { get; set; }
        public bool Withdrawn { get; set; }
        public string? WithdrawnKind { get; set; }
        public string? WithdrawnReason { get; set; }
        public DateTime? WithdrawnAt { get; set; }
    }

    private const string GameSql =
        """
        SELECT id, stage, group_name, match_number, tie_number, leg::int AS leg, home_team_id, away_team_id, status,
               home_source, away_source, (annulled_at IS NOT NULL) AS annulled, decided_administratively, home_goals, away_goals
        FROM games WHERE tournament_id = @Id
        """;

    private static WithdrawalGame ToPure(GRow g) => new(
        g.Id, g.Stage, g.GroupName, g.MatchNumber, g.TieNumber, g.Leg, g.HomeTeamId, g.AwayTeamId, g.Status,
        g.HomeSource, g.AwaySource, g.Annulled);

    private static Task<TInfo?> FindAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid club, bool lockRow, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<TInfo>(new CommandDefinition(
            "SELECT id, name, status, (suspended_at IS NOT NULL) AS suspended FROM tournaments "
            + "WHERE id = @Id AND status <> 'draft' AND club_id = @Club" + (lockRow ? " FOR UPDATE" : ""),
            new { Id = id, Club = club }, transaction: tx, cancellationToken: ct));

    private static async Task<List<GRow>> GamesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct) =>
        (await conn.QueryAsync<GRow>(new CommandDefinition(GameSql, new { Id = id }, transaction: tx, cancellationToken: ct))).ToList();

    private static async Task<Dictionary<Guid, string>> NamesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct) =>
        (await conn.QueryAsync<TeamRow>(new CommandDefinition(
            "SELECT id, name FROM teams WHERE tournament_id = @Id", new { Id = id }, transaction: tx, cancellationToken: ct)))
        .ToDictionary(x => x.Id, x => x.Name);

    private static async Task<HashSet<Guid>> WithdrawnAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct) =>
        (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM teams WHERE tournament_id = @Id AND withdrawn_at IS NOT NULL",
            new { Id = id }, transaction: tx, cancellationToken: ct))).ToHashSet();

    private static ApiError? CheckOpen(TInfo t)
    {
        if (t.Status is not ("registration_closed" or "ongoing"))
        {
            return WithdrawalErrors.WrongStatus;
        }

        return t.Suspended ? WithdrawalErrors.Suspended : null;
    }

    private static (Guid? Club, ApiError? Error) ManagerClub(HttpContext ctx) =>
        StaffScope.ClubIdOf(ctx.User) is { } c ? ((Guid?)c, (ApiError?)null) : ((Guid?)null, (ApiError?)StaffErrors.NotFound);

    private static ApiError? RequireReason(string? reason, out string clean)
    {
        clean = (reason ?? "").Trim();
        if (clean.Length == 0)
        {
            return ApiError.Validation(new Dictionary<string, string[]> { ["reason"] = ["Indica o motivo."] });
        }

        if (clean.Length > 500)
        {
            return ApiError.Validation(new Dictionary<string, string[]> { ["reason"] = ["O motivo tem no máximo 500 caracteres."] });
        }

        return null;
    }

    private static async Task ApplyAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, IReadOnlyList<GRow> rows, IReadOnlyList<WithdrawalChange> changes,
        IReadOnlyList<SlotFill> fills, string reason, DateTime now, CancellationToken ct)
    {
        var pure = rows.Select(ToPure).ToList();
        foreach (var c in changes)
        {
            var row = rows.First(x => x.Id == c.GameId);
            switch (c.Kind)
            {
                case "annul":
                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        UPDATE games SET status_before_annul = status, status = 'cancelled', annulled_at = @Now,
                               admin_reason = @Reason, updated_at = @Now
                        WHERE id = @Id AND annulled_at IS NULL
                        """,
                        new { Id = c.GameId, Now = now, Reason = reason }, transaction: tx, cancellationToken: ct));
                    break;
                case "admin_win":
                    var homeWins = c.Winner == row.HomeTeamId;
                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        UPDATE games SET status = 'finished', home_goals = @H, away_goals = @A, home_penalties = NULL, away_penalties = NULL,
                               decided_administratively = true, admin_winner_team_id = @W, admin_reason = @Reason, updated_at = @Now
                        WHERE id = @Id
                        """,
                        new { Id = c.GameId, H = homeWins ? 1 : 0, A = homeWins ? 0 : 1, W = c.Winner, Now = now, Reason = reason },
                        transaction: tx, cancellationToken: ct));
                    break;
                case "admin_skip":
                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        UPDATE games SET status_before_annul = status, status = 'cancelled', annulled_at = @Now,
                               decided_administratively = true, admin_winner_team_id = @W, admin_reason = @Reason, updated_at = @Now
                        WHERE id = @Id AND annulled_at IS NULL
                        """,
                        new { Id = c.GameId, W = c.Winner, Now = now, Reason = reason }, transaction: tx, cancellationToken: ct));
                    break;
            }

            if (c.Kind is "admin_win" or "admin_skip")
            {
                var tieIds = Withdrawal.TieOf(pure, ToPure(row)).Select(x => x.Id).ToArray();
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE games SET admin_winner_team_id = @W WHERE id = ANY(@Ids) AND admin_winner_team_id IS NULL",
                    new { W = c.Winner, Ids = tieIds }, transaction: tx, cancellationToken: ct));
            }
        }

        foreach (var f in fills)
        {
            var column = f.Side == "home" ? "home_team_id" : "away_team_id";
            await conn.ExecuteAsync(new CommandDefinition(
                $"UPDATE games SET {column} = @T, updated_at = @Now WHERE id = @Id AND {column} IS NULL",
                new { Id = f.GameId, T = f.TeamId, Now = now }, transaction: tx, cancellationToken: ct));
        }
    }

    private static object PlanDto(
        IReadOnlyList<WithdrawalChange> changes, IReadOnlyList<SlotFill> fills, IReadOnlyList<string> notes,
        IReadOnlyList<GRow> rows, IReadOnlyDictionary<Guid, string> names)
    {
        int NumberOf(Guid id) => rows.First(x => x.Id == id).MatchNumber;
        string NameOf(Guid? id) => id is { } k && names.TryGetValue(k, out var n) ? n : "";
        return new
        {
            changes = changes.Select(c => new
            {
                gameId = c.GameId, matchNumber = NumberOf(c.GameId), kind = c.Kind, winnerTeamId = c.Winner, winnerName = NameOf(c.Winner),
            }),
            fills = fills.Select(f => new
            {
                gameId = f.GameId, matchNumber = NumberOf(f.GameId), side = f.Side, teamId = f.TeamId, teamName = NameOf(f.TeamId),
            }),
            notes,
        };
    }

    public static void MapWithdrawalEndpoints(this RouteGroupBuilder g)
    {
        // Equipas confirmadas com o estado de saída (o admin também vê).
        g.MapGet("/club-tournaments/{id:guid}/roster", async (Guid id, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            Guid? club = null;
            if (role == "manager")
            {
                club = StaffScope.ClubIdOf(ctx.User);
                if (club is null)
                {
                    return StaffErrors.NotFound.ToResult();
                }
            }
            else if (role != "admin")
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<TInfo>(new CommandDefinition(
                "SELECT id, name, status, (suspended_at IS NOT NULL) AS suspended FROM tournaments "
                + "WHERE id = @Id AND status <> 'draft' AND (@Club::uuid IS NULL OR club_id = @Club)",
                new { Id = id, Club = club }, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var rows = await conn.QueryAsync<TeamRow>(new CommandDefinition(
                """
                SELECT id, name, (confirmed_at IS NOT NULL) AS confirmed, (withdrawn_at IS NOT NULL) AS withdrawn,
                       withdrawn_kind, withdrawn_reason, withdrawn_at
                FROM teams WHERE tournament_id = @Id AND confirmed_at IS NOT NULL
                ORDER BY confirmed_at, created_at, id
                """,
                new { Id = id }, cancellationToken: ct));
            return Results.Ok(new
            {
                canEdit = role == "manager" && CheckOpen(t) is null,
                items = rows.Select(x => new { x.Id, x.Name, x.Withdrawn, x.WithdrawnKind, x.WithdrawnReason, x.WithdrawnAt }),
            });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        // Retirar uma equipa. Com «preview» só mostra o que mudaria.
        g.MapPost("/club-tournaments/{id:guid}/teams/{teamId:guid}/withdraw", async (
            Guid id, Guid teamId, WithdrawRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock,
            CancellationToken ct) =>
        {
            var fields = new Dictionary<string, string[]>();
            if (req.Kind is not ("voluntary" or "manager"))
            {
                fields["kind"] = ["Indica se a equipa pediu para sair ou se a retiras tu."];
            }

            var reasonError = RequireReason(req.Reason, out var reason);
            if (reasonError is not null)
            {
                fields["reason"] = [reason.Length > 500 ? "O motivo tem no máximo 500 caracteres." : "Indica o motivo."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var (club, scopeError) = ManagerClub(ctx);
            if (scopeError is not null || club is null)
            {
                return (scopeError ?? StaffErrors.NotFound).ToResult();
            }

            var preview = req.Preview == true;
            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club.Value, !preview, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckOpen(t) is { } closed)
            {
                return closed.ToResult();
            }

            var team = await conn.QuerySingleOrDefaultAsync<TeamRow>(new CommandDefinition(
                """
                SELECT id, name, (confirmed_at IS NOT NULL) AS confirmed, (withdrawn_at IS NOT NULL) AS withdrawn
                FROM teams WHERE id = @T AND tournament_id = @Id AND confirmed_at IS NOT NULL
                """,
                new { T = teamId, Id = id }, transaction: tx, cancellationToken: ct));
            if (team is null)
            {
                return WithdrawalErrors.TeamNotFound.ToResult();
            }

            if (team.Withdrawn)
            {
                return WithdrawalErrors.AlreadyWithdrawn.ToResult();
            }

            var rows = await GamesAsync(conn, tx, id, ct);
            var names = await NamesAsync(conn, tx, id, ct);
            var already = await WithdrawnAsync(conn, tx, id, ct);
            var plan = Withdrawal.Plan(rows.Select(ToPure).ToList(), teamId, already);
            var dto = PlanDto(plan.Changes, plan.Fills, plan.Notes, rows, names);
            var notice = req.Kind == "manager" ? WithdrawalErrors.RefundNotice : null;
            if (preview)
            {
                return Results.Ok(new { preview = true, team = new { team.Id, team.Name }, plan = dto, refundNotice = notice });
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE teams SET withdrawn_at = @Now, withdrawn_kind = @Kind, withdrawn_reason = @Reason WHERE id = @T",
                new { T = teamId, Now = now, Kind = req.Kind, Reason = reason }, transaction: tx, cancellationToken: ct));
            await ApplyAsync(conn, tx, rows, plan.Changes, plan.Fills, reason, now, ct);
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.team_withdrawn", "team", teamId.ToString(),
                    Before: new { withdrawn = false },
                    After: new
                    {
                        withdrawn = true, kind = req.Kind, team = team.Name, tournament = t.Name,
                        gamesChanged = plan.Changes.Count, slotsFilled = plan.Fills.Count,
                    },
                    Reason: reason, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { preview = false, team = new { team.Id, team.Name }, plan = dto, refundNotice = notice });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Anular um jogo (deixa de contar).
        g.MapPost("/club-tournaments/{id:guid}/games/{gameId:guid}/annul", async (
            Guid id, Guid gameId, GameReasonRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (RequireReason(req.Reason, out var reason) is { } bad)
            {
                return bad.ToResult();
            }

            var (club, scopeError) = ManagerClub(ctx);
            if (scopeError is not null || club is null)
            {
                return (scopeError ?? StaffErrors.NotFound).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club.Value, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckOpen(t) is { } closed)
            {
                return closed.ToResult();
            }

            var game = (await GamesAsync(conn, tx, id, ct)).FirstOrDefault(x => x.Id == gameId);
            if (game is null)
            {
                return WithdrawalErrors.GameNotFound.ToResult();
            }

            if (game.Annulled)
            {
                return WithdrawalErrors.AlreadyAnnulled.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE games SET status_before_annul = status, status = 'cancelled', annulled_at = @Now,
                       admin_reason = @Reason, updated_at = @Now
                WHERE id = @Id
                """,
                new { Id = gameId, Now = now, Reason = reason }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("game.annulled", "game", gameId.ToString(),
                    Before: new { status = game.Status }, After: new { status = "cancelled", match = game.MatchNumber, tournament = t.Name },
                    Reason: reason, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { gameId, status = "cancelled" });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Repor um jogo anulado.
        g.MapPost("/club-tournaments/{id:guid}/games/{gameId:guid}/restore", async (
            Guid id, Guid gameId, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var (club, scopeError) = ManagerClub(ctx);
            if (scopeError is not null || club is null)
            {
                return (scopeError ?? StaffErrors.NotFound).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club.Value, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckOpen(t) is { } closed)
            {
                return closed.ToResult();
            }

            var game = (await GamesAsync(conn, tx, id, ct)).FirstOrDefault(x => x.Id == gameId);
            if (game is null)
            {
                return WithdrawalErrors.GameNotFound.ToResult();
            }

            if (!game.Annulled)
            {
                return WithdrawalErrors.NotAnnulled.ToResult();
            }

            var out_ = await WithdrawnAsync(conn, tx, id, ct);
            if (game.DecidedAdministratively
                || (game.HomeTeamId is { } h && out_.Contains(h)) || (game.AwayTeamId is { } a && out_.Contains(a)))
            {
                return WithdrawalErrors.CannotRestore.ToResult();
            }

            var restored = await conn.ExecuteScalarAsync<string>(new CommandDefinition(
                """
                UPDATE games SET status = COALESCE(status_before_annul, 'scheduled'), annulled_at = NULL, status_before_annul = NULL,
                       admin_reason = NULL, updated_at = @Now
                WHERE id = @Id RETURNING status
                """,
                new { Id = gameId, Now = now }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("game.restored", "game", gameId.ToString(),
                    Before: new { status = "cancelled" }, After: new { status = restored, match = game.MatchNumber, tournament = t.Name },
                    ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { gameId, status = restored });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Decidir um jogo administrativamente (o gestor escolhe o vencedor).
        g.MapPost("/club-tournaments/{id:guid}/games/{gameId:guid}/administrative", async (
            Guid id, Guid gameId, AdministrativeRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (RequireReason(req.Reason, out var reason) is { } bad)
            {
                return bad.ToResult();
            }

            if (req.WinnerTeamId is not { } winner)
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["winnerTeamId"] = ["Escolhe a equipa vencedora."] }).ToResult();
            }

            var (club, scopeError) = ManagerClub(ctx);
            if (scopeError is not null || club is null)
            {
                return (scopeError ?? StaffErrors.NotFound).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club.Value, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckOpen(t) is { } closed)
            {
                return closed.ToResult();
            }

            var rows = await GamesAsync(conn, tx, id, ct);
            var game = rows.FirstOrDefault(x => x.Id == gameId);
            if (game is null)
            {
                return WithdrawalErrors.GameNotFound.ToResult();
            }

            if (game.Annulled)
            {
                return WithdrawalErrors.AlreadyAnnulled.ToResult();
            }

            if (game.Status == "running")
            {
                return WithdrawalErrors.Running.ToResult();
            }

            if (game.Status == "finished")
            {
                return WithdrawalErrors.HasResult.ToResult();
            }

            if (game.HomeTeamId is null || game.AwayTeamId is null)
            {
                return WithdrawalErrors.TeamsUnknown.ToResult();
            }

            if (winner != game.HomeTeamId && winner != game.AwayTeamId)
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["winnerTeamId"] = ["A vencedora tem de ser uma das duas equipas do jogo."] }).ToResult();
            }

            var names = await NamesAsync(conn, tx, id, ct);
            var already = await WithdrawnAsync(conn, tx, id, ct);
            var changes = new List<WithdrawalChange>();
            var fills = new List<SlotFill>();
            if (Withdrawal.IsKnockout(game.Stage))
            {
                var (c, f) = Withdrawal.DecideTie(rows.Select(ToPure).ToList(), ToPure(game), winner);
                changes.AddRange(c);
                fills.AddRange(f.Where(x => !already.Contains(x.TeamId)));
            }
            else
            {
                changes.Add(new WithdrawalChange(game.Id, "admin_win", winner));
            }

            await ApplyAsync(conn, tx, rows, changes, fills, reason, now, ct);
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("game.decided_administratively", "game", gameId.ToString(),
                    Before: new { status = game.Status },
                    After: new
                    {
                        winner = names.GetValueOrDefault(winner, ""), match = game.MatchNumber, tournament = t.Name,
                        gamesChanged = changes.Count, slotsFilled = fills.Count,
                    },
                    Reason: reason, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { gameId, plan = PlanDto(changes, fills, new List<string>(), rows, names) });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Pôr uma equipa num lugar ainda simbólico de um jogo («1.º Grupo A», «Vencedor do jogo 5»).
        g.MapPut("/club-tournaments/{id:guid}/games/{gameId:guid}/teams", async (
            Guid id, Guid gameId, SlotRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock,
            CancellationToken ct) =>
        {
            var fields = new Dictionary<string, string[]>();
            if (req.Side is not ("home" or "away"))
            {
                fields["side"] = ["Indica o lado: «home» ou «away»."];
            }

            if (req.TeamId is null)
            {
                fields["teamId"] = ["Escolhe a equipa."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var (club, scopeError) = ManagerClub(ctx);
            if (scopeError is not null || club is null)
            {
                return (scopeError ?? StaffErrors.NotFound).ToResult();
            }

            var teamId = req.TeamId!.Value;
            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club.Value, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckOpen(t) is { } closed)
            {
                return closed.ToResult();
            }

            var game = (await GamesAsync(conn, tx, id, ct)).FirstOrDefault(x => x.Id == gameId);
            if (game is null)
            {
                return WithdrawalErrors.GameNotFound.ToResult();
            }

            var home = req.Side == "home";
            var source = home ? game.HomeSource : game.AwaySource;
            if (source is null || game.Status != "scheduled" || game.Annulled)
            {
                return WithdrawalErrors.SlotNotOpen.ToResult();
            }

            var valid = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM teams WHERE id = @T AND tournament_id = @Id AND confirmed_at IS NOT NULL AND withdrawn_at IS NULL)",
                new { T = teamId, Id = id }, transaction: tx, cancellationToken: ct));
            var other = home ? game.AwayTeamId : game.HomeTeamId;
            if (!valid || other == teamId)
            {
                return WithdrawalErrors.SlotInvalidTeam.ToResult();
            }

            var before = home ? game.HomeTeamId : game.AwayTeamId;
            var column = home ? "home_team_id" : "away_team_id";
            await conn.ExecuteAsync(new CommandDefinition(
                $"UPDATE games SET {column} = @T, updated_at = @Now WHERE id = @Id",
                new { Id = gameId, T = teamId, Now = now }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("game.slot_set", "game", gameId.ToString(),
                    Before: new { side = req.Side, teamId = before },
                    After: new { side = req.Side, teamId, source, match = game.MatchNumber, tournament = t.Name }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { gameId, side = req.Side, teamId });
        }).RequireAuthorization(StaffSessionService.PolicyManager);
    }
}
