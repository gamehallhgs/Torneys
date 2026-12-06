using Dapper;
using GameHall.Api.Common;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

public static class PublishErrors
{
    public static readonly ApiError ClosesInPast = new(StatusCodes.Status409Conflict, "publish_closes_in_past",
        "O fim das inscrições já passou: corrige as datas do rascunho antes de publicar.");

    public static readonly ApiError VenueUnavailable = new(StatusCodes.Status409Conflict, "publish_venue_unavailable",
        "O local do torneio foi arquivado ou já não existe: escolhe outro no rascunho antes de publicar.");

    public static readonly ApiError ClubSuspended = new(StatusCodes.Status409Conflict, "publish_club_suspended",
        "O clube está suspenso: não é possível publicar torneios.");
}

/// <summary>Regras comuns de publicar um rascunho (publicação direta e aprovação do pedido).</summary>
public static class TournamentPublishing
{
    private sealed class Info
    {
        public DateTime RegistrationClosesAt { get; set; }
        public Guid? DefaultVenueId { get; set; }
        public string ClubStatus { get; set; } = "";
    }

    /// <summary>Verifica o rascunho no momento de publicar (as datas e o local podem ter ficado velhos desde que foi guardado). Null = pode.</summary>
    public static async Task<ApiError?> CheckAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, DateTime now, CancellationToken ct)
    {
        var i = await conn.QuerySingleOrDefaultAsync<Info>(new CommandDefinition(
            """
            SELECT t.registration_closes_at, t.default_venue_id, c.status AS club_status
            FROM tournaments t
            JOIN clubs c ON c.id = t.club_id
            WHERE t.id = @Id
            """,
            new { Id = id }, transaction: tx, cancellationToken: ct));
        if (i is null)
        {
            return DraftErrors.NotFound;
        }

        if (i.ClubStatus != "active")
        {
            return PublishErrors.ClubSuspended;
        }

        if (i.RegistrationClosesAt.ToUniversalTime() <= now)
        {
            return PublishErrors.ClosesInPast;
        }

        if (i.DefaultVenueId is not { } venueId)
        {
            return PublishErrors.VenueUnavailable;
        }

        // Tranca o local até ao fim da transação: sem isto, o gestor podia arquivá-lo entre esta verificação e a publicação
        // (o arquivo só recusa locais de torneios já publicados). FOR SHARE espera por um arquivo em curso e bloqueia o seguinte.
        var active = await conn.ExecuteScalarAsync<bool?>(new CommandDefinition(
            "SELECT archived_at IS NULL FROM venues WHERE id = @Id FOR SHARE",
            new { Id = venueId }, transaction: tx, cancellationToken: ct));
        if (active != true)
        {
            return PublishErrors.VenueUnavailable;
        }

        // Os outros locais também têm de estar ativos (e ficam trancados da mesma forma).
        var inactiveExtras = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            SELECT count(*)::int FROM venues v
            WHERE v.id IN (SELECT venue_id FROM tournament_extra_venues WHERE tournament_id = @Tournament) AND v.archived_at IS NOT NULL
            """,
            new { Tournament = id }, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT 1 FROM venues WHERE id IN (SELECT venue_id FROM tournament_extra_venues WHERE tournament_id = @Tournament) FOR SHARE",
            new { Tournament = id }, transaction: tx, cancellationToken: ct));
        return inactiveExtras == 0 ? null : PublishErrors.VenueUnavailable;
    }

    /// <summary>Passa o rascunho a «inscrições abertas» (visível aos jogadores; só se pode inscrever a partir da data de abertura).</summary>
    public static async Task<bool> PublishAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, DateTime now, CancellationToken ct) =>
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments
            SET status = 'registration_open', published_at = @Now, registration_opens_at = COALESCE(registration_opens_at, @Now), updated_at = @Now
            WHERE id = @Id AND status = 'draft'
            """,
            new { Id = id, Now = now }, transaction: tx, cancellationToken: ct)) == 1;
}

/// <summary>
/// Publicar o PRIMEIRO torneio de um clube (fase 13c-1): o gestor pede, UM admin decide (sem reautenticação, 24 h).
/// Os torneios seguintes do clube publicam-se diretamente.
/// </summary>
public sealed class TournamentPublishAction : IStaffRequestAction
{
    public string Kind => RequestKinds.TournamentPublish;

    public string TargetType => TargetTypes.Tournament;

    public bool ManagerRequest => true;

    public string Describe(string targetName) => $"publicar o torneio «{targetName}» (primeiro torneio do clube)";

    public string DescribeForRequester(string targetName) => $"publicar o torneio «{targetName}»";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "draft" ? null : RequestErrors.InvalidTarget("O torneio já não é um rascunho.");

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var invalid = await TournamentPublishing.CheckAsync(conn, tx, target.Id, now, ct);
        if (invalid is not null)
        {
            return invalid;
        }

        if (!await TournamentPublishing.PublishAsync(conn, tx, target.Id, now, ct))
        {
            return RequestErrors.InvalidTarget("O torneio já não é um rascunho.");
        }

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("tournament.published", "tournament", target.Id.ToString(),
                After: new { name = target.DisplayName, via = "request", requestId = request.Id, requestedBy = request.RequestedBy }, ClubId: target.ClubId), ct);
        return null;
    }
}

/// <summary>Publicar rascunhos e ver os torneios publicados do clube com as equipas que se vão inscrevendo.</summary>
public static class TournamentPublishEndpoints
{
    private sealed class PublishedRow
    {
        public Guid Id { get; set; }
        public Guid ClubId { get; set; }
        public string ClubName { get; set; } = "";
        public string Name { get; set; } = "";
        public string Sport { get; set; } = "";
        public string Format { get; set; } = "";
        public string Status { get; set; } = "";
        public bool Suspended { get; set; }
        public DateOnly StartsOn { get; set; }
        public DateOnly EndsOn { get; set; }
        public DateTime? RegistrationOpensAt { get; set; }
        public DateTime RegistrationClosesAt { get; set; }
        public int? MaxTeams { get; set; }
        public int MinTeams { get; set; }
        public int MinPlayersPerTeam { get; set; }
        public int MaxPlayersPerTeam { get; set; }
        public int EntryFeeCents { get; set; }
        public Guid? CoverKey { get; set; }
        public DateTime? PublishedAt { get; set; }
        public DateTime? FirstPaymentAt { get; set; }
        public DateTime? AwaitingDecisionAt { get; set; }
        public int TeamsTotal { get; set; }
        public int TeamsConfirmed { get; set; }
    }

    private sealed class TeamRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string ColorHex { get; set; } = "";
        public bool IsDemo { get; set; }
        public string? LeaderName { get; set; }
        public int Players { get; set; }
        public int Paid { get; set; }
        public string State { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime? WithdrawnAt { get; set; }
        public string? WithdrawnReason { get; set; }
    }

    private sealed class MemberRow
    {
        public string DisplayName { get; set; } = "";
        public DateOnly BirthDate { get; set; }
        public string? Gender { get; set; }
        public bool IsLeader { get; set; }
        public bool Paid { get; set; }
        public DateTime JoinedAt { get; set; }
    }

    private const string PublishedSelect =
        """
        SELECT t.id, t.club_id, c.name AS club_name, t.name, t.sport, t.format, t.status, (t.suspended_at IS NOT NULL) AS suspended,
               t.starts_on, t.ends_on, t.registration_opens_at, t.registration_closes_at, t.max_teams, t.min_teams, t.min_players_per_team,
               t.max_players_per_team, t.entry_fee_cents, t.cover_key, t.published_at, t.first_payment_at,
               CASE WHEN t.status = 'registration_closed' AND t.suspended_at IS NULL THEN t.awaiting_decision_at END AS awaiting_decision_at,
               (SELECT count(*)::int FROM teams x WHERE x.tournament_id = t.id) AS teams_total,
               (SELECT count(*)::int FROM teams x WHERE x.tournament_id = t.id AND x.confirmed_at IS NOT NULL) AS teams_confirmed
        FROM tournaments t
        JOIN clubs c ON c.id = t.club_id
        """;

    private static object ToDto(PublishedRow r) => new
    {
        r.Id, r.ClubId, r.ClubName, r.Name, r.Sport, r.Format, r.Status, r.Suspended, r.StartsOn, r.EndsOn,
        r.RegistrationOpensAt, r.RegistrationClosesAt, r.MaxTeams, r.MinTeams, r.MinPlayersPerTeam, r.MaxPlayersPerTeam, r.EntryFeeCents,
        HasCover = r.CoverKey != null, r.CoverKey, r.PublishedAt,
        HasPayments = r.FirstPaymentAt != null, r.FirstPaymentAt,
        r.AwaitingDecisionAt, DecisionDeadline = r.AwaitingDecisionAt.HasValue ? r.AwaitingDecisionAt + TournamentDecisionService.DecisionWindow : (DateTime?)null,
        r.TeamsTotal, r.TeamsConfirmed, FreeSlots = r.MaxTeams is { } mx ? Math.Max(0, mx - r.TeamsConfirmed) : (int?)null,
    };

    public static void MapTournamentPublishEndpoints(this RouteGroupBuilder g)
    {
        g.MapPost("/tournament-drafts/{id:guid}/publish", async (
            Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, StaffRequestService svc, TimeProvider clock, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var actor = audit.ActorOf(ctx);
            DraftRow? row;
            await using (var conn = await db.OpenConnectionAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                row = await TournamentDraftEndpoints.FindAsync(conn, tx, id, club, true, ct);
                if (row is null)
                {
                    return DraftErrors.NotFound.ToResult();
                }

                if (row.Status != "draft")
                {
                    return DraftErrors.NotDraft.ToResult();
                }

                var invalid = await TournamentPublishing.CheckAsync(conn, tx, id, now, ct);
                if (invalid is not null)
                {
                    return invalid.ToResult();
                }

                // O 1.º torneio do clube precisa de aprovação (feito fora desta transação, pelo motor de pedidos).
                if (!row.NeedsApproval)
                {
                    await TournamentPublishing.PublishAsync(conn, tx, id, now, ct);
                    await audit.AppendAsync(conn, tx, actor,
                        new AuditEntry("tournament.published", "tournament", id.ToString(),
                            After: new { name = row.Name, via = "direct" }, ClubId: club), ct);
                    await tx.CommitAsync(ct);
                    var published = await TournamentDraftEndpoints.FindAsync(conn, null, id, club, false, ct);
                    return Results.Ok(new { published = true, requested = false, tournament = TournamentDraftEndpoints.ToDto(published!) });
                }
            }

            var outcome = await svc.CreateAsync(
                StaffSessionContext.From(ctx.User), actor,
                new CreateStaffRequest(RequestKinds.TournamentPublish, null, "Pedido de publicação do primeiro torneio do clube.", TargetId: id), ct);
            return outcome.IsOk
                ? Results.Json(new { published = false, requested = true, request = outcome.Value }, statusCode: StatusCodes.Status202Accepted)
                : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Torneios já publicados do clube (o gestor vê os seus; o admin, de todos ou de um clube).
        g.MapGet("/club-tournaments", async (Guid? clubId, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            if (role is not ("admin" or "manager"))
            {
                return StaffErrors.NotFound.ToResult();
            }

            var club = role == "admin" ? clubId : StaffScope.ClubIdOf(ctx.User);
            if (role == "manager" && club is null)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var rows = await conn.QueryAsync<PublishedRow>(new CommandDefinition(
                PublishedSelect + "\nWHERE t.status <> 'draft' AND (@Club::uuid IS NULL OR t.club_id = @Club) ORDER BY t.starts_on DESC, t.name, t.id",
                new { Club = club }, cancellationToken: ct));
            return Results.Ok(new { items = rows.Select(ToDto) });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        // Equipas que se vão inscrevendo: equipa, líder, nº de jogadores e estado (os membros em detalhe ficam para a 15a).
        g.MapGet("/club-tournaments/{id:guid}/teams", async (Guid id, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            if (role is not ("admin" or "manager"))
            {
                return StaffErrors.NotFound.ToResult();
            }

            var club = role == "admin" ? (Guid?)null : StaffScope.ClubIdOf(ctx.User);
            if (role == "manager" && club is null)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<PublishedRow>(new CommandDefinition(
                PublishedSelect + "\nWHERE t.id = @Id AND t.status <> 'draft' AND (@Club::uuid IS NULL OR t.club_id = @Club)",
                new { Id = id, Club = club }, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var teams = await conn.QueryAsync<TeamRow>(new CommandDefinition(
                """
                SELECT x.id, x.name, x.color_hex, x.is_demo, u.display_name AS leader_name,
                       (SELECT count(*)::int FROM team_members m WHERE m.team_id = x.id) AS players,
                       (SELECT count(*)::int FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL) AS paid,
                       CASE WHEN x.confirmed_at IS NOT NULL THEN 'confirmed'
                            WHEN x.reserved_at IS NOT NULL THEN 'reserved'
                            WHEN x.closed_at IS NOT NULL THEN 'queued'
                            ELSE 'forming' END AS state,
                       x.created_at, x.withdrawn_at, x.withdrawn_reason
                FROM teams x
                LEFT JOIN users u ON u.id = x.host_user_id
                WHERE x.tournament_id = @Id
                ORDER BY (x.confirmed_at IS NULL), x.created_at, x.name
                """,
                new { Id = id }, cancellationToken: ct));
            return Results.Ok(new
            {
                tournament = ToDto(t),
                teams = teams.Select(x => new { x.Id, x.Name, x.ColorHex, x.IsDemo, x.LeaderName, x.Players, x.Paid, x.State, x.CreatedAt, Withdrawn = x.WithdrawnAt != null, x.WithdrawnReason }),
            });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        // 15a: os jogadores de uma equipa (nome, idade, género, papel, pagou). O gestor só vê as equipas do seu clube;
        // o admin vê as de todos. Cada consulta fica na auditoria (são dados de pessoas).
        g.MapGet("/club-tournaments/{id:guid}/teams/{teamId:guid}/members", async (
            Guid id, Guid teamId, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            if (role is not ("admin" or "manager"))
            {
                return StaffErrors.NotFound.ToResult();
            }

            var club = role == "admin" ? (Guid?)null : StaffScope.ClubIdOf(ctx.User);
            if (role == "manager" && club is null)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<PublishedRow>(new CommandDefinition(
                PublishedSelect + "\nWHERE t.id = @Id AND t.status <> 'draft' AND (@Club::uuid IS NULL OR t.club_id = @Club)",
                new { Id = id, Club = club }, transaction: tx, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var team = await conn.QuerySingleOrDefaultAsync<TeamRow>(new CommandDefinition(
                """
                SELECT x.id, x.name, x.color_hex, x.is_demo, x.withdrawn_at, x.withdrawn_reason
                FROM teams x WHERE x.id = @Team AND x.tournament_id = @Id
                """,
                new { Team = teamId, Id = id }, transaction: tx, cancellationToken: ct));
            if (team is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var members = (await conn.QueryAsync<MemberRow>(new CommandDefinition(
                """
                SELECT u.display_name, u.birth_date, u.gender, (m.user_id = x.host_user_id) AS is_leader,
                       (m.paid_at IS NOT NULL) AS paid, m.joined_at
                FROM team_members m
                JOIN teams x ON x.id = m.team_id
                JOIN users u ON u.id = m.user_id
                WHERE m.team_id = @Team
                ORDER BY (m.user_id = x.host_user_id) DESC, m.joined_at, u.display_name
                """,
                new { Team = teamId }, transaction: tx, cancellationToken: ct))).ToList();

            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("team.members_viewed", "team", teamId.ToString(), ClubId: t.ClubId,
                    After: new { tournament = t.Name, team = team.Name, players = members.Count }), ct);
            await tx.CommitAsync(ct);

            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            static int AgeOn(DateOnly birth, DateOnly day) => day.Year - birth.Year - (day < birth.AddYears(day.Year - birth.Year) ? 1 : 0);
            return Results.Ok(new
            {
                team = new { team.Id, team.Name, Withdrawn = team.WithdrawnAt != null, team.WithdrawnReason },
                members = members.Select(m => new { Name = m.DisplayName, Age = AgeOn(m.BirthDate, today), m.Gender, m.IsLeader, m.Paid, m.JoinedAt }),
            });
        }).RequireAuthorization(StaffSessionService.PolicyAny);
    }
}
