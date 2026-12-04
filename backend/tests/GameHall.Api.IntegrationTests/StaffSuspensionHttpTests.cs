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
/// Fase 12c-1: suspender e reativar clubes e torneios por pedido de dois admins, pela API de verdade. Cada sessão é criada diretamente
/// na base de dados (já com MFA feito e, se pedido, com reautenticação recente).
/// </summary>
[Collection("Api")]
public class StaffSuspensionHttpTests : IAsyncLifetime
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

    private Task<HttpResponseMessage> CreateAsync(Who who, string kind, Guid targetId, object? extra = null, string reason = "Motivo de teste")
    {
        var dict = new Dictionary<string, object?> { ["kind"] = kind, ["targetId"] = targetId, ["reason"] = reason };
        if (extra is not null)
        {
            foreach (var p in extra.GetType().GetProperties())
            {
                dict[p.Name] = p.GetValue(extra);
            }
        }

        return SendAsync(HttpMethod.Post, "/api/v1/staff/requests", who, dict);
    }

    private Task<HttpResponseMessage> DecideAsync(Who who, Guid id, string action) =>
        SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{id}/{action}", who);

    private static async Task<JsonElement> JsonOf(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string?> CodeOf(HttpResponseMessage res) => (await JsonOf(res)).GetProperty("code").GetString();

    private async Task<Guid> ClubAsync()
    {
        var id = Guid.NewGuid();
        await SqlAsync("INSERT INTO clubs (id, name) VALUES (@Id, @Name)", new { Id = id, Name = "Clube " + id.ToString("N") });
        return id;
    }

    /// <summary>Torneio de teste. Por defeito já com o 1.º pagamento (só assim se suspende e reembolsa); «paid: false» = ainda sem pagamentos.</summary>
    private async Task<Guid> TournamentAsync(string status = "registration_open", TimeSpan? closesIn = null, bool paid = true)
    {
        var id = await Seed.TournamentAsync(_db.Source, status: status, closesIn: closesIn, finishedAgo: status == "finished" ? TimeSpan.FromDays(1) : null);
        if (paid)
        {
            await SqlAsync("UPDATE tournaments SET first_payment_at = now() WHERE id = @Id", new { Id = id });
        }

        return id;
    }

    /// <summary>Abre o pedido com o primeiro admin e aprova-o com o segundo.</summary>
    private async Task<HttpResponseMessage> ApproveAsync(string kind, Guid target, object? extra = null, string reason = "Motivo de teste")
    {
        var a = await SessionAsync("admin");
        var b = await SessionAsync("admin");
        var res = await CreateAsync(a, kind, target, extra, reason);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = (await JsonOf(res)).GetProperty("id").GetGuid();
        return await DecideAsync(b, id, "approve");
    }

    private Task<bool> SuspendedAsync(Guid tournament) =>
        ScalarAsync<bool>("SELECT suspended_at IS NOT NULL FROM tournaments WHERE id = @Id", new { Id = tournament });

    private Task<int> AuditCountAsync(string action) =>
        ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = @Action", new { Action = action });

    // ---------- Clubes ----------

    [PgFact]
    public async Task A_club_is_suspended_and_reactivated_with_two_admins()
    {
        var club = await ClubAsync();

        var res = await ApproveAsync("club_suspend", club);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("suspended", await ScalarAsync<string>("SELECT status FROM clubs WHERE id = @Id", new { Id = club }));
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT suspended_at FROM clubs WHERE id = @Id", new { Id = club }));
        Assert.Equal(1, await AuditCountAsync("club.suspended"));

        var again = await CreateAsync(await SessionAsync("admin"), "club_suspend", club);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("invalid_target", await CodeOf(again));

        var back = await ApproveAsync("club_reactivate", club);
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.Equal("active", await ScalarAsync<string>("SELECT status FROM clubs WHERE id = @Id", new { Id = club }));
        Assert.Null(await ScalarAsync<DateTime?>("SELECT suspended_at FROM clubs WHERE id = @Id", new { Id = club }));
        Assert.Equal(1, await AuditCountAsync("club.reactivated"));
    }

    [PgFact]
    public async Task Suspending_a_club_suspends_its_active_tournaments_and_reactivating_does_not_resume_them()
    {
        var club = await ClubAsync();
        var other = await ClubAsync();
        var open = await Seed.TournamentAsync(_db.Source, status: "registration_open", club: club);
        var ongoing = await Seed.TournamentAsync(_db.Source, status: "ongoing", club: club);
        var unpaid = await Seed.TournamentAsync(_db.Source, status: "registration_open", club: club);
        var finished = await Seed.TournamentAsync(_db.Source, status: "finished", finishedAgo: TimeSpan.FromDays(1), club: club);
        var elsewhere = await Seed.TournamentAsync(_db.Source, status: "registration_open", club: other);
        await SqlAsync("UPDATE tournaments SET first_payment_at = now() WHERE id = ANY(@Ids)", new { Ids = new[] { open, ongoing, finished, elsewhere } });
        var player = await Seed.UserAsync(_db.Source);
        var team = await Seed.TeamAsync(_db.Source, open, player, closedAgo: TimeSpan.FromHours(1), confirmed: true);
        Assert.NotEqual(Guid.Empty, team);
        var unpaidPlayer = await Seed.UserAsync(_db.Source);
        await Seed.TeamAsync(_db.Source, unpaid, unpaidPlayer);

        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync("club_suspend", club, reason: "Falta de pagamento")).StatusCode);

        Assert.True(await SuspendedAsync(open));
        Assert.True(await SuspendedAsync(ongoing));
        Assert.False(await SuspendedAsync(finished));
        Assert.False(await SuspendedAsync(elsewhere));

        // Sem pagamentos: não fica suspenso, é eliminado (cancelado) e a equipa é avisada com o motivo da suspensão do clube.
        Assert.False(await SuspendedAsync(unpaid));
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = unpaid }));
        Assert.Equal(1, await AuditCountAsync("tournament.cancelled"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = 'tournament_removed'", new { U = unpaidPlayer }));
        Assert.Contains("eliminado por motivo de suspensão do clube", await ScalarAsync<string>(
            "SELECT data->>'message' FROM notifications WHERE user_id = @U AND type = 'tournament_removed'", new { U = unpaidPlayer }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT (after_data->>'tournamentsCancelled')::int FROM staff_audit_log WHERE action = 'club.suspended'"));
        Assert.Equal("Clube suspenso: Falta de pagamento",
            await ScalarAsync<string>("SELECT suspension_reason FROM tournaments WHERE id = @Id", new { Id = open }));
        Assert.Equal(2, await AuditCountAsync("tournament.suspended"));
        Assert.Equal(2, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.suspended' AND club_id = @C", new { C = club }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = 'tournament_suspended'", new { U = player }));
        Assert.Equal(2, await ScalarAsync<int>("SELECT (after_data->>'tournamentsSuspended')::int FROM staff_audit_log WHERE action = 'club.suspended'"));

        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync("club_reactivate", club)).StatusCode);
        Assert.True(await SuspendedAsync(open));
        Assert.True(await SuspendedAsync(ongoing));
    }

    [PgFact]
    public async Task Every_tournament_belongs_to_a_club_and_shows_the_club_name_as_organizer()
    {
        var club = await ClubAsync();
        var name = await ScalarAsync<string>("SELECT name FROM clubs WHERE id = @Id", new { Id = club });
        var t = await Seed.TournamentAsync(_db.Source, club: club);
        var demo = await Seed.TournamentAsync(_db.Source);

        Assert.Equal(club, await ScalarAsync<Guid>("SELECT club_id FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Equal("GameHall (demo)", await ScalarAsync<string>("SELECT c.name FROM tournaments x JOIN clubs c ON c.id = x.club_id WHERE x.id = @Id", new { Id = demo }));

        var admin = await SessionAsync("admin");
        var json = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/tournaments", admin));
        var item = json.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == t);
        Assert.Equal(name, item.GetProperty("organizerName").GetString());
    }

    [PgFact]
    public async Task Suspension_requests_validate_target_and_reason()
    {
        var a = await SessionAsync("admin");
        await SessionAsync("admin");

        var noTarget = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", a, new { kind = "club_suspend", reason = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, noTarget.StatusCode);

        var unknown = await CreateAsync(a, "club_suspend", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var noReason = await CreateAsync(a, "club_suspend", await ClubAsync(), reason: "");
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var notSuspended = await CreateAsync(a, "club_reactivate", await ClubAsync());
        Assert.Equal(HttpStatusCode.Conflict, notSuspended.StatusCode);
    }

    [PgFact]
    public async Task Two_open_requests_of_the_same_kind_for_the_same_tournament_are_refused()
    {
        var a = await SessionAsync("admin");
        await SessionAsync("admin");
        var t = await TournamentAsync();

        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(a, "tournament_suspend", t)).StatusCode);
        var second = await CreateAsync(a, "tournament_suspend", t);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    // ---------- Torneios ----------

    [PgFact]
    public async Task Suspending_a_tournament_releases_unpaid_reservations_and_keeps_confirmed_teams()
    {
        var t = await TournamentAsync();
        var reserved = await Seed.TeamAsync(_db.Source, t, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromHours(1), reserved: true);
        var confirmed = await Seed.TeamAsync(_db.Source, t, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromHours(2), confirmed: true);

        var res = await ApproveAsync("tournament_suspend", t);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(await SuspendedAsync(t));
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Null(await ScalarAsync<DateTime?>("SELECT reserved_at FROM teams WHERE id = @Id", new { Id = reserved }));
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT confirmed_at FROM teams WHERE id = @Id", new { Id = confirmed }));
        Assert.Equal(1, await AuditCountAsync("tournament.suspended"));

        var again = await CreateAsync(await SessionAsync("admin"), "tournament_suspend", t);
        Assert.Equal("invalid_target", await CodeOf(again));
    }

    [PgFact]
    public async Task Suspending_and_resuming_notifies_the_players_with_a_team_but_not_demo_teams()
    {
        var t = await TournamentAsync(closesIn: TimeSpan.FromDays(3));
        var player = await Seed.UserAsync(_db.Source);
        var demoPlayer = await Seed.UserAsync(_db.Source);
        var outsider = await Seed.UserAsync(_db.Source);
        await Seed.TeamAsync(_db.Source, t, player);
        await Seed.TeamAsync(_db.Source, t, demoPlayer, demo: true);

        await ApproveAsync("tournament_suspend", t, new { });
        Assert.Equal(1, await CountAsync(player, "tournament_suspended"));
        Assert.Equal(0, await CountAsync(demoPlayer, "tournament_suspended"));
        Assert.Equal(0, await CountAsync(outsider, "tournament_suspended"));
        Assert.Contains("Motivo de teste", await ScalarAsync<string>(
            "SELECT data->>'message' FROM notifications WHERE user_id = @U AND type = 'tournament_suspended'", new { U = player }));

        await ApproveAsync("tournament_resume", t);
        Assert.Equal(1, await CountAsync(player, "tournament_resumed"));
    }

    private Task<int> CountAsync(Guid user, string type) => ScalarAsync<int>(
        "SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = @T", new { U = user, T = type });

    // ---------- Cancelar (12c-3) ----------

    [PgFact]
    public async Task Cancelling_a_tournament_records_refunds_releases_reservations_and_notifies()
    {
        var t = await TournamentAsync(closesIn: TimeSpan.FromDays(3));
        var host = await Seed.UserAsync(_db.Source);
        var confirmed = await Seed.TeamAsync(_db.Source, t, host, closedAgo: TimeSpan.FromHours(2), confirmed: true);
        var reserved = await Seed.TeamAsync(_db.Source, t, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromHours(1), reserved: true);
        var demo = await Seed.TeamAsync(_db.Source, t, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromHours(3), confirmed: true, demo: true);

        // Reembolsar só com o torneio suspenso.
        var first = await SessionAsync("admin");
        await SessionAsync("admin"); // o pedido só se abre com pelo menos 2 admins ativos
        Assert.Equal("invalid_target", await CodeOf(await CreateAsync(first, "tournament_cancel", t)));
        await ApproveAsync("tournament_suspend", t);
        var res = await ApproveAsync("tournament_cancel", t);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.False(await SuspendedAsync(t));
        Assert.Equal(1, await AuditCountAsync("tournament.cancelled"));

        // Equipa confirmada: o que pagou de facto (1 jogador × parte de 500). Reserva por pagar e equipa demo: nada.
        var q = new { Id = t };
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM refunds_due WHERE tournament_id = @Id", q));
        Assert.Equal(confirmed, await ScalarAsync<Guid>("SELECT team_id FROM refunds_due WHERE tournament_id = @Id", q));
        Assert.Equal(500, await ScalarAsync<int>("SELECT amount_cents FROM refunds_due WHERE tournament_id = @Id", q));
        Assert.Equal("pending", await ScalarAsync<string>("SELECT status FROM refunds_due WHERE tournament_id = @Id", q));
        Assert.Null(await ScalarAsync<DateTime?>("SELECT reserved_at FROM teams WHERE id = @Id", new { Id = reserved }));
        Assert.Equal(1, await CountAsync(host, "tournament_cancelled"));
        Assert.Equal(0, await CountAsync(await ScalarAsync<Guid>("SELECT host_user_id FROM teams WHERE id = @Id", new { Id = demo }), "tournament_cancelled"));
    }

    [PgFact]
    public async Task Refund_is_what_was_really_paid_including_rounding_cents()
    {
        var t = await TournamentAsync();
        await SqlAsync("UPDATE tournaments SET entry_fee_cents = 6000 WHERE id = @Id", new { Id = t });

        // Dividido por 9: cada um paga 667 (6000/9 arredondado para cima) = 6003 no total.
        var split = await Seed.TeamAsync(_db.Source, t, null, closedAgo: TimeSpan.FromHours(2), confirmed: true);
        await SqlAsync("UPDATE teams SET share_cents = 667 WHERE id = @Id", new { Id = split });
        for (var i = 0; i < 9; i++)
        {
            await Seed.MemberAsync(_db.Source, split, t, await Seed.UserAsync(_db.Source), paid: true);
        }

        // O líder paga tudo: 6000, mesmo com os jogadores todos marcados como pagos.
        var total = await Seed.TeamAsync(_db.Source, t, null, closedAgo: TimeSpan.FromHours(1), confirmed: true, paymentMode: "total");
        await SqlAsync("UPDATE teams SET share_cents = 6000 WHERE id = @Id", new { Id = total });
        for (var i = 0; i < 3; i++)
        {
            await Seed.MemberAsync(_db.Source, total, t, await Seed.UserAsync(_db.Source), paid: true);
        }

        await ApproveAsync("tournament_suspend", t);
        await ApproveAsync("tournament_cancel", t);

        Assert.Equal(6003, await ScalarAsync<int>("SELECT amount_cents FROM refunds_due WHERE team_id = @Id", new { Id = split }));
        Assert.Equal(6000, await ScalarAsync<int>("SELECT amount_cents FROM refunds_due WHERE team_id = @Id", new { Id = total }));
    }

    [PgFact]
    public async Task A_suspended_tournament_can_be_cancelled_and_a_finished_one_cannot()
    {
        var t = await TournamentAsync();
        await ApproveAsync("tournament_suspend", t);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync("tournament_cancel", t)).StatusCode);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.False(await SuspendedAsync(t));

        var a = await SessionAsync("admin");
        await SessionAsync("admin");
        var finished = await TournamentAsync("finished");
        var res = await CreateAsync(a, "tournament_cancel", finished);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var again = await CreateAsync(a, "tournament_cancel", t);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [PgFact]
    public async Task The_admin_cancels_a_tournament_before_the_first_payment_and_only_then()
    {
        var admin = await SessionAsync("admin");
        var t = await TournamentAsync(paid: false);
        var player = await Seed.UserAsync(_db.Source);
        var reserved = await Seed.TeamAsync(_db.Source, t, player, closedAgo: TimeSpan.FromHours(1), reserved: true);
        var url = $"/api/v1/staff/tournaments/{t}/cancel";

        // Motivo obrigatório; só o admin cancela por aqui.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, url, admin, new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, url, await SessionAsync("manager"), new { reason = "Motivo válido" })).StatusCode);

        var res = await SendAsync(HttpMethod.Post, url, admin, new { reason = "Duplicado por engano" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Null(await ScalarAsync<DateTime?>("SELECT reserved_at FROM teams WHERE id = @Id", new { Id = reserved }));
        Assert.Equal(1, await AuditCountAsync("tournament.cancelled"));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(1, await CountAsync(player, "tournament_removed"));
        Assert.Contains("Duplicado por engano", await ScalarAsync<string>(
            "SELECT data->>'message' FROM notifications WHERE user_id = @U AND type = 'tournament_removed'", new { U = player }));

        // Já cancelado: recusa.
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, url, admin, new { reason = "Duplicado por engano" })).StatusCode);

        // Depois do 1.º pagamento já não se cancela: suspende-se e reembolsa-se.
        var paid = await TournamentAsync();
        var late = await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournaments/{paid}/cancel", admin, new { reason = "Duplicado por engano" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("tournament_has_payments", await CodeOf(late));
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = paid }));
    }

    [PgFact]
    public async Task A_tournament_of_a_suspended_club_cannot_be_resumed_but_can_still_be_refunded()
    {
        var club = await ClubAsync();
        var resumable = await Seed.TournamentAsync(_db.Source, status: "registration_open", club: club);
        var refundable = await Seed.TournamentAsync(_db.Source, status: "registration_open", club: club);
        await SqlAsync("UPDATE tournaments SET first_payment_at = now() WHERE id = ANY(@Ids)", new { Ids = new[] { resumable, refundable } });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync("club_suspend", club, reason: "Falta de pagamento")).StatusCode);
        Assert.True(await SuspendedAsync(resumable));

        // Clube suspenso: retomar é recusado (ao pedir) e a lista do admin avisa.
        var a = await SessionAsync("admin");
        await SessionAsync("admin");
        var res = await CreateAsync(a, "tournament_resume", resumable);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("invalid_target", await CodeOf(res));
        var items = (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/tournaments", a))).GetProperty("items").EnumerateArray().ToList();
        Assert.True(items.Single(i => i.GetProperty("id").GetGuid() == resumable).GetProperty("clubSuspended").GetBoolean());

        // Um pedido que já estava aberto e é aprovado depois de o clube ser suspenso também falha.
        await SqlAsync("UPDATE clubs SET status = 'active', suspended_at = NULL WHERE id = @C", new { C = club });
        var open = await CreateAsync(a, "tournament_resume", resumable, new { registrationClosesAt = DateTime.UtcNow.AddDays(10) });
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
        await SqlAsync("UPDATE clubs SET status = 'suspended', suspended_at = now() WHERE id = @C", new { C = club });
        var b = await SessionAsync("admin");
        var late = await DecideAsync(b, (await JsonOf(open)).GetProperty("id").GetGuid(), "approve");
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.True(await SuspendedAsync(resumable));

        // Reembolsar continua possível com o clube suspenso.
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync("tournament_cancel", refundable)).StatusCode);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = refundable }));

        // Com o clube reativado, retoma-se (outro torneio suspenso do clube).
        var again = await Seed.TournamentAsync(_db.Source, status: "registration_open", club: club);
        await SqlAsync("UPDATE tournaments SET first_payment_at = now(), suspended_at = now(), suspended_by = @By, suspension_reason = 'Teste' WHERE id = @Id", new { Id = again, By = a.Id });
        await SqlAsync("UPDATE clubs SET status = 'active', suspended_at = NULL WHERE id = @C", new { C = club });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync("tournament_resume", again, new { registrationClosesAt = DateTime.UtcNow.AddDays(10) })).StatusCode);
        Assert.False(await SuspendedAsync(again));
    }

    [PgFact]
    public async Task A_tournament_is_only_suspended_after_the_first_payment()
    {
        var a = await SessionAsync("admin");
        await SessionAsync("admin");
        var unpaid = await TournamentAsync(paid: false);

        var res = await CreateAsync(a, "tournament_suspend", unpaid);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("invalid_target", await CodeOf(res));

        // A lista do admin diz quais já têm pagamentos (decide que botões aparecem).
        var paid = await TournamentAsync();
        var items = (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/tournaments", a))).GetProperty("items").EnumerateArray().ToList();
        Assert.False(items.Single(i => i.GetProperty("id").GetGuid() == unpaid).GetProperty("hasPayments").GetBoolean());
        Assert.True(items.Single(i => i.GetProperty("id").GetGuid() == paid).GetProperty("hasPayments").GetBoolean());
    }

    [PgFact]
    public async Task Admin_lists_refunds_due_and_others_cannot()
    {
        var admin = await SessionAsync("admin");
        var t = await TournamentAsync();
        await Seed.TeamAsync(_db.Source, t, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromHours(2), confirmed: true);
        await ApproveAsync("tournament_suspend", t);
        await ApproveAsync("tournament_cancel", t);

        var res = await SendAsync(HttpMethod.Get, "/api/v1/staff/refunds", admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await JsonOf(res);
        Assert.Equal(500, json.GetProperty("pendingCents").GetInt64());
        Assert.Contains(json.GetProperty("items").EnumerateArray(), i => i.GetProperty("tournamentId").GetGuid() == t);

        var manager = await SessionAsync("manager");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/staff/refunds", manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/refunds", null)).StatusCode);
    }

    [PgFact]
    public async Task Only_open_closed_or_ongoing_tournaments_can_be_suspended()
    {
        await SessionAsync("admin");
        var a = await SessionAsync("admin");
        var finished = await TournamentAsync("finished");
        var res = await CreateAsync(a, "tournament_suspend", finished);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("invalid_target", await CodeOf(res));
    }

    [PgFact]
    public async Task Resuming_with_an_open_deadline_still_ahead_needs_no_new_deadline()
    {
        var t = await TournamentAsync(closesIn: TimeSpan.FromDays(3));
        await ApproveAsync("tournament_suspend", t);

        var res = await ApproveAsync("tournament_resume", t);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.False(await SuspendedAsync(t));
        Assert.Equal(1, await AuditCountAsync("tournament.resumed"));
    }

    [PgFact]
    public async Task Resuming_after_the_deadline_needs_a_new_one_and_sets_it()
    {
        var t = await TournamentAsync(closesIn: TimeSpan.FromHours(2));
        await ApproveAsync("tournament_suspend", t);
        await SqlAsync("UPDATE tournaments SET registration_closes_at = now() - interval '1 day' WHERE id = @Id", new { Id = t });

        var a = await SessionAsync("admin");
        await SessionAsync("admin");

        var without = await CreateAsync(a, "tournament_resume", t);
        Assert.Equal(HttpStatusCode.BadRequest, without.StatusCode);

        var tooSoon = await CreateAsync(a, "tournament_resume", t, new { registrationClosesAt = DateTime.UtcNow.AddMinutes(10) });
        Assert.Equal(HttpStatusCode.BadRequest, tooSoon.StatusCode);

        var newDeadline = DateTime.UtcNow.AddDays(5);
        var res = await ApproveAsync("tournament_resume", t, new { registrationClosesAt = newDeadline });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.False(await SuspendedAsync(t));
        var stored = await ScalarAsync<DateTime>("SELECT registration_closes_at FROM tournaments WHERE id = @Id", new { Id = t });
        Assert.InRange(Math.Abs((stored.ToUniversalTime() - newDeadline).TotalSeconds), 0, 2);
    }

    [PgFact]
    public async Task Admin_lists_non_draft_tournaments_with_their_suspension()
    {
        var admin = await SessionAsync("admin");
        var open = await TournamentAsync();
        var draft = await TournamentAsync("draft");
        await ApproveAsync("tournament_suspend", open);

        var res = await SendAsync(HttpMethod.Get, "/api/v1/staff/tournaments", admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var items = (await JsonOf(res)).GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("id").GetGuid() == open && i.GetProperty("suspended").GetBoolean());
        Assert.DoesNotContain(items, i => i.GetProperty("id").GetGuid() == draft);

        var manager = await SessionAsync("manager");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/staff/tournaments", manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/tournaments", null)).StatusCode);
    }
}
