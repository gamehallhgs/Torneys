using System.Buffers.Text;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Sessões do staff: cookie opaco (32 bytes aleatórios; na base de dados só o hash), validade por inatividade e
/// absoluta, e o token CSRF (derivado do id da sessão com HMAC, por isso não precisa de ser guardado).
/// </summary>
public sealed class StaffSessionService(
    StaffStore store,
    StaffSettingsProvider settings,
    IOptions<SecurityOptions> securityOptions,
    IHostEnvironment env,
    TimeProvider clock)
{
    public const string Scheme = "StaffSession";
    public const string Policy = "StaffSession";           // qualquer estado (pending_mfa ou active)
    public const string PolicyPending = "StaffPending";    // só pending_mfa
    public const string PolicyAny = "StaffAny";            // MFA feito, qualquer papel
    public const string PolicyAdmin = "StaffAdmin";        // MFA feito, só admin
    public const string PolicyManager = "StaffManager";    // MFA feito, só gestor
    public const string PolicyReferee = "StaffReferee";    // MFA feito, só árbitro

    // Nomes das claims do staff. De propósito não usam "sub" nem "role" (são as do JWT dos jogadores).
    public const string ClaimSessionId = "sid";
    public const string ClaimStaffId = "staff_id";
    public const string ClaimRole = "staff_role";
    public const string ClaimClubId = "club_id";
    public const string ClaimClubName = "club_name";
    public const string ClaimClubStatus = "club_status";
    public const string ClaimState = "mfa_state";
    public const string ClaimEmail = "staff_email";
    public const string ClaimName = "staff_name";
    public const string ClaimExpiresAt = "session_expires_at";
    public const string ClaimIdleMinutes = "idle_minutes";
    public const string ClaimReauthAt = "reauth_at";

    /// <summary>Com o intervalo mínimo entre atualizações de «última atividade» (evita uma escrita por pedido).</summary>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromSeconds(60);

    private readonly string _pepper = securityOptions.Value.Pepper;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Em produção o prefixo __Host- obriga a Secure, Path=/ e sem Domain.</summary>
    public bool SecureCookie => !env.IsDevelopment();

    public string CookieName => SecureCookie ? "__Host-gh_staff" : "gh_staff";

    public CookieOptions NewCookieOptions() => new()
    {
        HttpOnly = true,
        Secure = SecureCookie,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        IsEssential = true
    };

    public string CsrfFor(Guid sessionId) => Hashing.Hmac(_pepper, "staff-csrf", sessionId.ToString("N"));

    public bool IsCsrfValid(string? sessionIdClaim, string? sent)
    {
        if (!Guid.TryParse(sessionIdClaim, out var sessionId) || string.IsNullOrEmpty(sent))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(CsrfFor(sessionId)), Encoding.UTF8.GetBytes(sent));
    }

    /// <summary>Cria a sessão (estado pending_mfa). Devolve o valor do cookie (só aqui existe em claro).</summary>
    public async Task<(string Token, Guid SessionId, DateTime ExpiresAt, int IdleMinutes)> CreateAsync(
        StaffUserRow user, string ipHash, string? userAgent, CancellationToken ct)
    {
        var now = Now;
        var cfg = await settings.GetAsync(ct);
        var idle = cfg.IdleMinutesFor(user.Role);
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

        var row = new StaffSessionRow
        {
            Id = Guid.NewGuid(),
            StaffId = user.Id,
            TokenHash = Hashing.Sha256Hex(token),
            CreatedAt = now,
            LastSeenAt = now,
            IpHash = ipHash,
            UserAgent = string.IsNullOrWhiteSpace(userAgent) ? null : (userAgent.Length <= 200 ? userAgent : userAgent[..200])
        };

        await store.CreateSessionAsync(
            row, cfg.MaxSessionsFor(user.Role), now.AddMinutes(-idle), now.AddHours(-cfg.AbsoluteHours), ct);

        return (token, row.Id, now.AddHours(cfg.AbsoluteHours), idle);
    }

    /// <summary>
    /// Valida o cookie em cada pedido: sessão aberta, dentro dos prazos, conta ativa e, para árbitros,
    /// clube não suspenso. Devolve null se algo falhar (e fecha a sessão quando já não pode voltar a servir).
    /// </summary>
    public async Task<ClaimsPrincipal?> ValidateAsync(string cookieValue, CancellationToken ct)
    {
        var view = await store.FindSessionAsync(Hashing.Sha256Hex(cookieValue), ct);
        if (view is null)
        {
            return null;
        }

        var now = Now;
        var cfg = await settings.GetAsync(ct);
        var idle = cfg.IdleMinutesFor(view.Role);
        var absoluteEnd = view.CreatedAt.AddHours(cfg.AbsoluteHours);

        if (now >= absoluteEnd)
        {
            await store.EndSessionAsync(view.SessionId, "expired", now, ct);
            return null;
        }

        if (now - view.LastSeenAt >= TimeSpan.FromMinutes(idle))
        {
            await store.EndSessionAsync(view.SessionId, "idle", now, ct);
            return null;
        }

        if (view.UserStatus != "active")
        {
            await store.EndSessionAsync(view.SessionId, "account_disabled", now, ct);
            return null;
        }

        // Árbitros de um clube suspenso ficam bloqueados (sem fechar a sessão: voltam quando o clube for retomado).
        if (view.Role == "referee" && view.ClubStatus == "suspended")
        {
            return null;
        }

        if (now - view.LastSeenAt >= TouchInterval)
        {
            await store.TouchSessionAsync(view.SessionId, now, ct);
        }

        var claims = new List<Claim>
        {
            new(ClaimSessionId, view.SessionId.ToString()),
            new(ClaimStaffId, view.StaffId.ToString()),
            new(ClaimRole, view.Role),
            new(ClaimState, view.State),
            new(ClaimEmail, view.Email),
            new(ClaimName, view.DisplayName),
            new(ClaimExpiresAt, absoluteEnd.ToString("o", CultureInfo.InvariantCulture)),
            new(ClaimIdleMinutes, idle.ToString(CultureInfo.InvariantCulture))
        };

        if (view.ReauthAt is not null)
        {
            claims.Add(new Claim(ClaimReauthAt, view.ReauthAt.Value.ToString("o", CultureInfo.InvariantCulture)));
        }

        if (view.ClubId is not null)
        {
            claims.Add(new Claim(ClaimClubId, view.ClubId.Value.ToString()));
            claims.Add(new Claim(ClaimClubName, view.ClubName ?? ""));
            claims.Add(new Claim(ClaimClubStatus, view.ClubStatus ?? ""));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme, ClaimName, ClaimRole));
    }

    public Task EndAsync(Guid sessionId, string reason, CancellationToken ct) =>
        store.EndSessionAsync(sessionId, reason, Now, ct);
}
