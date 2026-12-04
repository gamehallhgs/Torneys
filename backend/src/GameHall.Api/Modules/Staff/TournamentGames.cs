using System.Text.Json;
using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Formats;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

public sealed record GamesPreviewRequest(GenerationSpec? Spec);

public sealed record GamesGenerateRequest(GenerationSpec? Spec, bool? Replace);

public sealed record DurationsRequest(
    int? PartMinutes, int? BreakMinutes, bool? ExtraTimeEnabled, int? ExtraPartMinutes, int? ExtraPauseMinutes, bool? NeutralField);

public static class GenerationErrors
{
    public static readonly ApiError WrongStatus = new(StatusCodes.Status409Conflict, "generation_wrong_status",
        "Os jogos só se geram depois de as inscrições fecharem e antes de o torneio começar.");

    public static readonly ApiError Suspended = new(StatusCodes.Status409Conflict, "generation_suspended",
        "O torneio está suspenso: não é possível gerar jogos.");

    public static ApiError TooFewTeams(int have, int need) => new(StatusCodes.Status409Conflict, "generation_too_few_teams",
        $"Há {have} equipa(s) confirmada(s) e o mínimo do torneio é {need}.");

    public static readonly ApiError HasResults = new(StatusCodes.Status409Conflict, "generation_has_results",
        "Já há jogos com resultado: não é possível voltar a gerar nem apagar os jogos.");

    public static readonly ApiError AlreadyGenerated = new(StatusCodes.Status409Conflict, "games_already_generated",
        "Já existem jogos gerados. Confirma que queres substituí-los (as horas e os campos já definidos perdem-se).");

    public static readonly ApiError NothingGenerated = new(StatusCodes.Status409Conflict, "games_not_generated",
        "Ainda não há jogos gerados.");

    public static readonly ApiError DurationsLocked = new(StatusCodes.Status409Conflict, "durations_locked",
        "O torneio já começou: as durações e o campo neutro já não se podem alterar.");

    public static readonly ApiError SpecRequired = new(StatusCodes.Status400BadRequest, "spec_required",
        "Indica a configuração do formato.");
}

/// <summary>
/// Gerar e publicar os jogos de um torneio (14f-2). Só o gestor do clube gera; o admin só vê.
/// Os jogos gerados ficam escondidos dos jogadores até o gestor os publicar.
/// </summary>
public static class TournamentGameEndpoints
{
    private sealed class Info
    {
        public Guid Id { get; set; }
        public Guid ClubId { get; set; }
        public string Name { get; set; } = "";
        public string Format { get; set; } = "";
        public string Status { get; set; } = "";
        public bool Suspended { get; set; }
        public int MinTeams { get; set; }
        public bool NeutralField { get; set; }
        public string Sport { get; set; } = "";
        public int PartMinutes { get; set; }
        public int BreakMinutes { get; set; }
        public bool ExtraTimeEnabled { get; set; }
        public int ExtraPartMinutes { get; set; }
        public int ExtraPauseMinutes { get; set; }
        public DateTime? GamesGeneratedAt { get; set; }
        public DateTime? GamesPublishedAt { get; set; }
        public string? FormatConfig { get; set; }
    }

    private sealed class TeamItem
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class GameItem
    {
        public Guid Id { get; set; }
        public int MatchNumber { get; set; }
        public string Stage { get; set; } = "";
        public string? GroupName { get; set; }
        public int RoundNumber { get; set; }
        public string? RoundLabel { get; set; }
        public Guid? HomeTeamId { get; set; }
        public Guid? AwayTeamId { get; set; }
        public string? HomeName { get; set; }
        public string? AwayName { get; set; }
        public string? HomeSource { get; set; }
        public string? AwaySource { get; set; }
        public int Leg { get; set; }
        public int? TieNumber { get; set; }
        public DateTime? ScheduledAt { get; set; }
        public string? FieldName { get; set; }
        public string Status { get; set; } = "";
        public int? HomeGoals { get; set; }
        public int? AwayGoals { get; set; }
        public bool Annulled { get; set; }
        public bool DecidedAdministratively { get; set; }
        public string? AdminReason { get; set; }
        public Guid? AdminWinnerTeamId { get; set; }
        public bool HomeWithdrawn { get; set; }
        public bool AwayWithdrawn { get; set; }
    }

    public static string FormatKind(string tournamentFormat) => tournamentFormat switch
    {
        "single_elimination" => "knockout",
        "groups_knockout" => "groups",
        "league_knockout" => "league_knockout",
        _ => "league",
    };

    private const string InfoSql =
        """
        SELECT t.id, t.club_id, t.name, t.format, t.status, (t.suspended_at IS NOT NULL) AS suspended, t.min_teams, t.neutral_field,
               t.sport, t.part_minutes::int AS part_minutes, t.break_minutes::int AS break_minutes, t.extra_time_enabled,
               t.extra_part_minutes::int AS extra_part_minutes, t.extra_pause_minutes::int AS extra_pause_minutes,
               t.games_generated_at, t.games_published_at, t.format_config::text AS format_config
        FROM tournaments t
        WHERE t.id = @Id AND t.status <> 'draft' AND (@Club::uuid IS NULL OR t.club_id = @Club)
        """;

    private static Task<Info?> FindAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, Guid? club, bool lockRow, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<Info>(new CommandDefinition(
            InfoSql + (lockRow ? "\nFOR UPDATE OF t" : ""), new { Id = id, Club = club }, transaction: tx, cancellationToken: ct));

    private static async Task<List<TeamItem>> ConfirmedAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, CancellationToken ct) =>
        (await conn.QueryAsync<TeamItem>(new CommandDefinition(
            "SELECT id, name FROM teams WHERE tournament_id = @Id AND confirmed_at IS NOT NULL AND withdrawn_at IS NULL ORDER BY confirmed_at, created_at, id",
            new { Id = id }, transaction: tx, cancellationToken: ct))).ToList();

    private static Durations DurationsOf(Info t) =>
        new(t.PartMinutes, t.BreakMinutes, t.ExtraTimeEnabled, t.ExtraPartMinutes, t.ExtraPauseMinutes);

    /// <summary>As durações e o campo neutro fixam-se quando o primeiro jogo começa (ou o torneio já acabou/foi cancelado).</summary>
    private static async Task<bool> DurationsLockedAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Info t, CancellationToken ct) =>
        t.Status is "ongoing" or "finished" or "cancelled"
        || await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM games WHERE tournament_id = @Id AND status IN ('running', 'finished'))",
            new { Id = t.Id }, transaction: tx, cancellationToken: ct));

    private static Task<bool> HasResultsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, CancellationToken ct) =>
        conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            """
            SELECT EXISTS (SELECT 1 FROM games WHERE tournament_id = @Id
                           AND (status IN ('running', 'finished') OR home_goals IS NOT NULL OR away_goals IS NOT NULL))
            """,
            new { Id = id }, transaction: tx, cancellationToken: ct));

    /// <summary>Regras de quando se podem gerar jogos (sem olhar a resultados). Null = pode.</summary>
    public static ApiError? CheckEligible(string status, bool suspended, int confirmed, int minTeams)
    {
        if (status != "registration_closed")
        {
            return GenerationErrors.WrongStatus;
        }

        if (suspended)
        {
            return GenerationErrors.Suspended;
        }

        var need = Math.Max(2, minTeams);
        return confirmed < need ? GenerationErrors.TooFewTeams(confirmed, need) : null;
    }

    private static object GameDto(GameItem g) => new
    {
        g.Id, g.MatchNumber, g.Stage, g.GroupName, g.RoundNumber, g.RoundLabel,
        Home = g.HomeTeamId is { } h ? new { Id = h, Name = g.HomeName } : null,
        Away = g.AwayTeamId is { } a ? new { Id = a, Name = g.AwayName } : null,
        g.HomeSource, g.AwaySource, g.Leg, g.TieNumber, g.ScheduledAt, g.FieldName, g.Status, g.HomeGoals, g.AwayGoals,
        g.Annulled, g.DecidedAdministratively, g.AdminReason, g.AdminWinnerTeamId, g.HomeWithdrawn, g.AwayWithdrawn,
    };

    private static object PreviewDto(GeneratedGame g, IReadOnlyDictionary<string, string> names) => new
    {
        g.MatchNumber, g.Stage, g.GroupName, g.RoundNumber, g.RoundLabel,
        Home = g.HomeTeam is { } h ? new { Id = h, Name = names.GetValueOrDefault(h, h) } : null,
        Away = g.AwayTeam is { } a ? new { Id = a, Name = names.GetValueOrDefault(a, a) } : null,
        g.HomeSource, g.AwaySource, g.Leg, g.TieNumber,
    };

    private static (Guid? Club, bool IsManager, ApiError? Error) Scope(HttpContext ctx)
    {
        var role = StaffScope.RoleOf(ctx.User);
        if (role == "manager")
        {
            if (StaffScope.ClubIdOf(ctx.User) is { } c)
            {
                return ((Guid?)c, true, (ApiError?)null);
            }

            return ((Guid?)null, true, (ApiError?)StaffErrors.NotFound);
        }

        if (role == "admin")
        {
            return ((Guid?)null, false, (ApiError?)null);
        }

        return ((Guid?)null, false, (ApiError?)StaffErrors.NotFound);
    }

    private static GenerationSpec Normalize(GenerationSpec spec, string format) => spec with
    {
        Format = format,
        ByeMode = spec.ByeMode ?? "registration",
        Hosting = spec.Hosting ?? "manual",
        Pairing = spec.Pairing ?? "registration",
    };

    public static void MapTournamentGameEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/club-tournaments/{id:guid}/generation", async (Guid id, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var (club, isManager, error) = Scope(ctx);
            if (error is not null)
            {
                return error.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var t = await FindAsync(conn, null, id, club, false, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var teams = await ConfirmedAsync(conn, null, id, ct);
            var blocked = CheckEligible(t.Status, t.Suspended, teams.Count, t.MinTeams);
            var count = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM games WHERE tournament_id = @Id AND generated", new { Id = id }, cancellationToken: ct));
            var hasResults = await HasResultsAsync(conn, null, id, ct);
            return Results.Ok(new
            {
                tournament = new { t.Id, t.Name, t.Status, t.Suspended, t.MinTeams, t.NeutralField, Format = FormatKind(t.Format) },
                durations = DurationSettings.DurationsDto(DurationsOf(t)),
                durationsLocked = await DurationsLockedAsync(conn, null, t, ct),
                hasKnockout = MatchDurations.FormatHasKnockout(t.Format),
                defaults = DurationSettings.DurationsDto((await DurationSettings.ReadAsync(conn, null, ct)).BySport[t.Sport]),
                limits = DurationSettings.LimitsDto(),
                canEdit = isManager,
                eligible = blocked is null && (!hasResults),
                blockedCode = blocked?.Code ?? (hasResults ? GenerationErrors.HasResults.Code : null),
                blockedMessage = blocked?.Message ?? (hasResults ? GenerationErrors.HasResults.Message : null),
                teams = teams.Select(x => new { x.Id, x.Name }),
                generated = count > 0,
                gameCount = count,
                hasResults,
                generatedAt = t.GamesGeneratedAt,
                publishedAt = t.GamesPublishedAt,
                published = t.GamesPublishedAt != null,
                config = t.FormatConfig is null ? (JsonElement?)null : JsonDocument.Parse(t.FormatConfig).RootElement,
            });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapGet("/club-tournaments/{id:guid}/games", async (Guid id, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var (club, _, error) = Scope(ctx);
            if (error is not null)
            {
                return error.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var t = await FindAsync(conn, null, id, club, false, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var rows = await conn.QueryAsync<GameItem>(new CommandDefinition(
                """
                SELECT g.id, g.match_number, g.stage, g.group_name, g.round_number, g.round_label,
                       g.home_team_id, g.away_team_id, h.name AS home_name, a.name AS away_name, g.home_source, g.away_source,
                       g.leg::int AS leg, g.tie_number, g.scheduled_at, g.field_name, g.status, g.home_goals, g.away_goals,
                       (g.annulled_at IS NOT NULL) AS annulled, g.decided_administratively, g.admin_reason, g.admin_winner_team_id,
                       (h.withdrawn_at IS NOT NULL) AS home_withdrawn, (a.withdrawn_at IS NOT NULL) AS away_withdrawn
                FROM games g
                LEFT JOIN teams h ON h.id = g.home_team_id
                LEFT JOIN teams a ON a.id = g.away_team_id
                WHERE g.tournament_id = @Id
                ORDER BY g.match_number
                """,
                new { Id = id }, cancellationToken: ct));
            return Results.Ok(new { published = t.GamesPublishedAt != null, items = rows.Select(GameDto) });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        // Pré-visualização dos jogos que sairiam (não grava nada).
        g.MapPost("/club-tournaments/{id:guid}/generation/preview", async (
            Guid id, GamesPreviewRequest req, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            if (req.Spec is null)
            {
                return GenerationErrors.SpecRequired.ToResult();
            }

            var (club, _, error) = Scope(ctx);
            if (error is not null)
            {
                return error.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var t = await FindAsync(conn, null, id, club, false, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var teams = await ConfirmedAsync(conn, null, id, ct);
            var blocked = CheckEligible(t.Status, t.Suspended, teams.Count, t.MinTeams);
            if (blocked is not null)
            {
                return blocked.ToResult();
            }

            var spec = Normalize(req.Spec, FormatKind(t.Format));
            var seed = spec.Seed ?? Random.Shared.Next();
            try
            {
                var games = GameGeneration.Build(teams.Select(x => x.Id.ToString()).ToList(), spec, seed);
                var names = teams.ToDictionary(x => x.Id.ToString(), x => x.Name);
                return Results.Ok(new { seed, gameCount = games.Count, items = games.Select(x => PreviewDto(x, names)) });
            }
            catch (GenerationException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Gerar (ou voltar a gerar) os jogos.
        g.MapPost("/club-tournaments/{id:guid}/generation", async (
            Guid id, GamesGenerateRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (req.Spec is null)
            {
                return GenerationErrors.SpecRequired.ToResult();
            }

            var (club, _, error) = Scope(ctx);
            if (error is not null || club is null)
            {
                return (error ?? StaffErrors.NotFound).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var teams = await ConfirmedAsync(conn, tx, id, ct);
            var blocked = CheckEligible(t.Status, t.Suspended, teams.Count, t.MinTeams);
            if (blocked is not null)
            {
                return blocked.ToResult();
            }

            if (await HasResultsAsync(conn, tx, id, ct))
            {
                return GenerationErrors.HasResults.ToResult();
            }

            var existing = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM games WHERE tournament_id = @Id AND generated", new { Id = id }, transaction: tx, cancellationToken: ct));
            if (existing > 0 && req.Replace != true)
            {
                return GenerationErrors.AlreadyGenerated.ToResult();
            }

            var spec = Normalize(req.Spec, FormatKind(t.Format));
            var seed = spec.Seed ?? Random.Shared.Next();
            IReadOnlyList<GeneratedGame> games;
            try
            {
                games = GameGeneration.Build(teams.Select(x => x.Id.ToString()).ToList(), spec, seed);
            }
            catch (GenerationException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM games WHERE tournament_id = @Id AND generated", new { Id = id }, transaction: tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO games (id, tournament_id, stage, group_name, round_number, round_label, match_number, home_team_id, away_team_id,
                                   status, leg, tie_number, home_source, away_source, generated)
                VALUES (@Id, @T, @Stage, @GroupName, @RoundNumber, @RoundLabel, @MatchNumber, @Home, @Away,
                        'scheduled', @Leg, @Tie, @HomeSource, @AwaySource, true)
                """,
                games.Select(x => new
                {
                    Id = Guid.NewGuid(), T = id, x.Stage, x.GroupName, x.RoundNumber, x.RoundLabel, x.MatchNumber,
                    Home = x.HomeTeam is null ? (Guid?)null : Guid.Parse(x.HomeTeam),
                    Away = x.AwayTeam is null ? (Guid?)null : Guid.Parse(x.AwayTeam),
                    x.Leg, Tie = x.TieNumber, x.HomeSource, x.AwaySource,
                }).ToList(),
                transaction: tx, cancellationToken: ct));

            var config = JsonSerializer.Serialize(spec with { Seed = seed }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE tournaments SET format_config = @Config::jsonb, games_generated_at = @Now, updated_at = @Now WHERE id = @Id",
                new { Id = id, Config = config, Now = now }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.games_generated", "tournament", id.ToString(),
                    After: new { name = t.Name, format = spec.Format, games = games.Count, replaced = existing > 0 }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { seed, gameCount = games.Count, replaced = existing > 0 });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Durações, prolongamento e campo neutro do torneio (até o primeiro jogo começar).
        g.MapPatch("/club-tournaments/{id:guid}/durations", async (
            Guid id, DurationsRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var (club, _, error) = Scope(ctx);
            if (error is not null || club is null)
            {
                return (error ?? StaffErrors.NotFound).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (await DurationsLockedAsync(conn, tx, t, ct))
            {
                return GenerationErrors.DurationsLocked.ToResult();
            }

            var before = DurationsOf(t);
            var next = new Durations(
                req.PartMinutes ?? before.PartMinutes, req.BreakMinutes ?? before.BreakMinutes, req.ExtraTimeEnabled ?? before.ExtraTimeEnabled,
                req.ExtraPartMinutes ?? before.ExtraPartMinutes, req.ExtraPauseMinutes ?? before.ExtraPauseMinutes);
            var fields = MatchDurations.Validate(next);
            if (next.ExtraTimeEnabled && !MatchDurations.FormatHasKnockout(t.Format))
            {
                fields["extraTimeEnabled"] = ["Uma liga sem eliminatórias não tem prolongamento."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var neutral = req.NeutralField ?? t.NeutralField;
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE tournaments SET part_minutes = @Part, break_minutes = @Break, extra_time_enabled = @Extra,
                       extra_part_minutes = @ExtraPart, extra_pause_minutes = @ExtraPause, neutral_field = @Neutral, updated_at = @Now
                WHERE id = @Id
                """,
                new { Id = id, Part = next.PartMinutes, Break = next.BreakMinutes, Extra = next.ExtraTimeEnabled, ExtraPart = next.ExtraPartMinutes,
                      ExtraPause = next.ExtraPauseMinutes, Neutral = neutral, Now = now },
                transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.durations_changed", "tournament", id.ToString(),
                    Before: new { before, neutralField = t.NeutralField }, After: new { after = next, neutralField = neutral, name = t.Name }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { durations = DurationSettings.DurationsDto(next), neutralField = neutral });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Apagar os jogos gerados (só sem resultados).
        g.MapDelete("/club-tournaments/{id:guid}/generation", async (
            Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var (club, _, error) = Scope(ctx);
            if (error is not null || club is null)
            {
                return (error ?? StaffErrors.NotFound).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (t.Status != "registration_closed")
            {
                return GenerationErrors.WrongStatus.ToResult();
            }

            if (await HasResultsAsync(conn, tx, id, ct))
            {
                return GenerationErrors.HasResults.ToResult();
            }

            var removed = await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM games WHERE tournament_id = @Id AND generated", new { Id = id }, transaction: tx, cancellationToken: ct));
            if (removed == 0)
            {
                return GenerationErrors.NothingGenerated.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE tournaments SET format_config = NULL, games_generated_at = NULL, games_published_at = NULL, updated_at = @Now WHERE id = @Id",
                new { Id = id, Now = now }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.games_deleted", "tournament", id.ToString(), After: new { name = t.Name, games = removed }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Mostrar os jogos aos jogadores.
        g.MapPost("/club-tournaments/{id:guid}/generation/publish", async (
            Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var (club, _, error) = Scope(ctx);
            if (error is not null || club is null)
            {
                return (error ?? StaffErrors.NotFound).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await FindAsync(conn, tx, id, club, true, ct);
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (t.GamesGeneratedAt is null)
            {
                return GenerationErrors.NothingGenerated.ToResult();
            }

            if (t.GamesPublishedAt is null)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE tournaments SET games_published_at = @Now, updated_at = @Now WHERE id = @Id",
                    new { Id = id, Now = now }, transaction: tx, cancellationToken: ct));
                await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                    new AuditEntry("tournament.games_published", "tournament", id.ToString(), After: new { name = t.Name }, ClubId: club), ct);
            }

            await tx.CommitAsync(ct);
            return Results.Ok(new { published = true, publishedAt = t.GamesPublishedAt ?? now });
        }).RequireAuthorization(StaffSessionService.PolicyManager);
    }
}
