using System.Buffers.Text;
using System.Text.Json;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Passkeys (WebAuthn) do staff (fase 10e). Regras:
///  - só admin e gestor; o gestor só com a sessão já ativa (a passkey é opcional para ele); árbitros não;
///  - a passkey exige verificação do utilizador (PIN/biometria): é ela própria um segundo fator;
///  - acrescentar uma passkey a uma conta que já tem outros métodos exige prova recente de um deles (reautenticação);
///  - desafio ligado à sessão, de uso único, 5 min; contador do autenticador guardado;
///  - falhas contam para o limite de 5 por sessão, como nos outros métodos.
/// Toda a criptografia está na <see cref="IWebAuthn"/>.
/// </summary>
public sealed class StaffPasskeyService(
    StaffMfaStore mfa,
    StaffMfaService core,
    StaffSettingsProvider settings,
    IWebAuthn webauthn,
    IOptions<SecurityOptions> security,
    IOptions<StaffOptions> staffOptions,
    TimeProvider clock)
{
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);

    private readonly string _key = security.Value.StaffMfaKey;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Identificador estável da conta para o WebAuthn (derivado, nada a guardar; não revela o id da conta).</summary>
    private byte[] UserHandle(Guid staffId) =>
        Convert.FromHexString(Hashing.Hmac(_key, "webauthn-user-handle", staffId.ToString("N")))[..32];

    // ---------- Registo ----------

    public async Task<Outcome<string>> BeginRegistrationAsync(StaffSessionContext s, CancellationToken ct)
    {
        if (s.Role == "referee" || (s.Role == "manager" && s.IsPending))
        {
            return Outcome<string>.Fail(MfaErrors.MethodNotAvailable);
        }

        var existing = await mfa.ListPasskeysAsync(s.StaffId, ct);
        if (existing.Count >= staffOptions.Value.Passkeys.MaxPerAccount)
        {
            return Outcome<string>.Fail(MfaErrors.PasskeyLimit);
        }

        var firstSetup = s.IsPending && await mfa.CountConfirmedMethodsAsync(s.StaffId, ct) == 0;
        if (!firstSetup && !await core.IsReauthFreshAsync(s, ct))
        {
            return Outcome<string>.Fail(MfaErrors.ReauthRequired);
        }

        var json = webauthn.BeginRegistration(UserHandle(s.StaffId), s.Email, s.Name, existing.Select(p => p.CredentialId).ToList());
        await mfa.SaveChallengeAsync(s.SessionId, "register", json, Now, Now + ChallengeLifetime, ct);
        return Outcome<string>.Ok(json);
    }

    public async Task<Outcome<(TotpConfirmResponse Body, MfaActivation? Activation)>> FinishRegistrationAsync(
        StaffSessionContext s, PasskeyFinishRequest req, CancellationToken ct)
    {
        static Outcome<(TotpConfirmResponse, MfaActivation?)> Fail(ApiError e) => Outcome<(TotpConfirmResponse, MfaActivation?)>.Fail(e);

        var optionsJson = await mfa.TakeChallengeAsync(s.SessionId, "register", Now, ct);
        if (optionsJson is null)
        {
            return Fail(MfaErrors.NoEnrollment);
        }

        var key = await webauthn.FinishRegistrationAsync(optionsJson, req.Credential.GetRawText(),
            async (id, token) => !await mfa.CredentialExistsAsync(id, token), ct);
        if (key is null)
        {
            return Fail(await core.RegisterFailureAsync(s, ct));
        }

        var label = string.IsNullOrWhiteSpace(req.Label) ? "Passkey" : req.Label.Trim();
        if (label.Length > 80 || label.Any(char.IsControl) || !await mfa.AddPasskeyAsync(s.StaffId, label, key, Now, ct))
        {
            return Fail(MfaErrors.InvalidCode);
        }

        string[]? codes = null;
        var (total, _) = await mfa.CountRecoveryCodesAsync(s.StaffId, ct);
        if (total == 0)
        {
            codes = await core.NewRecoveryCodesAsync(s.StaffId, ct);
        }

        if (!s.IsPending)
        {
            await mfa.SetReauthAsync(s.SessionId, Now, ct);
            return Outcome<(TotpConfirmResponse, MfaActivation?)>.Ok((new TotpConfirmResponse("active", codes, true), null));
        }

        if (!await core.RoleSatisfiedAsync(s, ct))
        {
            await mfa.SetReauthAsync(s.SessionId, Now, ct);   // acabou de provar a passkey: pode registar o método que falta
            return Outcome<(TotpConfirmResponse, MfaActivation?)>.Ok((new TotpConfirmResponse("pending_mfa", codes, false), null));
        }

        return Outcome<(TotpConfirmResponse, MfaActivation?)>.Ok(
            (new TotpConfirmResponse("active", codes, true), await core.ActivateAsync(s, ct)));
    }

    // ---------- Autenticação (login ou reautenticação) ----------

    public async Task<Outcome<string>> BeginAssertionAsync(StaffSessionContext s, CancellationToken ct)
    {
        var passkeys = await mfa.ListPasskeysAsync(s.StaffId, ct);
        if (passkeys.Count == 0)
        {
            return Outcome<string>.Fail(MfaErrors.MethodNotAvailable);
        }

        var json = webauthn.BeginAssertion(passkeys.Select(p => p.CredentialId).ToList());
        await mfa.SaveChallengeAsync(s.SessionId, "login", json, Now, Now + ChallengeLifetime, ct);
        return Outcome<string>.Ok(json);
    }

    /// <summary>Com a sessão pending ativa-a (devolve o cookie novo); com a sessão ativa renova a reautenticação.</summary>
    public async Task<Outcome<(MfaActivation? Activation, DateTime? ReauthValidUntil)>> VerifyAssertionAsync(
        StaffSessionContext s, PasskeyAssertRequest req, CancellationToken ct)
    {
        static Outcome<(MfaActivation?, DateTime?)> Fail(ApiError e) => Outcome<(MfaActivation?, DateTime?)>.Fail(e);

        var optionsJson = await mfa.TakeChallengeAsync(s.SessionId, "login", Now, ct);
        if (optionsJson is null)
        {
            return Fail(MfaErrors.NoEnrollment);
        }

        var raw = req.Credential.GetRawText();
        var credentialId = ReadCredentialId(req.Credential);
        var stored = credentialId is null
            ? null
            : (await mfa.ListPasskeysAsync(s.StaffId, ct)).FirstOrDefault(p => p.CredentialId.AsSpan().SequenceEqual(credentialId));
        if (stored is null)
        {
            return Fail(await core.RegisterFailureAsync(s, ct));
        }

        var handle = UserHandle(s.StaffId);
        var result = await webauthn.FinishAssertionAsync(optionsJson, raw, stored.PublicKey, (uint)stored.SignCount,
            (id, userHandle) => id.AsSpan().SequenceEqual(stored.CredentialId) && (userHandle is null || userHandle.AsSpan().SequenceEqual(handle)),
            ct);
        if (result is null || !result.CredentialId.AsSpan().SequenceEqual(stored.CredentialId))
        {
            return Fail(await core.RegisterFailureAsync(s, ct));
        }

        await mfa.SetPasskeyUsedAsync(stored.Id, result.SignCount, Now, ct);

        if (!s.IsPending)
        {
            var cfg = await settings.GetAsync(ct);
            await mfa.SetReauthAsync(s.SessionId, Now, ct);
            return Outcome<(MfaActivation?, DateTime?)>.Ok((null, Now.AddMinutes(cfg.ReauthMinutes)));
        }

        if (!await core.RoleSatisfiedAsync(s, ct))
        {
            await mfa.SetReauthAsync(s.SessionId, Now, ct);   // fator provado, faltam métodos: a sessão fica pending
            return Fail(MfaErrors.SetupIncomplete);
        }

        return Outcome<(MfaActivation?, DateTime?)>.Ok((await core.ActivateAsync(s, ct), null));
    }

    /// <summary>O «id» do credencial vem em base64url na resposta do browser.</summary>
    private static byte[]? ReadCredentialId(JsonElement credential)
    {
        try
        {
            return credential.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                ? Base64Url.DecodeFromChars(id.GetString()!)
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
