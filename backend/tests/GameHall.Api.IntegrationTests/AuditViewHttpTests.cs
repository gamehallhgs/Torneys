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
/// Fase 12d-1: vista da auditoria (filtros, paginação, CSV) pela API de verdade. Cada sessão é criada diretamente
/// na base de dados (já com MFA feito e, se pedido, com reautenticação recente).
/// </summary>
[Collection("Api")]
public class AuditViewHttpTests : IAsyncLifetime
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

    private static async Task<JsonElement> JsonOf(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private Task AddAsync(Guid? actor, string action, string targetType, string? targetId, string? reason = null, DateTime? at = null) =>
        SqlAsync(
            """
            INSERT INTO staff_audit_log (at, actor_id, actor_role, action, target_type, target_id, reason, before_data, after_data)
            VALUES (@At, @Actor, CASE WHEN @Actor::uuid IS NULL THEN 'system' ELSE 'admin' END, @Action, @TT, @TId, @Reason,
                    '{"a":1}'::jsonb, '{"a":2}'::jsonb)
            """,
            new { At = at ?? DateTime.UtcNow, Actor = actor, Action = action, TT = targetType, TId = targetId, Reason = reason });

    private static async Task<List<JsonElement>> ItemsAsync(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await JsonOf(res)).GetProperty("items").EnumerateArray().ToList();
    }

    [PgFact]
    public async Task Filters_are_cumulative_and_newest_comes_first()
    {
        var admin = await SessionAsync("admin");
        await AddAsync(null, "club.suspended", "club", "c1", "um");
        await AddAsync(admin.Id, "tournament.suspended", "tournament", "t1", "dois");
        await AddAsync(admin.Id, "tournament.cancelled", "tournament", "t1", "tres");
        await AddAsync(admin.Id, "tournament.cancelled", "tournament", "t2", "quatro");

        var all = await ItemsAsync(await SendAsync(HttpMethod.Get, "/api/v1/staff/audit", admin));
        Assert.True(all.Count >= 4);
        Assert.Equal("quatro", all[0].GetProperty("reason").GetString());

        var byAction = await ItemsAsync(await SendAsync(HttpMethod.Get, "/api/v1/staff/audit?action=tournament.cancelled", admin));
        Assert.Equal(2, byAction.Count);

        var cumulative = await ItemsAsync(await SendAsync(HttpMethod.Get,
            "/api/v1/staff/audit?action=tournament.cancelled&targetType=tournament&targetId=t1", admin));
        Assert.Single(cumulative);
        Assert.Equal("tres", cumulative[0].GetProperty("reason").GetString());
        Assert.Equal(2, cumulative[0].GetProperty("after").GetProperty("a").GetInt32());

        var systemOnly = await ItemsAsync(await SendAsync(HttpMethod.Get, "/api/v1/staff/audit?targetType=club&targetId=c1", admin));
        Assert.Single(systemOnly);
        Assert.Equal("system", systemOnly[0].GetProperty("actorRole").GetString());
    }

    [PgFact]
    public async Task Actor_search_matches_part_of_the_email_and_escapes_wildcards()
    {
        var admin = await SessionAsync("admin");
        await AddAsync(admin.Id, "x.one", "thing", "1");
        var part = admin.Email[..Math.Min(6, admin.Email.Length)].ToUpperInvariant();

        var found = await ItemsAsync(await SendAsync(HttpMethod.Get, $"/api/v1/staff/audit?actor={Uri.EscapeDataString(part)}", admin));
        Assert.Contains(found, i => i.GetProperty("action").GetString() == "x.one");

        var wildcard = await ItemsAsync(await SendAsync(HttpMethod.Get, "/api/v1/staff/audit?actor=%25", admin));
        Assert.Empty(wildcard);
    }

    [PgFact]
    public async Task Dates_filter_and_pagination_with_next_cursor()
    {
        var admin = await SessionAsync("admin");
        var now = DateTime.UtcNow;
        await AddAsync(null, "old.one", "thing", "d", at: now.AddDays(-10));
        for (var i = 0; i < 3; i++)
        {
            await AddAsync(null, "page.test", "thing", "p", at: now.AddMinutes(-i));
        }

        var from = Uri.EscapeDataString(now.AddDays(-1).ToString("O"));
        var recent = await ItemsAsync(await SendAsync(HttpMethod.Get, $"/api/v1/staff/audit?targetId=d&from={from}", admin));
        Assert.Empty(recent);

        var first = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/audit?targetId=p&limit=2", admin));
        Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        var cursor = first.GetProperty("nextBefore").GetInt64();

        var second = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/audit?targetId=p&limit=2&beforeId={cursor}", admin));
        Assert.Equal(1, second.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextBefore").ValueKind);
    }

    [PgFact]
    public async Task Csv_export_is_safe_for_spreadsheets_and_is_itself_audited()
    {
        var admin = await SessionAsync("admin");
        await AddAsync(null, "csv.test", "thing", "csv1", "=HYPERLINK(\"http://x\")");

        var res = await SendAsync(HttpMethod.Get, "/api/v1/staff/audit/export?targetId=csv1", admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/csv", res.Content.Headers.ContentType?.MediaType);
        var text = await res.Content.ReadAsStringAsync();
        Assert.Contains("id,data_utc,autor,papel,clube,acao", text);
        Assert.Contains("csv.test", text);
        Assert.Contains("\"'=HYPERLINK(", text);   // prefixo contra injeção de fórmulas
        Assert.DoesNotContain("\"=HYPERLINK", text);

        await using var c = await _db.Source.OpenConnectionAsync();
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'audit.exported'"));
    }

    [PgFact]
    public async Task Lists_the_known_actions_and_only_admins_can_read()
    {
        var admin = await SessionAsync("admin");
        await AddAsync(null, "known.action", "thing", "k");
        var actions = await ItemsAsync(await SendAsync(HttpMethod.Get, "/api/v1/staff/audit/actions", admin));
        Assert.Contains(actions, a => a.GetString() == "known.action");

        var manager = await SessionAsync("manager");
        foreach (var path in new[] { "/api/v1/staff/audit", "/api/v1/staff/audit/actions", "/api/v1/staff/audit/export" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, path, manager)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, path, null)).StatusCode);
        }
    }

    [Fact]
    public void Csv_cells_are_quoted_and_formulas_neutralised()
    {
        Assert.Equal("\"a\"\"b\"", AuditCsv.Cell("a\"b"));
        Assert.Equal("\"'=1+1\"", AuditCsv.Cell("=1+1"));
        Assert.Equal("\"'-5\"", AuditCsv.Cell("-5"));
        Assert.Equal("\"\"", AuditCsv.Cell(null));
    }
}
