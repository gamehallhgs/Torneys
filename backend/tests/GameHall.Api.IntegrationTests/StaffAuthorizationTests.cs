using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Staff;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Fase 10d: políticas por papel, isolamento entre clubes, modo só de leitura do gestor de um clube suspenso e
/// auditoria append-only. As sessões «ativas» são criadas direto na base de dados (o MFA já tem os seus testes).
/// </summary>
[Collection("Api")]
public class StaffAuthorizationTests : IAsyncLifetime
{
    private const string PanelOrigin = "https://painel.teste";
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

    private async Task<Guid> ClubAsync(string status = "active")
    {
        var id = Guid.NewGuid();
        await SqlAsync(
            "INSERT INTO clubs (id, name, status, suspended_at) VALUES (@Id, @Name, @Status, CASE WHEN @Status = 'suspended' THEN now() END)",
            new { Id = id, Name = "Clube " + id.ToString("N"), Status = status });
        return id;
    }

    /// <summary>Cria a conta e uma sessão já no estado pedido; devolve o cookie e o token CSRF.</summary>
    private async Task<(string Cookie, string Csrf, Guid StaffId)> SessionAsync(string role, Guid? club, bool active = true)
    {
        var staffId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var token = Convert.ToHexString(Guid.NewGuid().ToByteArray()) + Convert.ToHexString(Guid.NewGuid().ToByteArray());
        await SqlAsync(
            "INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash) VALUES (@Id, @Role, @Club, @Email, 'Staff de teste', 'x')",
            new { Id = staffId, Role = role, Club = club, Email = $"s{staffId:N}@teste.pt" });
        await SqlAsync(
            """
            INSERT INTO staff_sessions (id, staff_id, token_hash, state, created_at, last_seen_at, mfa_verified_at)
            VALUES (@Id, @StaffId, @Hash, @State, now(), now(), CASE WHEN @Active THEN now() END)
            """,
            new { Id = sessionId, StaffId = staffId, Hash = Hashing.Sha256Hex(token), State = active ? "active" : "pending_mfa", Active = active });

        var csrf = _factory!.Services.GetRequiredService<StaffSessionService>().CsrfFor(sessionId);
        return ($"{CookieName}={token}", csrf, staffId);
    }

    private async Task<HttpStatusCode> GetAsync(string url, string? cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (cookie is not null)
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return (await _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }).SendAsync(req)).StatusCode;
    }

    private async Task<HttpResponseMessage> GetResponseAsync(string url, string cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Cookie", cookie);
        return await _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }).SendAsync(req);
    }

    // ---------- Políticas por papel (sem HTTP: só as regras) ----------

    [PgTheory]
    // papel, estado, política, deve passar?
    [InlineData("admin", "active", "StaffAdmin", true)]
    [InlineData("manager", "active", "StaffAdmin", false)]
    [InlineData("referee", "active", "StaffAdmin", false)]
    [InlineData("manager", "active", "StaffManager", true)]
    [InlineData("admin", "active", "StaffManager", false)]
    [InlineData("referee", "active", "StaffManager", false)]
    [InlineData("referee", "active", "StaffReferee", true)]
    [InlineData("manager", "active", "StaffReferee", false)]
    [InlineData("admin", "active", "StaffReferee", false)]
    [InlineData("admin", "active", "StaffAny", true)]
    [InlineData("manager", "active", "StaffAny", true)]
    [InlineData("referee", "active", "StaffAny", true)]
    // sem MFA feito nenhuma política de painel passa
    [InlineData("admin", "pending_mfa", "StaffAdmin", false)]
    [InlineData("manager", "pending_mfa", "StaffManager", false)]
    [InlineData("referee", "pending_mfa", "StaffReferee", false)]
    [InlineData("admin", "pending_mfa", "StaffAny", false)]
    [InlineData("admin", "pending_mfa", "StaffSession", true)]    // «qualquer estado»: só autenticado
    [InlineData("admin", "pending_mfa", "StaffPending", true)]
    [InlineData("admin", "active", "StaffPending", false)]
    // papel inventado
    [InlineData("superuser", "active", "StaffAny", false)]
    public async Task Policies_only_let_the_right_role_and_state_through(string role, string state, string policy, bool expected)
    {
        var auth = _factory!.Services.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(StaffSessionService.ClaimRole, role), new Claim(StaffSessionService.ClaimState, state)],
            StaffSessionService.Scheme));

        var result = await auth.AuthorizeAsync(user, null, policy);

        Assert.Equal(expected, result.Succeeded);
    }

    [Fact]
    public void A_player_jwt_style_principal_never_passes_a_staff_policy()
    {
        // um token de jogador tem «role» e «sub», nunca as claims do staff
        var player = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "Admin")], "Bearer"));

        Assert.Null(player.FindFirst(StaffSessionService.ClaimRole));
        Assert.Null(StaffScope.RoleOf(player));
        Assert.Null(StaffScope.Resolve(player, Guid.NewGuid()));
    }

    // ---------- Isolamento entre clubes ----------

    [Fact]
    public void The_club_always_comes_from_the_session_and_only_admins_choose_one()
    {
        var own = Guid.NewGuid();
        var other = Guid.NewGuid();
        ClaimsPrincipal P(string role, Guid? club) => new(new ClaimsIdentity(
            club is null
                ? [new Claim(StaffSessionService.ClaimRole, role)]
                : [new Claim(StaffSessionService.ClaimRole, role), new Claim(StaffSessionService.ClaimClubId, club.Value.ToString())],
            StaffSessionService.Scheme));

        Assert.Equal(own, StaffScope.Resolve(P("manager", own), null));
        Assert.Equal(own, StaffScope.Resolve(P("manager", own), own));
        Assert.Null(StaffScope.Resolve(P("manager", own), other));
        Assert.Equal(own, StaffScope.Resolve(P("referee", own), null));
        Assert.Null(StaffScope.Resolve(P("referee", own), other));
        Assert.Equal(other, StaffScope.Resolve(P("admin", null), other));
        Assert.Null(StaffScope.Resolve(P("admin", null), null));
        Assert.Null(StaffScope.Resolve(P("manager", null), other));   // gestor sem clube na sessão: nada
    }

    [PgFact]
    public async Task Club_endpoint_matrix_between_roles_and_clubs()
    {
        var a = await ClubAsync();
        var b = await ClubAsync();
        var admin = await SessionAsync("admin", null);
        var managerA = await SessionAsync("manager", a);
        var refereeA = await SessionAsync("referee", a);
        var pendingManager = await SessionAsync("manager", await ClubAsync(), active: false);   // (um gestor ativo por clube)

        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync($"/api/v1/staff/clubs/{a}", null));
        Assert.Equal(HttpStatusCode.Forbidden, await GetAsync($"/api/v1/staff/clubs/{a}", pendingManager.Cookie));

        Assert.Equal(HttpStatusCode.OK, await GetAsync($"/api/v1/staff/clubs/{a}", admin.Cookie));
        Assert.Equal(HttpStatusCode.OK, await GetAsync($"/api/v1/staff/clubs/{b}", admin.Cookie));
        Assert.Equal(HttpStatusCode.OK, await GetAsync($"/api/v1/staff/clubs/{a}", managerA.Cookie));
        Assert.Equal(HttpStatusCode.OK, await GetAsync($"/api/v1/staff/clubs/{a}", refereeA.Cookie));

        // outro clube: «não encontrado», igual a um clube que não existe
        var other = await GetResponseAsync($"/api/v1/staff/clubs/{b}", managerA.Cookie);
        var missing = await GetResponseAsync($"/api/v1/staff/clubs/{Guid.NewGuid()}", managerA.Cookie);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(
            (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString(),
            (await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync($"/api/v1/staff/clubs/{b}", refereeA.Cookie));
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync($"/api/v1/staff/clubs/{Guid.NewGuid()}", admin.Cookie));
    }

    [PgFact]
    public async Task A_suspended_club_manager_can_still_read_but_its_referees_are_blocked()
    {
        var club = await ClubAsync("suspended");
        var manager = await SessionAsync("manager", club);
        var referee = await SessionAsync("referee", club);

        var read = await GetResponseAsync($"/api/v1/staff/clubs/{club}", manager.Cookie);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("suspended", (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync($"/api/v1/staff/clubs/{club}", referee.Cookie));
    }

    // ---------- Modo só de leitura (guarda de escrita) ----------

    private async Task<object?> RunGuardAsync(string role, string clubStatus, bool allowedEndpoint, bool withValidCsrf = true)
    {
        var sessionId = Guid.NewGuid();
        var sessions = _factory!.Services.GetRequiredService<StaffSessionService>();
        var guard = ActivatorUtilities.CreateInstance<StaffRequestGuard>(_factory.Services);

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(StaffSessionService.ClaimSessionId, sessionId.ToString()),
                new Claim(StaffSessionService.ClaimRole, role),
                new Claim(StaffSessionService.ClaimClubStatus, clubStatus)
            ], StaffSessionService.Scheme))
        };
        http.Request.Method = "POST";
        http.Request.Headers.Origin = PanelOrigin;
        http.Request.Headers["X-CSRF-Token"] = withValidCsrf ? sessions.CsrfFor(sessionId) : "errado";
        http.SetEndpoint(new Endpoint(null,
            new EndpointMetadataCollection(allowedEndpoint ? new object[] { new AllowWhenClubSuspendedAttribute() } : []), "teste"));

        return await guard.InvokeAsync(new DefaultEndpointFilterInvocationContext(http), _ => ValueTask.FromResult<object?>("passou"));
    }

    [PgFact]
    public async Task Writes_by_a_manager_of_a_suspended_club_are_refused_except_on_allowed_endpoints()
    {
        Assert.NotEqual("passou", await RunGuardAsync("manager", "suspended", allowedEndpoint: false));
        Assert.Equal("passou", await RunGuardAsync("manager", "suspended", allowedEndpoint: true));   // ex.: abrir um pedido
        Assert.Equal("passou", await RunGuardAsync("manager", "active", allowedEndpoint: false));
        Assert.Equal("passou", await RunGuardAsync("admin", "", allowedEndpoint: false));
    }

    [PgFact]
    public async Task The_guard_still_demands_a_valid_csrf_token_before_anything_else()
    {
        Assert.NotEqual("passou", await RunGuardAsync("manager", "active", allowedEndpoint: true, withValidCsrf: false));
    }

    // ---------- Auditoria ----------

    [PgFact]
    public async Task The_audit_log_is_append_only_even_for_the_application_itself()
    {
        await SqlAsync("INSERT INTO staff_audit_log (at, actor_id, actor_role, action, target_type) VALUES (now(), NULL, 'system', 'teste', 'x')");

        var update = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync("UPDATE staff_audit_log SET reason = 'x'"));
        var delete = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync("DELETE FROM staff_audit_log"));
        var truncate = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync("TRUNCATE staff_audit_log"));

        Assert.Equal(PostgresErrorCodes.RestrictViolation, update.SqlState);
        Assert.Equal(PostgresErrorCodes.RestrictViolation, delete.SqlState);
        Assert.Equal(PostgresErrorCodes.RestrictViolation, truncate.SqlState);
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM staff_audit_log"));
    }

    [PgFact]
    public async Task Audit_entries_can_be_written_in_the_same_transaction_as_a_change_and_roll_back_with_it()
    {
        var audit = _factory!.Services.GetRequiredService<StaffAudit>();
        await using var conn = await _db.Source.OpenConnectionAsync();
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await audit.AppendAsync(conn, tx, StaffAudit.System(),
                new AuditEntry("teste.mudanca", "coisa", "1", Before: new { v = 1 }, After: new { v = 2 }, Reason: "porque sim"), CancellationToken.None);
            await tx.RollbackAsync();
        }

        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM staff_audit_log WHERE action = 'teste.mudanca'"));

        await using (var tx = await conn.BeginTransactionAsync())
        {
            await audit.AppendAsync(conn, tx, StaffAudit.System(),
                new AuditEntry("teste.mudanca", "coisa", "1", Before: new { v = 1 }, After: new { v = 2 }, Reason: "porque sim"), CancellationToken.None);
            await tx.CommitAsync();
        }

        Assert.Equal("porque sim", await ScalarAsync<string>("SELECT reason FROM staff_audit_log WHERE action = 'teste.mudanca'"));
        Assert.Equal(2, await ScalarAsync<int>("SELECT (after_data->>'v')::int FROM staff_audit_log WHERE action = 'teste.mudanca'"));
    }

    [PgFact]
    public async Task Only_admins_read_the_audit_and_it_can_be_filtered_by_club_and_paged()
    {
        var a = await ClubAsync();
        var b = await ClubAsync();
        var audit = _factory!.Services.GetRequiredService<StaffAudit>();
        foreach (var (club, n) in new[] { (a, 3), (b, 1) })
        {
            for (var i = 0; i < n; i++)
            {
                await audit.TryAppendAsync(StaffAudit.System(), new AuditEntry("teste.acao", "coisa", i.ToString(), ClubId: club), CancellationToken.None);
            }
        }

        var admin = await SessionAsync("admin", null);
        var manager = await SessionAsync("manager", a);
        var referee = await SessionAsync("referee", a);

        Assert.Equal(HttpStatusCode.Forbidden, await GetAsync("/api/v1/staff/audit", manager.Cookie));
        Assert.Equal(HttpStatusCode.Forbidden, await GetAsync("/api/v1/staff/audit", referee.Cookie));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync("/api/v1/staff/audit", null));

        var forA = await (await GetResponseAsync($"/api/v1/staff/audit?clubId={a}", admin.Cookie)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, forA.GetProperty("items").GetArrayLength());

        var page = await (await GetResponseAsync($"/api/v1/staff/audit?clubId={a}&limit=2", admin.Cookie)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        var next = page.GetProperty("next").GetInt64();
        var rest = await (await GetResponseAsync($"/api/v1/staff/audit?clubId={a}&limit=2&before={next}", admin.Cookie)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, rest.GetProperty("items").GetArrayLength());
    }

    [PgFact]
    public async Task Login_mfa_and_logout_leave_audit_entries_without_any_secret()
    {
        var club = await ClubAsync();
        var staffId = Guid.NewGuid();
        var email = $"s{staffId:N}@teste.pt";
        var hash = _factory!.Services.GetRequiredService<StaffPasswordHasher>().Hash("Correct-Horse-Battery-Staple-77");
        await SqlAsync("INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash) VALUES (@Id, 'manager', @Club, @Email, 'G', @Hash)",
            new { Id = staffId, Club = club, Email = email, Hash = hash });

        HttpRequestMessage Post(string url, object body, string? cookie = null, string? csrf = null)
        {
            var r = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            r.Headers.TryAddWithoutValidation("Origin", PanelOrigin);
            if (cookie is not null) r.Headers.TryAddWithoutValidation("Cookie", cookie);
            if (csrf is not null) r.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
            return r;
        }

        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var login = await client.SendAsync(Post("/api/v1/staff/login", new { email, password = "Correct-Horse-Battery-Staple-77" }));
        var csrf = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("csrfToken").GetString()!;
        var cookie = login.Headers.GetValues("Set-Cookie").First(v => v.StartsWith(CookieName + "=")).Split(';')[0];

        var enroll = await (await client.SendAsync(Post("/api/v1/staff/mfa/totp/enroll", new { }, cookie, csrf))).Content.ReadFromJsonAsync<JsonElement>();
        var secretText = enroll.GetProperty("secret").GetString()!;
        var secret = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var ch in secretText)
        {
            buffer = (buffer << 5) | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(ch);
            bits += 5;
            if (bits >= 8) { secret.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; }
        }

        var confirm = await client.SendAsync(Post("/api/v1/staff/mfa/totp/confirm",
            new { code = Totp.Code(secret.ToArray(), Totp.StepOf(DateTime.UtcNow)) }, cookie, csrf));
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var recovery = (await confirm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        cookie = confirm.Headers.GetValues("Set-Cookie").First(v => v.StartsWith(CookieName + "=")).Split(';')[0];
        await client.SendAsync(Post("/api/v1/staff/logout", new { }, cookie, csrf));

        var actions = (await ScalarAsync<string>("SELECT string_agg(action, ',' ORDER BY id) FROM staff_audit_log WHERE actor_id = @Id", new { Id = staffId })).Split(',');
        Assert.Equal(new[] { "staff.login", "staff.totp_enrolled", "staff.logout" }, actions);
        Assert.Equal(0, await ScalarAsync<long>(
            "SELECT count(*) FROM staff_audit_log WHERE actor_id = @Id AND club_id IS DISTINCT FROM @Club", new { Id = staffId, Club = club }));

        // nada de segredos nem códigos na auditoria
        var everything = await ScalarAsync<string>("SELECT string_agg(coalesce(before_data::text,'') || coalesce(after_data::text,'') || coalesce(reason,'') || coalesce(target_id,''), ' ') FROM staff_audit_log");
        Assert.DoesNotContain(secretText, everything);
        Assert.All(recovery, c => Assert.DoesNotContain(c, everything));
    }
}
