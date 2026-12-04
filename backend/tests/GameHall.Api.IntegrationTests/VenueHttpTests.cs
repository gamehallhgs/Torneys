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
/// Fase 13a-2: locais de jogo do clube (gestor escreve, admin lê), pela API de verdade. Cada sessão é criada diretamente
/// na base de dados (já com MFA feito e, se pedido, com reautenticação recente).
/// </summary>
[Collection("Api")]
public class VenueHttpTests : IAsyncLifetime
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

    private static object Venue(string name = "Pavilhão Norte", string district = "Porto", string municipality = "Porto", object? coords = null) =>
        new { name, address = "Rua do Desporto 12", district, municipality, latitude = 41.15m, longitude = -8.61m };

    private async Task<Guid> CreateVenueAsync(Who who, string name = "Pavilhão Norte")
    {
        var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", who, Venue(name));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await JsonOf(res)).GetProperty("id").GetGuid();
    }

    private Task<int> AuditCountAsync(string action) =>
        ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = @Action", new { Action = action });

    [PgFact]
    public async Task A_manager_creates_edits_archives_and_restores_venues_of_his_club_with_audit()
    {
        var m = await SessionAsync("manager");
        var id = await CreateVenueAsync(m);

        var list = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", m));
        var item = list.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("Pavilhão Norte", item.GetProperty("name").GetString());
        Assert.False(item.GetProperty("archived").GetBoolean());
        Assert.Equal(41.15m, item.GetProperty("latitude").GetDecimal());

        var put = await SendAsync(HttpMethod.Put, $"/api/v1/staff/venues/{id}", m,
            new { name = "Pavilhão Sul", address = "Av. Nova 1", district = "Braga", municipality = "Braga" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var edited = await JsonOf(put);
        Assert.Equal("Pavilhão Sul", edited.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, edited.GetProperty("latitude").ValueKind);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/archive", m)).StatusCode);
        var active = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", m));
        Assert.Equal(0, active.GetProperty("items").GetArrayLength());
        var all = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/venues?includeArchived=true", m));
        Assert.True(all.GetProperty("items")[0].GetProperty("archived").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore", m)).StatusCode);
        Assert.Equal(1, (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", m))).GetProperty("items").GetArrayLength());

        Assert.Equal(1, await AuditCountAsync("venue.created"));
        Assert.Equal(1, await AuditCountAsync("venue.updated"));
        Assert.Equal(1, await AuditCountAsync("venue.archived"));
        Assert.Equal(1, await AuditCountAsync("venue.restored"));
    }

    [PgFact]
    public async Task Staff_can_read_the_districts_list_with_their_session()
    {
        var m = await SessionAsync("manager");
        var res = await SendAsync(HttpMethod.Get, "/api/v1/staff/geo/districts", m);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var list = await JsonOf(res);
        Assert.Equal(18, list.GetArrayLength());
        Assert.True(list[0].GetProperty("municipalities").GetArrayLength() > 0);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/geo/districts", null)).StatusCode);
    }

    [PgFact]
    public async Task Venue_data_is_validated_and_names_are_unique_per_club()
    {
        var m = await SessionAsync("manager");
        await CreateVenueAsync(m, "Pavilhão Norte");

        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", m, Venue("pavilhão norte"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", m, Venue(name: "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", m, Venue(district: "Inventado"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", m, Venue(district: "Braga", municipality: "Porto"))).StatusCode);
        var onlyLat = await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", m,
            new { name = "Outro", address = "Rua A 1", district = "Porto", municipality = "Porto", latitude = 41.1m });
        Assert.Equal(HttpStatusCode.BadRequest, onlyLat.StatusCode);
        var badLat = await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", m,
            new { name = "Outro", address = "Rua A 1", district = "Porto", municipality = "Porto", latitude = 91m, longitude = 0m });
        Assert.Equal(HttpStatusCode.BadRequest, badLat.StatusCode);

        // Arquivar liberta o nome; recuperar com o nome já ocupado dá conflito.
        var id = await CreateVenueAsync(m, "Campo B");
        await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/archive", m);
        await CreateVenueAsync(m, "Campo B");
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore", m)).StatusCode);
    }

    [PgFact]
    public async Task A_manager_never_sees_or_changes_venues_of_another_club()
    {
        var a = await SessionAsync("manager");
        var b = await SessionAsync("manager");
        var id = await CreateVenueAsync(a);

        Assert.Equal(0, (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", b))).GetProperty("items").GetArrayLength());
        var put = await SendAsync(HttpMethod.Put, $"/api/v1/staff/venues/{id}", b, Venue("Roubado"));
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/archive", b)).StatusCode);
        Assert.Equal("Pavilhão Norte", await ScalarAsync<string>("SELECT name FROM venues WHERE id = @Id", new { Id = id }));
    }

    [PgFact]
    public async Task Admins_only_read_with_a_club_and_referees_see_nothing()
    {
        var m = await SessionAsync("manager");
        await CreateVenueAsync(m);
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { Id = m.Id });
        var admin = await SessionAsync("admin");
        var referee = await SessionAsync("referee");

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", admin)).StatusCode);
        var read = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/venues?clubId={club}", admin));
        Assert.Equal(1, read.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", admin, Venue())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", referee)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", null)).StatusCode);
    }

    [PgFact]
    public async Task A_suspended_club_can_read_its_venues_but_not_change_them()
    {
        var m = await SessionAsync("manager");
        var id = await CreateVenueAsync(m);
        await SqlAsync("UPDATE clubs SET status = 'suspended', suspended_at = now() WHERE id = (SELECT club_id FROM staff_users WHERE id = @Id)", new { Id = m.Id });

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", m)).StatusCode);
        var create = await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", m, Venue("Novo"));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal("club_suspended", (await JsonOf(create)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/venues/{id}", m, Venue("Outro"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/archive", m)).StatusCode);
    }

    [PgFact]
    public async Task An_admin_manages_venues_of_any_club_with_a_mandatory_reason_and_audit()
    {
        var m = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { Id = m.Id });
        var admin = await SessionAsync("admin");
        var url = $"/api/v1/staff/clubs/{club}/venues";

        // Sem motivo: recusa; com motivo: cria.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, url, admin, Venue())).StatusCode);
        var created = await SendAsync(HttpMethod.Post, url, admin, new { name = "Campo Admin", address = "Rua A 1", district = "Porto", municipality = "Porto", reason = "Pedido por email do clube" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await JsonOf(created)).GetProperty("id").GetGuid();
        Assert.Equal(club, await ScalarAsync<Guid>("SELECT club_id FROM venues WHERE id = @Id", new { Id = id }));

        var put = await SendAsync(HttpMethod.Put, $"{url}/{id}", admin,
            new { name = "Campo Admin 2", address = "Rua A 2", district = "Porto", municipality = "Matosinhos", reason = "Morada corrigida" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, $"{url}/{id}", admin, Venue("Sem motivo"))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, $"{url}/{id}/archive", admin, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{url}/{id}/archive", admin, new { reason = "Já não é usado" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{url}/{id}/restore", admin, new { reason = "Voltou a ser usado" })).StatusCode);

        // O gestor vê o local criado pelo admin.
        var seen = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/venues", m));
        Assert.Equal("Campo Admin 2", seen.GetProperty("items")[0].GetProperty("name").GetString());

        Assert.Equal(4, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action LIKE 'venue.%' AND actor_role = 'admin' AND club_id = @C AND reason IS NOT NULL", new { C = club }));
        Assert.Equal("Morada corrigida", await ScalarAsync<string>("SELECT reason FROM staff_audit_log WHERE action = 'venue.updated'"));
    }

    [PgFact]
    public async Task Admin_venue_routes_check_the_club_and_are_closed_to_managers()
    {
        var a = await SessionAsync("manager");
        var b = await SessionAsync("manager");
        var clubA = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { Id = a.Id });
        var clubB = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { Id = b.Id });
        var id = await CreateVenueAsync(a);
        var admin = await SessionAsync("admin");

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{Guid.NewGuid()}/venues", admin,
            new { name = "X1", address = "Rua A 1", district = "Porto", municipality = "Porto", reason = "Teste" })).StatusCode);
        // Local do clube A pedido pelo caminho do clube B: não existe.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/clubs/{clubB}/venues/{id}", admin,
            new { name = "Y1", address = "Rua A 1", district = "Porto", municipality = "Porto", reason = "Teste" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{clubA}/venues", a,
            new { name = "Z1", address = "Rua A 1", district = "Porto", municipality = "Porto", reason = "Teste" })).StatusCode);
        Assert.Equal("Pavilhão Norte", await ScalarAsync<string>("SELECT name FROM venues WHERE id = @Id", new { Id = id }));
    }

    // ---------- 13a-4: local arquivado pelo admin ----------

    /// <summary>Gestor + local criado por ele + um admin que o arquiva (com motivo). Devolve tudo o que os testes precisam.</summary>
    private async Task<(Who Manager, Who Admin, Guid Club, Guid Venue)> ArchivedByAdminAsync(string name = "Pavilhão Norte")
    {
        var m = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { Id = m.Id });
        var id = await CreateVenueAsync(m, name);
        var admin = await SessionAsync("admin", reauth: false);
        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{club}/venues/{id}/archive", admin, new { reason = "Morada falsa" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (m, admin, club, id);
    }

    private async Task<JsonElement> OnlyVenueAsync(Who manager)
    {
        var list = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/venues?includeArchived=true", manager));
        return list.GetProperty("items").EnumerateArray().Single();
    }

    [PgFact]
    public async Task When_an_admin_archives_a_venue_the_manager_is_told_by_email_and_sees_why()
    {
        var (m, _, _, id) = await ArchivedByAdminAsync();

        var mail = Assert.Single(_email.Sent, e => e.To == m.Email);
        Assert.Contains("arquivado", mail.Subject);
        Assert.Contains("Morada falsa", mail.Body);
        Assert.Contains("Pavilhão Norte", mail.Body);

        var v = await OnlyVenueAsync(m);
        Assert.True(v.GetProperty("archivedByAdmin").GetBoolean());
        Assert.Equal("Morada falsa", v.GetProperty("archiveReason").GetString());
        Assert.Equal(JsonValueKind.Null, v.GetProperty("restoreRequest").ValueKind);
        Assert.Equal("admin", await ScalarAsync<string>("SELECT archived_by_role FROM venues WHERE id = @Id", new { Id = id }));
    }

    [PgFact]
    public async Task A_manager_archive_does_not_email_anyone_and_is_not_marked_as_admin()
    {
        var m = await SessionAsync("manager");
        var id = await CreateVenueAsync(m);
        await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/archive", m);

        Assert.Empty(_email.Sent);
        var v = await OnlyVenueAsync(m);
        Assert.False(v.GetProperty("archivedByAdmin").GetBoolean());
        Assert.Equal("manager", await ScalarAsync<string>("SELECT archived_by_role FROM venues WHERE id = @Id", new { Id = id }));
    }

    [PgFact]
    public async Task A_manager_cannot_restore_directly_a_venue_archived_by_an_admin()
    {
        var (m, _, _, id) = await ArchivedByAdminAsync();

        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore", m);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("venue_restore_needs_request", (await JsonOf(res)).GetProperty("code").GetString());
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT archived_at FROM venues WHERE id = @Id", new { Id = id }));
    }

    [PgFact]
    public async Task One_admin_approves_a_restore_request_without_reauthentication()
    {
        var (m, admin, club, id) = await ArchivedByAdminAsync();

        var create = await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", m, new { reason = "A morada estava certa, segue o contrato" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var req = await JsonOf(create);
        var reqId = req.GetProperty("id").GetGuid();
        Assert.Equal("venue_restore", req.GetProperty("kind").GetString());
        Assert.Equal("pending", req.GetProperty("status").GetString());
        Assert.Equal(id, req.GetProperty("targetVenueId").GetGuid());

        // O admin é avisado por email e o gestor vê o pedido por decidir.
        Assert.Contains(_email.Sent, e => e.To == admin.Email && e.Body.Contains("A morada estava certa"));
        var pending = (await OnlyVenueAsync(m)).GetProperty("restoreRequest");
        Assert.Equal("pending", pending.GetProperty("status").GetString());
        Assert.Equal(reqId, pending.GetProperty("id").GetGuid());

        // Pedido repetido enquanto o primeiro está aberto.
        var again = await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", m, new { reason = "Outra vez" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("request_already_open", (await JsonOf(again)).GetProperty("code").GetString());

        // O pedido aparece nos «Pedidos» do admin e o admin (sem reautenticação) aceita.
        var listed = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/requests?status=pending", admin));
        Assert.Contains(listed.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == reqId);
        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", admin);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal("executed", (await JsonOf(approve)).GetProperty("status").GetString());

        var v = await OnlyVenueAsync(m);
        Assert.False(v.GetProperty("archived").GetBoolean());
        Assert.False(v.GetProperty("archivedByAdmin").GetBoolean());
        Assert.Null(await ScalarAsync<string?>("SELECT archive_reason FROM venues WHERE id = @Id", new { Id = id }));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE action = 'venue.restored' AND actor_role = 'admin' AND club_id = @C AND reason = 'A morada estava certa, segue o contrato'", new { C = club }));
        Assert.Contains(_email.Sent, e => e.To == m.Email && e.Subject.Contains("aceite"));
    }

    [PgFact]
    public async Task A_rejected_restore_request_keeps_the_venue_archived_and_tells_the_manager()
    {
        var (m, admin, _, id) = await ArchivedByAdminAsync();
        var reqId = (await JsonOf(await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", m, new { reason = "Já corrigi" }))).GetProperty("id").GetGuid();

        var reject = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/reject", admin, new { note = "Falta comprovativo" });
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);

        var v = await OnlyVenueAsync(m);
        Assert.True(v.GetProperty("archived").GetBoolean());
        var state = v.GetProperty("restoreRequest");
        Assert.Equal("rejected", state.GetProperty("status").GetString());
        Assert.Equal("Falta comprovativo", state.GetProperty("decisionNote").GetString());
        Assert.Contains(_email.Sent, e => e.To == m.Email && e.Subject.Contains("rejeitado") && e.Body.Contains("Falta comprovativo"));

        // Pode voltar a pedir.
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", m, new { reason = "Segundo pedido" })).StatusCode);
    }

    [PgFact]
    public async Task Restore_requests_are_limited_to_venues_archived_by_an_admin_of_the_own_club()
    {
        var (m, admin, _, id) = await ArchivedByAdminAsync();
        var other = await SessionAsync("manager");

        // Outro clube: o local não existe para ele. Sem motivo: validação.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", other, new { reason = "Quero" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", m, new { })).StatusCode);

        // Local arquivado pelo próprio gestor: recupera sozinho, não precisa de pedido.
        var own = await CreateVenueAsync(m, "Campo B");
        await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{own}/archive", m);
        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{own}/restore-request", m, new { reason = "Quero" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("invalid_target", (await JsonOf(res)).GetProperty("code").GetString());

        // Um admin não abre este tipo de pedido; um gestor não decide.
        var asAdmin = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", admin, new { kind = "venue_restore", targetId = id, reason = "Teste" });
        Assert.Equal(HttpStatusCode.Forbidden, asAdmin.StatusCode);
        var reqId = (await JsonOf(await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", m, new { reason = "Já corrigi" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", m)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/reject", m, new { })).StatusCode);
    }

    [PgFact]
    public async Task Approving_fails_cleanly_if_the_name_was_taken_meanwhile()
    {
        var (m, admin, _, id) = await ArchivedByAdminAsync("Campo A");
        var reqId = (await JsonOf(await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{id}/restore-request", m, new { reason = "Já corrigi" }))).GetProperty("id").GetGuid();
        await CreateVenueAsync(m, "Campo A"); // o nome ficou livre ao arquivar e foi ocupado

        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", admin);
        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal("request_no_longer_valid", (await JsonOf(approve)).GetProperty("code").GetString());
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT archived_at FROM venues WHERE id = @Id", new { Id = id }));
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM staff_requests WHERE id = @Id", new { Id = reqId }));
    }
}
