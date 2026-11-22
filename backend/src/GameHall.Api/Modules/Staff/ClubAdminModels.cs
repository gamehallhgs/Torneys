using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

public sealed record CreateClubRequest(
    string? Name, string? ContactEmail, string? District, string? Municipality, string? Parish, string? ManagerEmail);

/// <param name="ManagerEmail">Só quando o clube ainda não tem gestor nem convite por aceitar (ou para mudar o email de um convite normal).</param>
public sealed record ResendInvitationRequest(string? ManagerEmail);

public sealed record ClubManagerDto(Guid Id, string DisplayName, string Email);

/// <param name="Expired">Já passou a validade: o admin tem de reenviar.</param>
/// <param name="ForTransfer">Convite de transferência da conta (o gestor anterior já saiu).</param>
public sealed record ClubInvitationDto(string Email, DateTime ExpiresAt, bool Expired, bool ForTransfer);

public sealed record ClubSummaryDto(
    Guid Id, string Name, string Status, string? ContactEmail, string? District, string? Municipality, string? Parish,
    DateTime CreatedAt, ClubManagerDto? Manager, ClubInvitationDto? Invitation);

/// <param name="EmailSent">False: o convite existe mas o email falhou; o admin pode reenviar.</param>
public sealed record CreatedClubDto(ClubSummaryDto Club, bool EmailSent);

public sealed record ResentInvitationDto(ClubInvitationDto Invitation, bool EmailSent);

public sealed class ClubListRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public string? ContactEmail { get; set; }
    public string? District { get; set; }
    public string? Municipality { get; set; }
    public string? Parish { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? ManagerId { get; set; }
    public string? ManagerName { get; set; }
    public string? ManagerEmail { get; set; }
    public string? InviteEmail { get; set; }
    public DateTime? InviteExpiresAt { get; set; }
    public bool? InviteForTransfer { get; set; }
}

public static class ClubErrors
{
    public static readonly ApiError NotFound =
        new(StatusCodes.Status404NotFound, "club_not_found", "Clube não encontrado.");

    public static readonly ApiError NameTaken =
        new(StatusCodes.Status409Conflict, "club_name_taken", "Já existe um clube com esse nome.");

    public static readonly ApiError HasManager =
        new(StatusCodes.Status409Conflict, "club_has_manager", "O clube já tem gestor. Para trocar de pessoa, abre um pedido de transferência da conta.");

    public static readonly ApiError NothingToResend =
        new(StatusCodes.Status400BadRequest, "validation_error", "Indica o email do gestor a convidar.",
            new Dictionary<string, string[]> { ["managerEmail"] = ["Indica o email do gestor a convidar."] });
}
