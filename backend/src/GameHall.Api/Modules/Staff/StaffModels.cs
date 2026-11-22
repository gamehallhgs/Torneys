using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

// ---------- Linhas da base de dados ----------

public sealed class StaffInvitationRow
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public string Role { get; set; } = "";
    public Guid? ClubId { get; set; }
    public string? ClubName { get; set; }
    public string Status { get; set; } = "";
    public DateTime ExpiresAt { get; set; }

    /// <summary>Preenchido só nos convites de transferência: a conta existente que passa para o novo titular.</summary>
    public Guid? ForStaffId { get; set; }
}

public sealed class StaffUserRow
{
    public Guid Id { get; set; }
    public string Role { get; set; } = "";
    public Guid? ClubId { get; set; }
    public string? ClubName { get; set; }
    public string? ClubStatus { get; set; }
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Status { get; set; } = "";
    public int FailedLoginCount { get; set; }
    public DateTime? LockedUntil { get; set; }
}

public sealed class StaffSessionRow
{
    public Guid Id { get; set; }
    public Guid StaffId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public string? IpHash { get; set; }
    public string? UserAgent { get; set; }
}

/// <summary>A sessão juntamente com a conta e o clube, para validar tudo num só pedido à base de dados.</summary>
public sealed class StaffSessionView
{
    public Guid SessionId { get; set; }
    public Guid StaffId { get; set; }
    public string State { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public string Role { get; set; } = "";
    public Guid? ClubId { get; set; }
    public string? ClubName { get; set; }
    public string? ClubStatus { get; set; }
    public string UserStatus { get; set; } = "";
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public DateTime? ReauthAt { get; set; }
}

public sealed class ClubRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
}

public enum AcceptInvitationResult
{
    Ok,
    InvalidInvitation,
    EmailInUse,
    ManagerExists
}

// ---------- Pedidos e respostas ----------

public sealed record StaffLoginRequest(string? Email, string? Password);

public sealed record InvitationTokenRequest(string? Token);

public sealed record AcceptInvitationRequest(string? Token, string? DisplayName, string? Password);

public sealed record InvitationInfoResponse(string Email, string Role, string? ClubName);

public sealed record StaffClubDto(Guid Id, string Name, string Status);

public sealed record StaffAccountDto(Guid Id, string Email, string DisplayName, string Role, StaffClubDto? Club);

/// <summary>
/// Estado da sessão do staff. <c>State</c> é «pending_mfa» até o MFA estar feito (10c) e «active» depois.
/// O <c>CsrfToken</c> tem de ir no cabeçalho <c>X-CSRF-Token</c> em todos os pedidos de escrita.
/// </summary>
public sealed record StaffSessionResponse(
    string State,
    string CsrfToken,
    StaffAccountDto Account,
    DateTime ExpiresAt,
    int IdleTimeoutMinutes);

// ---------- Erros ----------

public static class StaffErrors
{
    public static readonly ApiError InvalidInvitation =
        new(StatusCodes.Status400BadRequest, "invalid_invitation", "Convite inválido, expirado ou já usado.");

    public static readonly ApiError EmailInUse =
        new(StatusCodes.Status409Conflict, "email_in_use", "Este email já tem uma conta. Fala com quem te convidou.");

    public static readonly ApiError ManagerExists =
        new(StatusCodes.Status409Conflict, "manager_exists", "Este clube já tem um gestor ativo.");

    public static readonly ApiError PasswordCheckUnavailable =
        new(StatusCodes.Status503ServiceUnavailable, "password_check_unavailable",
            "Não foi possível verificar a palavra-passe agora. Tenta daqui a pouco.");

    public static readonly ApiError BadOrigin =
        new(StatusCodes.Status403Forbidden, "bad_origin", "Origem do pedido não permitida.");

    public static readonly ApiError ClubSuspended =
        new(StatusCodes.Status403Forbidden, "club_suspended", "O clube está suspenso: a tua conta está em modo só de leitura.");

    public static readonly ApiError NotFound =
        new(StatusCodes.Status404NotFound, "not_found", "Não encontrado.");

    public static readonly ApiError CsrfFailed =
        new(StatusCodes.Status403Forbidden, "csrf_failed", "Pedido recusado (token CSRF em falta ou inválido).");
}

// ---------- MFA (fase 10c) ----------

public sealed class MfaMethodRow
{
    public Guid Id { get; set; }
    public Guid StaffId { get; set; }
    public string Kind { get; set; } = "";
    public string? SecretEnc { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    public long? LastUsedStep { get; set; }
}

public sealed class PasskeyRow
{
    public Guid Id { get; set; }
    public Guid StaffId { get; set; }
    public string Label { get; set; } = "";
    public byte[] CredentialId { get; set; } = [];
    public byte[] PublicKey { get; set; } = [];
    public long SignCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}

public sealed record PasskeyFinishRequest(string? Label, System.Text.Json.JsonElement Credential);

public sealed record PasskeyAssertRequest(System.Text.Json.JsonElement Credential);

public sealed record MfaVerifyRequest(string? Method, string? Code);

public sealed record MfaCodeRequest(string? Code);

/// <summary>O que o painel precisa para decidir o ecrã seguinte: registar o TOTP, pedir o código, etc.</summary>
public sealed record MfaStatusResponse(
    string State,
    bool TotpEnrolled,
    bool TotpPending,
    bool EnrollmentRequired,
    string[] AllowedMethods,
    int RecoveryCodesLeft,
    DateTime? ReauthValidUntil,
    bool PasskeyEnrolled,
    int PasskeyCount);

public sealed record TotpEnrollResponse(string Secret, string OtpAuthUri);

public sealed record TotpConfirmResponse(string State, string[]? RecoveryCodes, bool SetupComplete);

public sealed record RecoveryCodesResponse(string[] RecoveryCodes);

public sealed record ReauthResponse(DateTime ValidUntil);

public static class MfaErrors
{
    public static readonly ApiError InvalidCode =
        new(StatusCodes.Status400BadRequest, "invalid_mfa_code", "Código inválido ou expirado.");

    /// <summary>Demasiadas falhas: a sessão foi terminada e a conta bloqueada por uns minutos.</summary>
    public static readonly ApiError TooManyFailures =
        new(StatusCodes.Status401Unauthorized, "mfa_session_ended", "Demasiadas tentativas falhadas. Inicia sessão de novo mais tarde.");

    public static readonly ApiError MethodNotAvailable =
        new(StatusCodes.Status400BadRequest, "mfa_method_not_available", "Este método de verificação não está disponível para a tua conta.");

    public static readonly ApiError EnrollmentRequired =
        new(StatusCodes.Status403Forbidden, "mfa_enrollment_required", "Tens de registar a aplicação de autenticação primeiro.");

    public static readonly ApiError AlreadyEnrolled =
        new(StatusCodes.Status409Conflict, "mfa_already_enrolled", "Já tens uma aplicação de autenticação registada.");

    public static readonly ApiError NoEnrollment =
        new(StatusCodes.Status400BadRequest, "mfa_no_enrollment", "Não há nenhum registo por confirmar. Começa de novo.");

    public static readonly ApiError ReauthRequired =
        new(StatusCodes.Status403Forbidden, "reauth_required", "Confirma outra vez a tua identidade para continuares.");

    public static readonly ApiError SetupIncomplete =
        new(StatusCodes.Status403Forbidden, "mfa_setup_incomplete", "A tua conta ainda precisa de mais métodos de verificação para entrar.");

    public static readonly ApiError PasskeyLimit =
        new(StatusCodes.Status409Conflict, "passkey_limit", "Já tens o máximo de passkeys registadas.");

    public static readonly ApiError TooSoon =
        new(StatusCodes.Status429TooManyRequests, "email_code_too_soon", "Espera um minuto antes de pedires outro código.");
}
