using System.Buffers.Text;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace GameHall.Api.Modules.Staff;

/// <summary>A sessão que fez o pedido, lida das claims (a validação do cookie já a confirmou na base de dados).</summary>
public sealed record StaffSessionContext(
    Guid SessionId, Guid StaffId, string Role, string State, string Email, string Name, DateTime? ReauthAt)
{
    public bool IsPending => State == "pending_mfa";

    public static StaffSessionContext From(ClaimsPrincipal user)
    {
        string Claim(string type) => user.FindFirst(type)?.Value ?? "";
        DateTime? reauth = DateTime.TryParse(Claim(StaffSessionService.ClaimReauthAt), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var r) ? r : null;

        return new StaffSessionContext(
            Guid.Parse(Claim(StaffSessionService.ClaimSessionId)),
            Guid.Parse(Claim(StaffSessionService.ClaimStaffId)),
            Claim(StaffSessionService.ClaimRole),
            Claim(StaffSessionService.ClaimState),
            Claim(StaffSessionService.ClaimEmail),
            Claim(StaffSessionService.ClaimName),
            reauth);
    }
}

/// <summary>Resultado de uma verificação bem-sucedida que ativou a sessão: o cookie novo (o do login deixa de valer).</summary>
public sealed record MfaActivation(string NewToken);

/// <summary>
/// MFA do staff (fase 10c). Regras (docs/PAINEL_DECISOES.md 2b):
///  - gestor e admin: TOTP obrigatório (+ 10 códigos de recuperação). Sem TOTP não há acesso: a sessão fica em pending_mfa
///    e só pode registar o TOTP. (Admin: o mínimo de métodos vem de «staff_admin_min_methods»; passa a 2 com as passkeys, no 10e.)
///  - árbitro: código por email em cada login; se registar TOTP, o TOTP passa a ser o segundo fator obrigatório.
///  - 5 erros de MFA terminam a sessão e bloqueiam a conta uns minutos.
///  - reautenticação: provar o MFA outra vez dá uma janela (por defeito 5 min) para ações críticas.
/// </summary>
public sealed class StaffMfaService(
    StaffMfaStore mfa,
    StaffStore staff,
    StaffSessionService sessions,
    StaffSettingsProvider settings,
    StaffAudit audit,
    SecretBox box,
    IEmailSender email,
    IOptions<SecurityOptions> options,
    TimeProvider clock,
    ILogger<StaffMfaService> log)
{
    public const string Issuer = "GameHall Gestão";
    public const int RecoveryCodeCount = 10;
    private const string RecoveryAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";   // sem 0/O/1/I/L

    private readonly SecurityOptions _sec = options.Value;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ---------- Estado ----------

    public async Task<MfaStatusResponse> StatusAsync(StaffSessionContext s, CancellationToken ct)
    {
        var totp = await mfa.FindTotpAsync(s.StaffId, ct);
        var enrolled = totp?.ConfirmedAt is not null;
        var passkeys = (await mfa.ListPasskeysAsync(s.StaffId, ct)).Count;
        var (_, unused) = await mfa.CountRecoveryCodesAsync(s.StaffId, ct);
        var cfg = await settings.GetAsync(ct);

        var enrollmentRequired = !enrolled && passkeys == 0 && s.Role is "manager" or "admin";
        DateTime? validUntil = s.ReauthAt is { } r && r.AddMinutes(cfg.ReauthMinutes) > Now ? r.AddMinutes(cfg.ReauthMinutes) : null;

        return new MfaStatusResponse(s.State, enrolled, totp is not null && !enrolled, enrollmentRequired,
            AllowedMethods(s.Role, enrolled, passkeys > 0), unused, validUntil, passkeys > 0, passkeys);
    }

    private static string[] AllowedMethods(string role, bool totpEnrolled, bool passkeyEnrolled)
    {
        var methods = new List<string>();
        if (totpEnrolled)
        {
            methods.Add("totp");
        }

        if (passkeyEnrolled)
        {
            methods.Add("passkey");   // verifica-se pelas rotas /mfa/passkey/..., não por /mfa/verify
        }

        if (totpEnrolled || passkeyEnrolled)
        {
            methods.Add("recovery");
        }
        else if (role == "referee")
        {
            methods.Add("email");
        }

        return methods.ToArray();
    }

    // ---------- Registo do TOTP ----------

    public async Task<Outcome<TotpEnrollResponse>> BeginTotpAsync(StaffSessionContext s, CancellationToken ct)
    {
        // Um árbitro ainda sem MFA feito não pode mexer nos métodos: primeiro o código por email.
        if (s.IsPending && s.Role == "referee")
        {
            return Outcome<TotpEnrollResponse>.Fail(MfaErrors.MethodNotAvailable);
        }

        var existing = await mfa.FindTotpAsync(s.StaffId, ct);
        if (existing?.ConfirmedAt is not null)
        {
            return Outcome<TotpEnrollResponse>.Fail(MfaErrors.AlreadyEnrolled);
        }

        // Acrescentar um método a uma conta que já tem outros é uma ação crítica: pede prova recente de um deles
        // (com a sessão ativa, ou numa sessão ainda por verificar). Só a PRIMEIRA configuração dispensa essa prova;
        // senão, quem só soubesse a palavra-passe registava o seu próprio método.
        var fresh = await IsReauthFreshAsync(s, ct);
        var firstSetup = s.IsPending && await mfa.CountConfirmedMethodsAsync(s.StaffId, ct) == 0;
        if (!firstSetup && !fresh)
        {
            return Outcome<TotpEnrollResponse>.Fail(MfaErrors.ReauthRequired);
        }

        var id = Guid.NewGuid();
        var secret = Totp.NewSecret();
        await mfa.SavePendingTotpAsync(id, s.StaffId, box.Encrypt(secret, id.ToString()), Now, ct);

        return Outcome<TotpEnrollResponse>.Ok(new TotpEnrollResponse(Totp.ToBase32(secret), Totp.OtpAuthUri(Issuer, s.Email, secret)));
    }

    /// <summary>
    /// Confirma o TOTP com um código da app. Na primeira vez devolve os 10 códigos de recuperação (só aparecem agora).
    /// Se a sessão estava em pending_mfa e a conta já cumpre as regras do papel, ativa-a.
    /// </summary>
    public async Task<Outcome<(TotpConfirmResponse Body, MfaActivation? Activation)>> ConfirmTotpAsync(
        StaffSessionContext s, string? code, CancellationToken ct)
    {
        var method = await mfa.FindTotpAsync(s.StaffId, ct);
        if (method is null || method.ConfirmedAt is not null)
        {
            return Fail(method is null ? MfaErrors.NoEnrollment : MfaErrors.AlreadyEnrolled);
        }

        var secret = box.TryDecrypt(method.SecretEnc ?? "", method.Id.ToString());
        var step = secret is null ? null : Totp.Validate(secret, code, Now, null);
        if (step is null)
        {
            return Fail(await RegisterFailureAsync(s, ct));
        }

        if (!await mfa.ConfirmTotpAsync(method.Id, step.Value, Now, ct))
        {
            return Fail(MfaErrors.AlreadyEnrolled);
        }

        string[]? codes = null;
        var (total, _) = await mfa.CountRecoveryCodesAsync(s.StaffId, ct);
        if (total == 0)
        {
            codes = await NewRecoveryCodesAsync(s.StaffId, ct);
        }

        if (!s.IsPending)
        {
            await mfa.SetReauthAsync(s.SessionId, Now, ct);
            return Ok(new TotpConfirmResponse("active", codes, true), null);
        }

        if (!await RoleSatisfiedAsync(s, ct))
        {
            await mfa.SetReauthAsync(s.SessionId, Now, ct);   // acabou de provar o TOTP: pode registar o método que falta
            return Ok(new TotpConfirmResponse("pending_mfa", codes, false), null);
        }

        return Ok(new TotpConfirmResponse("active", codes, true), await ActivateAsync(s, ct));

        static Outcome<(TotpConfirmResponse, MfaActivation?)> Ok(TotpConfirmResponse b, MfaActivation? a) =>
            Outcome<(TotpConfirmResponse, MfaActivation?)>.Ok((b, a));
        static Outcome<(TotpConfirmResponse, MfaActivation?)> Fail(ApiError e) =>
            Outcome<(TotpConfirmResponse, MfaActivation?)>.Fail(e);
    }

    // ---------- Verificação (login) e reautenticação ----------

    /// <summary>Segundo fator do login: passa a sessão de pending_mfa a active.</summary>
    public async Task<Outcome<MfaActivation>> VerifyAsync(StaffSessionContext s, MfaVerifyRequest req, CancellationToken ct)
    {
        var check = await CheckAsync(s, req, ct);
        if (check is not null)
        {
            return Outcome<MfaActivation>.Fail(check);
        }

        if (!await RoleSatisfiedAsync(s, ct))
        {
            // O fator foi provado, mas faltam métodos: a sessão fica pending e pode registar o que falta.
            await mfa.SetReauthAsync(s.SessionId, Now, ct);
            return Outcome<MfaActivation>.Fail(MfaErrors.SetupIncomplete);
        }

        return Outcome<MfaActivation>.Ok(await ActivateAsync(s, ct));
    }

    /// <summary>Prova o MFA outra vez com a sessão já ativa. Devolve até quando vale a reautenticação.</summary>
    public async Task<Outcome<ReauthResponse>> ReauthAsync(StaffSessionContext s, MfaVerifyRequest req, CancellationToken ct)
    {
        var check = await CheckAsync(s, req, ct);
        if (check is not null)
        {
            return Outcome<ReauthResponse>.Fail(check);
        }

        var cfg = await settings.GetAsync(ct);
        await mfa.SetReauthAsync(s.SessionId, Now, ct);
        return Outcome<ReauthResponse>.Ok(new ReauthResponse(Now.AddMinutes(cfg.ReauthMinutes)));
    }

    public async Task<Outcome<RecoveryCodesResponse>> RegenerateRecoveryCodesAsync(StaffSessionContext s, CancellationToken ct)
    {
        if (!await IsReauthFreshAsync(s, ct))
        {
            return Outcome<RecoveryCodesResponse>.Fail(MfaErrors.ReauthRequired);
        }

        if (await mfa.CountConfirmedMethodsAsync(s.StaffId, ct) == 0)
        {
            return Outcome<RecoveryCodesResponse>.Fail(MfaErrors.EnrollmentRequired);
        }

        return Outcome<RecoveryCodesResponse>.Ok(new RecoveryCodesResponse(await NewRecoveryCodesAsync(s.StaffId, ct)));
    }

    public async Task<bool> IsReauthFreshAsync(StaffSessionContext s, CancellationToken ct)
    {
        var cfg = await settings.GetAsync(ct);
        return s.ReauthAt is { } r && Now - r <= TimeSpan.FromMinutes(cfg.ReauthMinutes);
    }

    // ---------- Código por email (árbitros sem TOTP) ----------

    public async Task<ApiError?> SendEmailCodeAsync(StaffSessionContext s, CancellationToken ct)
    {
        var totp = await mfa.FindTotpAsync(s.StaffId, ct);
        if (s.Role != "referee" || totp?.ConfirmedAt is not null)
        {
            return MfaErrors.MethodNotAvailable;
        }

        var last = await mfa.LastEmailCodeAtAsync(s.SessionId, ct);
        if (last is not null && Now - last.Value < TimeSpan.FromSeconds(_sec.EmailResendSeconds))
        {
            return MfaErrors.TooSoon;
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        await mfa.CreateEmailCodeAsync(s.StaffId, s.SessionId, EmailPurpose(s), EmailCodeHash(s.SessionId, code),
            Now, Now.AddMinutes(_sec.EmailCodeMinutes), ct);

        var (subject, body) = EmailTemplates.StaffLoginCode(s.Name, code, _sec.EmailCodeMinutes);
        try
        {
            await email.SendAsync(s.Email, subject, body, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Falha ao enviar o código de acesso do staff {StaffId}.", s.StaffId);
        }

        return null;
    }

    // ---------- Núcleo ----------

    /// <summary>Verifica o fator pedido. Devolve null se estiver certo, ou o erro (e conta a falha).</summary>
    private async Task<ApiError?> CheckAsync(StaffSessionContext s, MfaVerifyRequest req, CancellationToken ct)
    {
        var totp = await mfa.FindTotpAsync(s.StaffId, ct);
        var enrolled = totp?.ConfirmedAt is not null;
        var hasPasskey = (await mfa.ListPasskeysAsync(s.StaffId, ct)).Count > 0;

        if (!enrolled && !hasPasskey && s.Role is "manager" or "admin")
        {
            return MfaErrors.EnrollmentRequired;
        }

        var method = (req.Method ?? "").Trim().ToLowerInvariant();
        if (method == "passkey" || !AllowedMethods(s.Role, enrolled, hasPasskey).Contains(method))
        {
            return MfaErrors.MethodNotAvailable;
        }

        var ok = method switch
        {
            "totp" => await CheckTotpAsync(totp!, req.Code, ct),
            "recovery" => await mfa.ConsumeRecoveryCodeAsync(s.StaffId, RecoveryHash(s.StaffId, req.Code), Now, ct),
            _ => await mfa.ConsumeEmailCodeAsync(s.SessionId, EmailPurpose(s), EmailCodeHash(s.SessionId, (req.Code ?? "").Trim()), Now, ct)
        };

        return ok ? null : await RegisterFailureAsync(s, ct);
    }

    private async Task<bool> CheckTotpAsync(MfaMethodRow method, string? code, CancellationToken ct)
    {
        var secret = box.TryDecrypt(method.SecretEnc ?? "", method.Id.ToString());
        if (secret is null)
        {
            log.LogError("Não foi possível decifrar o TOTP {MethodId}: a Security:StaffMfaKey mudou?", method.Id);
            return false;
        }

        var step = Totp.Validate(secret, code, Now, method.LastUsedStep);
        return step is not null && await mfa.AcceptTotpStepAsync(method.Id, step.Value, Now, ct);
    }

    /// <summary>Conta a falha. À quinta (por defeito) termina a sessão e bloqueia a conta.</summary>
    internal async Task<ApiError> RegisterFailureAsync(StaffSessionContext s, CancellationToken ct)
    {
        var failures = await mfa.AddMfaFailureAsync(s.SessionId, ct);
        if (failures < _sec.MfaMaxFailures)
        {
            return MfaErrors.InvalidCode;
        }

        var now = Now;
        await sessions.EndAsync(s.SessionId, "mfa_failed", ct);
        await mfa.EndPendingSessionsAsync(s.StaffId, "mfa_failed", now, ct);
        await staff.SetLoginFailuresAsync(s.StaffId, 0, now.AddMinutes(_sec.LockoutMinutes), now, ct);
        log.LogWarning("Sessão de staff {SessionId} terminada: demasiadas falhas de MFA (conta {StaffId} bloqueada).", s.SessionId, s.StaffId);
        await audit.TryAppendAsync(StaffAudit.ActorOf(s, null),
            new AuditEntry("staff.mfa_locked", "staff_user", s.StaffId.ToString(), After: new { lockedMinutes = _sec.LockoutMinutes }), ct);

        try
        {
            var (subject, body) = EmailTemplates.AccountLocked(s.Name, _sec.LockoutMinutes);
            await email.SendAsync(s.Email, subject, body, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Falha ao enviar o aviso de bloqueio ao staff {StaffId}.", s.StaffId);
        }

        return MfaErrors.TooManyFailures;
    }

    /// <summary>Cumpre o papel os métodos que tem? (gestor: TOTP; admin: o mínimo configurado; árbitro: sempre.)</summary>
    internal async Task<bool> RoleSatisfiedAsync(StaffSessionContext s, CancellationToken ct)
    {
        switch (s.Role)
        {
            case "referee":
                return true;
            case "manager":
                return (await mfa.FindTotpAsync(s.StaffId, ct))?.ConfirmedAt is not null;
            default:
                var cfg = await settings.GetAsync(ct);
                return await mfa.CountConfirmedMethodsAsync(s.StaffId, ct) >= cfg.AdminMinMethods;
        }
    }

    internal async Task<MfaActivation> ActivateAsync(StaffSessionContext s, CancellationToken ct)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        if (!await mfa.ActivateSessionAsync(s.SessionId, Hashing.Sha256Hex(token), Now, ct))
        {
            // Já estava ativa ou foi terminada entre o pedido e agora: nada de cookie novo.
            throw new InvalidOperationException("A sessão deixou de estar em pending_mfa.");
        }

        return new MfaActivation(token);
    }

    internal async Task<string[]> NewRecoveryCodesAsync(Guid staffId, CancellationToken ct)
    {
        var codes = Enumerable.Range(0, RecoveryCodeCount)
            .Select(_ =>
            {
                var raw = new string(RandomNumberGenerator.GetItems<char>(RecoveryAlphabet, 10));
                return $"{raw[..5]}-{raw[5..]}";
            })
            .ToArray();

        await mfa.ReplaceRecoveryCodesAsync(staffId, codes.Select(c => RecoveryHash(staffId, c)).ToList(), Now, ct);
        return codes;
    }

    // ---------- Hashes ----------

    private static string EmailPurpose(StaffSessionContext s) => s.IsPending ? "login" : "reauth";

    /// <summary>Normaliza (maiúsculas, sem hífen nem espaços) e assina com a chave do MFA: na base só fica o hash.</summary>
    private string RecoveryHash(Guid staffId, string? code)
    {
        var normalized = new string((code ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return Hashing.Hmac(_sec.StaffMfaKey, "staff-recovery", $"{staffId:N}:{normalized}");
    }

    private string EmailCodeHash(Guid sessionId, string code) =>
        Hashing.Hmac(_sec.StaffMfaKey, "staff-email-code", $"{sessionId:N}:{code}");
}
