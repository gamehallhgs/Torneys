using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Auth;
using GameHall.Api.Modules.Staff;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Fase 10b: login do staff por cookie, sessões, CSRF, limites e convites, pela API de verdade.
/// Os cookies são geridos à mão (o cliente de teste não os guarda) para se ver exatamente o que é enviado.
/// </summary>
[Collection("Api")]
public class StaffAuthHttpTests : IAsyncLifetime
{
    private const string PanelOrigin = "https://painel.teste";
    private const string GoodPassword = "Correct-Horse-Battery-Staple-77";
    private const string CookieName = "gh_staff";   // em Development (os testes); em produção é __Host-gh_staff

    private TestDb _db = null!;
    private WebApplicationFactory<Program>? _factory;

    public async Task InitializeAsync()
    {
        if (!Pg.Available)
        {
            return;
        }

        _db = await TestDb.CreateAsync(migrate: false);   // a API migra no arranque
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", _db.ConnectionString);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", "integration-test-signing-key-0123456789abcdef");
        Environment.SetEnvironmentVariable("Security__Pepper", "integration-test-pepper-0123456789abcdef");
        Environment.SetEnvironmentVariable("Security__StaffMfaKey", "integration-test-staff-mfa-key-0123456789abcdef");
        Environment.SetEnvironmentVariable("Security__CheckPwnedPasswords", "false");
        Environment.SetEnvironmentVariable("Lifecycle__Enabled", "false");
        Environment.SetEnvironmentVariable("Staff__AllowedOrigins__0", PanelOrigin);
        _factory = new WebApplicationFactory<Program>();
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

    private async Task<Guid> ClubAsync(string status = "active")
    {
        var id = Guid.NewGuid();
        await using var c = await _db.Source.OpenConnectionAsync();
        await c.ExecuteAsync(
            "INSERT INTO clubs (id, name, status, suspended_at) VALUES (@Id, @Name, @Status, CASE WHEN @Status = 'suspended' THEN now() END)",
            new { Id = id, Name = "Clube " + id.ToString("N"), Status = status });
        return id;
    }

    private async Task<(Guid Id, string Email)> StaffAsync(string role, Guid? clubId = null, string status = "active")
    {
        var id = Guid.NewGuid();
        var email = $"s{id:N}@teste.pt";
        var hash = _factory!.Services.GetRequiredService<StaffPasswordHasher>().Hash(GoodPassword);
        await using var c = await _db.Source.OpenConnectionAsync();
        await c.ExecuteAsync(
            """
            INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash, status, disabled_at)
            VALUES (@Id, @Role, @ClubId, @Email, 'Staff de teste', @Hash, @Status, CASE WHEN @Status = 'disabled' THEN now() END)
            """,
            new { Id = id, Role = role, ClubId = clubId, Email = email, Hash = hash, Status = status });
        return (id, email);
    }

    private async Task<(Guid Id, string Email, Guid ClubId)> ManagerAsync()
    {
        var club = await ClubAsync();
        var (id, email) = await StaffAsync("manager", club);
        return (id, email, club);
    }

    private static HttpRequestMessage Post(string url, object? body, string? origin = PanelOrigin, string? cookie = null, string? csrf = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body ?? new { }) };
        if (origin is not null)
        {
            req.Headers.TryAddWithoutValidation("Origin", origin);
        }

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

    private static HttpRequestMessage Get(string url, string? cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (cookie is not null)
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return req;
    }

    private Task<HttpResponseMessage> LoginAsync(string email, string password = GoodPassword, string? origin = PanelOrigin) =>
        NewClient().SendAsync(Post("/api/v1/staff/login", new { email, password }, origin));

    private static string? CookieOf(HttpResponseMessage res)
    {
        if (!res.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return null;
        }

        var line = values.FirstOrDefault(v => v.StartsWith(CookieName + "=", StringComparison.Ordinal));
        return line?.Split(';')[0];
    }

    private static async Task<string> CodeOfAsync(HttpResponseMessage res)
    {
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("code").GetString()!;
    }

    private sealed record LoggedIn(string Cookie, string Csrf);

    private async Task<LoggedIn> LoginOkAsync(string email)
    {
        var res = await LoginAsync(email);
        Assert.True(res.StatusCode == HttpStatusCode.OK, "Login falhou: " + await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return new LoggedIn(CookieOf(res)!, json.GetProperty("csrfToken").GetString()!);
    }

    private async Task<HttpStatusCode> SessionStatusAsync(string cookie) =>
        (await NewClient().SendAsync(Get("/api/v1/staff/session", cookie))).StatusCode;

    private async Task<long> OpenSessionsAsync(Guid staffId)
    {
        await using var c = await _db.Source.OpenConnectionAsync();
        return await c.ExecuteScalarAsync<long>(
            "SELECT count(*) FROM staff_sessions WHERE staff_id = @Id AND ended_at IS NULL", new { Id = staffId });
    }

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

    private static string ValueOf(string cookiePair) => cookiePair[(cookiePair.IndexOf('=') + 1)..];

    private Task AgeSessionAsync(string cookiePair, string column, string interval) =>
        SqlAsync($"UPDATE staff_sessions SET {column} = now() - interval '{interval}' WHERE token_hash = @Hash",
            new { Hash = Hashing.Sha256Hex(ValueOf(cookiePair)) });

    // ---------- Login e cookie ----------

    [PgFact]
    public async Task Login_creates_a_pending_mfa_session_with_a_hardened_cookie_that_is_never_stored_in_clear()
    {
        var (_, email, _) = await ManagerAsync();

        var res = await LoginAsync(email);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var setCookie = string.Join(";", res.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        Assert.Contains("httponly", setCookie);
        Assert.Contains("samesite=strict", setCookie);
        Assert.Contains("path=/", setCookie);

        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending_mfa", body.GetProperty("state").GetString());
        Assert.Equal("manager", body.GetProperty("account").GetProperty("role").GetString());
        var csrf = body.GetProperty("csrfToken").GetString();
        Assert.False(string.IsNullOrEmpty(csrf));

        var cookie = CookieOf(res)!;
        var session = await NewClient().SendAsync(Get("/api/v1/staff/session", cookie));
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var sessionBody = await session.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending_mfa", sessionBody.GetProperty("state").GetString());
        Assert.Equal(csrf, sessionBody.GetProperty("csrfToken").GetString());

        // só o hash fica na base de dados
        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM staff_sessions WHERE token_hash = @V", new { V = ValueOf(cookie) }));
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM staff_sessions WHERE token_hash = @V", new { V = Hashing.Sha256Hex(ValueOf(cookie)) }));
    }

    [PgFact]
    public async Task Wrong_password_unknown_email_and_disabled_account_all_answer_the_same()
    {
        var (_, email, _) = await ManagerAsync();
        var (_, disabledEmail) = await StaffAsync("admin", status: "disabled");

        var wrong = await LoginAsync(email, "palavra-passe-errada-123");
        var unknown = await LoginAsync("ninguem@teste.pt");
        var disabled = await LoginAsync(disabledEmail);   // com a palavra-passe certa

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
        Assert.Equal("invalid_credentials", await CodeOfAsync(wrong));
        Assert.Equal("invalid_credentials", await CodeOfAsync(unknown));
        Assert.Equal("invalid_credentials", await CodeOfAsync(disabled));
        Assert.Null(CookieOf(wrong));
    }

    [PgFact]
    public async Task Five_wrong_passwords_lock_the_account_even_for_the_right_password()
    {
        var (id, email, _) = await ManagerAsync();

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email, "errada-errada-errada")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email)).StatusCode);
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT locked_until FROM staff_users WHERE id = @Id", new { Id = id }));
    }

    [PgFact]
    public async Task Writes_need_the_panel_origin()
    {
        var (_, email, _) = await ManagerAsync();

        var none = await LoginAsync(email, origin: null);
        var evil = await LoginAsync(email, origin: "https://evil.example");

        Assert.Equal(HttpStatusCode.Forbidden, none.StatusCode);
        Assert.Equal("bad_origin", await CodeOfAsync(none));
        Assert.Equal(HttpStatusCode.Forbidden, evil.StatusCode);
        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM staff_sessions"));
    }

    [PgFact]
    public async Task Logout_needs_the_csrf_token_and_ends_the_session()
    {
        var (_, email, _) = await ManagerAsync();
        var s = await LoginOkAsync(email);

        var noCsrf = await NewClient().SendAsync(Post("/api/v1/staff/logout", null, cookie: s.Cookie));
        var wrongCsrf = await NewClient().SendAsync(Post("/api/v1/staff/logout", null, cookie: s.Cookie, csrf: "errado"));
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        Assert.Equal("csrf_failed", await CodeOfAsync(noCsrf));
        Assert.Equal(HttpStatusCode.Forbidden, wrongCsrf.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(s.Cookie));

        var ok = await NewClient().SendAsync(Post("/api/v1/staff/logout", null, cookie: s.Cookie, csrf: s.Csrf));

        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(s.Cookie));
        Assert.Equal("logout", await ScalarAsync<string>("SELECT ended_reason FROM staff_sessions WHERE token_hash = @H", new { H = Hashing.Sha256Hex(ValueOf(s.Cookie)) }));
    }

    [PgFact]
    public async Task The_two_doors_are_separate_the_cookie_does_not_open_player_routes_and_a_player_token_does_not_open_staff_routes()
    {
        var (_, email, _) = await ManagerAsync();
        var s = await LoginOkAsync(email);

        var cookieOnPlayerRoute = await NewClient().SendAsync(Get("/api/v1/me", s.Cookie));
        Assert.Equal(HttpStatusCode.Unauthorized, cookieOnPlayerRoute.StatusCode);

        var player = await Seed.UserAsync(_db.Source);
        var (token, _) = _factory!.Services.GetRequiredService<TokenService>()
            .CreateAccessToken(new User { Id = player, Role = UserRole.Player }, legalOk: true);
        var req = Get("/api/v1/staff/session", null);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().SendAsync(req)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync("gh_staff=valor-inventado"));
    }

    // ---------- Limites de sessões ----------

    [PgFact]
    public async Task A_manager_keeps_at_most_two_sessions_and_the_least_recent_one_is_ended()
    {
        var (id, email, _) = await ManagerAsync();

        var first = await LoginOkAsync(email);
        var second = await LoginOkAsync(email);
        var third = await LoginOkAsync(email);

        Assert.Equal(2, await OpenSessionsAsync(id));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(first.Cookie));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(second.Cookie));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(third.Cookie));
        Assert.Equal("replaced", await ScalarAsync<string>("SELECT ended_reason FROM staff_sessions WHERE token_hash = @H", new { H = Hashing.Sha256Hex(ValueOf(first.Cookie)) }));
    }

    [PgFact]
    public async Task Simultaneous_logins_of_a_manager_never_leave_more_than_two_open_sessions()
    {
        var (id, email, _) = await ManagerAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => LoginAsync(email)));

        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(2, await OpenSessionsAsync(id));
    }

    [PgFact]
    public async Task Admins_and_referees_have_a_safety_cap_of_ten_sessions()
    {
        var club = await ClubAsync();
        var (adminId, adminEmail) = await StaffAsync("admin");
        var (refereeId, refereeEmail) = await StaffAsync("referee", club);

        for (var i = 0; i < 12; i++)
        {
            await LoginOkAsync(adminEmail);
            await LoginOkAsync(refereeEmail);
        }

        Assert.Equal(10, await OpenSessionsAsync(adminId));
        Assert.Equal(10, await OpenSessionsAsync(refereeId));
    }

    // ---------- Prazos ----------

    [PgFact]
    public async Task Idle_and_absolute_limits_close_the_session_and_referees_get_a_longer_idle_time()
    {
        var club = await ClubAsync();
        var (_, managerEmail) = await StaffAsync("manager", club);
        var (_, refereeEmail) = await StaffAsync("referee", club);

        var idle = await LoginOkAsync(managerEmail);
        await AgeSessionAsync(idle.Cookie, "last_seen_at", "31 minutes");
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(idle.Cookie));
        Assert.Equal("idle", await ScalarAsync<string>("SELECT ended_reason FROM staff_sessions WHERE token_hash = @H", new { H = Hashing.Sha256Hex(ValueOf(idle.Cookie)) }));

        var absolute = await LoginOkAsync(managerEmail);
        await AgeSessionAsync(absolute.Cookie, "created_at", "13 hours");
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(absolute.Cookie));
        Assert.Equal("expired", await ScalarAsync<string>("SELECT ended_reason FROM staff_sessions WHERE token_hash = @H", new { H = Hashing.Sha256Hex(ValueOf(absolute.Cookie)) }));

        var referee = await LoginOkAsync(refereeEmail);
        await AgeSessionAsync(referee.Cookie, "last_seen_at", "31 minutes");
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(referee.Cookie));   // árbitro: 2 h
        await AgeSessionAsync(referee.Cookie, "last_seen_at", "121 minutes");
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(referee.Cookie));
    }

    [PgFact]
    public async Task A_disabled_account_loses_its_session_immediately_and_cannot_log_in()
    {
        var (id, email, _) = await ManagerAsync();
        var s = await LoginOkAsync(email);
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(s.Cookie));

        await SqlAsync("UPDATE staff_users SET status = 'disabled', disabled_at = now() WHERE id = @Id", new { Id = id });

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(s.Cookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email)).StatusCode);
    }

    [PgFact]
    public async Task A_suspended_club_blocks_its_referees_but_the_manager_still_gets_in()
    {
        var club = await ClubAsync();
        var (_, managerEmail) = await StaffAsync("manager", club);
        var (_, refereeEmail) = await StaffAsync("referee", club);
        var referee = await LoginOkAsync(refereeEmail);
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(referee.Cookie));

        await SqlAsync("UPDATE clubs SET status = 'suspended', suspended_at = now() WHERE id = @Id", new { Id = club });

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(referee.Cookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(refereeEmail)).StatusCode);

        var manager = await LoginAsync(managerEmail);
        Assert.Equal(HttpStatusCode.OK, manager.StatusCode);
        var body = await manager.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("suspended", body.GetProperty("account").GetProperty("club").GetProperty("status").GetString());

        // retomado o clube, o árbitro volta a entrar com a mesma sessão
        await SqlAsync("UPDATE clubs SET status = 'active', suspended_at = NULL WHERE id = @Id", new { Id = club });
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(referee.Cookie));
    }

    // ---------- Convites ----------

    private async Task<string> InvitationAsync(string email, string role, Guid? clubId, string status = "pending", int expiresInHours = 72)
    {
        var token = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        await SqlAsync(
            """
            INSERT INTO staff_invitations (id, token_hash, email, role, club_id, status, created_at, expires_at, revoked_at)
            VALUES (gen_random_uuid(), @Hash, @Email, @Role, @ClubId, @Status,
                    now() - interval '3 days', now() + make_interval(hours => @Hours),
                    CASE WHEN @Status = 'revoked' THEN now() END)
            """,
            new { Hash = Hashing.Sha256Hex(token), Email = email, Role = role, ClubId = clubId, Status = status, Hours = expiresInHours });
        return token;
    }

    private Task<HttpResponseMessage> AcceptAsync(string token, string name = "Nova Pessoa", string password = GoodPassword) =>
        NewClient().SendAsync(Post("/api/v1/staff/invitations/accept", new { token, displayName = name, password }));

    [PgFact]
    public async Task An_invitation_can_be_inspected_only_while_it_is_usable()
    {
        var club = await ClubAsync();
        var good = await InvitationAsync("convite1@teste.pt", "manager", club);
        var expired = await InvitationAsync("convite2@teste.pt", "manager", club, expiresInHours: -1);
        var revoked = await InvitationAsync("convite3@teste.pt", "manager", club, status: "revoked");

        var ok = await NewClient().SendAsync(Post("/api/v1/staff/invitations/inspect", new { token = good }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("convite1@teste.pt", body.GetProperty("email").GetString());
        Assert.Equal("manager", body.GetProperty("role").GetString());

        foreach (var bad in new[] { expired, revoked, "token-inventado", "" })
        {
            var res = await NewClient().SendAsync(Post("/api/v1/staff/invitations/inspect", new { token = bad }));
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("invalid_invitation", await CodeOfAsync(res));
        }
    }

    [PgFact]
    public async Task Accepting_an_invitation_creates_the_account_once_and_the_new_staff_can_log_in()
    {
        var club = await ClubAsync();
        var token = await InvitationAsync("novo.gestor@teste.pt", "manager", club);

        var accepted = await AcceptAsync(token);
        Assert.True(accepted.StatusCode == HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync());

        var again = await AcceptAsync(token);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invalid_invitation", await CodeOfAsync(again));

        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM staff_users WHERE email = 'novo.gestor@teste.pt' AND role = 'manager' AND club_id = @C", new { C = club }));
        Assert.StartsWith("pp1:$argon2id$", await ScalarAsync<string>("SELECT password_hash FROM staff_users WHERE email = 'novo.gestor@teste.pt'"));
        Assert.Equal("accepted", await ScalarAsync<string>("SELECT status FROM staff_invitations WHERE email = 'novo.gestor@teste.pt'"));

        var login = await LoginAsync("novo.gestor@teste.pt");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [PgFact]
    public async Task Staff_passwords_need_at_least_fourteen_characters_and_cannot_contain_the_email()
    {
        var club = await ClubAsync();
        var token = await InvitationAsync("pessoa.exemplo@teste.pt", "manager", club);

        var tooShort = await AcceptAsync(token, password: "abcdefghijklm");   // 13 caracteres
        var withEmail = await AcceptAsync(token, password: "pessoa.exemplo-segura-99");

        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Equal("validation_error", await CodeOfAsync(tooShort));
        Assert.Equal(HttpStatusCode.BadRequest, withEmail.StatusCode);
        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM staff_users WHERE email = 'pessoa.exemplo@teste.pt'"));

        // o convite continua pendente e aceita uma palavra-passe boa
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(token)).StatusCode);
    }

    [PgFact]
    public async Task Accepting_fails_cleanly_when_the_email_became_a_player_or_the_club_already_has_a_manager()
    {
        var club = await ClubAsync();
        var player = await Seed.UserAsync(_db.Source);
        await SqlAsync("UPDATE users SET email = 'ja.jogador@teste.pt' WHERE id = @Id", new { Id = player });
        var emailTaken = await InvitationAsync("ja.jogador@teste.pt", "referee", club);

        await StaffAsync("manager", club);
        var managerTaken = await InvitationAsync("outro.gestor@teste.pt", "manager", club);

        var a = await AcceptAsync(emailTaken);
        var b = await AcceptAsync(managerTaken);

        Assert.Equal(HttpStatusCode.Conflict, a.StatusCode);
        Assert.Equal("email_in_use", await CodeOfAsync(a));
        Assert.Equal(HttpStatusCode.Conflict, b.StatusCode);
        Assert.Equal("manager_exists", await CodeOfAsync(b));
        // nada foi gravado: os dois convites continuam pendentes
        Assert.Equal(2, await ScalarAsync<long>("SELECT count(*) FROM staff_invitations WHERE status = 'pending' AND email IN ('ja.jogador@teste.pt', 'outro.gestor@teste.pt')"));
    }

    [PgFact]
    public async Task Simultaneous_acceptances_of_the_same_invitation_create_a_single_account()
    {
        var club = await ClubAsync();
        var token = await InvitationAsync("corrida@teste.pt", "referee", club);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AcceptAsync(token)));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(4, results.Count(r => r.StatusCode == HttpStatusCode.BadRequest));
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM staff_users WHERE email = 'corrida@teste.pt'"));
    }

    // ---------- Todas as rotas do staff declaram a sua política ----------

    [PgFact]
    public void Every_staff_route_declares_its_policy_or_allows_anonymous_explicitly()
    {
        var endpoints = _factory!.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/staff", StringComparison.Ordinal) == true)
            .ToList();

        Assert.NotEmpty(endpoints);
        foreach (var e in endpoints)
        {
            var declared = e.Metadata.GetMetadata<IAllowAnonymous>() is not null ||
                           e.Metadata.GetMetadata<IAuthorizeData>() is not null;
            Assert.True(declared, $"A rota {e.RoutePattern.RawText} não declara política nem AllowAnonymous.");

            // E, se não é anónima, a política tem de ser uma das do staff (nunca a de jogadores nem uma sem nome).
            if (e.Metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                var known = new[] { "StaffSession", "StaffPending", "StaffAny", "StaffAdmin", "StaffManager", "StaffReferee" };
                Assert.True(e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy is not null && known.Contains(a.Policy)),
                    $"A rota {e.RoutePattern.RawText} não usa uma política do staff.");
            }
        }
    }
}
