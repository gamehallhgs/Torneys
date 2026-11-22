using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Staff;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Fase 10c: MFA do staff pela API de verdade: registo do TOTP, códigos de recuperação, código por email (árbitros),
/// 5 falhas, reautenticação e a regra do admin. Os cookies são geridos à mão (como em StaffAuthHttpTests).
/// </summary>
[Collection("Api")]
public class StaffMfaHttpTests : IAsyncLifetime
{
    private const string PanelOrigin = "https://painel.teste";
    private const string GoodPassword = "Correct-Horse-Battery-Staple-77";
    private const string CookieName = "gh_staff";

    private TestDb _db = null!;
    private WebApplicationFactory<Program>? _factory;
    private readonly RecordingEmail _email = new();

    public async Task InitializeAsync()
    {
        if (!Pg.Available)
        {
            return;
        }

        _db = await TestDb.CreateAsync(migrate: false);
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", _db.ConnectionString);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", "integration-test-signing-key-0123456789abcdef");
        Environment.SetEnvironmentVariable("Security__Pepper", "integration-test-pepper-0123456789abcdef");
        Environment.SetEnvironmentVariable("Security__StaffMfaKey", "integration-test-staff-mfa-key-0123456789abcdef");
        Environment.SetEnvironmentVariable("Security__CheckPwnedPasswords", "false");
        Environment.SetEnvironmentVariable("Lifecycle__Enabled", "false");
        Environment.SetEnvironmentVariable("Staff__AllowedOrigins__0", PanelOrigin);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IEmailSender>();
            s.AddSingleton<IEmailSender>(_email);
        }));
        _ = _factory.Server;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (Pg.Available)
        {
            await _db.DisposeAsync();
        }
    }

    // ---------- Ajudas ----------

    private HttpClient NewClient() => _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private async Task SqlAsync(string sql, object? args = null)
    {
        await using var c = await _db.Source.OpenConnectionAsync();
        await c.ExecuteAsync(sql, args);
    }

    private async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var c = await _db.Source.OpenConnectionAsync();
        return (await c.ExecuteScalarAsync<T>(sql, args))!;
    }

    private async Task<string> StaffAsync(string role)
    {
        var id = Guid.NewGuid();
        var email = $"s{id:N}@teste.pt";
        Guid? club = null;
        if (role != "admin")
        {
            club = Guid.NewGuid();
            await SqlAsync("INSERT INTO clubs (id, name) VALUES (@Id, @Name)", new { Id = club, Name = "Clube " + club.Value.ToString("N") });
        }

        var hash = _factory!.Services.GetRequiredService<StaffPasswordHasher>().Hash(GoodPassword);
        await SqlAsync(
            "INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash) VALUES (@Id, @Role, @Club, @Email, 'Staff de teste', @Hash)",
            new { Id = id, Role = role, Club = club, Email = email, Hash = hash });
        return email;
    }

    private static HttpRequestMessage Post(string url, object? body, string? cookie = null, string? csrf = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body ?? new { }) };
        req.Headers.TryAddWithoutValidation("Origin", PanelOrigin);
        if (cookie is not null)
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        if (csrf is not null)
        {
            req.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        }

        return req;
    }

    private sealed class Sess(string cookie, string csrf)
    {
        public string Cookie { get; set; } = cookie;
        public string Csrf { get; } = csrf;
    }

    private static string? CookieOf(HttpResponseMessage res) =>
        res.Headers.TryGetValues("Set-Cookie", out var v)
            ? v.FirstOrDefault(x => x.StartsWith(CookieName + "=", StringComparison.Ordinal))?.Split(';')[0]
            : null;

    private async Task<Sess> LoginAsync(string email)
    {
        var res = await NewClient().SendAsync(Post("/api/v1/staff/login", new { email, password = GoodPassword }));
        Assert.True(res.StatusCode == HttpStatusCode.OK, "Login falhou: " + await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending_mfa", json.GetProperty("state").GetString());
        return new Sess(CookieOf(res)!, json.GetProperty("csrfToken").GetString()!);
    }

    private Task<HttpResponseMessage> CallAsync(Sess s, string path, object? body = null) =>
        NewClient().SendAsync(Post("/api/v1/staff/mfa" + path, body, s.Cookie, s.Csrf));

    private async Task<JsonElement> JsonOf(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private async Task<HttpStatusCode> SessionStatusAsync(Sess s)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/staff/session");
        req.Headers.TryAddWithoutValidation("Cookie", s.Cookie);
        return (await NewClient().SendAsync(req)).StatusCode;
    }

    private async Task<string> StateAsync(Sess s)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/staff/session");
        req.Headers.TryAddWithoutValidation("Cookie", s.Cookie);
        return (await (await NewClient().SendAsync(req)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString()!;
    }

    private static byte[] FromBase32(string s)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var ch in s)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(ch);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return bytes.ToArray();
    }

    /// <summary>Faz login, regista o TOTP e confirma. Devolve a sessão já ativa, o segredo e os códigos de recuperação.</summary>
    private async Task<(Sess Session, byte[] Secret, string[] Recovery)> EnrolledAsync(string email)
    {
        var s = await LoginAsync(email);
        var enroll = await CallAsync(s, "/totp/enroll");
        Assert.Equal(HttpStatusCode.OK, enroll.StatusCode);
        var secret = FromBase32((await JsonOf(enroll)).GetProperty("secret").GetString()!);

        var confirm = await CallAsync(s, "/totp/confirm", new { code = Totp.Code(secret, Totp.StepOf(DateTime.UtcNow)) });
        Assert.True(confirm.StatusCode == HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync());
        var body = await JsonOf(confirm);
        var recovery = body.GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        s.Cookie = CookieOf(confirm) ?? s.Cookie;
        return (s, secret, recovery);
    }

    private static string NextCode(byte[] secret) => Totp.Code(secret, Totp.StepOf(DateTime.UtcNow) + 1);

    // ---------- Registo do TOTP ----------

    [PgFact]
    public async Task A_manager_without_totp_stays_pending_and_can_only_enroll()
    {
        var email = await StaffAsync("manager");
        var s = await LoginAsync(email);

        var status = await JsonOf(await NewClient().SendAsync(WithCookie(HttpMethod.Get, "/api/v1/staff/mfa/status", s)));
        Assert.True(status.GetProperty("enrollmentRequired").GetBoolean());
        Assert.False(status.GetProperty("totpEnrolled").GetBoolean());

        var verify = await CallAsync(s, "/verify", new { method = "totp", code = "123456" });
        Assert.Equal(HttpStatusCode.Forbidden, verify.StatusCode);
        Assert.Equal("mfa_enrollment_required", await ErrorCodeAsync(verify));
        Assert.Equal("pending_mfa", await StateAsync(s));
    }

    private static HttpRequestMessage WithCookie(HttpMethod m, string url, Sess s)
    {
        var req = new HttpRequestMessage(m, url);
        req.Headers.TryAddWithoutValidation("Cookie", s.Cookie);
        return req;
    }

    [PgFact]
    public async Task Confirming_the_totp_activates_the_session_rotates_the_cookie_and_gives_ten_recovery_codes()
    {
        var email = await StaffAsync("manager");
        var s = await LoginAsync(email);
        var oldCookie = s.Cookie;
        var enroll = await JsonOf(await CallAsync(s, "/totp/enroll"));
        Assert.StartsWith("otpauth://totp/", enroll.GetProperty("otpAuthUri").GetString());
        var secret = FromBase32(enroll.GetProperty("secret").GetString()!);

        var wrong = await CallAsync(s, "/totp/confirm", new { code = "000000" });
        Assert.Equal("invalid_mfa_code", await ErrorCodeAsync(wrong));
        Assert.Equal("pending_mfa", await StateAsync(s));

        var ok = await CallAsync(s, "/totp/confirm", new { code = Totp.Code(secret, Totp.StepOf(DateTime.UtcNow)) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await JsonOf(ok);
        Assert.Equal("active", body.GetProperty("state").GetString());
        var codes = body.GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(10, codes.Length);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches("^[A-Z2-9]{5}-[A-Z2-9]{5}$", c));

        // o cookie do login deixou de valer; o novo é uma sessão ativa
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(new Sess(oldCookie, s.Csrf)));
        s.Cookie = CookieOf(ok)!;
        Assert.Equal("active", await StateAsync(s));
    }

    [PgFact]
    public async Task The_totp_secret_and_the_recovery_codes_are_never_stored_in_clear()
    {
        var email = await StaffAsync("manager");
        var s = await LoginAsync(email);
        var enroll = await JsonOf(await CallAsync(s, "/totp/enroll"));
        var base32 = enroll.GetProperty("secret").GetString()!;
        var secret = FromBase32(base32);
        var ok = await CallAsync(s, "/totp/confirm", new { code = Totp.Code(secret, Totp.StepOf(DateTime.UtcNow)) });
        var codes = (await JsonOf(ok)).GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToArray();

        var stored = await ScalarAsync<string>("SELECT secret_enc FROM staff_mfa_methods WHERE kind = 'totp' LIMIT 1");
        Assert.StartsWith("v1:", stored);
        Assert.DoesNotContain(base32, stored);

        var hashes = (await ScalarAsync<string>("SELECT string_agg(code_hash, ',') FROM staff_recovery_codes"));
        Assert.All(codes, c => Assert.DoesNotContain(c.Replace("-", ""), hashes, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(10, await ScalarAsync<long>("SELECT count(*) FROM staff_recovery_codes"));
    }

    [PgFact]
    public async Task Enrolling_again_is_refused_once_the_totp_is_confirmed()
    {
        var (s, _, _) = await EnrolledAsync(await StaffAsync("manager"));
        await SqlAsync("UPDATE staff_sessions SET reauth_at = now()");   // até com reautenticação fresca

        var again = await CallAsync(s, "/totp/enroll");

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("mfa_already_enrolled", await ErrorCodeAsync(again));
    }

    // ---------- Login com TOTP e códigos de recuperação ----------

    [PgFact]
    public async Task Login_with_a_valid_totp_activates_the_session_and_the_same_code_never_works_twice()
    {
        var email = await StaffAsync("manager");
        var (_, secret, _) = await EnrolledAsync(email);

        var s = await LoginAsync(email);
        var code = NextCode(secret);   // o passo atual já foi gasto ao confirmar: usa o seguinte
        var ok = await CallAsync(s, "/verify", new { method = "totp", code });

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        s.Cookie = CookieOf(ok)!;
        Assert.Equal("active", await StateAsync(s));

        var s2 = await LoginAsync(email);
        var replay = await CallAsync(s2, "/verify", new { method = "totp", code });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("invalid_mfa_code", await ErrorCodeAsync(replay));
        Assert.Equal("pending_mfa", await StateAsync(s2));
    }

    [PgFact]
    public async Task A_recovery_code_logs_in_once_and_is_accepted_without_dash_or_case()
    {
        var email = await StaffAsync("manager");
        var (_, _, recovery) = await EnrolledAsync(email);

        var s = await LoginAsync(email);
        var typed = recovery[0].Replace("-", "").ToLowerInvariant();
        var ok = await CallAsync(s, "/verify", new { method = "recovery", code = typed });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var s2 = await LoginAsync(email);
        var again = await CallAsync(s2, "/verify", new { method = "recovery", code = recovery[0] });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        var other = await CallAsync(s2, "/verify", new { method = "recovery", code = recovery[1] });
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(8, await ScalarAsync<long>("SELECT count(*) FROM staff_recovery_codes WHERE used_at IS NULL"));
    }

    [PgFact]
    public async Task Five_wrong_codes_end_the_session_lock_the_account_and_warn_by_email()
    {
        var email = await StaffAsync("manager");
        await EnrolledAsync(email);
        var s = await LoginAsync(email);
        _email.Sent.Clear();

        for (var i = 0; i < 4; i++)
        {
            var bad = await CallAsync(s, "/verify", new { method = "totp", code = "000000" });
            Assert.Equal("invalid_mfa_code", await ErrorCodeAsync(bad));
        }

        var last = await CallAsync(s, "/verify", new { method = "totp", code = "000000" });
        Assert.Equal(HttpStatusCode.Unauthorized, last.StatusCode);
        Assert.Equal("mfa_session_ended", await ErrorCodeAsync(last));

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(s));
        Assert.Equal("mfa_failed", await ScalarAsync<string>("SELECT ended_reason FROM staff_sessions WHERE token_hash = @H",
            new { H = Hashing.Sha256Hex(s.Cookie[(s.Cookie.IndexOf('=') + 1)..]) }));
        Assert.Contains(_email.Sent, m => m.To == email);

        var relogin = await NewClient().SendAsync(Post("/api/v1/staff/login", new { email, password = GoodPassword }));
        Assert.Equal(HttpStatusCode.Unauthorized, relogin.StatusCode);   // conta bloqueada
    }

    // ---------- Reautenticação ----------

    [PgFact]
    public async Task Reauth_is_only_for_active_sessions_and_opens_a_window_for_critical_actions()
    {
        var email = await StaffAsync("manager");
        var (active, secret, recovery) = await EnrolledAsync(email);

        // sessão pending não pode reautenticar
        var pending = await LoginAsync(email);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(pending, "/reauth", new { method = "totp", code = "123456" })).StatusCode);

        // reautenticação velha: ação crítica pede nova prova
        await SqlAsync("UPDATE staff_sessions SET reauth_at = now() - interval '10 minutes' WHERE state = 'active'");
        var denied = await CallAsync(active, "/recovery-codes/regenerate");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("reauth_required", await ErrorCodeAsync(denied));

        var reauth = await CallAsync(active, "/reauth", new { method = "totp", code = NextCode(secret) });
        Assert.Equal(HttpStatusCode.OK, reauth.StatusCode);

        var fresh = await CallAsync(active, "/recovery-codes/regenerate");
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        var newCodes = (await JsonOf(fresh)).GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(10, newCodes.Length);
        Assert.Empty(newCodes.Intersect(recovery));

        // os códigos antigos deixaram de valer
        var s = await LoginAsync(email);
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(s, "/verify", new { method = "recovery", code = recovery[0] })).StatusCode);
    }

    // ---------- Árbitros ----------

    [PgFact]
    public async Task A_referee_logs_in_with_an_email_code_that_works_once_and_can_be_resent_only_after_a_minute()
    {
        var email = await StaffAsync("referee");
        var s = await LoginAsync(email);
        _email.Sent.Clear();

        Assert.Equal(HttpStatusCode.NoContent, (await CallAsync(s, "/email/send")).StatusCode);
        var mail = Assert.Single(_email.Sent);
        Assert.Equal(email, mail.To);
        var code = System.Text.RegularExpressions.Regex.Match(mail.Body, @"\b\d{6}\b").Value;
        Assert.Equal(6, code.Length);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await CallAsync(s, "/email/send")).StatusCode);

        var wrong = await CallAsync(s, "/verify", new { method = "email", code = code == "000000" ? "000001" : "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var ok = await CallAsync(s, "/verify", new { method = "email", code });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        s.Cookie = CookieOf(ok)!;
        Assert.Equal("active", await StateAsync(s));

        var s2 = await LoginAsync(email);
        var replay = await CallAsync(s2, "/verify", new { method = "email", code });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);   // outro código e outra sessão
    }

    [PgFact]
    public async Task An_email_code_cannot_be_used_in_another_session()
    {
        var email = await StaffAsync("referee");
        var a = await LoginAsync(email);
        var b = await LoginAsync(email);
        _email.Sent.Clear();
        await CallAsync(a, "/email/send");
        var code = System.Text.RegularExpressions.Regex.Match(_email.Sent[0].Body, @"\b\d{6}\b").Value;

        var stolen = await CallAsync(b, "/verify", new { method = "email", code });

        Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);
    }

    [PgFact]
    public async Task Email_codes_are_only_for_referees_without_totp_and_managers_cannot_use_them()
    {
        var manager = await LoginAsync(await StaffAsync("manager"));
        var res = await CallAsync(manager, "/email/send");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("mfa_method_not_available", await ErrorCodeAsync(res));
    }

    [PgFact]
    public async Task A_pending_referee_cannot_enroll_a_totp_but_an_active_one_can_with_a_fresh_reauth_and_then_needs_it()
    {
        var email = await StaffAsync("referee");
        var s = await LoginAsync(email);
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(s, "/totp/enroll")).StatusCode);

        _email.Sent.Clear();
        await CallAsync(s, "/email/send");
        var code = System.Text.RegularExpressions.Regex.Match(_email.Sent[0].Body, @"\b\d{6}\b").Value;
        var verified = await CallAsync(s, "/verify", new { method = "email", code });
        s.Cookie = CookieOf(verified)!;   // a sessão ativa acabou de provar o MFA: reautenticação fresca

        var enroll = await JsonOf(await CallAsync(s, "/totp/enroll"));
        var secret = FromBase32(enroll.GetProperty("secret").GetString()!);
        var confirm = await CallAsync(s, "/totp/confirm", new { code = Totp.Code(secret, Totp.StepOf(DateTime.UtcNow)) });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        // no login seguinte, o TOTP substitui o código por email
        var s2 = await LoginAsync(email);
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(s2, "/email/send")).StatusCode);
        var ok = await CallAsync(s2, "/verify", new { method = "totp", code = NextCode(secret) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    // ---------- Admin ----------

    [PgFact]
    public async Task An_admin_needs_the_configured_number_of_methods_to_become_active()
    {
        await SqlAsync("UPDATE platform_settings SET value = '2' WHERE key = 'staff_admin_min_methods'");
        var s = await LoginAsync(await StaffAsync("admin"));
        var enroll = await JsonOf(await CallAsync(s, "/totp/enroll"));
        var secret = FromBase32(enroll.GetProperty("secret").GetString()!);

        var confirm = await CallAsync(s, "/totp/confirm", new { code = Totp.Code(secret, Totp.StepOf(DateTime.UtcNow)) });

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var body = await JsonOf(confirm);
        Assert.Equal("pending_mfa", body.GetProperty("state").GetString());
        Assert.False(body.GetProperty("setupComplete").GetBoolean());
        Assert.Equal("pending_mfa", await StateAsync(s));   // sem passkey (10e) o admin não entra

        var verify = await CallAsync(s, "/verify", new { method = "totp", code = NextCode(secret) });
        Assert.Equal(HttpStatusCode.Forbidden, verify.StatusCode);
        Assert.Equal("mfa_setup_incomplete", await ErrorCodeAsync(verify));
    }

    [PgFact]
    public async Task With_the_default_rule_an_admin_becomes_active_with_the_totp_alone()
    {
        var (s, _, _) = await EnrolledAsync(await StaffAsync("admin"));

        Assert.Equal("active", await StateAsync(s));
    }

    // ---------- Segurança dos pedidos ----------

    [PgFact]
    public async Task Mfa_routes_need_a_session_and_the_csrf_token()
    {
        var anon = await NewClient().SendAsync(Post("/api/v1/staff/mfa/verify", new { method = "totp", code = "123456" }));
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        var s = await LoginAsync(await StaffAsync("manager"));
        var noCsrf = await NewClient().SendAsync(Post("/api/v1/staff/mfa/totp/enroll", null, s.Cookie, csrf: null));
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
    }
}
