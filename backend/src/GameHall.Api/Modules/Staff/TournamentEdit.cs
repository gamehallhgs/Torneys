using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Teams;
using GameHall.Api.Modules.Tournaments;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

public static class EditErrors
{
    public static readonly ApiError NotEditable =
        new(StatusCodes.Status409Conflict, "tournament_not_editable",
            "Só se edita um torneio publicado com as inscrições abertas ou fechadas (os rascunhos editam-se à parte e os torneios a decorrer, terminados ou cancelados já não).");

    public static readonly ApiError NotCancellable = new(StatusCodes.Status409Conflict, "tournament_not_cancellable",
        "Só se cancela um torneio com inscrições abertas ou fechadas.");

    public static readonly ApiError HasPayments = new(StatusCodes.Status409Conflict, "tournament_has_payments",
        "Já houve pagamentos neste torneio: já não se pode cancelar aqui (pede ao administrador).");

    public static readonly ApiError HasPaymentsAdmin = new(StatusCodes.Status409Conflict, "tournament_has_payments",
        "Já houve pagamentos neste torneio: já não se cancela. Pede a suspensão e depois o reembolso.");

    public static readonly ApiError NotAwaitingDecision = new(StatusCodes.Status409Conflict, "tournament_not_awaiting_decision",
        "Este torneio não está à espera de uma decisão tua (as inscrições só se prolongam depois de terminarem sem o mínimo de equipas).");

    public static readonly ApiError Suspended =
        new(StatusCodes.Status409Conflict, "tournament_suspended", "Este torneio está suspenso pela organização: não se edita até ser retomado.");

    public static ApiError Fields(string code, string message, Dictionary<string, string[]> fields) =>
        new(StatusCodes.Status409Conflict, code, message, fields);
}

/// <summary>
/// Como cada campo do formulário se liga às definições «campos bloqueados» e ao aviso aos jogadores (fase 13c-2).
/// <c>Lock</c> = nome na lista das Definições (bloqueia depois do 1.º pagamento); <c>Notice</c> = o que aparece no aviso aos
/// jogadores (vazio = alteração que não afeta a participação, não avisa ninguém).
/// </summary>
public static class TournamentEditFields
{
    public sealed record Field(string Name, string? Lock, string? Notice);

    public static readonly IReadOnlyList<Field> All =
    [
        new("name", null, null),
        new("description", null, null),
        new("sport", "sport", "modalidade"),
        new("format", "format", "formato"),
        new("hasThirdPlace", "format", "formato"),
        new("tiebreakers", "format", "formato"),
        new("gender", "gender", "género"),
        new("minAge", "age_group", "idade"),
        new("maxAge", "age_group", "idade"),
        new("minTeams", "min_teams", null),
        new("maxTeams", "min_teams", null),
        new("minPlayersPerTeam", "players_per_team", "jogadores por equipa"),
        new("maxPlayersPerTeam", "players_per_team", "jogadores por equipa"),
        new("entryFeeCents", "price", "preço"),
        new("startsOn", null, "datas do torneio"),
        new("endsOn", null, "datas do torneio"),
        new("registrationOpensAt", null, "datas das inscrições"),
        new("registrationClosesAt", null, "datas das inscrições"),
        new("venueId", "location", "local"),
        new("extraVenueIds", "location", "local"),
        new("rules", "rules", "regras"),
    ];

    /// <summary>Campos do formulário que ficam bloqueados dado o conjunto de definições bloqueadas.</summary>
    public static string[] FormFieldsLockedBy(IEnumerable<string> locked) =>
        All.Where(f => f.Lock is not null && locked.Contains(f.Lock)).Select(f => f.Name).ToArray();

    private static DateTime Minute(DateTime d) => new(d.Ticks - d.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);

    /// <summary>Compara o que está gravado com o pedido (datas ao minuto: o painel só envia minutos). Devolve os nomes dos campos que mudam.</summary>
    public static List<string> Changed(DraftRow b, DraftRequest r, string[] rules, Guid venueId)
    {
        var c = new List<string>();
        void Diff(string name, bool changed)
        {
            if (changed)
            {
                c.Add(name);
            }
        }

        Diff("name", b.Name != r.Name!.Trim());
        Diff("description", (b.Description ?? "") != (r.Description?.Trim() ?? ""));
        Diff("sport", b.Sport != r.Sport);
        Diff("format", b.Format != r.Format);
        Diff("hasThirdPlace", b.HasThirdPlace != (r.HasThirdPlace ?? false));
        Diff("tiebreakers", !b.Tiebreakers.SequenceEqual(r.Tiebreakers ?? []));
        Diff("gender", b.Gender != r.Gender);
        Diff("minAge", b.MinAge != r.MinAge);
        Diff("maxAge", b.MaxAge != r.MaxAge);
        Diff("minTeams", b.MinTeams != r.MinTeams);
        Diff("maxTeams", b.MaxTeams != r.MaxTeams);
        Diff("minPlayersPerTeam", b.MinPlayersPerTeam != r.MinPlayersPerTeam);
        Diff("maxPlayersPerTeam", b.MaxPlayersPerTeam != r.MaxPlayersPerTeam);
        Diff("entryFeeCents", b.EntryFeeCents != r.EntryFeeCents);
        Diff("startsOn", b.StartsOn != r.StartsOn);
        Diff("endsOn", b.EndsOn != r.EndsOn);
        Diff("registrationOpensAt", (b.RegistrationOpensAt is { } bo ? Minute(bo.ToUniversalTime()) : (DateTime?)null)
            != (r.RegistrationOpensAt is { } ro ? Minute(ro.ToUniversalTime()) : (DateTime?)null));
        Diff("registrationClosesAt", Minute(b.RegistrationClosesAt.ToUniversalTime()) != Minute(r.RegistrationClosesAt!.Value.ToUniversalTime()));
        Diff("venueId", b.DefaultVenueId != venueId);
        Diff("extraVenueIds", !b.ExtraVenueIds.OrderBy(x => x).SequenceEqual(TournamentDraftEndpoints.ExtraIds(r).OrderBy(x => x)));
        Diff("rules", !DraftRules.Parse(b.RulesText).SequenceEqual(rules));
        return c;
    }

    /// <summary>O que avisar aos jogadores (sem repetições, pela ordem do formulário). Vazio = nada a avisar.</summary>
    public static List<string> NoticeOf(IEnumerable<string> changed) =>
        All.Where(f => f.Notice is not null && changed.Contains(f.Name)).Select(f => f.Notice!).Distinct().ToList();
}

/// <summary>
/// Editar um torneio já publicado (fase 13c-2). O gestor edita o seu torneio enquanto não houver o primeiro pagamento; depois só
/// os campos que NÃO estão bloqueados nas Definições. Alterações que afetam a participação avisam os jogadores com equipa.
/// Tudo fica na auditoria (antes e depois dos campos alterados).
/// </summary>
public sealed record CancelTournamentRequest(string? Reason);

public sealed record ExtendRegistrationRequest(DateTime? RegistrationClosesAt);

internal sealed class ExtendState
{
    public string Status { get; set; } = "";
    public bool Suspended { get; set; }
    public bool Awaiting { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateTime ClosesAt { get; set; }
}

public static class TournamentEditEndpoints
{
    private sealed class TeamStats
    {
        public int Total { get; set; }
        public int Closed { get; set; }
        public int Holding { get; set; }
        public int Largest { get; set; }
        public int SmallestClosed { get; set; }
    }

    private static readonly string[] EditableStatuses = ["registration_open", "registration_closed"];

    public static void MapTournamentEditEndpoints(this RouteGroupBuilder g)
    {
        // Os dados completos do torneio publicado, para o formulário de edição, com os campos que já estão bloqueados.
        g.MapGet("/club-tournaments/{id:guid}", async (Guid id, HttpContext ctx, NpgsqlDataSource db, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return DraftErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var row = await TournamentDraftEndpoints.FindAsync(conn, null, id, club, false, ct);
            if (row is null || row.Status == "draft")
            {
                return DraftErrors.NotFound.ToResult();
            }

            var firstPayment = await conn.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
                "SELECT first_payment_at FROM tournaments WHERE id = @Id", new { Id = id }, cancellationToken: ct));
            var cfg = await PlatformConfigStore.ReadAsync(conn, null, false, ct);
            var locked = firstPayment is null ? [] : TournamentEditFields.FormFieldsLockedBy(cfg.LockedFields);
            var suspended = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT suspended_at IS NOT NULL FROM tournaments WHERE id = @Id", new { Id = id }, cancellationToken: ct));
            return Results.Ok(new
            {
                tournament = TournamentDraftEndpoints.ToDto(row),
                hasPayments = firstPayment is not null,
                lockedFields = locked,
                canEdit = EditableStatuses.Contains(row.Status) && !suspended,
                canCancel = EditableStatuses.Contains(row.Status) && !suspended && firstPayment is null,
            });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        // Cancelar antes do 1.º pagamento: é como apagar o torneio (fica «cancelado», fora das listas, e avisa quem tinha equipa).
        g.MapPost("/club-tournaments/{id:guid}/cancel", async (
            Guid id, CancelTournamentRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var reason = req.Reason?.Trim() ?? "";
            if (reason.Length is < 5 or > 500)
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["reason"] = ["Indica o motivo (entre 5 e 500 caracteres)."] }).ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            // Tranca o torneio: um 1.º pagamento ao mesmo tempo espera por este pedido (e depois já não se cancela).
            var t = await TournamentDraftEndpoints.FindAsync(conn, tx, id, club, true, ct);
            if (t is null || t.Status == "draft")
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (!EditableStatuses.Contains(t.Status))
            {
                return EditErrors.NotCancellable.ToResult();
            }

            var meta = await conn.QuerySingleAsync<(DateTime? FirstPaymentAt, bool Suspended)>(new CommandDefinition(
                "SELECT first_payment_at, suspended_at IS NOT NULL FROM tournaments WHERE id = @Id", new { Id = id }, transaction: tx, cancellationToken: ct));
            if (meta.Suspended)
            {
                return EditErrors.Suspended.ToResult();
            }

            if (meta.FirstPaymentAt is not null)
            {
                return EditErrors.HasPayments.ToResult();
            }

            // Reservas por pagar voltam à formação (não houve cobrança).
            var reserved = (await conn.QueryAsync<Guid>(new CommandDefinition(
                "SELECT id FROM teams WHERE tournament_id = @Id AND reserved_at IS NOT NULL AND confirmed_at IS NULL AND NOT is_demo FOR UPDATE",
                new { Id = id }, transaction: tx, cancellationToken: ct))).ToArray();
            foreach (var teamId in reserved)
            {
                await ReservationAllocator.ResetToFormingAsync(conn, tx, teamId);
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE tournaments SET status = 'cancelled', updated_at = @Now WHERE id = @Id",
                new { Id = id, Now = now }, transaction: tx, cancellationToken: ct));
            var actor = audit.ActorOf(ctx);
            await audit.AppendAsync(conn, tx, actor,
                new AuditEntry("tournament.cancelled", "tournament", id.ToString(),
                    Before: new { status = t.Status }, After: new { via = "manager", status = "cancelled" }, Reason: reason, ClubId: club), ct);
            await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, id, NotificationTypes.TournamentRemoved,
                SuspensionTexts.CancelledTitle, name => SuspensionTexts.Removed(name, reason), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { cancelled = true });
        }).RequireAuthorization(StaffSessionService.PolicyManager).RequireRateLimiting("auth");

        // 13d-1: o prazo passou sem o mínimo de equipas e o torneio espera a decisão do gestor: prolongar as inscrições.
        // As equipas eliminadas não voltam (podem inscrever-se de novo). O novo fim respeita a regra do fecho (até às 23:59 de 2 dias antes do início).
        g.MapPost("/club-tournaments/{id:guid}/extend-registration", async (
            Guid id, ExtendRegistrationRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<ExtendState>(new CommandDefinition(
                """
                SELECT status, suspended_at IS NOT NULL AS suspended, awaiting_decision_at IS NOT NULL AS awaiting, starts_on,
                       registration_closes_at AS closes_at
                FROM tournaments WHERE id = @Id AND club_id = @Club AND status <> 'draft' FOR UPDATE
                """,
                new { Id = id, Club = club }, transaction: tx, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (t.Suspended)
            {
                return EditErrors.Suspended.ToResult();
            }

            if (t.Status != "registration_closed" || !t.Awaiting)
            {
                return EditErrors.NotAwaitingDecision.ToResult();
            }

            var latest = TournamentRules.LatestRegistrationClose(t.StartsOn);
            var fields = new Dictionary<string, string[]>();
            if (req.RegistrationClosesAt is not { } at)
            {
                fields["registrationClosesAt"] = ["Indica quando fecham as inscrições."];
            }
            else if (at.ToUniversalTime() <= now.AddHours(1))
            {
                fields["registrationClosesAt"] = ["O novo fim das inscrições tem de ser daqui a mais de 1 hora."];
            }
            else if (at.ToUniversalTime() > latest)
            {
                fields["registrationClosesAt"] = ["As inscrições fecham, no máximo, às 23:59 de 2 dias antes do início do torneio."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var newClose = req.RegistrationClosesAt!.Value.ToUniversalTime();
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE tournaments
                SET status = 'registration_open', registration_closes_at = @Close, awaiting_decision_at = NULL,
                    decision_warned_day3_at = NULL, decision_warned_day6_at = NULL, updated_at = @Now
                WHERE id = @Id
                """,
                new { Id = id, Close = newClose, Now = now }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.registration_extended", "tournament", id.ToString(),
                    Before: new { status = t.Status, registrationClosesAt = t.ClosesAt },
                    After: new { status = "registration_open", registrationClosesAt = newClose }, ClubId: club), ct);
            await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, id, NotificationTypes.TournamentChanged,
                SuspensionTexts.ChangedTitle, name => SuspensionTexts.RegistrationExtended(name, newClose), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { extended = true, registrationClosesAt = newClose });
        }).RequireAuthorization(StaffSessionService.PolicyManager).RequireRateLimiting("auth");

        g.MapPut("/club-tournaments/{id:guid}", async (
            Guid id, DraftRequest req, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, TimeProvider clock, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            // Tranca o torneio: um pagamento ao mesmo tempo espera por este pedido (o gatilho do 1.º pagamento atualiza esta linha).
            var before = await TournamentDraftEndpoints.FindAsync(conn, tx, id, club, true, ct);
            if (before is null || before.Status == "draft")
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (!EditableStatuses.Contains(before.Status))
            {
                return EditErrors.NotEditable.ToResult();
            }

            var meta = await conn.QuerySingleAsync<(DateTime? FirstPaymentAt, bool Suspended)>(new CommandDefinition(
                "SELECT first_payment_at, suspended_at IS NOT NULL FROM tournaments WHERE id = @Id", new { Id = id }, transaction: tx, cancellationToken: ct));
            if (meta.Suspended)
            {
                return EditErrors.Suspended.ToResult();
            }

            // A data de abertura já passou: não se altera (e o campo, se vier vazio, mantém-se).
            var opened = before.RegistrationOpensAt is { } bo && bo <= now;
            if (req.RegistrationOpensAt is null)
            {
                req = req with { RegistrationOpensAt = before.RegistrationOpensAt };
            }

            var errors = DraftErrors.Validate(req, now, out var rules, registrationOpened: opened, unchangedCloses: before.RegistrationClosesAt.ToUniversalTime());
            if (errors.Count > 0)
            {
                return ApiError.Validation(errors).ToResult();
            }

            var venue = await TournamentDraftEndpoints.ActiveVenueAsync(conn, tx, club, req.VenueId!.Value, ct);
            if (venue is null)
            {
                return TournamentDraftEndpoints.VenueFieldError();
            }

            var extras = TournamentDraftEndpoints.ExtraIds(req);
            if (!await TournamentDraftEndpoints.ExtraVenuesActiveAsync(conn, tx, club, extras, ct))
            {
                return TournamentDraftEndpoints.ExtraVenueFieldError();
            }

            var changed = TournamentEditFields.Changed(before, req, rules, venue.Id);
            if (opened && changed.Contains("registrationOpensAt"))
            {
                return ApiError.Validation(new Dictionary<string, string[]>
                {
                    ["registrationOpensAt"] = ["As inscrições já abriram: a data de abertura já não se altera."],
                }).ToResult();
            }

            // Até ao 1.º pagamento as datas mudam livremente. Depois, início e fim do torneio só por pedido ao
            // administrador e o fim das inscrições só se adia (sempre até 2 dias antes do início: ver a validação).
            var dateErrors = new Dictionary<string, string[]>();
            if (meta.FirstPaymentAt is not null)
            {
                foreach (var f in new[] { "startsOn", "endsOn" }.Where(changed.Contains))
                {
                    dateErrors[f] = ["Já há pagamentos: as datas do torneio só se alteram por pedido ao administrador."];
                }

                if (changed.Contains("registrationClosesAt") && req.RegistrationClosesAt < before.RegistrationClosesAt)
                {
                    dateErrors["registrationClosesAt"] = ["Já há pagamentos: o fim das inscrições só se pode adiar, não antecipar."];
                }
            }

            if (dateErrors.Count > 0)
            {
                return ApiError.Validation(dateErrors).ToResult();
            }

            if (changed.Count == 0)
            {
                await tx.RollbackAsync(ct);
                var same = await TournamentDraftEndpoints.FindAsync(conn, null, id, club, false, ct);
                return Results.Ok(new { tournament = TournamentDraftEndpoints.ToDto(same!), changed = Array.Empty<string>(), notified = false });
            }

            // Campos bloqueados nas Definições: só depois do 1.º pagamento.
            if (meta.FirstPaymentAt is not null)
            {
                var cfg = await PlatformConfigStore.ReadAsync(conn, tx, false, ct);
                var lockedNow = TournamentEditFields.FormFieldsLockedBy(cfg.LockedFields);
                var hit = changed.Where(lockedNow.Contains).ToList();
                if (hit.Count > 0)
                {
                    return EditErrors.Fields("tournament_field_locked",
                        "Já há pagamentos: alguns campos já não se podem alterar.",
                        hit.ToDictionary(f => f, _ => new[] { "Este campo já não se altera: o torneio já tem pagamentos." })).ToResult();
                }
            }

            // O que já está inscrito não pode ficar incoerente com o torneio.
            var stats = await conn.QuerySingleAsync<TeamStats>(new CommandDefinition(
                """
                WITH s AS (
                    SELECT x.*, (SELECT count(*) FROM team_members m WHERE m.team_id = x.id)::int AS n
                    FROM teams x WHERE x.tournament_id = @Id)
                SELECT count(*)::int AS total,
                       (count(*) FILTER (WHERE closed_at IS NOT NULL))::int AS closed,
                       (count(*) FILTER (WHERE reserved_at IS NOT NULL OR confirmed_at IS NOT NULL))::int AS holding,
                       COALESCE(max(n), 0)::int AS largest,
                       COALESCE(min(n) FILTER (WHERE closed_at IS NOT NULL), 0)::int AS smallest_closed
                FROM s
                """,
                new { Id = id }, transaction: tx, cancellationToken: ct));
            var conflicts = new Dictionary<string, string[]>();
            if (stats.Total > 0)
            {
                foreach (var f in new[] { "sport", "gender", "minAge", "maxAge" }.Where(changed.Contains))
                {
                    conflicts[f] = ["Já há equipas inscritas: esta característica já não se altera."];
                }
            }

            if (changed.Contains("entryFeeCents") && stats.Closed > 0)
            {
                conflicts["entryFeeCents"] = ["Há equipas já fechadas com o preço antigo: o preço já não se altera."];
            }

            if (changed.Contains("maxTeams") && req.MaxTeams is { } newMax && newMax < stats.Holding)
            {
                conflicts["maxTeams"] = [$"Já há {stats.Holding} equipas com vaga: as vagas não podem ser menos."];
            }

            if (changed.Contains("maxPlayersPerTeam") && req.MaxPlayersPerTeam < stats.Largest)
            {
                conflicts["maxPlayersPerTeam"] = [$"Há uma equipa com {stats.Largest} jogadores: o máximo não pode ser menor."];
            }

            if (changed.Contains("minPlayersPerTeam") && stats.Closed > 0 && req.MinPlayersPerTeam > stats.SmallestClosed)
            {
                conflicts["minPlayersPerTeam"] = [$"Há uma equipa já fechada com {stats.SmallestClosed} jogadores: o mínimo não pode ser maior."];
            }

            if (conflicts.Count > 0)
            {
                return EditErrors.Fields("tournament_has_teams",
                    "Já há equipas inscritas e esta alteração deixava-as incoerentes com o torneio.", conflicts).ToResult();
            }

            // Datas que não mudam ficam como estavam (o painel só envia minutos).
            var save = req with
            {
                RegistrationOpensAt = changed.Contains("registrationOpensAt") ? req.RegistrationOpensAt : before.RegistrationOpensAt,
                RegistrationClosesAt = changed.Contains("registrationClosesAt") ? req.RegistrationClosesAt : before.RegistrationClosesAt,
            };
            await conn.ExecuteAsync(new CommandDefinition(
                TournamentDraftEndpoints.UpdateSql, TournamentDraftEndpoints.Params(save, rules, venue, id, now),
                transaction: tx, cancellationToken: ct));
            if (changed.Contains("extraVenueIds"))
            {
                await TournamentDraftEndpoints.SaveExtraVenuesAsync(conn, tx, id, extras, ct);
            }

            var notice = TournamentEditFields.NoticeOf(changed);
            var actor = audit.ActorOf(ctx);
            await audit.AppendAsync(conn, tx, actor,
                new AuditEntry("tournament.updated", "tournament", id.ToString(),
                    Before: Pick(before, changed), After: Pick(save, rules, venue.Id, changed),
                    ClubId: club), ct);
            if (notice.Count > 0)
            {
                await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, id, NotificationTypes.TournamentChanged,
                    SuspensionTexts.ChangedTitle, name => SuspensionTexts.Changed(name, notice), ct);
            }

            await tx.CommitAsync(ct);
            var fresh = await TournamentDraftEndpoints.FindAsync(conn, null, id, club, false, ct);
            return Results.Ok(new { tournament = TournamentDraftEndpoints.ToDto(fresh!), changed, notified = notice.Count > 0 });
        }).RequireAuthorization(StaffSessionService.PolicyManager);
    }

    private static Dictionary<string, object?> Pick(DraftRow b, IEnumerable<string> changed)
    {
        var all = new Dictionary<string, object?>
        {
            ["name"] = b.Name, ["description"] = b.Description, ["sport"] = b.Sport, ["format"] = b.Format, ["hasThirdPlace"] = b.HasThirdPlace,
            ["tiebreakers"] = b.Tiebreakers, ["gender"] = b.Gender, ["minAge"] = b.MinAge, ["maxAge"] = b.MaxAge, ["minTeams"] = b.MinTeams, ["maxTeams"] = b.MaxTeams,
            ["minPlayersPerTeam"] = b.MinPlayersPerTeam, ["maxPlayersPerTeam"] = b.MaxPlayersPerTeam, ["entryFeeCents"] = b.EntryFeeCents,
            ["startsOn"] = b.StartsOn, ["endsOn"] = b.EndsOn, ["registrationOpensAt"] = b.RegistrationOpensAt,
            ["registrationClosesAt"] = b.RegistrationClosesAt, ["venueId"] = b.DefaultVenueId, ["extraVenueIds"] = b.ExtraVenueIds, ["rules"] = DraftRules.Parse(b.RulesText),
        };
        return all.Where(kv => changed.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    private static Dictionary<string, object?> Pick(DraftRequest r, string[] rules, Guid venueId, IEnumerable<string> changed)
    {
        var all = new Dictionary<string, object?>
        {
            ["name"] = r.Name?.Trim(), ["description"] = r.Description?.Trim(), ["sport"] = r.Sport, ["format"] = r.Format,
            ["hasThirdPlace"] = r.HasThirdPlace ?? false, ["tiebreakers"] = r.Tiebreakers, ["gender"] = r.Gender, ["minAge"] = r.MinAge,
            ["maxAge"] = r.MaxAge, ["minTeams"] = r.MinTeams, ["maxTeams"] = r.MaxTeams, ["minPlayersPerTeam"] = r.MinPlayersPerTeam,
            ["maxPlayersPerTeam"] = r.MaxPlayersPerTeam, ["entryFeeCents"] = r.EntryFeeCents, ["startsOn"] = r.StartsOn, ["endsOn"] = r.EndsOn,
            ["registrationOpensAt"] = r.RegistrationOpensAt, ["registrationClosesAt"] = r.RegistrationClosesAt, ["venueId"] = venueId,
            ["extraVenueIds"] = TournamentDraftEndpoints.ExtraIds(r), ["rules"] = rules,
        };
        return all.Where(kv => changed.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
    }
}
