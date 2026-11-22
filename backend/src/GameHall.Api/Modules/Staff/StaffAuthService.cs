using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Auth;
using Microsoft.Extensions.Options;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Regras do login do staff e dos convites. Mesmos princípios do login dos jogadores: respostas iguais para
/// «não existe», «bloqueada», «desativada» e «palavra-passe errada»; tempo de resposta igualado; bloqueio por falhas;
/// nada de emails, palavras-passe ou tokens nos logs.
/// </summary>
public sealed class StaffAuthService(
    StaffStore store,
    StaffSessionService sessions,
    StaffPasswordHasher hasher,
    PwnedPasswordChecker pwned,
    IEmailSender email,
    StaffAudit audit,
    IOptions<SecurityOptions> securityOptions,
    TimeProvider clock,
    ILogger<StaffAuthService> log)
{
    private readonly SecurityOptions _sec = securityOptions.Value;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ---------- Convites ----------

    public async Task<Outcome<InvitationInfoResponse>> InspectInvitationAsync(string? token, CancellationToken ct)
    {
        var invitation = await FindUsableInvitationAsync(token, ct);
        return invitation is null
            ? Outcome<InvitationInfoResponse>.Fail(StaffErrors.InvalidInvitation)
            : Outcome<InvitationInfoResponse>.Ok(new InvitationInfoResponse(invitation.Email, invitation.Role, invitation.ClubName));
    }

    /// <summary>Aceita o convite: define o nome e a palavra-passe (mínimo 14, verificada contra fugas, que bloqueia se o serviço falhar).</summary>
    public async Task<ApiError?> AcceptInvitationAsync(AcceptInvitationRequest req, CancellationToken ct)
    {
        var invitation = await FindUsableInvitationAsync(req.Token, ct);
        if (invitation is null)
        {
            return StaffErrors.InvalidInvitation;
        }

        var displayName = req.DisplayName?.Trim() ?? "";
        var fields = new Dictionary<string, string[]>();

        if (displayName.Length is < 1 or > 100 || displayName.Any(char.IsControl))
        {
            fields["displayName"] = ["O nome é obrigatório (até 100 caracteres)."];
        }

        var problems = PasswordPolicy.Validate(req.Password, invitation.Email, displayName, PasswordPolicy.StaffMinLength);
        if (problems.Count > 0)
        {
            fields["password"] = problems.Select(p => PasswordPolicy.Describe(p, PasswordPolicy.StaffMinLength)).ToArray();
        }

        if (fields.Count > 0)
        {
            return ApiError.Validation(fields);
        }

        switch (await pwned.CheckAsync(req.Password!, ct))
        {
            case PwnedStatus.Pwned:
                return ApiError.Validation(new Dictionary<string, string[]>
                {
                    ["password"] = ["Esta palavra-passe apareceu em fugas de dados conhecidas. Escolhe outra."]
                });
            case PwnedStatus.Unavailable:
                // Para o staff não deixamos passar: sem verificação não há palavra-passe.
                return StaffErrors.PasswordCheckUnavailable;
        }

        var result = await store.AcceptInvitationAsync(
            Hashing.Sha256Hex(req.Token!.Trim()), displayName, hasher.Hash(req.Password!), Now, ct);

        if (result == AcceptInvitationResult.Ok)
        {
            var created = await store.FindStaffByEmailAsync(invitation.Email, ct);
            if (created is not null)
            {
                await audit.TryAppendAsync(new StaffActor(created.Id, created.Role, created.ClubId, null, null),
                    new AuditEntry("staff.invitation_accepted", "staff_user", created.Id.ToString(), After: new { role = created.Role }), ct);
            }
        }

        return result switch
        {
            AcceptInvitationResult.Ok => null,
            AcceptInvitationResult.EmailInUse => StaffErrors.EmailInUse,
            AcceptInvitationResult.ManagerExists => StaffErrors.ManagerExists,
            _ => StaffErrors.InvalidInvitation
        };
    }

    private async Task<StaffInvitationRow?> FindUsableInvitationAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }

        var invitation = await store.FindInvitationAsync(Hashing.Sha256Hex(token.Trim()), ct);
        return invitation is { Status: "pending" } && invitation.ExpiresAt > Now ? invitation : null;
    }

    // ---------- Login ----------

    /// <summary>
    /// Login com email e palavra-passe. A sessão nasce em «pending_mfa»: só passa a «active» com o MFA (passo 10c).
    /// </summary>
    public async Task<Outcome<(string Token, StaffSessionResponse Body)>> LoginAsync(
        StaffLoginRequest req, string ip, string? userAgent, CancellationToken ct)
    {
        var now = Now;
        var password = req.Password ?? "";
        var emailNorm = AuthValidation.NormalizeEmail(req.Email);
        var user = emailNorm is null ? null : await store.FindStaffByEmailAsync(emailNorm, ct);

        // Não existe, está bloqueada, desativada ou é um árbitro de um clube suspenso: resposta igual a «palavra-passe errada».
        if (user is null ||
            (user.LockedUntil is not null && user.LockedUntil > now) ||
            user.Status != "active" ||
            (user.Role == "referee" && user.ClubStatus == "suspended"))
        {
            hasher.VerifyDummy(password);
            return Fail();
        }

        if (!hasher.Verify(password, user.PasswordHash))
        {
            var failures = user.FailedLoginCount + 1;
            DateTime? lockedUntil = null;
            if (failures >= _sec.MaxFailedLogins)
            {
                lockedUntil = now.AddMinutes(_sec.LockoutMinutes);
                failures = 0;
                log.LogWarning("Conta de staff {StaffId} bloqueada por falhas de início de sessão.", user.Id);
                var (subject, body) = EmailTemplates.AccountLocked(user.DisplayName, _sec.LockoutMinutes);
                await TrySendAsync(user.Email, subject, body, ct);
            }

            await store.SetLoginFailuresAsync(user.Id, failures, lockedUntil, now, ct);
            return Fail();
        }

        if (user.FailedLoginCount > 0 || user.LockedUntil is not null)
        {
            await store.SetLoginFailuresAsync(user.Id, 0, null, now, ct);
        }

        if (hasher.NeedsRehash(user.PasswordHash))
        {
            await store.SetPasswordHashAsync(user.Id, hasher.Hash(password), now, ct);
        }

        var created = await sessions.CreateAsync(user, IpHash(ip), userAgent, ct);
        var response = new StaffSessionResponse(
            "pending_mfa",
            sessions.CsrfFor(created.SessionId),
            new StaffAccountDto(
                user.Id, user.Email, user.DisplayName, user.Role,
                user.ClubId is null ? null : new StaffClubDto(user.ClubId.Value, user.ClubName ?? "", user.ClubStatus ?? "")),
            created.ExpiresAt,
            created.IdleMinutes);

        return Outcome<(string, StaffSessionResponse)>.Ok((created.Token, response));

        static Outcome<(string Token, StaffSessionResponse Body)> Fail() =>
            Outcome<(string Token, StaffSessionResponse Body)>.Fail(Errors.InvalidCredentials);
    }

    private string IpHash(string ip) => Hashing.Hmac(_sec.Pepper, "ip", ip)[..16];

    /// <summary>Falhas de envio nunca partem o pedido nem revelam nada ao cliente.</summary>
    private async Task TrySendAsync(string to, string subject, string body, CancellationToken ct)
    {
        try
        {
            await email.SendAsync(to, subject, body, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Falha ao enviar email (assunto: {Subject}).", subject);
        }
    }
}
