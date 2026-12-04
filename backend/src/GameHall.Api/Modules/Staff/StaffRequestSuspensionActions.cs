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
    public Guid? ClubId { get; set; }
    public DateTime? FirstPaymentAt { get; set; }
}

/// <summary>Suspender um clube (modo só de leitura para o gestor, árbitros bloqueados). Fase 12c-1.</summary>
public sealed class ClubSuspendAction : IStaffRequestAction
{
    private static string TruncateReason(string s) => s.Length <= 1000 ? s : s[..1000];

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
        // Cascata (13a): os torneios do clube que se podem suspender ficam suspensos (com aviso aos jogadores). Ao reativar o
        // clube NÃO se retomam sozinhos: o admin retoma cada um por pedido (pode haver prazos para rever).
        // 13c-5: só se suspende depois do 1.º pagamento. Os torneios sem pagamentos são eliminados (cancelados, sem
        // reembolsos) com aviso «eliminado por motivo de suspensão do clube»; os que já têm pagamentos ficam suspensos.
        var tournaments = (await conn.QueryAsync<(Guid Id, bool Paid)>(new CommandDefinition(
            "SELECT id, first_payment_at IS NOT NULL FROM tournaments WHERE club_id = @Id AND suspended_at IS NULL AND status = ANY(@Statuses) ORDER BY id",
            new { target.Id, Statuses = TournamentSuspender.Suspendable }, transaction: tx, cancellationToken: ct))).ToArray();
        var suspended = 0;
        var cancelled = 0;
        foreach (var (tournamentId, paid) in tournaments)
        {
            if (paid)
            {
                if (await TournamentSuspender.SuspendAsync(conn, tx, tournamentId, TruncateReason($"Clube suspenso: {request.Reason}"), approver, audit, now, request, target.Id, ct))
                {
                    suspended++;
                }
            }
            else if (await TournamentCanceller.CancelUnpaidAsync(conn, tx, tournamentId, TruncateReason($"Clube suspenso: {request.Reason}"), "club_suspended",
                         SuspensionTexts.RemovedByClubSuspension, approver, audit, now, target.Id, ct) == TournamentCanceller.Outcome.Cancelled)
            {
                cancelled++;
            }
        }

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("club.suspended", "club", target.Id.ToString(),
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy, tournamentsSuspended = suspended, tournamentsCancelled = cancelled },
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
    private static string[] Suspendable => TournamentSuspender.Suspendable;

    public string Kind => RequestKinds.TournamentSuspend;
    public string TargetType => TargetTypes.Tournament;
    public string Describe(string targetName) => $"suspender o torneio {targetName}";

    public ApiError? Validate(Guid requesterId, StaffTarget target) => TournamentSuspender.ValidateTarget(target);

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        return await TournamentSuspender.SuspendAsync(conn, tx, target.Id, request.Reason, approver, audit, now, request, null, ct)
            ? null
            : RequestErrors.InvalidTarget("O torneio já não pode ser suspenso.");
    }
}

/// <summary>
/// Suspensão TEMPORÁRIA pedida pelo gestor do clube (ex.: o local ficou indisponível). Decidida por UM admin, sem
/// reautenticação. Faz o mesmo que a suspensão pedida entre admins; retomar continua a ser um pedido de admin.
/// </summary>
public sealed class TournamentSuspendRequestAction : IStaffRequestAction
{
    public string Kind => RequestKinds.TournamentSuspendRequest;
    public string TargetType => TargetTypes.Tournament;
    public bool ManagerRequest => true;
    public string Describe(string targetName) => $"suspender temporariamente o torneio «{targetName}» (pedido do gestor)";
    public string DescribeForRequester(string targetName) => $"suspender o torneio «{targetName}»";

    public ApiError? Validate(Guid requesterId, StaffTarget target) => TournamentSuspender.ValidateTarget(target);

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct) =>
        await TournamentSuspender.SuspendAsync(conn, tx, target.Id, request.Reason, approver, audit, now, request, null, ct)
            ? null
            : RequestErrors.InvalidTarget("O torneio já não pode ser suspenso.");
}

/// <summary>Suspensão de UM torneio dentro de uma transação já aberta: usada pelo pedido de suspensão e pela cascata do clube.</summary>
internal static class TournamentSuspender
{
    public static readonly string[] Suspendable = ["registration_open", "registration_closed", "ongoing"];

    /// <summary>Regras de quem pode ser suspenso: estado certo e já com o 1.º pagamento (antes disso cancela-se).</summary>
    public static ApiError? ValidateTarget(StaffTarget target) =>
        target.Status == "suspended" ? RequestErrors.InvalidTarget("O torneio já está suspenso.")
        : !Suspendable.Contains(target.Status) ? RequestErrors.InvalidTarget("Só se suspende um torneio com inscrições abertas ou fechadas, ou a decorrer.")
        : !target.HasPayments ? RequestErrors.InvalidTarget("Só se suspende um torneio depois do 1.º pagamento. Antes disso, cancela-se.")
        : null;

    /// <summary>Devolve false (sem mexer em nada) se o torneio já não se pode suspender.</summary>
    public static async Task<bool> SuspendAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournamentId, string reason, StaffActor approver, StaffAudit audit,
        DateTime now, StaffRequestRow request, Guid? viaClubId, CancellationToken ct)
    {
        // Ordem de bloqueios do projeto: o torneio primeiro, depois as equipas.
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            "SELECT status, suspended_at, registration_closes_at, club_id, first_payment_at FROM tournaments WHERE id = @Id FOR UPDATE", new { Id = tournamentId }, transaction: tx, cancellationToken: ct));
        if (t is null || t.SuspendedAt is not null || !Suspendable.Contains(t.Status) || t.FirstPaymentAt is null)
        {
            return false;
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments
            SET suspended_at = @Now, suspended_by = @By, suspension_reason = @Reason, updated_at = @Now
            WHERE id = @Id
            """,
            new { Id = tournamentId, Now = now, By = approver.StaffId, Reason = reason }, transaction: tx, cancellationToken: ct));

        var reserved = (await conn.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT id FROM teams
            WHERE tournament_id = @Id AND reserved_at IS NOT NULL AND confirmed_at IS NULL AND NOT is_demo
            FOR UPDATE
            """,
            new { Id = tournamentId }, transaction: tx, cancellationToken: ct))).ToArray();
        foreach (var teamId in reserved)
        {
            await ReservationAllocator.ResetToFormingAsync(conn, tx, teamId);
        }

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("tournament.suspended", "tournament", tournamentId.ToString(),
                Before: new { status = t.Status },
                After: new
                {
                    via = viaClubId is null ? "request" : "club_suspended", requestId = request.Id, requestedBy = request.RequestedBy,
                    clubId = viaClubId, reservationsReleased = reserved.Length,
                },
                Reason: request.Reason, ClubId: t.ClubId), ct);
        await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, tournamentId, NotificationTypes.TournamentSuspended,
            SuspensionTexts.SuspendedTitle, name => SuspensionTexts.Suspended(name, reason), ct);
        return true;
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

    private const string ClubSuspendedMessage = "O clube está suspenso: não se retoma um torneio enquanto o clube estiver suspenso (reativa o clube primeiro).";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status != "suspended" ? RequestErrors.InvalidTarget("O torneio não está suspenso.")
        : target.ClubSuspended ? RequestErrors.InvalidTarget(ClubSuspendedMessage)
        : null;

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
            "SELECT status, suspended_at, registration_closes_at, club_id FROM tournaments WHERE id = @Id FOR UPDATE",
            new { target.Id }, transaction: tx, cancellationToken: ct));
        if (t?.SuspendedAt is null)
        {
            return RequestErrors.InvalidTarget("O torneio não está suspenso.");
        }

        if (await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM clubs WHERE id = @C AND status = 'suspended')", new { C = t.ClubId }, transaction: tx, cancellationToken: ct)))
        {
            return RequestErrors.InvalidTarget(ClubSuspendedMessage);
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
    public string Describe(string targetName) => $"reembolsar o torneio {targetName}";

    // 13c-5: só se reembolsa um torneio SUSPENSO (o que já tem o 1.º pagamento). Antes do 1.º pagamento o torneio cancela-se
    // diretamente (admin ou gestor). O estado real confirma-se na execução.
    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "suspended" && target.HasPayments
            ? null
            : RequestErrors.InvalidTarget("Só se reembolsa um torneio suspenso (depois do 1.º pagamento). Antes disso, cancela-se.");

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            "SELECT status, suspended_at, registration_closes_at, first_payment_at FROM tournaments WHERE id = @Id FOR UPDATE", new { target.Id }, transaction: tx, cancellationToken: ct));
        if (t is null || !Cancellable.Contains(t.Status) || t.SuspendedAt is null || t.FirstPaymentAt is null)
        {
            return RequestErrors.InvalidTarget("O torneio já não pode ser reembolsado (tem de estar suspenso e com pagamentos).");
        }

        await TournamentRefunds.CancelAndRecordAsync(conn, tx, target.Id, t.Status, t.SuspendedAt is not null, request.Reason,
            request.Id, request.RequestedBy, "request", approver, audit, now, ct);
        return null;
    }
}

/// <summary>
/// 13d-1: o gestor pede o cancelamento COM reembolsos de um torneio «à espera de decisão» (prazo passou sem o mínimo de
/// equipas). O gestor nunca cancela sozinho um torneio com pagamentos: decide um admin, com reautenticação. Se aprovado,
/// cancela o torneio, regista os reembolsos de quem pagou e avisa as equipas.
/// </summary>
public sealed class TournamentCancelRequestAction : IStaffRequestAction
{
    public string Kind => RequestKinds.TournamentCancelRequest;
    public string TargetType => TargetTypes.Tournament;
    public bool ManagerRequest => true;
    public bool ManagerNeedsReauth => true;

    public string Describe(string targetName) => $"cancelar com reembolso o torneio «{targetName}» (pedido do gestor)";
    public string DescribeForRequester(string targetName) => $"cancelar o torneio «{targetName}»";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status == "registration_closed" && target.AwaitingDecision && target.HasPayments
            ? null
            : RequestErrors.InvalidTarget("Só se pede o cancelamento com reembolso de um torneio à espera da tua decisão e com pagamentos.");

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            "SELECT status, suspended_at, registration_closes_at, first_payment_at FROM tournaments WHERE id = @Id AND awaiting_decision_at IS NOT NULL FOR UPDATE",
            new { target.Id }, transaction: tx, cancellationToken: ct));
        if (t is null || t.Status != "registration_closed" || t.SuspendedAt is not null || t.FirstPaymentAt is null)
        {
            return RequestErrors.InvalidTarget("O torneio já não está à espera de decisão.");
        }

        await TournamentRefunds.CancelAndRecordAsync(conn, tx, target.Id, t.Status, false, request.Reason,
            request.Id, request.RequestedBy, "manager_request", approver, audit, now, ct);
        return null;
    }
}
