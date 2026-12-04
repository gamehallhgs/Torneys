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
/// Fase 12d-2: definições críticas da plataforma, alteradas por pedido de dois admins, pela API de verdade. Cada sessão é criada diretamente
/// na base de dados (já com MFA feito e, se pedido, com reautenticação recente).
/// </summary>
[Collection("Api")]
public class PlatformSettingsHttpTests : IAsyncLifetime
{
    private const string PanelOrigin = "https://painel.teste";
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

    private sealed record Who(string Cookie, string Csrf, Guid Id, string Email);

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

    private async Task<Guid> UserAsync(string role, string email, string status = "active")
    {
        var id = Guid.NewGuid();
        Guid? club = null;
        if (role != "admin")
        {
            club = Guid.NewGuid();
            await SqlAsync("INSERT INTO clubs (id, name) VALUES (@Id, @Name)", new { Id = club, Name = "Clube " + club.Value.ToString("N") });
        }

        await SqlAsync(
            """
            INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash, status, disabled_at)
            VALUES (@Id, @Role, @Club, @Email, 'Staff de teste', 'x', @Status, CASE WHEN @Status = 'disabled' THEN now() END)
            """,
            new { Id = id, Role = role, Club = club, Email = email, Status = status });
        return id;
    }

    /// <summary>Conta + sessão. <paramref name="reauth"/>: a sessão acabou de reautenticar?</summary>
    private async Task<Who> SessionAsync(string role, bool reauth = true, bool active = true)
    {
        var email = $"s{Guid.NewGuid():N}@teste.pt";
        var staffId = await UserAsync(role, email);
        var sessionId = Guid.NewGuid();
        var token = Convert.ToHexString(Guid.NewGuid().ToByteArray()) + Convert.ToHexString(Guid.NewGuid().ToByteArray());
        await SqlAsync(
            """
            INSERT INTO staff_sessions (id, staff_id, token_hash, state, created_at, last_seen_at, mfa_verified_at, reauth_at)
            VALUES (@Id, @StaffId, @Hash, @State, now(), now(), CASE WHEN @Active THEN now() END, CASE WHEN @Reauth THEN now() END)
            """,
            new { Id = sessionId, StaffId = staffId, Hash = Hashing.Sha256Hex(token), State = active ? "active" : "pending_mfa", Active = active, Reauth = reauth && active });

        var csrf = _factory!.Services.GetRequiredService<StaffSessionService>().CsrfFor(sessionId);
        return new Who($"{CookieName}={token}", csrf, staffId, email);
    }

    private HttpClient NewClient() => _factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Who? who, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (method != HttpMethod.Get)
        {
            req.Content = JsonContent.Create(body ?? new { });
            req.Headers.TryAddWithoutValidation("Origin", PanelOrigin);
        }

        if (who is not null)
        {
            req.Headers.TryAddWithoutValidation("Cookie", who.Cookie);
            if (method != HttpMethod.Get)
            {
                req.Headers.TryAddWithoutValidation("X-CSRF-Token", who.Csrf);
            }
        }

        return await NewClient().SendAsync(req);
    }

    private Task<HttpResponseMessage> OpenAsync(Who who, object settings, string reason = "Motivo de teste") =>
        SendAsync(HttpMethod.Post, "/api/v1/staff/requests", who, new { kind = "settings_change", reason, settings });

    private Task<HttpResponseMessage> DecideAsync(Who who, Guid id, string action) =>
        SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{id}/{action}", who);

    private static async Task<JsonElement> JsonOf(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private Task<string> SettingAsync(string key) => ScalarAsync<string>("SELECT value FROM platform_settings WHERE key = @Key", new { Key = key });

    [PgFact]
    public async Task Defaults_are_read_by_admins_only()
    {
        var admin = await SessionAsync("admin");
        var manager = await SessionAsync("manager");

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/staff/settings", manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/settings", null)).StatusCode);

        var json = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/settings", admin));
        Assert.Equal(48, json.GetProperty("correctionWindowManagerHours").GetInt32());
        Assert.Equal(15, json.GetProperty("defaultCommissionPercent").GetInt32());
        Assert.Equal(10, json.GetProperty("lockedFields").GetArrayLength());
        Assert.Equal(3, json.GetProperty("maxTournamentsPerClub").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("pendingRequestId").ValueKind);
    }

    [PgFact]
    public async Task Nothing_changes_until_a_second_admin_approves_and_then_everything_changes_and_is_audited()
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");

        var res = await OpenAsync(a, new { lockedFields = new[] { "price", "format" }, correctionWindowManagerHours = 24, defaultCommissionPercent = 12 });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var created = await JsonOf(res);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(24, created.GetProperty("settings").GetProperty("correctionWindowManagerHours").GetInt32());
        Assert.Equal("48", await SettingAsync("correction_window_manager_hours"));

        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(a, id, "approve")).StatusCode);

        var ok = await DecideAsync(b, id, "approve");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("24", await SettingAsync("correction_window_manager_hours"));
        Assert.Equal("12", await SettingAsync("default_commission_percent"));
        Assert.Equal("price,format", await SettingAsync("locked_fields"));

        var json = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/settings", a));
        Assert.Equal(2, json.GetProperty("lockedFields").GetArrayLength());
        Assert.Equal(12, json.GetProperty("defaultCommissionPercent").GetInt32());

        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'settings.changed'"));
        Assert.Equal(48, await ScalarAsync<int>("SELECT (before_data->>'correctionWindowManagerHours')::int FROM staff_audit_log WHERE action = 'settings.changed'"));
        Assert.Equal(24, await ScalarAsync<int>("SELECT (after_data->>'correctionWindowManagerHours')::int FROM staff_audit_log WHERE action = 'settings.changed'"));
    }

    [PgFact]
    public async Task Only_the_asked_changes_apply_and_the_rest_stays()
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");

        var id = (await JsonOf(await OpenAsync(a, new { defaultCommissionPercent = 18 }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(b, id, "approve")).StatusCode);

        Assert.Equal("18", await SettingAsync("default_commission_percent"));
        Assert.Equal("48", await SettingAsync("correction_window_manager_hours"));
        Assert.Equal(10, (await SettingAsync("locked_fields")).Split(',').Length);
    }

    [PgFact]
    public async Task Invalid_empty_or_unchanged_requests_are_refused()
    {
        var a = await SessionAsync("admin");
        await SessionAsync("admin");

        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { defaultCommissionPercent = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { defaultCommissionPercent = 101 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { correctionWindowManagerHours = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { correctionWindowManagerHours = 169 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { lockedFields = new[] { "inventado" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { defaultCommissionPercent = 15 }, reason: "")).StatusCode);

        var same = await OpenAsync(a, new { defaultCommissionPercent = 15, correctionWindowManagerHours = 48 });
        Assert.Equal(HttpStatusCode.Conflict, same.StatusCode);
        Assert.Equal("invalid_target", (await JsonOf(same)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task The_default_commission_can_be_any_percentage_from_0_to_100()
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");

        foreach (var pct in new[] { 0, 100 })
        {
            var id = (await JsonOf(await OpenAsync(a, new { defaultCommissionPercent = pct }))).GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await DecideAsync(b, id, "approve")).StatusCode);
            Assert.Equal(pct.ToString(), await SettingAsync("default_commission_percent"));
        }
    }

    [PgFact]
    public async Task Only_one_settings_request_can_be_open_and_the_page_shows_it()
    {
        var a = await SessionAsync("admin");
        await SessionAsync("admin");

        var first = await OpenAsync(a, new { defaultCommissionPercent = 11 });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var id = (await JsonOf(first)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Conflict, (await OpenAsync(a, new { defaultCommissionPercent = 12 })).StatusCode);

        var json = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/settings", a));
        Assert.Equal(id, json.GetProperty("pendingRequestId").GetGuid());
    }

    [PgFact]
    public async Task A_locked_fields_list_can_be_emptied_and_approval_needs_recent_reauth()
    {
        var a = await SessionAsync("admin");
        var stale = await SessionAsync("admin", reauth: false);

        var id = (await JsonOf(await OpenAsync(a, new { lockedFields = Array.Empty<string>() }))).GetProperty("id").GetGuid();
        var denied = await DecideAsync(stale, id, "approve");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("reauth_required", (await JsonOf(denied)).GetProperty("code").GetString());

        var b = await SessionAsync("admin");
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(b, id, "approve")).StatusCode);
        Assert.Equal("", await SettingAsync("locked_fields"));
    }

    [PgFact]
    public async Task The_tournament_limit_per_club_is_changed_by_two_admins_within_its_range()
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { maxTournamentsPerClub = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await OpenAsync(a, new { maxTournamentsPerClub = 51 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await OpenAsync(a, new { maxTournamentsPerClub = 3 })).StatusCode); // já em vigor

        var id = (await JsonOf(await OpenAsync(a, new { maxTournamentsPerClub = 6 }))).GetProperty("id").GetGuid();
        Assert.Equal("3", await SettingAsync("max_tournaments_per_club"));
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await DecideAsync(b, id, "approve")).StatusCode);
            Assert.Equal("6", await SettingAsync("max_tournaments_per_club"));
            Assert.Equal(6, (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/settings", a))).GetProperty("maxTournamentsPerClub").GetInt32());
        }
        finally
        {
            await SqlAsync("UPDATE platform_settings SET value = '3' WHERE key = 'max_tournaments_per_club'");
        }
    }
}
