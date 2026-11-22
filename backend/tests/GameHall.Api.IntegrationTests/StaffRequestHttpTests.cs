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
/// Fase 12a: pedidos ao admin e aprovação por dois admins, pela API de verdade. Cada sessão é criada diretamente
/// na base de dados (já com MFA feito e, se pedido, com reautenticação recente).
/// </summary>
[Collection("Api")]
public class StaffRequestHttpTests : IAsyncLifetime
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

    private Task<HttpResponseMessage> CreateReqAsync(Who who, string kind, string targetEmail, string reason = "Perdeu o telemóvel") =>
        SendAsync(HttpMethod.Post, "/api/v1/staff/requests", who, new { kind, targetEmail, reason });

    private Task<HttpResponseMessage> DecideAsync(Who who, Guid id, string action, object? body = null) =>
        SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{id}/{action}", who, body);

    private static async Task<JsonElement> JsonOf(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string?> CodeOf(HttpResponseMessage res) => (await JsonOf(res)).GetProperty("code").GetString();

    private async Task<Guid> OpenAsync(Who requester, string kind, string targetEmail)
    {
        var res = await CreateReqAsync(requester, kind, targetEmail);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await JsonOf(res)).GetProperty("id").GetGuid();
    }

    private Task<string> StatusOfAsync(Guid id) => ScalarAsync<string>("SELECT status FROM staff_requests WHERE id = @Id", new { Id = id });

    private Task<int> AuditCountAsync(string action, Guid? actor = null) => ScalarAsync<int>(
        "SELECT count(*)::int FROM staff_audit_log WHERE action = @Action AND (@Actor::uuid IS NULL OR actor_id = @Actor)",
        new { Action = action, Actor = actor });

    /// <summary>Conta alvo (gestor) com MFA, códigos de recuperação e uma sessão aberta.</summary>
    private async Task<(Guid Id, string Email, Guid SessionId)> TargetWithMfaAsync()
    {
        var email = $"t{Guid.NewGuid():N}@teste.pt";
        var id = await UserAsync("manager", email);
        var sessionId = Guid.NewGuid();
        await SqlAsync(
            "INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, confirmed_at, created_at) VALUES (@M, @S, 'totp', 'x', now(), now())",
            new { M = Guid.NewGuid(), S = id });
        await SqlAsync(
            "INSERT INTO staff_recovery_codes (id, staff_id, code_hash, created_at) VALUES (@C, @S, @H, now())",
            new { C = Guid.NewGuid(), S = id, H = Guid.NewGuid().ToString("N") });
        await SqlAsync(
            "INSERT INTO staff_sessions (id, staff_id, token_hash, state, created_at, last_seen_at, mfa_verified_at) VALUES (@Id, @S, @H, 'active', now(), now(), now())",
            new { Id = sessionId, S = id, H = Hashing.Sha256Hex(Guid.NewGuid().ToString("N")) });
        return (id, email, sessionId);
    }

    // ---------- Acesso ----------

    [PgFact]
    public async Task Only_active_admins_can_use_the_requests_routes()
    {
        var admin = await SessionAsync("admin");
        var manager = await SessionAsync("manager");
        var pending = await SessionAsync("admin", active: false);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/requests", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/staff/requests", manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/staff/requests", pending)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/v1/staff/requests", admin)).StatusCode);

        var denied = await CreateReqAsync(manager, "mfa_reset", admin.Email);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    // ---------- Abrir ----------

    [PgFact]
    public async Task Opening_a_request_needs_two_active_admins_and_notifies_the_other_admins()
    {
        var alone = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();

        var refused = await CreateReqAsync(alone, "mfa_reset", target.Email);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("not_enough_admins", await CodeOf(refused));

        var other = await SessionAsync("admin");
        var res = await CreateReqAsync(alone, "mfa_reset", target.Email);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonOf(res);
        Assert.Equal("pending", json.GetProperty("status").GetString());
        Assert.Equal("mfa_reset", json.GetProperty("kind").GetString());
        Assert.Equal(alone.Id, json.GetProperty("requestedBy").GetGuid());

        // expira daqui a ~24 h
        var hours = (json.GetProperty("expiresAt").GetDateTime() - json.GetProperty("createdAt").GetDateTime()).TotalHours;
        Assert.InRange(hours, 23.9, 24.1);

        Assert.Contains(_email.Sent, m => m.To == other.Email);
        Assert.DoesNotContain(_email.Sent, m => m.To == alone.Email);
        Assert.Equal(1, await AuditCountAsync("staff.request_created", alone.Id));
    }

    [PgFact]
    public async Task Opening_a_request_validates_its_input_and_target()
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();

        var bad = await CreateReqAsync(a, "coisa_estranha", target.Email, reason: "   ");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var errors = (await JsonOf(bad)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("kind", out _));
        Assert.True(errors.TryGetProperty("reason", out _));

        var missing = await CreateReqAsync(a, "mfa_reset", "ninguem@teste.pt");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("target_not_found", await CodeOf(missing));

        var self = await CreateReqAsync(a, "mfa_reset", a.Email);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("invalid_target", await CodeOf(self));

        var notAdmin = await CreateReqAsync(a, "admin_disable", target.Email);
        Assert.Equal(HttpStatusCode.Conflict, notAdmin.StatusCode);
        Assert.Equal("invalid_target", await CodeOf(notAdmin));

        _ = b;
    }

    [PgFact]
    public async Task A_second_open_request_of_the_same_kind_for_the_same_account_is_refused()
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();

        await OpenAsync(a, "mfa_reset", target.Email);
        var dup = await CreateReqAsync(b, "mfa_reset", target.Email);
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal("request_already_open", await CodeOf(dup));
    }

    // ---------- Aprovar ----------

    [PgFact]
    public async Task Another_admin_with_a_fresh_reauth_approves_and_the_mfa_of_the_target_is_reset()
    {
        var requester = await SessionAsync("admin");
        var approver = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();
        var id = await OpenAsync(requester, "mfa_reset", target.Email);

        var res = await DecideAsync(approver, id, "approve");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await JsonOf(res);
        Assert.Equal("executed", json.GetProperty("status").GetString());
        Assert.Equal(approver.Id, json.GetProperty("decidedBy").GetGuid());

        Assert.Equal("executed", await StatusOfAsync(id));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM staff_mfa_methods WHERE staff_id = @Id", new { Id = target.Id }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM staff_recovery_codes WHERE staff_id = @Id", new { Id = target.Id }));
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT ended_at FROM staff_sessions WHERE id = @Id", new { Id = target.SessionId }));

        // auditoria: a ação é do aprovador; o pedido ficou registado por quem o abriu
        Assert.Equal(1, await AuditCountAsync("staff.mfa_reset", approver.Id));
        Assert.Equal(1, await AuditCountAsync("staff.request_approved", approver.Id));
        Assert.Equal(1, await AuditCountAsync("staff.request_created", requester.Id));

        // já decidido: não se aprova outra vez
        var again = await DecideAsync(approver, id, "approve");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("request_not_pending", await CodeOf(again));
    }

    [PgFact]
    public async Task Approval_without_a_fresh_reauth_is_refused_and_the_request_stays_open()
    {
        var requester = await SessionAsync("admin");
        var approver = await SessionAsync("admin", reauth: false);
        var target = await TargetWithMfaAsync();
        var id = await OpenAsync(requester, "mfa_reset", target.Email);

        var res = await DecideAsync(approver, id, "approve");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("reauth_required", await CodeOf(res));
        Assert.Equal("pending", await StatusOfAsync(id));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_mfa_methods WHERE staff_id = @Id", new { Id = target.Id }));

        // a reautenticação velha (fora da janela) também não vale
        await SqlAsync("UPDATE staff_sessions SET reauth_at = now() - interval '1 hour' WHERE staff_id = @Id", new { Id = approver.Id });
        Assert.Equal("reauth_required", await CodeOf(await DecideAsync(approver, id, "approve")));
    }

    [PgFact]
    public async Task The_requester_cannot_approve_or_reject_their_own_request_but_can_cancel_it()
    {
        var requester = await SessionAsync("admin");
        var other = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();
        var id = await OpenAsync(requester, "mfa_reset", target.Email);

        var approve = await DecideAsync(requester, id, "approve");
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        Assert.Equal("cannot_decide_own_request", await CodeOf(approve));
        var reject = await DecideAsync(requester, id, "reject", new { note = "x" });
        Assert.Equal("cannot_decide_own_request", await CodeOf(reject));
        Assert.Equal("pending", await StatusOfAsync(id));

        // só o autor cancela
        var otherCancel = await DecideAsync(other, id, "cancel");
        Assert.Equal(HttpStatusCode.Forbidden, otherCancel.StatusCode);
        Assert.Equal("only_requester_cancels", await CodeOf(otherCancel));

        var cancel = await DecideAsync(requester, id, "cancel");
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal("cancelled", await StatusOfAsync(id));
        Assert.Equal(1, await AuditCountAsync("staff.request_cancelled", requester.Id));
    }

    [PgFact]
    public async Task Rejecting_records_the_note_and_changes_nothing_on_the_target()
    {
        var requester = await SessionAsync("admin");
        var other = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();
        var id = await OpenAsync(requester, "mfa_reset", target.Email);

        var res = await DecideAsync(other, id, "reject", new { note = "Não confirmei com o titular." });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await JsonOf(res);
        Assert.Equal("rejected", json.GetProperty("status").GetString());
        Assert.Equal("Não confirmei com o titular.", json.GetProperty("decisionNote").GetString());
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_mfa_methods WHERE staff_id = @Id", new { Id = target.Id }));
        Assert.Equal(1, await AuditCountAsync("staff.request_rejected", other.Id));
    }

    [PgFact]
    public async Task An_expired_request_cannot_be_approved_and_is_closed_as_expired()
    {
        var requester = await SessionAsync("admin");
        var approver = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();
        var id = await OpenAsync(requester, "mfa_reset", target.Email);
        await SqlAsync(
            "UPDATE staff_requests SET created_at = now() - interval '48 hours', expires_at = now() - interval '24 hours' WHERE id = @Id", new { Id = id });

        var res = await DecideAsync(approver, id, "approve");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("request_expired", await CodeOf(res));
        Assert.Equal("expired", await StatusOfAsync(id));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_mfa_methods WHERE staff_id = @Id", new { Id = target.Id }));
        Assert.Equal(1, await AuditCountAsync("staff.request_expired"));
    }

    [PgFact]
    public async Task Listing_expires_due_requests_and_filters_by_status()
    {
        var requester = await SessionAsync("admin");
        var other = await SessionAsync("admin");
        var t1 = await TargetWithMfaAsync();
        var t2 = await TargetWithMfaAsync();
        var old = await OpenAsync(requester, "mfa_reset", t1.Email);
        var fresh = await OpenAsync(requester, "mfa_reset", t2.Email);
        await SqlAsync("UPDATE staff_requests SET created_at = now() - interval '2 days', expires_at = now() - interval '1 day' WHERE id = @Id", new { Id = old });

        var pending = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/requests?status=pending", other));
        var ids = pending.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(fresh, ids);
        Assert.DoesNotContain(old, ids);

        var expired = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/requests?status=expired", other));
        Assert.Contains(old, expired.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));

        var bad = await SendAsync(HttpMethod.Get, "/api/v1/staff/requests?status=banana", other);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var one = await SendAsync(HttpMethod.Get, $"/api/v1/staff/requests/{fresh}", other);
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        var missing = await SendAsync(HttpMethod.Get, $"/api/v1/staff/requests/{Guid.NewGuid()}", other);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [PgFact]
    public async Task If_the_requester_is_no_longer_an_active_admin_the_approval_cancels_the_request()
    {
        var requester = await SessionAsync("admin");
        var approver = await SessionAsync("admin");
        var target = await TargetWithMfaAsync();
        var id = await OpenAsync(requester, "mfa_reset", target.Email);
        await SqlAsync("UPDATE staff_users SET status = 'disabled', disabled_at = now() WHERE id = @Id", new { Id = requester.Id });

        var res = await DecideAsync(approver, id, "approve");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("request_no_longer_valid", await CodeOf(res));
        Assert.Equal("cancelled", await StatusOfAsync(id));
        Assert.NotNull(await ScalarAsync<string?>("SELECT failure_code FROM staff_requests WHERE id = @Id", new { Id = id }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_mfa_methods WHERE staff_id = @Id", new { Id = target.Id }));
        Assert.Equal(1, await AuditCountAsync("staff.request_invalidated"));
    }

    // ---------- Desativar outro admin ----------

    [PgFact]
    public async Task Disabling_another_admin_works_with_the_approval_of_a_second_admin_and_ends_their_sessions()
    {
        var requester = await SessionAsync("admin");
        var approver = await SessionAsync("admin");
        var leaving = await SessionAsync("admin");
        var id = await OpenAsync(requester, "admin_disable", leaving.Email);

        var res = await DecideAsync(approver, id, "approve");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("disabled", await ScalarAsync<string>("SELECT status FROM staff_users WHERE id = @Id", new { Id = leaving.Id }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM staff_sessions WHERE staff_id = @Id AND ended_at IS NULL", new { Id = leaving.Id }));
        Assert.Equal(1, await AuditCountAsync("staff.disabled", approver.Id));

        // a conta desativada já não entra
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/requests", leaving)).StatusCode);
    }
}
