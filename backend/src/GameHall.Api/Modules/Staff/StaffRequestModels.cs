using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

/// <summary>Estados de um pedido (coincidem com o CHECK da tabela staff_requests).</summary>
public static class RequestStatus
{
    public const string Pending = "pending";
    public const string Executed = "executed";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
    public const string Expired = "expired";
}

/// <summary>Tipos de pedido que já têm uma ação ligada ao motor de dois admins.</summary>
public static class RequestKinds
{
    public const string MfaReset = "mfa_reset";
    public const string AdminDisable = "admin_disable";
    public const string ManagerTransfer = "manager_transfer";
    public const string ClubSuspend = "club_suspend";
    public const string ClubReactivate = "club_reactivate";
    public const string TournamentSuspend = "tournament_suspend";
    public const string TournamentResume = "tournament_resume";
    public const string TournamentCancel = "tournament_cancel";
    public const string SettingsChange = "settings_change";
    public const string VenueRestore = "venue_restore";
    public const string TournamentPublish = "tournament_publish";
    public const string TournamentSuspendRequest = "tournament_suspend_request";
    public const string TournamentCancelRequest = "tournament_cancel_request";
    public const string TournamentDatesRequest = "tournament_dates_request";
}

/// <summary>Sobre o quê o pedido atua: uma conta de staff (por email) ou um clube/torneio (por id).</summary>
public static class TargetTypes
{
    public const string Staff = "staff";
    public const string Club = "club";
    public const string Tournament = "tournament";
    public const string Venue = "venue";

    /// <summary>Sem alvo: as definições da plataforma (um pedido aberto de cada vez).</summary>
    public const string Platform = "platform";
}

/// <param name="TargetEmail">Pedidos sobre uma conta de staff: o email da conta.</param>
/// <param name="NewEmail">Só para a transferência da conta de um gestor: o email do novo titular.</param>
/// <param name="TargetId">Pedidos sobre um clube ou um torneio: o id.</param>
/// <param name="Settings">Só para alterar as definições da plataforma: o que mudar (o que vier a null não muda).</param>
/// <param name="RegistrationClosesAt">Só para retomar um torneio: novo fim das inscrições (obrigatório se o prazo já passou ou está a acabar).</param>
public sealed record CreateStaffRequest(
    string? Kind, string? TargetEmail, string? Reason, string? NewEmail = null, Guid? TargetId = null, DateTime? RegistrationClosesAt = null, SettingsChanges? Settings = null,
    DateOnly? StartsOn = null, DateOnly? EndsOn = null);

public sealed record RejectStaffRequest(string? Note);

/// <summary>A conta sobre a qual o pedido atua (lida e, quando preciso, bloqueada dentro da transação).</summary>
public sealed class StaffTarget
{
    public Guid Id { get; set; }
    public string Role { get; set; } = "";
    public string Status { get; set; } = "";
    public Guid? ClubId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";

    /// <summary>Torneio: já houve o 1.º pagamento (first_payment_at). Decide se se cancela ou se suspende/reembolsa.</summary>
    public bool HasPayments { get; set; }

    /// <summary>Torneio: o clube dele está suspenso (não se retoma enquanto estiver).</summary>
    public bool ClubSuspended { get; set; }

    /// <summary>Torneio: ficou à espera de decisão do gestor (prazo passou sem o mínimo de equipas; 13d-1).</summary>
    public bool AwaitingDecision { get; set; }

    /// <summary>Alvo «virtual» dos pedidos que não atuam sobre uma conta, clube ou torneio (as definições).</summary>
    public static readonly StaffTarget PlatformTarget = new() { Id = Guid.Empty, Role = "platform", Status = "active", DisplayName = "Definições da plataforma" };
}

public sealed class StaffRequestRow
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "";
    public string Status { get; set; } = "";
    public Guid RequestedBy { get; set; }
    public string RequestedByName { get; set; } = "";
    public Guid? TargetStaffId { get; set; }
    public Guid? TargetClubId { get; set; }
    public Guid? TargetTournamentId { get; set; }
    public Guid? TargetVenueId { get; set; }
    public string? TargetName { get; set; }
    public string? TargetEmail { get; set; }
    public string Reason { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }
    public DateTime? ExecutedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? FailureCode { get; set; }
}

/// <summary>O que a API devolve de um pedido.</summary>
public sealed record StaffRequestDto(
    Guid Id,
    string Kind,
    string Status,
    Guid RequestedBy,
    string RequestedByName,
    Guid? TargetStaffId,
    string? TargetName,
    string? TargetEmail,
    string Reason,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    Guid? DecidedBy,
    string? DecisionNote,
    DateTime? ExecutedAt,
    DateTime? ClosedAt,
    string? FailureCode,
    string? NewEmail = null,
    Guid? TargetClubId = null,
    Guid? TargetTournamentId = null,
    DateTime? RegistrationClosesAt = null,
    SettingsChanges? Settings = null,
    Guid? TargetVenueId = null,
    DateOnly? StartsOn = null,
    DateOnly? EndsOn = null)
{
    public static StaffRequestDto From(StaffRequestRow r) => new(
        r.Id, r.Kind, r.Status, r.RequestedBy, r.RequestedByName, r.TargetStaffId, r.TargetName, r.TargetEmail,
        r.Reason, r.CreatedAt, r.ExpiresAt, r.DecidedBy, r.DecisionNote, r.ExecutedAt, r.ClosedAt, r.FailureCode,
        PayloadText(r.Payload, "newEmail"), r.TargetClubId, r.TargetTournamentId,
        PayloadText(r.Payload, "registrationClosesAt") is { } d && DateTime.TryParse(d, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null,
        r.Kind == RequestKinds.SettingsChange ? SettingsChangeAction.ChangesOf(r.Payload) : null, r.TargetVenueId,
        r.Kind == RequestKinds.TournamentDatesRequest ? TournamentDatesChangeAction.DatesOf(r.Payload)?.Start : null,
        r.Kind == RequestKinds.TournamentDatesRequest ? TournamentDatesChangeAction.DatesOf(r.Payload)?.End : null);

    /// <summary>Quem vai aprovar tem de ver o email do novo titular numa transferência.</summary>
    private static string? PayloadText(string payload, string name)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payload);
            return doc.RootElement.TryGetProperty(name, out var e) ? e.GetString() : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

public static class RequestErrors
{
    public static readonly ApiError NotFound =
        new(StatusCodes.Status404NotFound, "request_not_found", "Pedido não encontrado.");

    public static readonly ApiError TargetNotFound =
        new(StatusCodes.Status404NotFound, "target_not_found", "Não existe nenhuma conta de staff com esse email.");

    public static readonly ApiError NotEnoughAdmins =
        new(StatusCodes.Status409Conflict, "not_enough_admins",
            "É preciso haver pelo menos 2 administradores ativos para abrir pedidos que exigem dois admins.");

    public static readonly ApiError AlreadyOpen =
        new(StatusCodes.Status409Conflict, "request_already_open", "Já existe um pedido igual por decidir para esta conta.");

    public static readonly ApiError NotPending =
        new(StatusCodes.Status409Conflict, "request_not_pending", "Este pedido já foi decidido, cancelado ou expirou.");

    public static readonly ApiError Expired =
        new(StatusCodes.Status409Conflict, "request_expired", "Este pedido expirou. Pede de novo, se ainda for preciso.");

    public static readonly ApiError CannotDecideOwn =
        new(StatusCodes.Status403Forbidden, "cannot_decide_own_request",
            "Quem abre o pedido não o pode aprovar nem rejeitar: tem de ser outro administrador.");

    public static readonly ApiError WrongRole =
        new(StatusCodes.Status403Forbidden, "request_wrong_role", "Este tipo de pedido não pode ser aberto com a tua conta.");

    public static readonly ApiError OnlyRequesterCancels =
        new(StatusCodes.Status403Forbidden, "only_requester_cancels", "Só quem abriu o pedido o pode cancelar.");

    public static readonly ApiError NoLongerValid =
        new(StatusCodes.Status409Conflict, "request_no_longer_valid",
            "O pedido deixou de ser válido (a conta ou quem o abriu mudou) e foi cancelado.");

    public static readonly ApiError EmailInUse =
        new(StatusCodes.Status409Conflict, "email_in_use", "Esse email já está associado a outra conta.");

    public static readonly ApiError InvitationPending =
        new(StatusCodes.Status409Conflict, "invitation_pending", "Já existe um convite por aceitar para esse email.");

    public static ApiError InvalidTarget(string message) =>
        new(StatusCodes.Status409Conflict, "invalid_target", message);
}
