using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Modules.Geo;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Corpo de criar/editar um local. Latitude e longitude vão juntas ou nenhuma.</summary>
public sealed record VenueRequest(
    string? Name, string? Address, string? District, string? Municipality, decimal? Latitude, decimal? Longitude);

/// <summary>Corpo do admin: os mesmos campos do local mais o motivo (obrigatório).</summary>
public sealed record AdminVenueRequest(
    string? Name, string? Address, string? District, string? Municipality, decimal? Latitude, decimal? Longitude, string? Reason)
{
    public VenueRequest Venue() => new(Name, Address, District, Municipality, Latitude, Longitude);
}

public sealed record AdminReason(string? Reason);

public sealed record VenueDto(
    Guid Id, Guid ClubId, string Name, string Address, string District, string Municipality,
    decimal? Latitude, decimal? Longitude, bool Archived, DateTime CreatedAt,
    bool ArchivedByAdmin = false, string? ArchiveReason = null, RestoreRequestDto? RestoreRequest = null);

/// <summary>O último pedido de recuperação do local (estado «expired» calculado se o prazo passou).</summary>
public sealed record RestoreRequestDto(Guid Id, string Status, string Reason, DateTime CreatedAt, DateTime ExpiresAt, string? DecisionNote);

public sealed class VenueRow
{
    public Guid Id { get; set; }
    public Guid ClubId { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string District { get; set; } = "";
    public string Municipality { get; set; } = "";
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? ArchivedByRole { get; set; }
    public string? ArchiveReason { get; set; }
    public Guid? RequestId { get; set; }
    public string? RequestStatus { get; set; }
    public string? RequestReason { get; set; }
    public DateTime? RequestCreatedAt { get; set; }
    public DateTime? RequestExpiresAt { get; set; }
    public string? RequestNote { get; set; }

    public VenueDto ToDto() => new(Id, ClubId, Name, Address, District, Municipality, Latitude, Longitude, ArchivedAt is not null, CreatedAt,
        ArchivedAt is not null && ArchivedByRole == "admin", ArchivedAt is not null ? ArchiveReason : null,
        RequestId is { } rid && ArchivedAt is not null
            ? new RestoreRequestDto(rid, RequestStatus!, RequestReason ?? "", RequestCreatedAt!.Value, RequestExpiresAt!.Value, RequestNote)
            : null);
}

public static class VenueErrors
{
    public static readonly ApiError NotFound =
        new(StatusCodes.Status404NotFound, "venue_not_found", "Local não encontrado.");

    public static readonly ApiError NameTaken =
        new(StatusCodes.Status409Conflict, "venue_name_taken", "O clube já tem um local com esse nome.");

    /// <summary>O gestor não arquiva um local que um torneio publicado (ainda não terminado nem cancelado) está a usar.</summary>
    public static ApiError InUse(string tournamentName) =>
        new(StatusCodes.Status409Conflict, "venue_in_use",
            $"Este local está a ser usado pelo torneio «{tournamentName}». Não se arquiva enquanto o torneio estiver publicado: " +
            "se o local ficar indisponível, pede a suspensão temporária do torneio.");

    public static readonly ApiError RestoreNeedsRequest =
        new(StatusCodes.Status409Conflict, "venue_restore_needs_request",
            "Este local foi arquivado por um administrador: pede a recuperação e um administrador decide.");

    public static Dictionary<string, string[]> Validate(VenueRequest r)
    {
        var f = new Dictionary<string, string[]>();
        var name = r.Name?.Trim() ?? "";
        var address = r.Address?.Trim() ?? "";
        if (name.Length is < 2 or > 120)
        {
            f["name"] = ["O nome tem de ter entre 2 e 120 caracteres."];
        }

        if (address.Length is < 3 or > 200)
        {
            f["address"] = ["A morada tem de ter entre 3 e 200 caracteres."];
        }

        if (!PortugalGeo.IsDistrict(r.District))
        {
            f["district"] = ["Escolhe um distrito."];
        }
        else if (!PortugalGeo.IsMunicipality(r.District, r.Municipality))
        {
            f["municipality"] = ["Escolhe um concelho desse distrito."];
        }

        if ((r.Latitude is null) != (r.Longitude is null))
        {
            f["latitude"] = ["Indica a latitude e a longitude, ou nenhuma."];
        }
        else if (r.Latitude is { } lat && r.Longitude is { } lon)
        {
            if (lat is < -90 or > 90)
            {
                f["latitude"] = ["A latitude fica entre -90 e 90."];
            }

            if (lon is < -180 or > 180)
            {
                f["longitude"] = ["A longitude fica entre -180 e 180."];
            }
        }

        return f;
    }
}

/// <summary>
/// Locais de jogo (fase 13a-2; 13a-4: o gestor vê sempre os arquivados pelo admin, para o aviso e o pedido de recuperação). O gestor gere os do SEU clube (clube suspenso: só leitura, pelo filtro geral); o admin só lê
/// (<c>?clubId=</c>); o árbitro não vê. Não há apagar: arquiva-se e recupera-se. Tudo fica na auditoria.
/// </summary>
public static class VenueEndpoints
{
    private const string Columns = "id, club_id, name, address, district, municipality, latitude, longitude, archived_at, created_at, archived_by_role, archive_reason";

    /// <summary>Colunas + o último pedido de recuperação (o estado passa a «expired» se o prazo já passou).</summary>
    private const string ColumnsWithRequest =
        """
        v.id, v.club_id, v.name, v.address, v.district, v.municipality, v.latitude, v.longitude, v.archived_at, v.created_at,
        v.archived_by_role, v.archive_reason,
        r.id AS request_id, r.reason AS request_reason, r.created_at AS request_created_at, r.expires_at AS request_expires_at,
        r.decision_note AS request_note,
        CASE WHEN r.status = 'pending' AND r.expires_at <= now() THEN 'expired' ELSE r.status END AS request_status
        """;

    public static void MapVenueEndpoints(this RouteGroupBuilder g)
    {
        // Os mesmos distritos e concelhos da app, mas para a sessão do staff (a rota /api/v1/geo exige o login de jogador).
        g.MapGet("/geo/districts", () => Results.Ok(PortugalGeo.Districts)).RequireAuthorization(StaffSessionService.PolicyAny);
        g.MapGet("/geo/parishes", (string? district, string? municipality) =>
            Results.Ok(new { items = PortugalParishes.Default.For(district, municipality) })).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapGet("/venues", async (Guid? clubId, bool? includeArchived, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            var club = role is "admin" or "manager" ? StaffScope.Resolve(ctx.User, clubId) : null;
            if (club is null)
            {
                return role == "admin"
                    ? ApiError.Validation(new Dictionary<string, string[]> { ["clubId"] = ["Indica o clube."] }).ToResult()
                    : StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var rows = await conn.QueryAsync<VenueRow>(new CommandDefinition(
                $"""
                SELECT {ColumnsWithRequest}
                FROM venues v
                LEFT JOIN LATERAL (
                    SELECT * FROM staff_requests q WHERE q.kind = 'venue_restore' AND q.target_venue_id = v.id
                    ORDER BY q.created_at DESC LIMIT 1) r ON true
                WHERE v.club_id = @Club AND (@All OR v.archived_at IS NULL OR (@Manager AND v.archived_by_role = 'admin')) ORDER BY v.archived_at IS NOT NULL, lower(v.name)
                """,
                new { Club = club, All = includeArchived == true, Manager = role == "manager" }, cancellationToken: ct));
            return Results.Ok(new { items = rows.Select(r => r.ToDto()) });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        // ---------- Gestor: o SEU clube ----------
        g.MapPost("/venues", (VenueRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
            CreateAsync(StaffScope.ClubIdOf(ctx.User), req, null, ctx, db, audit, clock, ct)).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapPut("/venues/{id:guid}", (Guid id, VenueRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
            UpdateAsync(StaffScope.ClubIdOf(ctx.User), id, req, null, ctx, db, audit, clock, ct)).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapPost("/venues/{id:guid}/archive", (Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
            SetArchivedAsync(StaffScope.ClubIdOf(ctx.User), id, true, null, ctx, db, audit, clock, ct)).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapPost("/venues/{id:guid}/restore", (Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
            SetArchivedAsync(StaffScope.ClubIdOf(ctx.User), id, false, null, ctx, db, audit, clock, ct)).RequireAuthorization(StaffSessionService.PolicyManager);

        // Local arquivado pelo admin: o gestor não o recupera sozinho, pede (decide 1 admin, sem reautenticação).
        g.MapPost("/venues/{id:guid}/restore-request", async (
            Guid id, AdminReason req, HttpContext ctx, StaffRequestService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.CreateAsync(
                StaffSessionContext.From(ctx.User), audit.ActorOf(ctx),
                new CreateStaffRequest(RequestKinds.VenueRestore, null, req.Reason, TargetId: id), ct);
            return outcome.IsOk ? Results.Created($"/api/v1/staff/requests/{outcome.Value!.Id}", outcome.Value) : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // ---------- Admin (13a-3): qualquer clube, com MOTIVO obrigatório; um admin chega e fica tudo na auditoria ----------
        g.MapPost("/clubs/{clubId:guid}/venues", (Guid clubId, AdminVenueRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
            CreateAsync(clubId, req.Venue(), req.Reason, ctx, db, audit, clock, ct, admin: true)).RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapPut("/clubs/{clubId:guid}/venues/{id:guid}", (Guid clubId, Guid id, AdminVenueRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
            UpdateAsync(clubId, id, req.Venue(), req.Reason, ctx, db, audit, clock, ct, admin: true)).RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapPost("/clubs/{clubId:guid}/venues/{id:guid}/archive", (Guid clubId, Guid id, AdminReason req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, IEmailSender email, ILogger<VenueRow> log, CancellationToken ct) =>
            SetArchivedAsync(clubId, id, true, req.Reason, ctx, db, audit, clock, ct, admin: true, email: email, log: log)).RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapPost("/clubs/{clubId:guid}/venues/{id:guid}/restore", (Guid clubId, Guid id, AdminReason req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
            SetArchivedAsync(clubId, id, false, req.Reason, ctx, db, audit, clock, ct, admin: true)).RequireAuthorization(StaffSessionService.PolicyAdmin);
    }

    private static Dictionary<string, string[]>? ReasonErrors(string? reason, bool admin)
    {
        if (!admin)
        {
            return null;
        }

        var r = reason?.Trim() ?? "";
        return r.Length is < 3 or > 1000
            ? new Dictionary<string, string[]> { ["reason"] = ["Indica o motivo (entre 3 e 1000 caracteres)."] }
            : null;
    }

    private static async Task<IResult> CreateAsync(
        Guid? club, VenueRequest req, string? reason, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock,
        CancellationToken ct, bool admin = false)
    {
        var errors = VenueErrors.Validate(req);
        if (ReasonErrors(reason, admin) is { } reasonErrors)
        {
            foreach (var kv in reasonErrors)
            {
                errors[kv.Key] = kv.Value;
            }
        }

        if (errors.Count > 0)
        {
            return ApiError.Validation(errors).ToResult();
        }

        if (club is null)
        {
            return StaffErrors.NotFound.ToResult();
        }

        var id = Guid.NewGuid();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (admin && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM clubs WHERE id = @Id)", new { Id = club }, transaction: tx, cancellationToken: ct)))
        {
            return ClubErrors.NotFound.ToResult();
        }

        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO venues (id, club_id, name, address, district, municipality, latitude, longitude, created_at, updated_at)
                VALUES (@Id, @Club, @Name, @Address, @District, @Municipality, @Latitude, @Longitude, @Now, @Now)
                """,
                Params(req, id, club.Value, clock.GetUtcNow().UtcDateTime), transaction: tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return VenueErrors.NameTaken.ToResult();
        }

        await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
            new AuditEntry("venue.created", "venue", id.ToString(), After: Snapshot(req), Reason: reason?.Trim(), ClubId: club), ct);
        await tx.CommitAsync(ct);
        var row = await conn.QuerySingleAsync<VenueRow>(new CommandDefinition(
            $"SELECT {Columns} FROM venues WHERE id = @Id", new { Id = id }, cancellationToken: ct));
        return Results.Created($"/api/v1/staff/venues/{id}", row.ToDto());
    }

    private static async Task<IResult> UpdateAsync(
        Guid? club, Guid id, VenueRequest req, string? reason, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock,
        CancellationToken ct, bool admin = false)
    {
        var errors = VenueErrors.Validate(req);
        if (ReasonErrors(reason, admin) is { } reasonErrors)
        {
            foreach (var kv in reasonErrors)
            {
                errors[kv.Key] = kv.Value;
            }
        }

        if (errors.Count > 0)
        {
            return ApiError.Validation(errors).ToResult();
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var before = await LockOwnAsync(conn, tx, club, id, ct);
        if (before is null)
        {
            return VenueErrors.NotFound.ToResult();
        }

        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE venues SET name = @Name, address = @Address, district = @District, municipality = @Municipality,
                                  latitude = @Latitude, longitude = @Longitude, updated_at = @Now
                WHERE id = @Id
                """,
                Params(req, id, before.ClubId, clock.GetUtcNow().UtcDateTime), transaction: tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return VenueErrors.NameTaken.ToResult();
        }

        await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
            new AuditEntry("venue.updated", "venue", id.ToString(),
                Before: new { before.Name, before.Address, before.District, before.Municipality, before.Latitude, before.Longitude },
                After: Snapshot(req), Reason: reason?.Trim(), ClubId: before.ClubId), ct);
        await tx.CommitAsync(ct);
        var row = await conn.QuerySingleAsync<VenueRow>(new CommandDefinition(
            $"SELECT {Columns} FROM venues WHERE id = @Id", new { Id = id }, cancellationToken: ct));
        return Results.Ok(row.ToDto());
    }

    private static async Task<IResult> SetArchivedAsync(
        Guid? club, Guid id, bool archive, string? reason, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock,
        CancellationToken ct, bool admin = false, IEmailSender? email = null, ILogger? log = null)
    {
        if (ReasonErrors(reason, admin) is { } errors)
        {
            return ApiError.Validation(errors).ToResult();
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var venue = await LockOwnAsync(conn, tx, club, id, ct);
        if (venue is null)
        {
            return VenueErrors.NotFound.ToResult();
        }

        if ((venue.ArchivedAt is not null) == archive)
        {
            return Results.Ok(venue.ToDto());
        }

        if (!archive && !admin && venue.ArchivedByRole == "admin")
        {
            return VenueErrors.RestoreNeedsRequest.ToResult();
        }

        // O gestor não arquiva um local em uso por um torneio publicado (rascunhos não contam: a publicação volta a verificar o local).
        // O admin continua a poder arquivar (13a-4): o torneio fica com o local indisponível e o gestor pede a suspensão.
        if (archive && !admin)
        {
            var inUse = await conn.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
                """
                SELECT name FROM tournaments
                WHERE (default_venue_id = @Id OR EXISTS (SELECT 1 FROM tournament_extra_venues e WHERE e.tournament_id = tournaments.id AND e.venue_id = @Id))
                  AND status IN ('registration_open', 'registration_closed', 'ongoing')
                ORDER BY starts_on, name LIMIT 1
                """,
                new { Id = id }, transaction: tx, cancellationToken: ct));
            if (inUse is not null)
            {
                return VenueErrors.InUse(inUse).ToResult();
            }
        }

        var actor = audit.ActorOf(ctx);

        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE venues SET archived_at = @At, archived_by_role = @Role, archived_by = @By, archive_reason = @Why, updated_at = @Now
                WHERE id = @Id
                """,
                new
                {
                    Id = id, At = archive ? clock.GetUtcNow().UtcDateTime : (DateTime?)null, Now = clock.GetUtcNow().UtcDateTime,
                    Role = archive ? (admin ? "admin" : "manager") : null, By = archive ? actor.StaffId : null,
                    Why = archive ? reason?.Trim() : null,
                },
                transaction: tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return VenueErrors.NameTaken.ToResult(); // ao recuperar: já existe outro local ativo com o mesmo nome
        }

        await audit.AppendAsync(conn, tx, actor,
            new AuditEntry(archive ? "venue.archived" : "venue.restored", "venue", id.ToString(),
                Before: new { venue.Name }, Reason: reason?.Trim(), ClubId: venue.ClubId), ct);
        await tx.CommitAsync(ct);
        if (archive && admin && email is not null)
        {
            await NotifyManagersAsync(conn, email, log, venue, reason!.Trim(), ct);
        }

        var row = await conn.QuerySingleAsync<VenueRow>(new CommandDefinition(
            $"SELECT {Columns} FROM venues WHERE id = @Id", new { Id = id }, cancellationToken: ct));
        return Results.Ok(row.ToDto());
    }

    /// <summary>Avisa por email o(s) gestor(es) ativo(s) do clube de que o admin arquivou o local. Se falhar, fica no log.</summary>
    private static async Task NotifyManagersAsync(
        NpgsqlConnection conn, IEmailSender email, ILogger? log, VenueRow venue, string reason, CancellationToken ct)
    {
        try
        {
            var managers = await conn.QueryAsync<(string Email, string DisplayName)>(new CommandDefinition(
                "SELECT email, display_name FROM staff_users WHERE role = 'manager' AND status = 'active' AND club_id = @Club",
                new { Club = venue.ClubId }, cancellationToken: ct));
            foreach (var m in managers)
            {
                var (subject, body) = EmailTemplates.VenueArchivedByAdmin(m.DisplayName, venue.Name, reason);
                await email.SendAsync(m.Email, subject, body, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "Não foi possível avisar o gestor de que o local {VenueId} foi arquivado.", venue.Id);
        }
    }

    /// <summary>O local (bloqueado) se for do clube indicado; senão null (outro clube = não encontrado).</summary>
    private static async Task<VenueRow?> LockOwnAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid? club, Guid id, CancellationToken ct)
    {
        return club is null
            ? null
            : await conn.QuerySingleOrDefaultAsync<VenueRow>(new CommandDefinition(
                $"SELECT {Columns} FROM venues WHERE id = @Id AND club_id = @Club FOR UPDATE",
                new { Id = id, Club = club }, transaction: tx, cancellationToken: ct));
    }

    private static object Params(VenueRequest r, Guid id, Guid club, DateTime now) => new
    {
        Id = id, Club = club, Now = now,
        Name = r.Name!.Trim(), Address = r.Address!.Trim(), r.District, r.Municipality, r.Latitude, r.Longitude,
    };

    private static object Snapshot(VenueRequest r) => new
    {
        Name = r.Name!.Trim(), Address = r.Address!.Trim(), r.District, r.Municipality, r.Latitude, r.Longitude,
    };
}
