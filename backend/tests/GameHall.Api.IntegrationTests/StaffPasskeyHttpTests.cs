using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Staff;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Autenticador de mentira: no lugar da Fido2NetLib, para testar TODAS as regras à volta das passkeys (quem pode
/// registar, desafio de uso único, contador, falhas, métodos mínimos) sem um browser. A criptografia real (atestação,
/// assinatura, origem e RP ID) é da biblioteca e verifica-se à mão com a página /dev/passkeys.
/// </summary>
public sealed class FakeWebAuthn : IWebAuthn
{
    public string BeginRegistration(byte[] userHandle, string name, string displayName, IReadOnlyList<byte[]> existing) =>
        JsonSerializer.Serialize(new { challenge = "fake", user = new { name } });

    public async Task<NewPasskey?> FinishRegistrationAsync(string optionsJson, string attestationJson,
        Func<byte[], CancellationToken, Task<bool>> isUnique, CancellationToken ct)
    {
        var json = JsonDocument.Parse(attestationJson).RootElement;
        if (!json.GetProperty("valid").GetBoolean())
        {
            return null;
        }

        var id = Base64Url.DecodeFromChars(json.GetProperty("credentialId").GetString()!);
        return await isUnique(id, ct) ? new NewPasskey(id, [1, 2, 3], 0, Guid.Empty) : null;
    }

    public string BeginAssertion(IReadOnlyList<byte[]> credentialIds) =>
        JsonSerializer.Serialize(new { challenge = "fake", allowCredentials = credentialIds.Select(id => Base64Url.EncodeToString(id)) });

    public Task<PasskeyAssertion?> FinishAssertionAsync(string optionsJson, string assertionJson, byte[] pk, uint stored,
        Func<byte[], byte[]?, bool> isOwner, CancellationToken ct)
    {
        var json = JsonDocument.Parse(assertionJson).RootElement;
        var id = Base64Url.DecodeFromChars(json.GetProperty("id").GetString()!);
        var counter = json.GetProperty("counter").GetUInt32();
        var ok = json.GetProperty("valid").GetBoolean() && isOwner(id, null) && (counter == 0 || counter > stored);
        return Task.FromResult(ok ? new PasskeyAssertion(id, counter) : null);
    }
}

[Collection("Api")]
public class StaffPasskeyHttpTests : IAsyncLifetime
{
    private const string PanelOrigin = "https://painel.teste";
    private const string GoodPassword = "Correct-Horse-Battery-Staple-77";
    private const string CookieName = "gh_staff";

    private TestDb _db = null!;
    private WebApplicationFactory<Program>? _factory;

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
            s.RemoveAll<IWebAuthn>();
            s.AddSingleton<IWebAuthn>(new FakeWebAuthn());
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

    private HttpClient NewClient() => _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private static string? CookieOf(HttpResponseMessage res) =>
        res.Headers.TryGetValues("Set-Cookie", out var v)
            ? v.FirstOrDefault(x => x.StartsWith(CookieName + "=", StringComparison.Ordinal))?.Split(';')[0]
            : null;

    private async Task<Sess> LoginAsync(string email)
    {
        var res = await NewClient().SendAsync(Post("/api/v1/staff/login", new { email, password = GoodPassword }));
        Assert.True(res.StatusCode == HttpStatusCode.OK, "Login falhou: " + await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return new Sess(CookieOf(res)!, json.GetProperty("csrfToken").GetString()!);
    }

    private Task<HttpResponseMessage> CallAsync(Sess s, string path, object? body = null) =>
        NewClient().SendAsync(Post("/api/v1/staff/mfa" + path, body, s.Cookie, s.Csrf));

    private static async Task<JsonElement> JsonOf(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage res) => (await JsonOf(res)).GetProperty("code").GetString()!;

    private async Task<string> StateAsync(Sess s)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/staff/session");
        req.Headers.TryAddWithoutValidation("Cookie", s.Cookie);
        return (await JsonOf(await NewClient().SendAsync(req))).GetProperty("state").GetString()!;
    }

    private static string Cred(byte seed) => Base64Url.EncodeToString(Enumerable.Repeat(seed, 16).ToArray());

    /// <summary>Registo completo de uma passkey (opções + resposta). Atualiza o cookie se a sessão foi ativada.</summary>
    private async Task<HttpResponseMessage> RegisterAsync(Sess s, string credentialId, bool valid = true, string label = "Portátil")
    {
        var options = await CallAsync(s, "/passkey/register/options");
        if (options.StatusCode != HttpStatusCode.OK)
        {
            return options;
        }

        var res = await CallAsync(s, "/passkey/register/finish", new { label, credential = new { credentialId, valid } });
        s.Cookie = CookieOf(res) ?? s.Cookie;
        return res;
    }

    /// <summary>Autenticação com passkey (opções + resposta). Atualiza o cookie se a sessão foi ativada.</summary>
    private async Task<HttpResponseMessage> AssertAsync(Sess s, string credentialId, uint counter, bool valid = true)
    {
        var options = await CallAsync(s, "/passkey/options");
        if (options.StatusCode != HttpStatusCode.OK)
        {
            return options;
        }

        var res = await CallAsync(s, "/passkey/verify", new { credential = new { id = credentialId, counter, valid } });
        s.Cookie = CookieOf(res) ?? s.Cookie;
        return res;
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

    private async Task<HttpResponseMessage> EnrollTotpAsync(Sess s)
    {
        var enroll = await CallAsync(s, "/totp/enroll");
        if (enroll.StatusCode != HttpStatusCode.OK)
        {
            return enroll;
        }

        var secret = FromBase32((await JsonOf(enroll)).GetProperty("secret").GetString()!);
        var confirm = await CallAsync(s, "/totp/confirm", new { code = Totp.Code(secret, Totp.StepOf(DateTime.UtcNow)) });
        s.Cookie = CookieOf(confirm) ?? s.Cookie;
        return confirm;
    }

    private Task RequireTwoMethodsForAdminsAsync() =>
        SqlAsync("UPDATE platform_settings SET value = '2' WHERE key = 'staff_admin_min_methods'");

    // ---------- Registo ----------

    [PgFact]
    public async Task An_admin_registers_a_passkey_as_first_method_and_gets_an_active_session_and_recovery_codes()
    {
        var s = await LoginAsync(await StaffAsync("admin"));
        var oldCookie = s.Cookie;

        var res = await RegisterAsync(s, Cred(1));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.Equal("active", body.GetProperty("state").GetString());
        Assert.True(body.GetProperty("setupComplete").GetBoolean());
        Assert.Equal(10, body.GetProperty("recoveryCodes").GetArrayLength());

        Assert.NotEqual(oldCookie, s.Cookie);
        Assert.Equal("active", await StateAsync(s));
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM staff_mfa_methods WHERE kind = 'passkey' AND credential_id IS NOT NULL AND confirmed_at IS NOT NULL"));
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM staff_audit_log WHERE action = 'staff.passkey_registered'"));
    }

    [PgFact]
    public async Task The_registration_challenge_works_once()
    {
        var s = await LoginAsync(await StaffAsync("admin"));
        await CallAsync(s, "/passkey/register/options");
        var first = await CallAsync(s, "/passkey/register/finish", new { label = "A", credential = new { credentialId = Cred(2), valid = true } });
        s.Cookie = CookieOf(first) ?? s.Cookie;
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var replay = await CallAsync(s, "/passkey/register/finish", new { label = "A", credential = new { credentialId = Cred(3), valid = true } });

        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("mfa_no_enrollment", await ErrorCodeAsync(replay));
    }

    [PgFact]
    public async Task A_pending_manager_and_any_referee_cannot_register_passkeys()
    {
        var manager = await LoginAsync(await StaffAsync("manager"));
        var referee = await LoginAsync(await StaffAsync("referee"));

        var m = await CallAsync(manager, "/passkey/register/options");
        var r = await CallAsync(referee, "/passkey/register/options");

        Assert.Equal(HttpStatusCode.BadRequest, m.StatusCode);
        Assert.Equal("mfa_method_not_available", await ErrorCodeAsync(m));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [PgFact]
    public async Task An_active_manager_can_add_a_passkey_only_after_a_fresh_reauth()
    {
        var s = await LoginAsync(await StaffAsync("manager"));
        Assert.Equal(HttpStatusCode.OK, (await EnrollTotpAsync(s)).StatusCode);   // sessão ativa, reautenticação fresca

        await SqlAsync("UPDATE staff_sessions SET reauth_at = now() - interval '10 minutes' WHERE state = 'active'");
        var stale = await CallAsync(s, "/passkey/register/options");
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
        Assert.Equal("reauth_required", await ErrorCodeAsync(stale));

        await SqlAsync("UPDATE staff_sessions SET reauth_at = now() WHERE state = 'active'");
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(s, Cred(4))).StatusCode);

        var status = await JsonOf(await NewClient().SendAsync(WithCookie("/api/v1/staff/mfa/status", s)));
        Assert.True(status.GetProperty("passkeyEnrolled").GetBoolean());
        Assert.Contains("passkey", status.GetProperty("allowedMethods").EnumerateArray().Select(x => x.GetString()));
    }

    private static HttpRequestMessage WithCookie(string url, Sess s)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Cookie", s.Cookie);
        return req;
    }

    [PgFact]
    public async Task A_credential_id_cannot_be_registered_by_two_accounts()
    {
        var first = await LoginAsync(await StaffAsync("admin"));
        var second = await LoginAsync(await StaffAsync("admin"));
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(first, Cred(5))).StatusCode);

        var clash = await RegisterAsync(second, Cred(5));

        Assert.Equal(HttpStatusCode.BadRequest, clash.StatusCode);
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM staff_mfa_methods WHERE kind = 'passkey'"));
    }

    [PgFact]
    public async Task An_invalid_registration_response_is_refused_and_counts_as_a_failure()
    {
        var s = await LoginAsync(await StaffAsync("admin"));

        var res = await RegisterAsync(s, Cred(6), valid: false);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("invalid_mfa_code", await ErrorCodeAsync(res));
        Assert.Equal("pending_mfa", await StateAsync(s));
        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM staff_mfa_methods WHERE kind = 'passkey'"));
    }

    [PgFact]
    public async Task The_passkey_limit_per_account_is_enforced()
    {
        var s = await LoginAsync(await StaffAsync("admin"));
        for (byte i = 10; i < 15; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(s, Cred(i))).StatusCode);
        }

        var sixth = await RegisterAsync(s, Cred(20));

        Assert.Equal(HttpStatusCode.Conflict, sixth.StatusCode);
        Assert.Equal("passkey_limit", await ErrorCodeAsync(sixth));
    }

    // ---------- Login com passkey ----------

    [PgFact]
    public async Task Login_with_a_passkey_activates_the_session_and_a_counter_that_does_not_advance_is_refused()
    {
        var email = await StaffAsync("admin");
        await RegisterAsync(await LoginAsync(email), Cred(30));

        var s1 = await LoginAsync(email);
        var ok = await AssertAsync(s1, Cred(30), counter: 5);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("active", await StateAsync(s1));
        Assert.Equal(5, await ScalarAsync<long>("SELECT sign_count FROM staff_mfa_methods WHERE kind = 'passkey'"));

        var s2 = await LoginAsync(email);
        var replay = await AssertAsync(s2, Cred(30), counter: 5);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("pending_mfa", await StateAsync(s2));

        Assert.Equal(HttpStatusCode.OK, (await AssertAsync(s2, Cred(30), counter: 6)).StatusCode);
    }

    [PgFact]
    public async Task The_assertion_challenge_works_once()
    {
        var email = await StaffAsync("admin");
        await RegisterAsync(await LoginAsync(email), Cred(31));
        var s = await LoginAsync(email);
        await CallAsync(s, "/passkey/options");
        var bad = await CallAsync(s, "/passkey/verify", new { credential = new { id = Cred(31), counter = 1, valid = false } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var again = await CallAsync(s, "/passkey/verify", new { credential = new { id = Cred(31), counter = 1, valid = true } });

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("mfa_no_enrollment", await ErrorCodeAsync(again));   // o desafio já foi gasto
    }

    [PgFact]
    public async Task Another_accounts_passkey_cannot_be_used_and_five_failures_end_the_session()
    {
        var a = await StaffAsync("admin");
        var b = await StaffAsync("admin");
        await RegisterAsync(await LoginAsync(a), Cred(40));
        await RegisterAsync(await LoginAsync(b), Cred(41));

        var s = await LoginAsync(b);
        for (var i = 0; i < 4; i++)
        {
            var res = await AssertAsync(s, Cred(40), counter: 1);   // a passkey é da conta A
            Assert.Equal("invalid_mfa_code", await ErrorCodeAsync(res));
        }

        var last = await AssertAsync(s, Cred(40), counter: 1);
        Assert.Equal(HttpStatusCode.Unauthorized, last.StatusCode);
        Assert.Equal("mfa_session_ended", await ErrorCodeAsync(last));
    }

    [PgFact]
    public async Task An_account_without_passkeys_gets_no_assertion_options()
    {
        var s = await LoginAsync(await StaffAsync("admin"));

        var res = await CallAsync(s, "/passkey/options");

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("mfa_method_not_available", await ErrorCodeAsync(res));
    }

    [PgFact]
    public async Task Recovery_codes_log_in_a_passkey_only_admin()
    {
        var email = await StaffAsync("admin");
        var first = await LoginAsync(email);
        var codes = (await JsonOf(await RegisterAsync(first, Cred(50)))).GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToArray();

        var s = await LoginAsync(email);
        var ok = await CallAsync(s, "/verify", new { method = "recovery", code = codes[0] });

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [PgFact]
    public async Task Reauth_with_a_passkey_renews_the_window_for_an_active_session()
    {
        var s = await LoginAsync(await StaffAsync("admin"));
        await RegisterAsync(s, Cred(51));
        await SqlAsync("UPDATE staff_sessions SET reauth_at = now() - interval '10 minutes' WHERE state = 'active'");

        var res = await AssertAsync(s, Cred(51), counter: 1);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True((await JsonOf(res)).TryGetProperty("validUntil", out _));
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(s, "/recovery-codes/regenerate")).StatusCode);
    }

    // ---------- Admin: dois métodos ----------

    [PgFact]
    public async Task With_two_methods_required_a_passkey_alone_leaves_the_admin_pending_until_a_totp_is_added()
    {
        await RequireTwoMethodsForAdminsAsync();
        var s = await LoginAsync(await StaffAsync("admin"));

        var first = await RegisterAsync(s, Cred(60));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var body = await JsonOf(first);
        Assert.Equal("pending_mfa", body.GetProperty("state").GetString());
        Assert.False(body.GetProperty("setupComplete").GetBoolean());
        Assert.Equal("pending_mfa", await StateAsync(s));

        // acabou de provar a passkey: pode registar o TOTP que falta
        var totp = await EnrollTotpAsync(s);
        Assert.Equal(HttpStatusCode.OK, totp.StatusCode);
        Assert.Equal("active", (await JsonOf(totp)).GetProperty("state").GetString());
        Assert.Equal("active", await StateAsync(s));
    }

    [PgFact]
    public async Task Two_passkeys_are_still_one_kind_of_method()
    {
        await RequireTwoMethodsForAdminsAsync();
        var s = await LoginAsync(await StaffAsync("admin"));
        await RegisterAsync(s, Cred(61));

        var second = await RegisterAsync(s, Cred(62));

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("pending_mfa", (await JsonOf(second)).GetProperty("state").GetString());
        Assert.Equal("pending_mfa", await StateAsync(s));
    }

    [PgFact]
    public async Task Knowing_only_the_password_never_lets_anyone_add_a_method_to_an_account_that_already_has_one()
    {
        await RequireTwoMethodsForAdminsAsync();
        var email = await StaffAsync("admin");
        await RegisterAsync(await LoginAsync(email), Cred(70));   // a conta já tem uma passkey

        var attacker = await LoginAsync(email);   // só a palavra-passe: sem prova de nenhum método

        var totp = await CallAsync(attacker, "/totp/enroll");
        var passkey = await CallAsync(attacker, "/passkey/register/options");
        Assert.Equal(HttpStatusCode.Forbidden, totp.StatusCode);
        Assert.Equal("reauth_required", await ErrorCodeAsync(totp));
        Assert.Equal(HttpStatusCode.Forbidden, passkey.StatusCode);
        Assert.Equal("reauth_required", await ErrorCodeAsync(passkey));

        // o dono prova a passkey (faltam métodos: a sessão fica pending, mas com prova fresca) e já pode acrescentar
        var proof = await AssertAsync(attacker, Cred(70), counter: 1);
        Assert.Equal(HttpStatusCode.Forbidden, proof.StatusCode);
        Assert.Equal("mfa_setup_incomplete", await ErrorCodeAsync(proof));
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(attacker, "/totp/enroll")).StatusCode);
    }

    [PgFact]
    public async Task The_same_rule_protects_an_account_that_has_a_totp()
    {
        await RequireTwoMethodsForAdminsAsync();
        var email = await StaffAsync("admin");
        var first = await LoginAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await EnrollTotpAsync(first)).StatusCode);   // TOTP; com 2 exigidos fica pending

        var attacker = await LoginAsync(email);
        var res = await CallAsync(attacker, "/passkey/register/options");

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("reauth_required", await ErrorCodeAsync(res));
    }
}
