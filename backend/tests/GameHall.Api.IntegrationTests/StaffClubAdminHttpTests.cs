using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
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
/// Fase 12b: clubes para o admin (criar + convidar o gestor, reenviar) e transferência da conta do gestor, pela API de verdade. Cada sessão é criada diretamente
/// na base de dados (já com MFA feito e, se pedido, com reautenticação recente).
/// </summary>
[Collection("Api")]
public class StaffClubAdminHttpTests : IAsyncLifetime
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

    private const string Password = "Correct-Horse-Battery-Staple-77";

    private object NewClubBody(string? name = null, string? manager = null) => new
    {
        name = name ?? "Clube " + Guid.NewGuid().ToString("N")[..8],
        contactEmail = "contacto@clube.pt",
        district = "Braga",
        municipality = "Guimarães",
        parish = "Azurém",
        managerEmail = manager ?? $"g{Guid.NewGuid():N}@teste.pt"
    };

    private Task<HttpResponseMessage> CreateClubAsync(Who who, object body) => SendAsync(HttpMethod.Post, "/api/v1/staff/clubs", who, body);

    private string TokenSentTo(string to, int index = 0)
    {
        var mail = _email.Sent.Where(m => m.To == to).ElementAt(index);
        var m = Regex.Match(mail.Body, @"token=([A-Za-z0-9_\-]+)");
        Assert.True(m.Success, "o email não tem a ligação com o token");
        return m.Groups[1].Value;
    }

    private Task<HttpResponseMessage> AcceptAsync(string token, string name = "Nome Novo") =>
        SendAsync(HttpMethod.Post, "/api/v1/staff/invitations/accept", null, new { token, displayName = name, password = Password });

    private Task<HttpResponseMessage> LoginAsync(string email, string password = Password) =>
        SendAsync(HttpMethod.Post, "/api/v1/staff/login", null, new { email, password });

    // ---------- Criar clube + convidar ----------

    [PgFact]
    public async Task Only_admins_manage_clubs()
    {
        var admin = await SessionAsync("admin");
        var manager = await SessionAsync("manager");

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/clubs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/staff/clubs", manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateClubAsync(manager, NewClubBody())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/v1/staff/clubs", admin)).StatusCode);
    }

    [PgFact]
    public async Task Creating_a_club_invites_the_manager_by_email_and_the_invitation_creates_the_account()
    {
        var admin = await SessionAsync("admin");
        var managerEmail = $"g{Guid.NewGuid():N}@teste.pt";

        var res = await CreateClubAsync(admin, NewClubBody("Clube dos Testes", managerEmail));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonOf(res);
        Assert.True(json.GetProperty("emailSent").GetBoolean());
        var club = json.GetProperty("club");
        var clubId = club.GetProperty("id").GetGuid();
        Assert.Equal("Clube dos Testes", club.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, club.GetProperty("manager").ValueKind);
        Assert.Equal(managerEmail, club.GetProperty("invitation").GetProperty("email").GetString());

        var mail = Assert.Single(_email.Sent, m => m.To == managerEmail);
        Assert.Contains("https://painel.teste/convite?token=", mail.Body);
        Assert.Equal(1, await AuditCountAsync("club.created", admin.Id));
        Assert.Equal(1, await AuditCountAsync("staff.invited", admin.Id));

        // o gestor aceita o convite: cria-se a conta, ligada ao clube
        var accept = await AcceptAsync(TokenSentTo(managerEmail), "Gestor Novo");
        Assert.Equal(HttpStatusCode.NoContent, accept.StatusCode);
        Assert.Equal(clubId, await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE email = @E AND role = 'manager'", new { E = managerEmail }));

        var list = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/clubs", admin));
        var item = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == clubId);
        Assert.Equal(managerEmail, item.GetProperty("manager").GetProperty("email").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("invitation").ValueKind);
    }

    [PgFact]
    public async Task Creating_a_club_only_accepts_districts_and_municipalities_from_the_official_list()
    {
        var admin = await SessionAsync("admin");
        var ok = new { name = "Clube Geo " + Guid.NewGuid().ToString("N")[..6], contactEmail = "c@clube.pt", district = "braga", municipality = "guimarães", parish = "Azurém", managerEmail = $"g{Guid.NewGuid():N}@teste.pt" };

        var badDistrict = await CreateClubAsync(admin, new { ok.name, ok.contactEmail, district = "Atlântida", ok.municipality, ok.parish, ok.managerEmail });
        Assert.Equal(HttpStatusCode.BadRequest, badDistrict.StatusCode);
        Assert.True((await JsonOf(badDistrict)).GetProperty("errors").TryGetProperty("district", out _));

        var wrongPair = await CreateClubAsync(admin, new { ok.name, ok.contactEmail, district = "Braga", municipality = "Matosinhos", ok.parish, ok.managerEmail });
        Assert.Equal(HttpStatusCode.BadRequest, wrongPair.StatusCode);
        Assert.True((await JsonOf(wrongPair)).GetProperty("errors").TryGetProperty("municipality", out _));

        // a grafia certa é gravada, mesmo que venha em minúsculas
        Assert.Equal(HttpStatusCode.Created, (await CreateClubAsync(admin, ok)).StatusCode);
        Assert.Equal("Braga", await ScalarAsync<string>("SELECT district FROM clubs WHERE name = @N", new { N = ok.name }));
        Assert.Equal("Guimarães", await ScalarAsync<string>("SELECT municipality FROM clubs WHERE name = @N", new { N = ok.name }));
    }

    [PgFact]
    public async Task Creating_a_club_validates_the_input_and_refuses_repeated_names_and_used_emails()
    {
        var admin = await SessionAsync("admin");

        var bad = await CreateClubAsync(admin, new { name = "x", contactEmail = "nao-e-email", managerEmail = "" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var errors = (await JsonOf(bad)).GetProperty("errors");
        foreach (var key in new[] { "name", "contactEmail", "managerEmail", "district", "municipality", "parish" })
        {
            Assert.True(errors.TryGetProperty(key, out _), $"falta o erro do campo {key}");
        }

        Assert.Equal(HttpStatusCode.Created, (await CreateClubAsync(admin, NewClubBody("Clube Repetido"))).StatusCode);
        var dup = await CreateClubAsync(admin, NewClubBody("  clube repetido "));
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal("club_name_taken", await CodeOf(dup));

        // email já usado (outra conta): recusa e não deixa o clube a meio
        var inUse = await CreateClubAsync(admin, NewClubBody("Clube Sem Gestor", admin.Email));
        Assert.Equal(HttpStatusCode.Conflict, inUse.StatusCode);
        Assert.Equal("email_in_use", await CodeOf(inUse));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM clubs WHERE name = 'Clube Sem Gestor'"));

        // convite por aceitar para o mesmo email
        var email = $"g{Guid.NewGuid():N}@teste.pt";
        Assert.Equal(HttpStatusCode.Created, (await CreateClubAsync(admin, NewClubBody(manager: email))).StatusCode);
        var pending = await CreateClubAsync(admin, NewClubBody(manager: email));
        Assert.Equal(HttpStatusCode.Conflict, pending.StatusCode);
        Assert.Equal("invitation_pending", await CodeOf(pending));
    }

    [PgFact]
    public async Task An_expired_invitation_does_not_block_the_email_forever()
    {
        var admin = await SessionAsync("admin");
        var email = $"g{Guid.NewGuid():N}@teste.pt";
        Assert.Equal(HttpStatusCode.Created, (await CreateClubAsync(admin, NewClubBody(manager: email))).StatusCode);
        await SqlAsync("UPDATE staff_invitations SET created_at = now() - interval '5 days', expires_at = now() - interval '2 days' WHERE email = @E", new { E = email });

        Assert.Equal(HttpStatusCode.Created, (await CreateClubAsync(admin, NewClubBody(manager: email))).StatusCode);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_invitations WHERE email = @E AND status = 'pending'", new { E = email }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_invitations WHERE email = @E AND status = 'revoked'", new { E = email }));
    }

    // ---------- Reenviar o convite ----------

    [PgFact]
    public async Task Resending_replaces_the_invitation_and_the_old_link_stops_working()
    {
        var admin = await SessionAsync("admin");
        var email = $"g{Guid.NewGuid():N}@teste.pt";
        var created = await JsonOf(await CreateClubAsync(admin, NewClubBody(manager: email)));
        var clubId = created.GetProperty("club").GetProperty("id").GetGuid();
        var oldToken = TokenSentTo(email);

        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{clubId}/resend-invitation", admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True((await JsonOf(res)).GetProperty("emailSent").GetBoolean());
        var newToken = TokenSentTo(email, 1);
        Assert.NotEqual(oldToken, newToken);

        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_invitations WHERE club_id = @C AND status = 'pending'", new { C = clubId }));
        Assert.False((await AcceptAsync(oldToken)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(newToken)).StatusCode);
        Assert.Equal(1, await AuditCountAsync("staff.invitation_resent", admin.Id));
    }

    [PgFact]
    public async Task Resending_can_fix_a_wrong_email_and_is_refused_when_the_club_already_has_a_manager()
    {
        var admin = await SessionAsync("admin");
        var wrong = $"g{Guid.NewGuid():N}@teste.pt";
        var right = $"g{Guid.NewGuid():N}@teste.pt";
        var clubId = (await JsonOf(await CreateClubAsync(admin, NewClubBody(manager: wrong)))).GetProperty("club").GetProperty("id").GetGuid();

        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{clubId}/resend-invitation", admin, new { managerEmail = right });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Single(_email.Sent, m => m.To == right);
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(TokenSentTo(right))).StatusCode);

        var again = await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{clubId}/resend-invitation", admin);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("club_has_manager", await CodeOf(again));

        var missing = await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{Guid.NewGuid()}/resend-invitation", admin);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    // ---------- Transferir a conta do gestor ----------

    private async Task<(Guid StaffId, string Email, Guid ClubId, Guid SessionId)> ManagerAsync()
    {
        var email = $"m{Guid.NewGuid():N}@teste.pt";
        var id = await UserAsync("manager", email);
        var clubId = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { Id = id });
        var sessionId = Guid.NewGuid();
        await SqlAsync(
            "INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, confirmed_at, created_at) VALUES (@M, @S, 'totp', 'x', now(), now())",
            new { M = Guid.NewGuid(), S = id });
        await SqlAsync(
            "INSERT INTO staff_sessions (id, staff_id, token_hash, state, created_at, last_seen_at, mfa_verified_at) VALUES (@Id, @S, @H, 'active', now(), now(), now())",
            new { Id = sessionId, S = id, H = Hashing.Sha256Hex(Guid.NewGuid().ToString("N")) });
        return (id, email, clubId, sessionId);
    }

    private Task<HttpResponseMessage> TransferRequestAsync(Who who, string managerEmail, string? newEmail) =>
        SendAsync(HttpMethod.Post, "/api/v1/staff/requests", who, new { kind = "manager_transfer", targetEmail = managerEmail, newEmail, reason = "O gestor saiu do clube" });

    [PgFact]
    public async Task A_transfer_needs_a_second_admin_and_hands_the_same_account_to_the_new_holder()
    {
        var requester = await SessionAsync("admin");
        var approver = await SessionAsync("admin");
        var manager = await ManagerAsync();
        var newEmail = $"novo{Guid.NewGuid():N}@teste.pt";

        var open = await TransferRequestAsync(requester, manager.Email, newEmail);
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
        var id = (await JsonOf(open)).GetProperty("id").GetGuid();
        // nada muda enquanto não for aprovado
        Assert.Equal(manager.Email, await ScalarAsync<string>("SELECT email FROM staff_users WHERE id = @Id", new { Id = manager.StaffId }));

        var approve = await DecideAsync(approver, id, "approve");
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        // mesma conta (mesmo id e clube), email novo, sem MFA nem sessões
        Assert.Equal(newEmail, await ScalarAsync<string>("SELECT email FROM staff_users WHERE id = @Id", new { Id = manager.StaffId }));
        Assert.Equal(manager.ClubId, await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { Id = manager.StaffId }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM staff_mfa_methods WHERE staff_id = @Id", new { Id = manager.StaffId }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM staff_recovery_codes WHERE staff_id = @Id", new { Id = manager.StaffId }));
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT ended_at FROM staff_sessions WHERE id = @Id", new { Id = manager.SessionId }));
        Assert.Equal(1, await AuditCountAsync("staff.manager_transferred", approver.Id));

        // o gestor anterior já não entra; o novo ainda não (falta aceitar o convite)
        Assert.False((await LoginAsync(manager.Email)).IsSuccessStatusCode);
        Assert.False((await LoginAsync(newEmail)).IsSuccessStatusCode);

        // o novo titular recebe o convite, aceita, e entra com o que escolheu
        var token = TokenSentTo(newEmail);
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(token, "Novo Gestor")).StatusCode);
        Assert.Equal("Novo Gestor", await ScalarAsync<string>("SELECT display_name FROM staff_users WHERE id = @Id", new { Id = manager.StaffId }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_users WHERE role = 'manager' AND club_id = @C", new { C = manager.ClubId }));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(newEmail)).StatusCode);

        // o link só serve uma vez
        Assert.False((await AcceptAsync(token)).IsSuccessStatusCode);
    }

    [PgFact]
    public async Task A_transfer_request_validates_the_new_email_and_the_target()
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");
        var manager = await ManagerAsync();

        var missing = await TransferRequestAsync(a, manager.Email, null);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.True((await JsonOf(missing)).GetProperty("errors").TryGetProperty("newEmail", out _));

        var used = await TransferRequestAsync(a, manager.Email, b.Email);
        Assert.Equal(HttpStatusCode.Conflict, used.StatusCode);
        Assert.Equal("email_in_use", await CodeOf(used));

        var same = await TransferRequestAsync(a, manager.Email, manager.Email);
        Assert.Equal("invalid_target", await CodeOf(same));

        var notManager = await TransferRequestAsync(a, b.Email, $"x{Guid.NewGuid():N}@teste.pt");
        Assert.Equal(HttpStatusCode.Conflict, notManager.StatusCode);
        Assert.Equal("invalid_target", await CodeOf(notManager));
    }

    [PgFact]
    public async Task An_expired_transfer_invitation_can_be_resent_for_the_same_account()
    {
        var requester = await SessionAsync("admin");
        var approver = await SessionAsync("admin");
        var manager = await ManagerAsync();
        var newEmail = $"novo{Guid.NewGuid():N}@teste.pt";
        var id = (await JsonOf(await TransferRequestAsync(requester, manager.Email, newEmail))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(approver, id, "approve")).StatusCode);
        var oldToken = TokenSentTo(newEmail);

        await SqlAsync("UPDATE staff_invitations SET created_at = now() - interval '5 days', expires_at = now() - interval '2 days' WHERE email = @E", new { E = newEmail });
        Assert.False((await AcceptAsync(oldToken)).IsSuccessStatusCode);

        var list = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/clubs", requester));
        var item = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == manager.ClubId);
        Assert.True(item.GetProperty("invitation").GetProperty("expired").GetBoolean());
        Assert.True(item.GetProperty("invitation").GetProperty("forTransfer").GetBoolean());

        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{manager.ClubId}/resend-invitation", requester);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await AcceptAsync(TokenSentTo(newEmail, 1), "Novo Gestor")).StatusCode);
        Assert.Equal(manager.StaffId, await ScalarAsync<Guid>("SELECT id FROM staff_users WHERE email = @E", new { E = newEmail }));
    }
}
