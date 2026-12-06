using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Images;
using GameHall.Api.Modules.Tournaments;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Corpo de criar/editar um rascunho. O local vem sempre de um Local ativo do clube (copia nome, morada, distrito e concelho).</summary>
public sealed record DraftRequest(
    string? Name, string? Description, string? Sport, string? Format, bool? HasThirdPlace, string[]? Tiebreakers, string? Gender,
    int? MinAge, int? MaxAge, int? MaxTeams, int? MinPlayersPerTeam, int? MaxPlayersPerTeam, int? EntryFeeCents,
    DateOnly? StartsOn, DateOnly? EndsOn, DateTime? RegistrationOpensAt, DateTime? RegistrationClosesAt,
    Guid? VenueId, string[]? Rules, int? MinTeams = null, Guid[]? ExtraVenueIds = null);

public sealed class DraftRow
{
    public Guid Id { get; set; }
    public Guid ClubId { get; set; }
    public string ClubName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Sport { get; set; } = "";
    public string Format { get; set; } = "";
    public bool HasThirdPlace { get; set; }
    public string[] Tiebreakers { get; set; } = [];
    public string Gender { get; set; } = "";
    public int MinAge { get; set; }
    public int? MaxAge { get; set; }
    public int? MaxTeams { get; set; }
    public int MinTeams { get; set; } = 2;
    public int MinPlayersPerTeam { get; set; }
    public int MaxPlayersPerTeam { get; set; }
    public int EntryFeeCents { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public DateTime? RegistrationOpensAt { get; set; }
    public DateTime RegistrationClosesAt { get; set; }
    public Guid? DefaultVenueId { get; set; }
    public Guid[] ExtraVenueIds { get; set; } = [];
    public string? VenueName { get; set; }
    public string LocationName { get; set; } = "";
    public string? LocationAddress { get; set; }
    public string? District { get; set; }
    public string? Municipality { get; set; }
    public string? RulesText { get; set; }
    public decimal? CommissionPercent { get; set; }
    public string Status { get; set; } = "";
    public Guid? CoverKey { get; set; }
    public bool PublishPending { get; set; }
    public bool NeedsApproval { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class DraftRules
{
    public const int MaxRules = 50;
    private static readonly Regex Numbering = new(@"^\s*\d+\s*[\.\)]\s*", RegexOptions.Compiled);

    /// <summary>«1. regra\n2. regra» → ["regra", "regra"]. Texto antigo sem numeração também funciona (uma regra por linha).</summary>
    public static string[] Parse(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => Numbering.Replace(l, "").Trim())
                .Where(l => l.Length > 0)
                .ToArray();

    public static string? Format(IEnumerable<string> rules)
    {
        var list = rules.ToList();
        if (list.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        for (var i = 0; i < list.Count; i++)
        {
            sb.Append(i + 1).Append(". ").Append(list[i]);
            if (i < list.Count - 1)
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }
}

public static class DraftErrors
{
    public static readonly ApiError NotFound =
        new(StatusCodes.Status404NotFound, "tournament_not_found", "Torneio não encontrado.");

    public static ApiError LimitReached(int count, int limit) =>
        new(StatusCodes.Status409Conflict, "tournament_limit_reached",
            $"O clube já tem {count} torneios em simultâneo (limite: {limit}). Termina, cancela ou apaga um rascunho para criar outro.");

    public static readonly ApiError NotDraft =
        new(StatusCodes.Status409Conflict, "tournament_not_draft", "Este torneio já não é um rascunho.");

    private static readonly string[] Formats = ["single_elimination", "groups_knockout", "league", "league_knockout"];
    private static readonly string[] TieCriteria = [.. GameHall.Api.Modules.Formats.Standings.DefaultCriteria];

    /// <summary>Valida o corpo e devolve as regras já limpas (uma por linha, sem numeração).</summary>
    public static Dictionary<string, string[]> Validate(
        DraftRequest r, DateTime now, out string[] rules, bool registrationOpened = false, DateTime? unchangedCloses = null)
    {
        var f = new Dictionary<string, string[]>();
        var name = r.Name?.Trim() ?? "";
        if (name.Length is < 3 or > 120)
        {
            f["name"] = ["O nome tem de ter entre 3 e 120 caracteres."];
        }

        if ((r.Description?.Trim().Length ?? 0) > 2000)
        {
            f["description"] = ["A descrição pode ter até 2000 caracteres."];
        }

        if (r.Sport is null || !TournamentRules.Sports.Contains(r.Sport))
        {
            f["sport"] = ["Escolhe a modalidade."];
        }

        if (r.Format is null || !Formats.Contains(r.Format))
        {
            f["format"] = ["Escolhe o formato."];
        }

        if (r.Gender is null || !TournamentRules.Genders.Contains(r.Gender))
        {
            f["gender"] = ["Escolhe o género."];
        }

        // Lista ORDENADA e selecionada: só os critérios escolhidos, pela ordem que conta.
        if (r.Tiebreakers is not { Length: > 0 } tb)
        {
            f["tiebreakers"] = ["Escolhe pelo menos um critério de desempate."];
        }
        else if (tb.Any(c => !TieCriteria.Contains(c)) || tb.Distinct().Count() != tb.Length)
        {
            f["tiebreakers"] = ["Critério de desempate desconhecido ou repetido."];
        }

        // Na liga não há jogo do 3.º e 4.º lugar.
        if (r.Format == "league" && r.HasThirdPlace == true)
        {
            f["hasThirdPlace"] = ["Na liga não há jogo do 3.º e 4.º lugar."];
        }

        if (r.MinAge is null or < 13 or > 99)
        {
            f["minAge"] = ["A idade mínima fica entre 13 e 99."];
        }
        else if (r.MaxAge is { } max && (max < r.MinAge || max > 99))
        {
            f["maxAge"] = ["A idade máxima não pode ser inferior à mínima (nem superior a 99)."];
        }

        if (r.MinTeams is null or < 2 or > 128)
        {
            f["minTeams"] = ["O mínimo de equipas fica entre 2 e 128."];
        }

        // O máximo é opcional (vazio = sem limite); se existir, não pode ser inferior ao mínimo.
        if (r.MaxTeams is { } mt && (mt < 2 || mt > 128))
        {
            f["maxTeams"] = ["O máximo de equipas fica entre 2 e 128 (ou deixa vazio para não haver limite)."];
        }
        else if (r.MaxTeams is { } mx && r.MinTeams is { } mn && mx < mn)
        {
            f["maxTeams"] = ["O máximo de equipas não pode ser inferior ao mínimo."];
        }

        var sportMin = r.Sport is not null && TournamentRules.MinPlayersBySport.TryGetValue(r.Sport, out var sm) ? sm : 1;
        if (r.MinPlayersPerTeam is null or < 1 or > 40)
        {
            f["minPlayersPerTeam"] = ["O mínimo de jogadores por equipa fica entre 1 e 40."];
        }
        else if (r.MinPlayersPerTeam < sportMin)
        {
            f["minPlayersPerTeam"] = [$"Em {TournamentRules.SportName(r.Sport!)} cada equipa precisa de pelo menos {sportMin} jogadores."];
        }
        else if (r.MaxPlayersPerTeam is null || r.MaxPlayersPerTeam < r.MinPlayersPerTeam || r.MaxPlayersPerTeam > 40)
        {
            f["maxPlayersPerTeam"] = ["O máximo não pode ser inferior ao mínimo (nem superior a 40)."];
        }

        if (r.EntryFeeCents is null or < 0 or > 100_000)
        {
            f["entryFeeCents"] = ["O preço por equipa fica entre 0 e 1000 €."];
        }

        if (r.StartsOn is null)
        {
            f["startsOn"] = ["Indica a data de início."];
        }

        if (r.EndsOn is null || (r.StartsOn is { } s && r.EndsOn < s))
        {
            f["endsOn"] = ["Indica a data de fim (não anterior ao início)."];
        }

        if (r.RegistrationClosesAt is null)
        {
            f["registrationClosesAt"] = ["Indica o fim das inscrições."];
        }
        else if (unchangedCloses is { } same && Math.Abs((r.RegistrationClosesAt.Value.ToUniversalTime() - same).TotalMinutes) < 1)
        {
            // Num torneio já publicado, o fecho que não se mexe não se revalida (pode já ter passado).
        }
        else if (r.RegistrationClosesAt.Value.ToUniversalTime() <= now)
        {
            f["registrationClosesAt"] = ["O fecho das inscrições tem de ser depois de agora."];
        }
        else if (r.StartsOn is { } start)
        {
            var latest = TournamentRules.LatestRegistrationClose(start);
            if (r.RegistrationClosesAt.Value.ToUniversalTime() > latest)
            {
                f["registrationClosesAt"] =
                    [$"As inscrições têm de fechar até às 23:59 de {start.AddDays(-2):dd/MM/yyyy} (2 dias antes do início do torneio)."];
            }
        }

        if (r.RegistrationOpensAt is { } opens)
        {
            // Num torneio publicado cujas inscrições já abriram, a data de abertura está no passado e não se altera (quem chama verifica).
            if (opens.ToUniversalTime() <= now && !registrationOpened)
            {
                f["registrationOpensAt"] = ["A abertura das inscrições tem de ser depois de agora."];
            }
            else if (r.RegistrationClosesAt is { } closes && opens >= closes)
            {
                f["registrationOpensAt"] = ["A abertura das inscrições tem de ser antes do fecho."];
            }
        }

        if (r.VenueId is null)
        {
            f["venueId"] = ["Escolhe o local."];
        }

        if (TournamentDraftEndpoints.ExtraIds(r).Length > TournamentDraftEndpoints.MaxExtraVenues)
        {
            f["extraVenueIds"] = [$"No máximo {TournamentDraftEndpoints.MaxExtraVenues} locais além do principal."];
        }

        var list = (r.Rules ?? []).Select(x => (x ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim()).ToList();
        if (list.Count > DraftRules.MaxRules || list.Any(x => x.Length is < 3 or > 500))
        {
            f["rules"] = [$"No máximo {DraftRules.MaxRules} regras, cada uma com 3 a 500 caracteres (sem linhas vazias)."];
        }

        rules = [.. list];
        return f;
    }
}

/// <summary>
/// Rascunhos de torneio (fase 13b). O gestor cria, edita e apaga os do SEU clube enquanto forem rascunho (nada é visível aos jogadores);
/// o admin só os lê (<c>?clubId=</c> opcional). Publicar e bloqueios ficam para a 13c. Tudo fica na auditoria.
/// </summary>
public static class TournamentDraftEndpoints
{
    private const string Select =
        """
        SELECT t.id, t.club_id, c.name AS club_name, t.name, t.description, t.sport, t.format, t.has_third_place, t.tiebreakers, t.gender,
               t.min_age, t.max_age, t.max_teams, t.min_teams, t.min_players_per_team, t.max_players_per_team, t.entry_fee_cents,
               t.starts_on, t.ends_on, t.registration_opens_at, t.registration_closes_at, t.default_venue_id, v.name AS venue_name,
               ARRAY(SELECT e.venue_id FROM tournament_extra_venues e WHERE e.tournament_id = t.id ORDER BY e.position) AS extra_venue_ids,
               t.location_name, t.location_address, t.district, t.municipality, t.rules_text, t.commission_percent, t.status, t.cover_key,
               EXISTS (SELECT 1 FROM staff_requests r WHERE r.kind = 'tournament_publish' AND r.target_tournament_id = t.id AND r.status = 'pending') AS publish_pending,
               NOT EXISTS (SELECT 1 FROM tournaments p WHERE p.club_id = t.club_id AND p.published_at IS NOT NULL) AS needs_approval,
               t.created_at, t.updated_at
        FROM tournaments t
        JOIN clubs c ON c.id = t.club_id
        LEFT JOIN venues v ON v.id = t.default_venue_id
        """;

    public static object ToDto(DraftRow r) => new
    {
        r.Id, r.ClubId, r.ClubName, r.Name, r.Description, r.Sport, r.Format, r.HasThirdPlace, r.Tiebreakers, r.Gender,
        r.MinAge, r.MaxAge, r.MaxTeams, r.MinTeams, r.MinPlayersPerTeam, r.MaxPlayersPerTeam, r.EntryFeeCents,
        r.StartsOn, r.EndsOn, r.RegistrationOpensAt, r.RegistrationClosesAt,
        VenueId = r.DefaultVenueId, r.ExtraVenueIds, r.VenueName, r.LocationName, r.LocationAddress, r.District, r.Municipality,
        Rules = DraftRules.Parse(r.RulesText), r.CommissionPercent, r.Status, HasCover = r.CoverKey != null, r.CoverKey, r.PublishPending, r.NeedsApproval, r.CreatedAt, r.UpdatedAt,
    };

    public static void MapTournamentDraftEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/tournament-drafts", async (Guid? clubId, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            if (role is not ("admin" or "manager"))
            {
                return StaffErrors.NotFound.ToResult();
            }

            var club = role == "admin" ? clubId : StaffScope.ClubIdOf(ctx.User);
            await using var conn = await db.OpenConnectionAsync(ct);
            var rows = await conn.QueryAsync<DraftRow>(new CommandDefinition(
                Select + "\nWHERE t.status = 'draft' AND (@Club::uuid IS NULL OR t.club_id = @Club) ORDER BY t.updated_at DESC, t.id",
                new { Club = club }, cancellationToken: ct));
            return Results.Ok(new { items = rows.Select(ToDto) });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapGet("/tournament-drafts/{id:guid}", async (Guid id, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            if (role is not ("admin" or "manager"))
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var row = await FindAsync(conn, null, id, role == "admin" ? null : StaffScope.ClubIdOf(ctx.User), false, ct);
            return row is null || row.Status != "draft" || role == "manager" && StaffScope.ClubIdOf(ctx.User) is null
                ? DraftErrors.NotFound.ToResult()
                : Results.Ok(ToDto(row));
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/tournament-drafts", async (DraftRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var errors = DraftErrors.Validate(req, clock.GetUtcNow().UtcDateTime, out var rules);
            if (errors.Count > 0)
            {
                return ApiError.Validation(errors).ToResult();
            }

            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var venue = await ActiveVenueAsync(conn, tx, club, req.VenueId!.Value, ct);
            if (venue is null)
            {
                return VenueFieldError();
            }

            var extras = ExtraIds(req);
            if (!await ExtraVenuesActiveAsync(conn, tx, club, extras, ct))
            {
                return ExtraVenueFieldError();
            }

            var cfg = await PlatformConfigStore.ReadAsync(conn, tx, false, ct);

            // Limite de torneios em simultâneo: rascunhos e não terminados. Bloqueia a linha do clube para dois pedidos
            // ao mesmo tempo não passarem ambos o limite.
            await conn.ExecuteAsync(new CommandDefinition("SELECT 1 FROM clubs WHERE id = @Club FOR UPDATE", new { Club = club }, transaction: tx, cancellationToken: ct));
            var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM tournaments WHERE club_id = @Club AND status NOT IN ('finished', 'cancelled')",
                new { Club = club }, transaction: tx, cancellationToken: ct));
            if (open >= cfg.MaxTournamentsPerClub)
            {
                return DraftErrors.LimitReached(open, cfg.MaxTournamentsPerClub).ToResult();
            }

            var id = Guid.NewGuid();
            var now = clock.GetUtcNow().UtcDateTime;
            var actor = audit.ActorOf(ctx);
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO tournaments (id, name, description, sport, format, has_third_place, tiebreakers, gender, status,
                    registration_opens_at, registration_closes_at, starts_on, ends_on, location_name, location_address, district, municipality,
                    entry_fee_cents, min_age, max_age, max_teams, min_teams, min_players_per_team, max_players_per_team, rules_text,
                    club_id, default_venue_id, commission_percent, created_by, created_at, updated_at)
                VALUES (@Id, @Name, @Description, @Sport, @Format, @HasThirdPlace, @Tiebreakers, @Gender, 'draft',
                    @Opens, @Closes, @StartsOn, @EndsOn, @LocName, @LocAddress, @District, @Municipality,
                    @Fee, @MinAge, @MaxAge, @MaxTeams, @MinTeams, @MinPlayers, @MaxPlayers, @RulesText,
                    @Club, @Venue, @Commission, @By, @Now, @Now)
                """,
                Params(req, rules, venue, id, now) with { Club = club, Commission = cfg.DefaultCommissionPercent, By = actor.StaffId },
                transaction: tx, cancellationToken: ct));
            await SaveExtraVenuesAsync(conn, tx, id, extras, ct);
            await audit.AppendAsync(conn, tx, actor,
                new AuditEntry("tournament.draft_created", "tournament", id.ToString(),
                    After: new { req.Name, req.Sport, req.Format, venueId = venue.Id, extraVenueIds = extras }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            var row = await FindAsync(conn, null, id, null, false, ct);
            return Results.Created($"/api/v1/staff/tournament-drafts/{id}", ToDto(row!));
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapPut("/tournament-drafts/{id:guid}", async (Guid id, DraftRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            var errors = DraftErrors.Validate(req, clock.GetUtcNow().UtcDateTime, out var rules);
            if (errors.Count > 0)
            {
                return ApiError.Validation(errors).ToResult();
            }

            var club = StaffScope.ClubIdOf(ctx.User);
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var before = club is null ? null : await FindAsync(conn, tx, id, club, true, ct);
            if (before is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (before.Status != "draft")
            {
                return DraftErrors.NotDraft.ToResult();
            }

            var venue = await ActiveVenueAsync(conn, tx, club!.Value, req.VenueId!.Value, ct);
            if (venue is null)
            {
                return VenueFieldError();
            }

            var extras = ExtraIds(req);
            if (!await ExtraVenuesActiveAsync(conn, tx, club.Value, extras, ct))
            {
                return ExtraVenueFieldError();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await conn.ExecuteAsync(new CommandDefinition(
                UpdateSql, Params(req, rules, venue, id, now), transaction: tx, cancellationToken: ct));
            await SaveExtraVenuesAsync(conn, tx, id, extras, ct);
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.draft_updated", "tournament", id.ToString(),
                    Before: new { before.Name, before.Sport, before.Format, venueId = before.DefaultVenueId, extraVenueIds = before.ExtraVenueIds },
                    After: new { req.Name, req.Sport, req.Format, venueId = venue.Id, extraVenueIds = extras }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            var row = await FindAsync(conn, null, id, null, false, ct);
            return Results.Ok(ToDto(row!));
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Um rascunho ainda não tem equipas, jogos nem pagamentos: pode apagar-se (fica na auditoria).
        g.MapDelete("/tournament-drafts/{id:guid}", async (Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, IImageStorage images, CancellationToken ct) =>
        {
            var club = StaffScope.ClubIdOf(ctx.User);
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = club is null ? null : await FindAsync(conn, tx, id, club, true, ct);
            if (row is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (row.Status != "draft")
            {
                return DraftErrors.NotDraft.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM tournaments WHERE id = @Id", new { Id = id }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.draft_deleted", "tournament", id.ToString(), Before: new { row.Name, row.Sport, row.Format }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            await DeleteCoverFilesAsync(images, row.CoverKey);
            return Results.NoContent();
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        MapCoverEndpoints(g);
    }

    /// <summary>O UPDATE dos campos editáveis: igual no rascunho e no torneio publicado (13c-2).</summary>
    internal const string UpdateSql =
        """
        UPDATE tournaments SET name = @Name, description = @Description, sport = @Sport, format = @Format, has_third_place = @HasThirdPlace,
            tiebreakers = @Tiebreakers, gender = @Gender, registration_opens_at = @Opens, registration_closes_at = @Closes,
            starts_on = @StartsOn, ends_on = @EndsOn, location_name = @LocName, location_address = @LocAddress, district = @District,
            municipality = @Municipality, entry_fee_cents = @Fee, min_age = @MinAge, max_age = @MaxAge, max_teams = @MaxTeams, min_teams = @MinTeams,
            min_players_per_team = @MinPlayers, max_players_per_team = @MaxPlayers, rules_text = @RulesText,
            default_venue_id = @Venue, updated_at = @Now
        WHERE id = @Id
        """;

    internal static string CoverFile(Guid key, bool thumb) => thumb ? $"cover_{key:N}_thumb.webp" : $"cover_{key:N}.webp";

    internal static async Task DeleteCoverFilesAsync(IImageStorage images, Guid? key)
    {
        if (key is not { } k)
        {
            return;
        }

        try
        {
            await images.DeleteAsync(CoverFile(k, false), CancellationToken.None);
            await images.DeleteAsync(CoverFile(k, true), CancellationToken.None);
        }
        catch (IOException)
        {
            // ficheiro órfão: não impede a operação (já está tudo gravado na base de dados)
        }
    }

    internal static readonly ApiError ImageTooLarge =
        new(StatusCodes.Status413PayloadTooLarge, "image_too_large", "A imagem é grande de mais (máximo 5 MB).");

    internal static readonly ApiError ImageInvalid =
        new(StatusCodes.Status400BadRequest, "image_invalid", "Envia uma imagem JPG, PNG ou WebP válida.");

    internal static readonly ApiError NoCover =
        new(StatusCodes.Status404NotFound, "cover_not_found", "Este torneio não tem imagem.");

    /// <summary>Capa do rascunho: o gestor envia (corpo = bytes da imagem) e remove; gestor e admin veem.</summary>
    private static void MapCoverEndpoints(RouteGroupBuilder g)
    {
        g.MapPut("/tournament-drafts/{id:guid}/cover", async (Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, IImageStorage images, CancellationToken ct) =>
        {
            var club = StaffScope.ClubIdOf(ctx.User);
            if (club is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (ctx.Request.ContentLength > CoverImageProcessor.MaxBytes)
            {
                return ImageTooLarge.ToResult();
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > CoverImageProcessor.MaxBytes)
                {
                    return ImageTooLarge.ToResult();
                }
            }

            var processed = buffer.Length == 0 ? null : CoverImageProcessor.Process(buffer.ToArray());
            if (processed is null)
            {
                return ImageInvalid.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = await FindAsync(conn, tx, id, club, true, ct);
            if (row is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (row.Status != "draft")
            {
                return DraftErrors.NotDraft.ToResult();
            }

            var key = Guid.NewGuid();
            await images.SaveAsync(CoverFile(key, false), processed.Full, ct);
            await images.SaveAsync(CoverFile(key, true), processed.Thumb, ct);
            try
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE tournaments SET cover_key = @Key, updated_at = now() WHERE id = @Id",
                    new { Key = key, Id = id }, transaction: tx, cancellationToken: ct));
                await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                    new AuditEntry("tournament.draft_cover_set", "tournament", id.ToString(), ClubId: club,
                        Before: new { hadCover = row.CoverKey != null }, After: new { name = row.Name, bytes = processed.Full.Length }), ct);
                await tx.CommitAsync(ct);
            }
            catch
            {
                await DeleteCoverFilesAsync(images, key);
                throw;
            }

            await DeleteCoverFilesAsync(images, row.CoverKey);
            var fresh = await FindAsync(conn, null, id, club, false, ct);
            return Results.Ok(ToDto(fresh!));
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapDelete("/tournament-drafts/{id:guid}/cover", async (Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, IImageStorage images, CancellationToken ct) =>
        {
            var club = StaffScope.ClubIdOf(ctx.User);
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = club is null ? null : await FindAsync(conn, tx, id, club, true, ct);
            if (row is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (row.Status != "draft")
            {
                return DraftErrors.NotDraft.ToResult();
            }

            if (row.CoverKey is null)
            {
                return NoCover.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE tournaments SET cover_key = NULL, updated_at = now() WHERE id = @Id", new { Id = id }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.draft_cover_removed", "tournament", id.ToString(), ClubId: club, Before: new { name = row.Name, hadCover = true }), ct);
            await tx.CommitAsync(ct);
            await DeleteCoverFilesAsync(images, row.CoverKey);
            var fresh = await FindAsync(conn, null, id, club, false, ct);
            return Results.Ok(ToDto(fresh!));
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapGet("/tournament-drafts/{id:guid}/cover", async (Guid id, string? size, HttpContext ctx, NpgsqlDataSource db, IImageStorage images, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            if (role is not ("admin" or "manager") || role == "manager" && StaffScope.ClubIdOf(ctx.User) is null)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var row = await FindAsync(conn, null, id, role == "admin" ? null : StaffScope.ClubIdOf(ctx.User), false, ct);
            if (row is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (row.CoverKey is not { } key)
            {
                return NoCover.ToResult();
            }

            var bytes = await images.ReadAsync(CoverFile(key, size == "thumb"), ct);
            if (bytes is null)
            {
                return NoCover.ToResult();
            }

            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.File(bytes, "image/webp");
        }).RequireAuthorization(StaffSessionService.PolicyAny);
    }

    internal static IResult VenueFieldError() =>
        ApiError.Validation(new Dictionary<string, string[]> { ["venueId"] = ["Escolhe um dos locais ativos do teu clube."] }).ToResult();

    internal static async Task<DraftRow?> FindAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, Guid? club, bool forUpdate, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition(
            Select + "\nWHERE t.id = @Id AND (@Club::uuid IS NULL OR t.club_id = @Club)" + (forUpdate ? " FOR UPDATE OF t" : ""),
            new { Id = id, Club = club }, transaction: tx, cancellationToken: ct));

    internal sealed class VenueInfo
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Address { get; set; } = "";
        public string District { get; set; } = "";
        public string Municipality { get; set; } = "";
    }

    /// <summary>Máximo de locais além do principal.</summary>
    internal const int MaxExtraVenues = 10;

    /// <summary>Os outros locais pedidos: sem repetidos e sem o principal.</summary>
    internal static Guid[] ExtraIds(DraftRequest r) =>
        (r.ExtraVenueIds ?? []).Distinct().Where(x => x != r.VenueId).ToArray();

    internal static ApiError ExtraVenueFieldErrorValue =>
        ApiError.Validation(new Dictionary<string, string[]> { ["extraVenueIds"] = ["Escolhe só locais ativos do teu clube."] });

    internal static IResult ExtraVenueFieldError() => ExtraVenueFieldErrorValue.ToResult();

    /// <summary>Todos os outros locais existem, são do clube e estão ativos (tranca-os até ao fim da transação).</summary>
    internal static async Task<bool> ExtraVenuesActiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid club, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0)
        {
            return true;
        }

        var found = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM venues WHERE id = ANY(@Ids) AND club_id = @Club AND archived_at IS NULL FOR SHARE",
            new { Ids = ids, Club = club }, transaction: tx, cancellationToken: ct))).Count();
        return found == ids.Length;
    }

    /// <summary>Substitui os outros locais do torneio (pela ordem recebida).</summary>
    internal static async Task SaveExtraVenuesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournament, Guid[] ids, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM tournament_extra_venues WHERE tournament_id = @T", new { T = tournament }, transaction: tx, cancellationToken: ct));
        if (ids.Length > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO tournament_extra_venues (tournament_id, venue_id, position)
                SELECT @T, x.v, (x.n - 1)::smallint FROM unnest(@Ids) WITH ORDINALITY AS x(v, n)
                """,
                new { T = tournament, Ids = ids }, transaction: tx, cancellationToken: ct));
        }
    }

    internal static async Task<VenueInfo?> ActiveVenueAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid club, Guid venue, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<VenueInfo>(new CommandDefinition(
            "SELECT id, name, address, district, municipality FROM venues WHERE id = @Venue AND club_id = @Club AND archived_at IS NULL FOR SHARE",
            new { Venue = venue, Club = club }, transaction: tx, cancellationToken: ct));

    internal sealed record Args(
        Guid Id, string Name, string? Description, string Sport, string Format, bool HasThirdPlace, string[] Tiebreakers, string Gender,
        DateTime? Opens, DateTime Closes, DateOnly StartsOn, DateOnly EndsOn, string LocName, string LocAddress, string District, string Municipality,
        int Fee, int MinAge, int? MaxAge, int? MaxTeams, int MinTeams, int MinPlayers, int MaxPlayers, string? RulesText, Guid Venue, DateTime Now)
    {
        public Guid? Club { get; init; }
        public decimal? Commission { get; init; }
        public Guid? By { get; init; }
    }

    internal static Args Params(DraftRequest r, string[] rules, VenueInfo v, Guid id, DateTime now) => new(
        id, r.Name!.Trim(), string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim(), r.Sport!, r.Format!, r.HasThirdPlace ?? false,
        r.Tiebreakers is { Length: > 0 } ? r.Tiebreakers.Distinct().ToArray() : [], r.Gender!,
        r.RegistrationOpensAt?.ToUniversalTime(), r.RegistrationClosesAt!.Value.ToUniversalTime(), r.StartsOn!.Value, r.EndsOn!.Value,
        v.Name, v.Address, v.District, v.Municipality,
        r.EntryFeeCents!.Value, r.MinAge!.Value, r.MaxAge, r.MaxTeams, r.MinTeams!.Value, r.MinPlayersPerTeam!.Value, r.MaxPlayersPerTeam!.Value,
        DraftRules.Format(rules), v.Id, now);
}
