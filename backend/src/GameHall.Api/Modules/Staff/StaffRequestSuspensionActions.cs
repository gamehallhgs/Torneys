using GameHall.Api.Modules.Notifications;
using System.Text.Json;
using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Teams;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Linha lida (e bloqueada) do torneio pelas ações de suspensão. Nomes = colunas (snake_case).</summary>
internal sealed class TournamentState
{
    public string Status { get; set; } = "";
    public DateTime? SuspendedAt { get; set; }
    public DateTime RegistrationClosesAt { get; set; }
}

/// <summary>Suspender um clube (modo só de leitura para o gestor, árbitros bloqueados). Fase 12c-1.</summary>
public sealed class ClubSuspendAction : IStaffRequestAction
{
    public string Kind => RequestKinds.ClubSuspend;
    public string TargetType => TargetTypes.Club;
    public string Describe(string targetName) => $"suspender o clube {targetName}";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "active" ? null : RequestErrors.InvalidTarget("O clube já está suspenso.");

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var status = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT status FROM clubs WHERE id = @Id FOR UPDATE", new { target.Id }, transaction: tx, cancellationToken: ct));
        if (status != "active")
        {
            return RequestErrors.InvalidTarget("O clube já está suspenso.");
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE clubs SET status = 'suspended', suspended_at = @Now, suspension_reason = @Reason, updated_at = @Now WHERE id = @Id",
            new { target.Id, Now = now, request.Reason }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("club.suspended", "club", target.Id.ToString(),
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy },
                Reason: request.Reason, ClubId: target.Id), ct);
        return null;
    }
}

/// <summary>Reativar um clube suspenso. Fase 12c-1.</summary>
public sealed class ClubReactivateAction : IStaffRequestAction
{
    public string Kind => RequestKinds.ClubReactivate;
    public string TargetType => TargetTypes.Club;
    public string Describe(string targetName) => $"reativar o clube {targetName}";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "suspended" ? null : RequestErrors.InvalidTarget("O clube não está suspenso.");

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var status = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT status FROM clubs WHERE id = @Id FOR UPDATE", new { target.Id }, transaction: tx, cancellationToken: ct));
        if (status != "suspended")
        {
            return RequestErrors.InvalidTarget("O clube não está suspenso.");
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE clubs SET status = 'active', suspended_at = NULL, suspension_reason = NULL, updated_at = @Now WHERE id = @Id",
            new { target.Id, Now = now }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("club.reactivated", "club", target.Id.ToString(),
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy },
                Reason: request.Reason, ClubId: target.Id), ct);
        return null;
    }
}

/// <summary>
/// Suspender um torneio: sem novas inscrições nem ações das equipas, trabalhos em segundo plano a ignorá-lo. As reservas
/// a meio do pagamento cancelam-se (nada foi cobrado; a equipa volta à formação e refaz o pagamento se o torneio retomar).
/// </summary>
public sealed class TournamentSuspendAction : IStaffRequestAction
{
    private static readonly string[] Suspendable = ["registration_open", "registration_closed", "ongoing"];

    public string Kind => RequestKinds.TournamentSuspend;
    public string TargetType => TargetTypes.Tournament;
    public string Describe(string targetName) => $"suspender o torneio {targetName}";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "suspended" ? RequestErrors.InvalidTarget("O torneio já está suspenso.")
        : Suspendable.Contains(target.Status) ? null
        : RequestErrors.InvalidTarget("Só se suspende um torneio com inscrições abertas ou fechadas, ou a decorrer.");

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        // Ordem de bloqueios do projeto: o torneio primeiro, depois as equipas.
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            "SELECT status, suspended_at, registration_closes_at FROM tournaments WHERE id = @Id FOR UPDATE", new { target.Id }, transaction: tx, cancellationToken: ct));
        if (t is null || t.SuspendedAt is not null || !Suspendable.Contains(t.Status))
        {
            return RequestErrors.InvalidTarget("O torneio já não pode ser suspenso.");
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments
            SET suspended_at = @Now, suspended_by = @By, suspension_reason = @Reason, updated_at = @Now
            WHERE id = @Id
            """,
            new { target.Id, Now = now, By = approver.StaffId, request.Reason }, transaction: tx, cancellationToken: ct));

        var reserved = (await conn.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT id FROM teams
            WHERE tournament_id = @Id AND reserved_at IS NOT NULL AND confirmed_at IS NULL AND NOT is_demo
            FOR UPDATE
            """,
            new { target.Id }, transaction: tx, cancellationToken: ct))).ToArray();
        foreach (var teamId in reserved)
        {
            await ReservationAllocator.ResetToFormingAsync(conn, tx, teamId);
        }

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("tournament.suspended", "tournament", target.Id.ToString(),
                Before: new { status = t.Status },
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy, reservationsReleased = reserved.Length },
                Reason: request.Reason), ct);
        await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, target.Id, NotificationTypes.TournamentSuspended,
            SuspensionTexts.SuspendedTitle, name => SuspensionTexts.Suspended(name, request.Reason), ct);
        return null;
    }
}

/// <summary>
/// Retomar um torneio suspenso. Se as inscrições ainda estão abertas e o prazo já passou (ou acaba dentro de 1 hora) é
/// obrigatório dar um novo prazo, senão o trabalho em segundo plano fecharia as inscrições logo a seguir e eliminaria equipas.
/// </summary>
public sealed class TournamentResumeAction : IStaffRequestAction
{
    private static readonly TimeSpan MinimumLeft = TimeSpan.FromHours(1);

    public string Kind => RequestKinds.TournamentResume;
    public string TargetType => TargetTypes.Tournament;
    public string Describe(string targetName) => $"retomar o torneio {targetName}";

    public string? BuildPayload(CreateStaffRequest req, Dictionary<string, string[]> fields)
    {
        if (req.RegistrationClosesAt is not { } at)
        {
            return null;
        }

        if (at.ToUniversalTime() <= DateTime.UtcNow + MinimumLeft)
        {
            fields["registrationClosesAt"] = ["O novo fim das inscrições tem de ser daqui a mais de 1 hora."];
            return null;
        }

        return JsonSerializer.Serialize(new { registrationClosesAt = at.ToUniversalTime().ToString("O") });
    }

    private static DateTime? NewDeadline(string? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.TryGetProperty("registrationClosesAt", out var e)
                   && DateTime.TryParse(e.GetString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)
                ? d.ToUniversalTime()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "suspended" ? null : RequestErrors.InvalidTarget("O torneio não está suspenso.");

    public async Task<ApiError?> PreCheckAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? payload, StaffTarget target, CancellationToken ct)
    {
        var t = await conn.QuerySingleAsync<TournamentState>(new CommandDefinition(
            "SELECT status, registration_closes_at FROM tournaments WHERE id = @Id", new { target.Id }, transaction: tx, cancellationToken: ct));
        if (t.Status == "registration_open" && NewDeadline(payload) is null && t.RegistrationClosesAt <= DateTime.UtcNow + MinimumLeft)
        {
            return ApiError.Validation(new Dictionary<string, string[]>
            {
                ["registrationClosesAt"] = ["O prazo das inscrições já passou (ou acaba em menos de 1 hora): define quando fecham."]
            });
        }

        return null;
    }

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            "SELECT status, suspended_at, registration_closes_at FROM tournaments WHERE id = @Id FOR UPDATE",
            new { target.Id }, transaction: tx, cancellationToken: ct));
        if (t?.SuspendedAt is null)
        {
            return RequestErrors.InvalidTarget("O torneio não está suspenso.");
        }

        var newDeadline = t.Status == "registration_open" ? NewDeadline(request.Payload) : null;
        if (t.Status == "registration_open" && newDeadline is null && t.RegistrationClosesAt <= now + MinimumLeft)
        {
            return RequestErrors.InvalidTarget("O prazo das inscrições já passou: o pedido tem de indicar o novo prazo.");
        }

        if (newDeadline is { } d && d <= now)
        {
            return RequestErrors.InvalidTarget("O novo prazo das inscrições já passou.");
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments
            SET suspended_at = NULL, suspended_by = NULL, suspension_reason = NULL, updated_at = @Now,
                registration_closes_at = COALESCE(@NewDeadline, registration_closes_at)
            WHERE id = @Id
            """,
            new { target.Id, Now = now, NewDeadline = newDeadline }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("tournament.resumed", "tournament", target.Id.ToString(),
                Before: new { suspendedAt = t.SuspendedAt, registrationClosesAt = t.RegistrationClosesAt },
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy, registrationClosesAt = newDeadline },
                Reason: request.Reason), ct);
        await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, target.Id, NotificationTypes.TournamentResumed,
            SuspensionTexts.ResumedTitle, name => SuspensionTexts.Resumed(name, newDeadline), ct);
        return null;
    }
}

/// <summary>
/// Cancelar um torneio (também suspenso). Só muda o estado e regista o que há a devolver: dinheiro só mexe na fase
/// dos pagamentos. O valor é o que foi REALMENTE pago: no pagamento dividido, a parte de cada um (arredondada para cima)
/// × os jogadores que pagaram (pode passar o preço do torneio em cêntimos); no «o líder paga tudo», o que o líder pagou.
/// Reservas por pagar voltam à formação.
/// </summary>
public sealed class TournamentCancelAction : IStaffRequestAction
{
    private static readonly string[] Cancellable = ["registration_open", "registration_closed", "ongoing"];

    public string Kind => RequestKinds.TournamentCancel;
    public string TargetType => TargetTypes.Tournament;
    public string Describe(string targetName) => $"cancelar o torneio {targetName}";

    // O estado do alvo vem como «suspended» quando está suspenso; o estado real confirma-se na execução.
    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "suspended" || Cancellable.Contains(target.Status)
            ? null
            : RequestErrors.InvalidTarget("Só se cancela um torneio com inscrições abertas ou fechadas, ou a decorrer.");

    private sealed class DueRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public int Cents { get; set; }
    }

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            "SELECT status, suspended_at, registration_closes_at FROM tournaments WHERE id = @Id FOR UPDATE", new { target.Id }, transaction: tx, cancellationToken: ct));
        if (t is null || !Cancellable.Contains(t.Status))
        {
            return RequestErrors.InvalidTarget("O torneio já não pode ser cancelado.");
        }

        // Valores a devolver (antes de mexer nas reservas, que não têm pagamentos cobrados).
        var due = (await conn.QueryAsync<DueRow>(new CommandDefinition(
            """
            SELECT x.id, x.name,
                   CASE WHEN x.payment_mode = 'total' THEN COALESCE(x.share_cents, 0)
                        ELSE COALESCE(x.share_cents, 0) * (SELECT count(*)::int FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL)
                   END AS cents
            FROM teams x
            WHERE x.tournament_id = @Id AND NOT x.is_demo
              AND EXISTS (SELECT 1 FROM team_members m WHERE m.team_id = x.id AND m.paid_at IS NOT NULL)
            """,
            new { target.Id }, transaction: tx, cancellationToken: ct))).Where(d => d.Cents > 0).ToList();
        foreach (var d in due)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO refunds_due (id, tournament_id, team_id, team_name, amount_cents, reason, request_id)
                VALUES (@Id, @T, @Team, @Name, @Cents, @Reason, @Req)
                """,
                new { Id = Guid.NewGuid(), T = target.Id, Team = d.Id, d.Name, d.Cents, request.Reason, Req = request.Id },
                transaction: tx, cancellationToken: ct));
        }

        var reserved = (await conn.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT id FROM teams
            WHERE tournament_id = @Id AND reserved_at IS NOT NULL AND confirmed_at IS NULL AND NOT is_demo
            FOR UPDATE
            """,
            new { target.Id }, transaction: tx, cancellationToken: ct))).ToArray();
        foreach (var teamId in reserved)
        {
            await ReservationAllocator.ResetToFormingAsync(conn, tx, teamId);
        }

        // Aviso antes de a suspensão (se havia) ser limpa; a notificação não depende dela.
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments
            SET status = 'cancelled', suspended_at = NULL, suspended_by = NULL, suspension_reason = NULL, updated_at = @Now
            WHERE id = @Id
            """,
            new { target.Id, Now = now }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("tournament.cancelled", "tournament", target.Id.ToString(),
                Before: new { status = t.Status, suspended = t.SuspendedAt is not null },
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy, refundsDue = due.Count, refundsDueCents = due.Sum(d => d.Cents) },
                Reason: request.Reason), ct);
        await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, target.Id, NotificationTypes.TournamentCancelled,
            SuspensionTexts.CancelledTitle, name => SuspensionTexts.Cancelled(name, request.Reason), ct);
        return null;
    }
}
