using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Auth;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Staff;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>Fase 14f-2: gerar, ver, apagar e publicar os jogos de um torneio (gestor), pela API de verdade.</summary>
[Collection("Api")]
public class TournamentGamesHttpTests : IAsyncLifetime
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

    private async Task<Guid> ClubOf(Who w) => await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { w.Id });

    /// <summary>Torneio do clube do gestor, com inscrições fechadas e <paramref name="confirmed"/> equipas confirmadas.</summary>
    private async Task<Guid> ClosedTournamentAsync(Who manager, int confirmed, string format = "league", string status = "registration_closed", string sport = "football7")
    {
        var club = await ClubOf(manager);
        var t = await Seed.TournamentAsync(_db.Source, status: status, maxTeams: 16, format: format, club: club, sport: sport);
        for (var i = 0; i < confirmed; i++)
        {
            await Seed.TeamAsync(_db.Source, t, confirmed: true, name: $"Equipa {i + 1}");
        }

        return t;
    }

    private static string Base(Guid t) => $"/api/v1/staff/club-tournaments/{t}";

    private static object LeagueSpec(int legs = 1) => new { spec = new { format = "league", legs } };

    [PgFact]
    public async Task Generation_status_says_when_games_can_be_generated()
    {
        var m = await SessionAsync("manager");
        var ok = await ClosedTournamentAsync(m, 4);
        var open = await ClosedTournamentAsync(m, 4, status: "registration_open");

        var a = await JsonOf(await SendAsync(HttpMethod.Get, Base(ok) + "/generation", m));
        Assert.True(a.GetProperty("eligible").GetBoolean());
        Assert.True(a.GetProperty("canEdit").GetBoolean());
        Assert.Equal(4, a.GetProperty("teams").GetArrayLength());
        Assert.Equal("league", a.GetProperty("tournament").GetProperty("format").GetString());

        var b = await JsonOf(await SendAsync(HttpMethod.Get, Base(open) + "/generation", m));
        Assert.False(b.GetProperty("eligible").GetBoolean());
        Assert.Equal("generation_wrong_status", b.GetProperty("blockedCode").GetString());
    }

    [PgFact]
    public async Task Preview_does_not_write_and_generate_saves_all_games_and_the_chosen_config()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);

        var preview = await SendAsync(HttpMethod.Post, Base(t) + "/generation/preview", m, LeagueSpec());
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal(6, (await JsonOf(preview)).GetProperty("gameCount").GetInt32());
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T", new { T = t }));

        var res = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "league", legs = 1, seed = 11 } });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(6, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T AND generated AND status = 'scheduled'", new { T = t }));
        Assert.Equal(11, await ScalarAsync<int>("SELECT (format_config->>'seed')::int FROM tournaments WHERE id = @T", new { T = t }));
        Assert.True(await ScalarAsync<bool>("SELECT games_generated_at IS NOT NULL AND games_published_at IS NULL FROM tournaments WHERE id = @T", new { T = t }));

        var list = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/games", m));
        Assert.Equal(6, list.GetProperty("items").GetArrayLength());
        Assert.False(list.GetProperty("published").GetBoolean());
    }

    [PgFact]
    public async Task Knockout_is_saved_whole_with_games_that_still_have_no_teams()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 8, format: "single_elimination");

        var res = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "knockout" } });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(7, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T", new { T = t }));
        Assert.Equal(3, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE tournament_id = @T AND home_team_id IS NULL AND home_source LIKE 'Vencedor do jogo %'", new { T = t }));
    }

    [PgFact]
    public async Task Generating_again_needs_confirmation_and_replaces_the_games()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        await SqlAsync("UPDATE games SET scheduled_at = now() + interval '3 days', field_name = 'Campo 1' WHERE tournament_id = @T", new { T = t });

        var again = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("games_already_generated", (await JsonOf(again)).GetProperty("code").GetString());

        var replace = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "league", legs = 2 }, replace = true });
        Assert.Equal(HttpStatusCode.OK, replace.StatusCode);
        Assert.Equal(12, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T", new { T = t }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T AND field_name IS NOT NULL", new { T = t }));
    }

    [PgFact]
    public async Task Cannot_generate_with_too_few_teams_or_when_a_game_has_a_result()
    {
        var m = await SessionAsync("manager");
        var few = await ClosedTournamentAsync(m, 3);
        await SqlAsync("UPDATE tournaments SET min_teams = 4 WHERE id = @T", new { T = few });
        var res = await SendAsync(HttpMethod.Post, Base(few) + "/generation", m, LeagueSpec());
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("generation_too_few_teams", (await JsonOf(res)).GetProperty("code").GetString());

        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        await SqlAsync("UPDATE games SET status = 'finished', home_goals = 1, away_goals = 0 WHERE id = (SELECT id FROM games WHERE tournament_id = @T LIMIT 1)", new { T = t });
        var blocked = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "league" }, replace = true });
        Assert.Equal("generation_has_results", (await JsonOf(blocked)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Delete, Base(t) + "/generation", m)).StatusCode);
        Assert.Equal(6, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T", new { T = t }));
    }

    [PgFact]
    public async Task Suspended_tournament_cannot_generate()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SqlAsync("UPDATE tournaments SET suspended_at = now(), suspended_by = @By, suspension_reason = 'Teste' WHERE id = @T", new { T = t, By = m.Id });
        var res = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        Assert.Equal("generation_suspended", (await JsonOf(res)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task Invalid_spec_gives_a_400_and_saves_nothing()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        var res = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "league", legs = 3 } });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("invalid_legs", (await JsonOf(res)).GetProperty("code").GetString());
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T", new { T = t }));
    }

    [PgFact]
    public async Task Admin_can_read_but_not_generate_and_other_clubs_cannot_see_it()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());

        var admin = await SessionAsync("admin");
        var read = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/generation", admin));
        Assert.False(read.GetProperty("canEdit").GetBoolean());
        Assert.Equal(6, (await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/games", admin))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, Base(t) + "/generation", admin, LeagueSpec())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, Base(t) + "/generation/publish", admin)).StatusCode);

        var other = await SessionAsync("manager");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, Base(t) + "/generation", other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, Base(t) + "/generation", other, LeagueSpec())).StatusCode);
    }

    [PgFact]
    public async Task Players_only_see_generated_games_after_they_are_published()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        var store = new GameHall.Api.Modules.Games.GameStore(_db.Source);

        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, Base(t) + "/generation/publish", m)).StatusCode);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        Assert.Empty(await store.ListGamesAsync(t, null, CancellationToken.None));

        var pub = await SendAsync(HttpMethod.Post, Base(t) + "/generation/publish", m);
        Assert.Equal(HttpStatusCode.OK, pub.StatusCode);
        Assert.Equal(6, (await store.ListGamesAsync(t, null, CancellationToken.None)).Count);
        Assert.True((await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/generation", m))).GetProperty("published").GetBoolean());
    }

    [PgFact]
    public async Task Deleting_the_games_clears_the_generation_and_hides_them_again()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        await SendAsync(HttpMethod.Post, Base(t) + "/generation/publish", m);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, Base(t) + "/generation", m)).StatusCode);
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T", new { T = t }));
        Assert.True(await ScalarAsync<bool>(
            "SELECT format_config IS NULL AND games_generated_at IS NULL AND games_published_at IS NULL FROM tournaments WHERE id = @T", new { T = t }));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Delete, Base(t) + "/generation", m)).StatusCode);
    }

    [PgFact]
    public async Task Generating_and_publishing_leave_an_audit_trail()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        await SendAsync(HttpMethod.Post, Base(t) + "/generation/publish", m);
        var actions = await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @T AND action IN ('tournament.games_generated', 'tournament.games_published')",
            new { T = t.ToString() });
        Assert.Equal(2, actions);
    }

    [PgFact]
    public async Task Published_games_expose_source_text_leg_and_tie_to_players()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4, format: "single_elimination");
        var store = new GameHall.Api.Modules.Games.GameStore(_db.Source);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "knockout", twoLegsKnockout = true } });
        await SendAsync(HttpMethod.Post, Base(t) + "/generation/publish", m);

        var rows = await store.ListGamesAsync(t, null, CancellationToken.None);
        Assert.Equal(5, rows.Count);
        Assert.Equal(2, rows.Count(r => r.Leg == 1));
        Assert.Equal(2, rows.Count(r => r.Leg == 2));
        Assert.All(rows.Where(r => r.Leg != 0), r => Assert.NotNull(r.TieNumber));
        var final = Assert.Single(rows, r => r.RoundNumber == 2);
        Assert.Null(final.HomeTeamId);
        Assert.StartsWith("Vencedor do confronto ", final.HomeSource);
    }

    // ---------- 14h: durações, prolongamento e campo neutro ----------

    private static string Dur(Guid t) => Base(t) + "/durations";

    [PgFact]
    public async Task New_tournaments_get_the_platform_defaults_of_their_sport_and_extra_time_only_with_a_knockout()
    {
        var m = await SessionAsync("manager");
        var club = await ClubOf(m);
        var f11 = await Seed.TournamentAsync(_db.Source, status: "registration_open", format: "single_elimination", sport: "football11", club: club);
        var league = await Seed.TournamentAsync(_db.Source, status: "registration_open", format: "league", sport: "futsal", club: club);

        var a = await JsonOf(await SendAsync(HttpMethod.Get, Base(f11) + "/generation", m));
        Assert.Equal(45, a.GetProperty("durations").GetProperty("partMinutes").GetInt32());
        Assert.Equal(15, a.GetProperty("durations").GetProperty("breakMinutes").GetInt32());
        Assert.True(a.GetProperty("durations").GetProperty("extraTimeEnabled").GetBoolean());
        Assert.Equal(15, a.GetProperty("durations").GetProperty("extraPartMinutes").GetInt32());
        Assert.True(a.GetProperty("tournament").GetProperty("neutralField").GetBoolean());
        Assert.False(a.GetProperty("durationsLocked").GetBoolean());

        var b = await JsonOf(await SendAsync(HttpMethod.Get, Base(league) + "/generation", m));
        Assert.Equal(20, b.GetProperty("durations").GetProperty("partMinutes").GetInt32());
        Assert.False(b.GetProperty("durations").GetProperty("extraTimeEnabled").GetBoolean());
        Assert.False(b.GetProperty("hasKnockout").GetBoolean());
    }

    [PgFact]
    public async Task The_manager_changes_durations_and_neutral_field_until_a_game_starts()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4, format: "single_elimination");

        var res = await SendAsync(new HttpMethod("PATCH"), Dur(t), m, new { partMinutes = 30, breakMinutes = 10, extraTimeEnabled = false, neutralField = false });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(30, await ScalarAsync<int>("SELECT part_minutes::int FROM tournaments WHERE id = @T", new { T = t }));
        Assert.Equal(10, await ScalarAsync<int>("SELECT break_minutes::int FROM tournaments WHERE id = @T", new { T = t }));
        Assert.False(await ScalarAsync<bool>("SELECT extra_time_enabled FROM tournaments WHERE id = @T", new { T = t }));
        Assert.False(await ScalarAsync<bool>("SELECT neutral_field FROM tournaments WHERE id = @T", new { T = t }));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @T AND action = 'tournament.durations_changed'", new { T = t.ToString() }));

        // O que não vem no pedido fica como estava.
        await SendAsync(new HttpMethod("PATCH"), Dur(t), m, new { extraTimeEnabled = true });
        Assert.Equal(30, await ScalarAsync<int>("SELECT part_minutes::int FROM tournaments WHERE id = @T", new { T = t }));
        Assert.True(await ScalarAsync<bool>("SELECT extra_time_enabled FROM tournaments WHERE id = @T", new { T = t }));

        // Com um jogo a decorrer já não se muda.
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "knockout" } });
        await SqlAsync("UPDATE games SET status = 'running' WHERE id = (SELECT id FROM games WHERE tournament_id = @T LIMIT 1)", new { T = t });
        var locked = await SendAsync(new HttpMethod("PATCH"), Dur(t), m, new { partMinutes = 40 });
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        Assert.Equal("durations_locked", (await JsonOf(locked)).GetProperty("code").GetString());
        Assert.Equal(30, await ScalarAsync<int>("SELECT part_minutes::int FROM tournaments WHERE id = @T", new { T = t }));
        Assert.True((await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/generation", m))).GetProperty("durationsLocked").GetBoolean());
    }

    [PgFact]
    public async Task Durations_are_locked_once_the_tournament_is_ongoing()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4, status: "ongoing");
        var res = await SendAsync(new HttpMethod("PATCH"), Dur(t), m, new { partMinutes = 40 });
        Assert.Equal("durations_locked", (await JsonOf(res)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task Invalid_durations_give_field_errors_and_change_nothing()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4, format: "single_elimination");
        var res = await SendAsync(new HttpMethod("PATCH"), Dur(t), m, new { partMinutes = 3, breakMinutes = 40, extraPartMinutes = 31 });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var fields = (await JsonOf(res)).GetProperty("errors");
        Assert.True(fields.TryGetProperty("partMinutes", out _));
        Assert.True(fields.TryGetProperty("breakMinutes", out _));
        Assert.True(fields.TryGetProperty("extraPartMinutes", out _));
        Assert.Equal(25, await ScalarAsync<int>("SELECT part_minutes::int FROM tournaments WHERE id = @T", new { T = t }));
    }

    [PgFact]
    public async Task A_league_without_knockout_cannot_turn_extra_time_on()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4, format: "league");
        var res = await SendAsync(new HttpMethod("PATCH"), Dur(t), m, new { extraTimeEnabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.True((await JsonOf(res)).GetProperty("errors").TryGetProperty("extraTimeEnabled", out _));
    }

    [PgFact]
    public async Task Only_the_manager_of_the_club_changes_durations()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        var admin = await SessionAsync("admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(new HttpMethod("PATCH"), Dur(t), admin, new { partMinutes = 30 })).StatusCode);
        var other = await SessionAsync("manager");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(new HttpMethod("PATCH"), Dur(t), other, new { partMinutes = 30 })).StatusCode);
        Assert.Equal(25, await ScalarAsync<int>("SELECT part_minutes::int FROM tournaments WHERE id = @T", new { T = t }));
    }

    [PgFact]
    public async Task Defaults_endpoint_lists_every_sport_the_margin_and_the_limits()
    {
        var m = await SessionAsync("manager");
        var d = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/formats/defaults", m));
        Assert.Equal(20, d.GetProperty("marginMinutes").GetInt32());
        Assert.Equal(25, d.GetProperty("sports").GetProperty("football7").GetProperty("partMinutes").GetInt32());
        Assert.Equal(30, d.GetProperty("sports").GetProperty("football9").GetProperty("partMinutes").GetInt32());
        Assert.Equal(45, d.GetProperty("sports").GetProperty("football11").GetProperty("partMinutes").GetInt32());
        Assert.Equal(20, d.GetProperty("sports").GetProperty("futsal").GetProperty("partMinutes").GetInt32());
        Assert.Equal(60, d.GetProperty("limits").GetProperty("partMinutes").GetProperty("max").GetInt32());
    }

    [PgFact]
    public async Task Proposals_use_the_platform_defaults_unless_the_request_overrides_them_and_warn_about_extra_time()
    {
        var m = await SessionAsync("manager");
        var basic = await JsonOf(await SendAsync(HttpMethod.Post, "/api/v1/staff/formats/proposals/preview", m,
            new { teamCount = 8, format = "knockout", modality = "f7", fields = 1, days = new[] { new { start = "09:00", end = "18:00" } } }));
        Assert.Equal(85, basic.GetProperty("slotMinutes").GetInt32());
        Assert.Equal(0, basic.GetProperty("notes").GetArrayLength());

        var custom = await JsonOf(await SendAsync(HttpMethod.Post, "/api/v1/staff/formats/proposals/preview", m,
            new { teamCount = 8, format = "knockout", modality = "f7", fields = 1, days = new[] { new { start = "09:00", end = "18:00" } },
                  partMinutes = 30, breakMinutes = 10, marginMinutes = 10, extraTimeMinutes = 15 }));
        Assert.Equal(80, custom.GetProperty("slotMinutes").GetInt32());
        Assert.Equal(15, custom.GetProperty("extraTimeMinutes").GetInt32());
        Assert.Equal(1, custom.GetProperty("notes").GetArrayLength());

        var league = await JsonOf(await SendAsync(HttpMethod.Post, "/api/v1/staff/formats/proposals/preview", m,
            new { teamCount = 8, format = "league", modality = "f7", fields = 1, days = new[] { new { start = "09:00", end = "18:00" } }, extraTimeMinutes = 15 }));
        Assert.Equal(0, league.GetProperty("notes").GetArrayLength());

        var bad = await SendAsync(HttpMethod.Post, "/api/v1/staff/formats/proposals/preview", m,
            new { teamCount = 8, format = "knockout", modality = "f7", fields = 1, days = new[] { new { start = "09:00", end = "18:00" } }, partMinutes = 99 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True((await JsonOf(bad)).GetProperty("errors").TryGetProperty("partMinutes", out _));
    }

    // ---------- 14i: equipa que se retira e jogos anulados / decididos administrativamente ----------

    private static string Withdraw(Guid t, Guid team) => Base(t) + $"/teams/{team}/withdraw";

    private async Task<Guid> TeamIdAsync(Guid t, string name) =>
        await ScalarAsync<Guid>("SELECT id FROM teams WHERE tournament_id = @T AND name = @N", new { T = t, N = name });

    private async Task<Guid> OngoingKnockoutOfFourAsync(Who m, bool twoLegs)
    {
        var t = await ClosedTournamentAsync(m, 4, format: "single_elimination");
        var gen = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, new { spec = new { format = "knockout", twoLegsKnockout = twoLegs } });
        Assert.Equal(HttpStatusCode.OK, gen.StatusCode);
        await SqlAsync("UPDATE tournaments SET status = 'ongoing' WHERE id = @T", new { T = t });
        return t;
    }

    private async Task<int> InFinalAsync(Guid t, Guid team) => await ScalarAsync<int>(
        "SELECT count(*)::int FROM games WHERE tournament_id = @T AND round_number = 2 AND (home_team_id = @X OR away_team_id = @X)",
        new { T = t, X = team });

    [PgFact]
    public async Task Withdrawing_a_team_from_a_league_annuls_its_games_and_is_audited()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        var team = await TeamIdAsync(t, "Equipa 1");
        await SqlAsync(
            "UPDATE games SET status = 'finished', home_goals = 2, away_goals = 0 "
            + "WHERE id = (SELECT id FROM games WHERE tournament_id = @T AND (home_team_id = @X OR away_team_id = @X) LIMIT 1)",
            new { T = t, X = team });

        var res = await SendAsync(HttpMethod.Post, Withdraw(t, team), m, new { kind = "voluntary", reason = "A equipa desistiu" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonOf(res)).GetProperty("refundNotice").ValueKind);
        Assert.Equal(3, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE tournament_id = @T AND status = 'cancelled' AND annulled_at IS NOT NULL AND (home_team_id = @X OR away_team_id = @X)",
            new { T = t, X = team }));
        Assert.Equal(3, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE tournament_id = @T AND status = 'scheduled'", new { T = t }));
        Assert.Equal("voluntary", await ScalarAsync<string>("SELECT withdrawn_kind FROM teams WHERE id = @X", new { X = team }));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @T AND action = 'tournament.team_withdrawn'", new { T = team.ToString() }));
    }

    [PgFact]
    public async Task Preview_shows_the_plan_and_the_refund_notice_without_changing_anything()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        var team = await TeamIdAsync(t, "Equipa 2");

        var res = await SendAsync(HttpMethod.Post, Withdraw(t, team), m, new { kind = "manager", reason = "Não compareceu", preview = true });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await JsonOf(res);
        Assert.True(json.GetProperty("preview").GetBoolean());
        Assert.Equal(3, json.GetProperty("plan").GetProperty("changes").GetArrayLength());
        Assert.False(string.IsNullOrEmpty(json.GetProperty("refundNotice").GetString()));
        Assert.False(await ScalarAsync<bool>("SELECT withdrawn_at IS NOT NULL FROM teams WHERE id = @X", new { X = team }));
        Assert.Equal(6, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T AND status = 'scheduled'", new { T = t }));
    }

    [PgFact]
    public async Task In_a_single_leg_knockout_the_opponent_wins_1_0_and_goes_to_the_next_round()
    {
        var m = await SessionAsync("manager");
        var t = await OngoingKnockoutOfFourAsync(m, false);
        var home = await ScalarAsync<Guid>("SELECT home_team_id FROM games WHERE tournament_id = @T AND match_number = 1", new { T = t });
        var away = await ScalarAsync<Guid>("SELECT away_team_id FROM games WHERE tournament_id = @T AND match_number = 1", new { T = t });

        var res = await SendAsync(HttpMethod.Post, Withdraw(t, home), m, new { kind = "manager", reason = "Equipa não compareceu" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE tournament_id = @T AND match_number = 1 AND status = 'finished' AND home_goals = 0 AND away_goals = 1 "
            + "AND decided_administratively AND admin_winner_team_id = @W", new { T = t, W = away }));
        Assert.Equal(1, await InFinalAsync(t, away));
        Assert.Equal(0, await InFinalAsync(t, home));
    }

    [PgFact]
    public async Task In_a_two_leg_tie_both_games_are_decided_without_playing_and_the_opponent_goes_through()
    {
        var m = await SessionAsync("manager");
        var t = await OngoingKnockoutOfFourAsync(m, true);
        var home = await ScalarAsync<Guid>("SELECT home_team_id FROM games WHERE tournament_id = @T AND leg = 1 ORDER BY tie_number LIMIT 1", new { T = t });
        var away = await ScalarAsync<Guid>("SELECT away_team_id FROM games WHERE tournament_id = @T AND leg = 1 ORDER BY tie_number LIMIT 1", new { T = t });

        var res = await SendAsync(HttpMethod.Post, Withdraw(t, home), m, new { kind = "voluntary", reason = "Desistência" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE tournament_id = @T AND leg > 0 AND status = 'cancelled' AND annulled_at IS NOT NULL "
            + "AND decided_administratively AND admin_winner_team_id = @W", new { T = t, W = away }));
        Assert.Equal(1, await InFinalAsync(t, away));

        var gameId = await ScalarAsync<Guid>("SELECT id FROM games WHERE tournament_id = @T AND leg = 1 AND status = 'cancelled' LIMIT 1", new { T = t });
        var restore = await SendAsync(HttpMethod.Post, Base(t) + $"/games/{gameId}/restore", m);
        Assert.Equal("game_cannot_restore", (await JsonOf(restore)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task Withdrawing_checks_status_reason_kind_scope_and_repeats()
    {
        var m = await SessionAsync("manager");
        var open = await ClosedTournamentAsync(m, 4, status: "registration_open");
        var wrong = await SendAsync(HttpMethod.Post, Withdraw(open, await TeamIdAsync(open, "Equipa 1")), m, new { kind = "manager", reason = "x" });
        Assert.Equal("withdrawal_wrong_status", (await JsonOf(wrong)).GetProperty("code").GetString());

        var t = await ClosedTournamentAsync(m, 4);
        var team = await TeamIdAsync(t, "Equipa 1");
        var noReason = await SendAsync(HttpMethod.Post, Withdraw(t, team), m, new { kind = "manager" });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.True((await JsonOf(noReason)).GetProperty("errors").TryGetProperty("reason", out _));
        var badKind = await SendAsync(HttpMethod.Post, Withdraw(t, team), m, new { kind = "outro", reason = "x" });
        Assert.True((await JsonOf(badKind)).GetProperty("errors").TryGetProperty("kind", out _));

        Assert.Equal("team_not_found",
            (await JsonOf(await SendAsync(HttpMethod.Post, Withdraw(t, Guid.NewGuid()), m, new { kind = "manager", reason = "x" }))).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendAsync(HttpMethod.Post, Withdraw(t, team), await SessionAsync("manager"), new { kind = "manager", reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendAsync(HttpMethod.Post, Withdraw(t, team), await SessionAsync("admin"), new { kind = "manager", reason = "x" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, Withdraw(t, team), m, new { kind = "manager", reason = "x" })).StatusCode);
        var again = await SendAsync(HttpMethod.Post, Withdraw(t, team), m, new { kind = "manager", reason = "x" });
        Assert.Equal("team_already_withdrawn", (await JsonOf(again)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task A_game_can_be_annulled_and_restored_with_a_reason()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        var game = await ScalarAsync<Guid>("SELECT id FROM games WHERE tournament_id = @T AND match_number = 1", new { T = t });
        var url = Base(t) + $"/games/{game}";

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, url + "/annul", m, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, url + "/annul", m, new { reason = "Campo impraticável" })).StatusCode);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM games WHERE id = @G", new { G = game }));
        Assert.Equal("game_already_annulled", (await JsonOf(await SendAsync(HttpMethod.Post, url + "/annul", m, new { reason = "x" }))).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, url + "/restore", m)).StatusCode);
        Assert.Equal("scheduled", await ScalarAsync<string>("SELECT status FROM games WHERE id = @G", new { G = game }));
        Assert.Equal("game_not_annulled", (await JsonOf(await SendAsync(HttpMethod.Post, url + "/restore", m))).GetProperty("code").GetString());
        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @G AND action IN ('game.annulled', 'game.restored')", new { G = game.ToString() }));
    }

    [PgFact]
    public async Task The_manager_can_decide_a_game_administratively_and_the_winner_moves_on()
    {
        var m = await SessionAsync("manager");
        var t = await OngoingKnockoutOfFourAsync(m, false);
        var game = await ScalarAsync<Guid>("SELECT id FROM games WHERE tournament_id = @T AND match_number = 2", new { T = t });
        var home = await ScalarAsync<Guid>("SELECT home_team_id FROM games WHERE id = @G", new { G = game });
        var away = await ScalarAsync<Guid>("SELECT away_team_id FROM games WHERE id = @G", new { G = game });
        var url = Base(t) + $"/games/{game}/administrative";

        var outsider = await ScalarAsync<Guid>(
            "SELECT id FROM teams WHERE tournament_id = @T AND id <> @H AND id <> @A LIMIT 1", new { T = t, H = home, A = away });
        var bad = await SendAsync(HttpMethod.Post, url, m, new { winnerTeamId = outsider, reason = "x" });
        Assert.True((await JsonOf(bad)).GetProperty("errors").TryGetProperty("winnerTeamId", out _));

        var finalId = await ScalarAsync<Guid>("SELECT id FROM games WHERE tournament_id = @T AND round_number = 2", new { T = t });
        var unknown = await SendAsync(HttpMethod.Post, Base(t) + $"/games/{finalId}/administrative", m, new { winnerTeamId = away, reason = "x" });
        Assert.Equal("game_teams_unknown", (await JsonOf(unknown)).GetProperty("code").GetString());

        var ok = await SendAsync(HttpMethod.Post, url, m, new { winnerTeamId = away, reason = "Equipa da casa sem jogadores" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE id = @G AND status = 'finished' AND home_goals = 0 AND away_goals = 1 AND decided_administratively", new { G = game }));
        Assert.Equal(1, await InFinalAsync(t, away));
        var again = await SendAsync(HttpMethod.Post, url, m, new { winnerTeamId = away, reason = "x" });
        Assert.Equal("game_has_result", (await JsonOf(again)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task A_team_can_be_placed_in_a_symbolic_slot_only_when_it_is_valid()
    {
        var m = await SessionAsync("manager");
        var t = await OngoingKnockoutOfFourAsync(m, false);
        var finalId = await ScalarAsync<Guid>("SELECT id FROM games WHERE tournament_id = @T AND round_number = 2", new { T = t });
        var url = Base(t) + $"/games/{finalId}/teams";
        var x = await TeamIdAsync(t, "Equipa 1");
        var y = await TeamIdAsync(t, "Equipa 2");

        var res = await SendAsync(HttpMethod.Put, url, m, new { side = "home", teamId = x });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(x, await ScalarAsync<Guid>("SELECT home_team_id FROM games WHERE id = @G", new { G = finalId }));

        var same = await SendAsync(HttpMethod.Put, url, m, new { side = "away", teamId = x });
        Assert.Equal("slot_invalid_team", (await JsonOf(same)).GetProperty("code").GetString());
        await SqlAsync("UPDATE teams SET withdrawn_at = now(), withdrawn_kind = 'voluntary', withdrawn_reason = 'x' WHERE id = @Y", new { Y = y });
        var out_ = await SendAsync(HttpMethod.Put, url, m, new { side = "away", teamId = y });
        Assert.Equal("slot_invalid_team", (await JsonOf(out_)).GetProperty("code").GetString());

        var semi = await ScalarAsync<Guid>("SELECT id FROM games WHERE tournament_id = @T AND match_number = 1", new { T = t });
        var fixedSlot = await SendAsync(HttpMethod.Put, Base(t) + $"/games/{semi}/teams", m, new { side = "home", teamId = y });
        Assert.Equal("slot_not_open", (await JsonOf(fixedSlot)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task The_team_list_shows_who_left_and_a_new_generation_leaves_them_out()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        var team = await TeamIdAsync(t, "Equipa 4");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, Withdraw(t, team), m, new { kind = "voluntary", reason = "Pediu para sair" })).StatusCode);

        var list = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/roster", m));
        Assert.True(list.GetProperty("canEdit").GetBoolean());
        Assert.Equal(4, list.GetProperty("items").GetArrayLength());
        Assert.Equal(1, list.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("withdrawn").GetBoolean()));

        var forAdmin = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/roster", await SessionAsync("admin")));
        Assert.False(forAdmin.GetProperty("canEdit").GetBoolean());

        var gen = await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        Assert.Equal(HttpStatusCode.OK, gen.StatusCode);
        Assert.Equal(3, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T", new { T = t }));
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE tournament_id = @T AND (home_team_id = @X OR away_team_id = @X)", new { T = t, X = team }));
    }

    // ---------- 14i-2: classificação do gestor ----------

    private async Task WinAsync(Guid t, string winner, string loser, int w = 2, int l = 0)
    {
        var a = await TeamIdAsync(t, winner);
        var b = await TeamIdAsync(t, loser);
        await SqlAsync(
            "UPDATE games SET status = 'finished', "
            + "home_goals = CASE WHEN home_team_id = @A THEN @W ELSE @L END, "
            + "away_goals = CASE WHEN home_team_id = @A THEN @L ELSE @W END "
            + "WHERE tournament_id = @T AND ((home_team_id = @A AND away_team_id = @B) OR (home_team_id = @B AND away_team_id = @A))",
            new { T = t, A = a, B = b, W = w, L = l });
    }

    [PgFact]
    public async Task The_manager_sees_the_standings_with_unpublished_games_but_the_public_does_not()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 3);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec())).StatusCode);
        await WinAsync(t, "Equipa 1", "Equipa 2");

        var res = await SendAsync(HttpMethod.Get, Base(t) + "/standings", m);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var rows = (await JsonOf(res)).GetProperty("groups")[0].GetProperty("rows");
        Assert.Equal("Equipa 1", rows[0].GetProperty("name").GetString());
        Assert.Equal(3, rows[0].GetProperty("points").GetInt32());

        var player = await Seed.UserAsync(_db.Source);
        var pubClient = NewClient();
        var tokens = _factory!.Services.GetRequiredService<TokenService>();
        var (token, _) = tokens.CreateAccessToken(new User { Id = player, Role = UserRole.Player }, true);
        pubClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var pub = await pubClient.GetAsync($"/api/v1/tournaments/{t}/standings");
        Assert.Equal(HttpStatusCode.OK, pub.StatusCode);
        var pubGroups = (await JsonOf(pub)).GetProperty("groups");
        var played = pubGroups.EnumerateArray().SelectMany(g => g.GetProperty("rows").EnumerateArray()).Sum(r => r.GetProperty("played").GetInt32());
        Assert.Equal(0, played);
    }

    [PgFact]
    public async Task A_total_tie_is_flagged_and_removing_criteria_leaves_ties()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 3);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        await WinAsync(t, "Equipa 1", "Equipa 2");
        await WinAsync(t, "Equipa 2", "Equipa 3");
        await WinAsync(t, "Equipa 3", "Equipa 1");

        var full = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/standings", m));
        Assert.All(full.GetProperty("groups")[0].GetProperty("rows").EnumerateArray(), r => Assert.True(r.GetProperty("tied").GetBoolean()));

        await SqlAsync("UPDATE tournaments SET tiebreakers = ARRAY['points'] WHERE id = @T", new { T = t });
        var onlyPoints = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/standings", m));
        Assert.Equal(1, onlyPoints.GetProperty("tiebreakers").GetArrayLength());
        Assert.All(onlyPoints.GetProperty("groups")[0].GetProperty("rows").EnumerateArray(), r => Assert.True(r.GetProperty("tied").GetBoolean()));
    }

    [PgFact]
    public async Task Standings_are_open_to_admins_and_closed_to_other_clubs()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 3);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, Base(t) + "/standings", await SessionAsync("admin"))).StatusCode);
        var other = await SessionAsync("manager");
        var res = await SendAsync(HttpMethod.Get, Base(t) + "/standings", other);
        Assert.Contains(res.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
    }

    // ---------- 14i-3: o gestor decide empates totais ----------

    private static string Ties(Guid t) => Base(t) + "/standings/decisions";

    /// <summary>Liga de 3 equipas com os 3 jogos terminados em ciclo (1 vence 2, 2 vence 3, 3 vence 1, todos por 1–0): empate total.</summary>
    private async Task<(Who Manager, Guid Tournament, Guid[] Teams)> CycleLeagueAsync()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 3);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec())).StatusCode);
        await WinAsync(t, "Equipa 1", "Equipa 2", 1, 0);
        await WinAsync(t, "Equipa 2", "Equipa 3", 1, 0);
        await WinAsync(t, "Equipa 3", "Equipa 1", 1, 0);
        Guid[] teams = [await TeamIdAsync(t, "Equipa 1"), await TeamIdAsync(t, "Equipa 2"), await TeamIdAsync(t, "Equipa 3")];
        return (m, t, teams);
    }

    private static object TieBody(Guid[] order, string? reason = "Sorteio presencial") => new { scope = "table", teamIds = order, reason };

    [PgFact]
    public async Task The_manager_decides_a_total_tie_with_a_reason_and_it_is_audited()
    {
        var (m, t, teams) = await CycleLeagueAsync();
        var order = new[] { teams[2], teams[0], teams[1] };

        var res = await SendAsync(HttpMethod.Post, Ties(t), m, TieBody(order));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/standings", m));
        var rows = body.GetProperty("groups")[0].GetProperty("rows");
        Assert.Equal("Equipa 3", rows[0].GetProperty("name").GetString());
        Assert.Equal("Equipa 1", rows[1].GetProperty("name").GetString());
        Assert.Equal("Equipa 2", rows[2].GetProperty("name").GetString());
        Assert.All(rows.EnumerateArray(), r => Assert.False(r.GetProperty("tied").GetBoolean()));
        Assert.All(rows.EnumerateArray(), r => Assert.True(r.GetProperty("decided").GetBoolean()));
        var decision = body.GetProperty("decisions")[0];
        Assert.True(decision.GetProperty("active").GetBoolean());
        Assert.Equal("Sorteio presencial", decision.GetProperty("reason").GetString());
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @T AND action = 'standings.tie_decided'", new { T = t.ToString() }));

    }

    [PgFact]
    public async Task A_tie_decision_needs_a_reason_a_real_tie_finished_games_and_the_manager()
    {
        var (m, t, teams) = await CycleLeagueAsync();
        var order = new[] { teams[0], teams[1], teams[2] };

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Ties(t), m, TieBody(order, "  "))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Ties(t), m, TieBody([teams[0]]))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, Ties(t), m, TieBody([teams[0], teams[1]]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, Ties(t), await SessionAsync("admin"), TieBody(order))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, Ties(t), await SessionAsync("manager"), TieBody(order))).StatusCode);

        // Com um jogo ainda por jogar o empate deixa de existir tal como estava: também não se decide.
        await SqlAsync("UPDATE games SET status = 'scheduled', home_goals = NULL, away_goals = NULL WHERE id = (SELECT id FROM games WHERE tournament_id = @T LIMIT 1)", new { T = t });
        var res = await SendAsync(HttpMethod.Post, Ties(t), m, TieBody(order));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [PgFact]
    public async Task A_decision_stops_applying_when_a_result_breaks_the_tie_and_can_be_removed()
    {
        var (m, t, teams) = await CycleLeagueAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, Ties(t), m, TieBody([teams[2], teams[0], teams[1]]))).StatusCode);

        await WinAsync(t, "Equipa 1", "Equipa 2", 4, 0);
        var body = await JsonOf(await SendAsync(HttpMethod.Get, Base(t) + "/standings", m));
        Assert.False(body.GetProperty("decisions")[0].GetProperty("active").GetBoolean());
        Assert.Equal("Equipa 1", body.GetProperty("groups")[0].GetProperty("rows")[0].GetProperty("name").GetString());
        Assert.All(body.GetProperty("groups")[0].GetProperty("rows").EnumerateArray(), r => Assert.False(r.GetProperty("decided").GetBoolean()));

        var id = body.GetProperty("decisions")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, Ties(t) + "/" + id, m)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, Ties(t) + "/" + id, m)).StatusCode);
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM tie_decisions WHERE tournament_id = @T", new { T = t }));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @T AND action = 'standings.tie_cleared'", new { T = t.ToString() }));
    }

    // ---------- 15b: equipa excluída por violar as regras (com 30 s para desfazer) ----------

    private static string Undo(Guid t, Guid team) => Base(t) + $"/teams/{team}/exclusion/undo";

    private async Task<(Who Manager, Guid Tournament, Guid Team)> ExcludedTeamAsync()
    {
        var m = await SessionAsync("manager");
        var t = await ClosedTournamentAsync(m, 4);
        await SendAsync(HttpMethod.Post, Base(t) + "/generation", m, LeagueSpec());
        var team = await TeamIdAsync(t, "Equipa 1");
        await SqlAsync(
            "UPDATE games SET status = 'finished', home_goals = 2, away_goals = 0 "
            + "WHERE id = (SELECT id FROM games WHERE tournament_id = @T AND (home_team_id = @X OR away_team_id = @X) LIMIT 1)",
            new { T = t, X = team });
        var res = await SendAsync(HttpMethod.Post, Withdraw(t, team), m,
            new { kind = "excluded", reason = "Jogador inscrito em duas equipas", rule = "Regra 4" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.False(string.IsNullOrEmpty((await JsonOf(res)).GetProperty("refundNotice").GetString()));
        return (m, t, team);
    }

    [PgFact]
    public async Task An_excluded_team_is_annulled_audited_and_its_players_are_only_told_after_the_undo_window()
    {
        var (_, t, team) = await ExcludedTeamAsync();
        // As equipas do teste não têm jogadores: junta dois para receberem o aviso.
        var p1 = await Seed.UserAsync(_db.Source);
        var p2 = await Seed.UserAsync(_db.Source);
        await Seed.MemberAsync(_db.Source, team, t, p1);
        await Seed.MemberAsync(_db.Source, team, t, p2);

        Assert.Equal("excluded", await ScalarAsync<string>("SELECT withdrawn_kind FROM teams WHERE id = @X", new { X = team }));
        Assert.Equal("Regra 4", await ScalarAsync<string>("SELECT excluded_rule FROM teams WHERE id = @X", new { X = team }));
        Assert.Equal(3, await ScalarAsync<int>(
            "SELECT count(*)::int FROM games WHERE tournament_id = @T AND status = 'cancelled' AND annulled_at IS NOT NULL AND (home_team_id = @X OR away_team_id = @X)",
            new { T = t, X = team }));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @T AND action = 'team.excluded'", new { T = team.ToString() }));

        // Dentro da janela ninguém é avisado.
        Assert.Equal(0, await TeamExclusionNotices.NotifyDueAsync(_db.Source, CancellationToken.None));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE type = 'team_excluded'"));

        // Passada a janela, os membros recebem o aviso (uma só vez).
        await SqlAsync("UPDATE teams SET withdrawn_at = now() - interval '1 minute' WHERE id = @X", new { X = team });
        Assert.Equal(1, await TeamExclusionNotices.NotifyDueAsync(_db.Source, CancellationToken.None));
        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT count(*)::int FROM notifications n JOIN team_members m ON m.user_id = n.user_id WHERE n.type = 'team_excluded' AND m.team_id = @X",
            new { X = team }));
        Assert.Contains("Regra violada: Regra 4", await ScalarAsync<string>("SELECT data->>'message' FROM notifications WHERE type = 'team_excluded' LIMIT 1"));
        Assert.Equal(0, await TeamExclusionNotices.NotifyDueAsync(_db.Source, CancellationToken.None));
    }

    [PgFact]
    public async Task The_manager_can_undo_an_exclusion_inside_the_window_and_nobody_is_told()
    {
        var (m, t, team) = await ExcludedTeamAsync();

        var res = await SendAsync(HttpMethod.Post, Undo(t, team), m);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.False(await ScalarAsync<bool>("SELECT withdrawn_at IS NOT NULL FROM teams WHERE id = @X", new { X = team }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T AND status = 'cancelled'", new { T = t }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM games WHERE tournament_id = @T AND status = 'finished' AND home_goals = 2", new { T = t }));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE target_id = @T AND action = 'team.exclusion_undone'", new { T = team.ToString() }));
        Assert.Equal(0, await TeamExclusionNotices.NotifyDueAsync(_db.Source, CancellationToken.None));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE type = 'team_excluded'"));

        // Já não há nada para desfazer.
        Assert.Equal("exclusion_undo_expired", (await JsonOf(await SendAsync(HttpMethod.Post, Undo(t, team), m))).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task Undoing_is_refused_after_the_window_if_a_game_changed_and_for_other_kinds_or_clubs()
    {
        var (m, t, team) = await ExcludedTeamAsync();

        var changed = await ScalarAsync<Guid>("SELECT id FROM games WHERE tournament_id = @T AND status = 'cancelled' LIMIT 1", new { T = t });
        await SqlAsync("UPDATE games SET admin_reason = 'mexido entretanto' WHERE id = @G", new { G = changed });
        var conflict = await SendAsync(HttpMethod.Post, Undo(t, team), m);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("exclusion_undo_conflict", (await JsonOf(conflict)).GetProperty("code").GetString());

        var other = await SessionAsync("manager");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, Undo(t, team), other)).StatusCode);

        await SqlAsync("UPDATE games SET admin_reason = 'Jogador inscrito em duas equipas' WHERE id = @G", new { G = changed });
        await SqlAsync("UPDATE teams SET withdrawn_at = now() - interval '1 minute' WHERE id = @X", new { X = team });
        var late = await SendAsync(HttpMethod.Post, Undo(t, team), m);
        Assert.Equal("exclusion_undo_expired", (await JsonOf(late)).GetProperty("code").GetString());

        var voluntary = await TeamIdAsync(t, "Equipa 2");
        await SendAsync(HttpMethod.Post, Withdraw(t, voluntary), m, new { kind = "voluntary", reason = "Desistência" });
        Assert.Equal("exclusion_undo_expired", (await JsonOf(await SendAsync(HttpMethod.Post, Undo(t, voluntary), m))).GetProperty("code").GetString());
    }

    // ---------- 15c-1: contestação da exclusão (líder) e decisão por dois admins ----------

    private HttpClient PlayerClient(Guid userId)
    {
        var client = NewClient();
        var tokens = _factory!.Services.GetRequiredService<TokenService>();
        var (token, _) = tokens.CreateAccessToken(new User { Id = userId, Role = UserRole.Player }, true);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Equipa excluída com líder e outro jogador que pagaram, já com a janela de desfazer terminada e os membros avisados.</summary>
    private async Task<(Guid Tournament, Guid Team, Guid Leader, Guid Other)> NotifiedExclusionAsync(bool paid = true)
    {
        var (_, t, team) = await ExcludedTeamAsync();
        var leader = await Seed.UserAsync(_db.Source);
        var other = await Seed.UserAsync(_db.Source);
        await SqlAsync("UPDATE teams SET host_user_id = @L, payment_mode = 'split', share_cents = 500 WHERE id = @X", new { L = leader, X = team });
        await Seed.MemberAsync(_db.Source, team, t, leader, paid: paid);
        await Seed.MemberAsync(_db.Source, team, t, other, paid: paid);
        await SqlAsync("UPDATE teams SET withdrawn_at = now() - interval '1 minute' WHERE id = @X", new { X = team });
        Assert.Equal(1, await TeamExclusionNotices.NotifyDueAsync(_db.Source, CancellationToken.None));
        return (t, team, leader, other);
    }

    [PgFact]
    public async Task The_leader_contests_and_two_different_admins_decide_it_and_an_accepted_contest_records_the_refund()
    {
        var (t, team, leader, other) = await NotifiedExclusionAsync();
        var asLeader = PlayerClient(leader);
        var asOther = PlayerClient(other);
        var url = $"/api/v1/teams/{team}/exclusion";

        var state = await JsonOf(await asLeader.GetAsync(url));
        Assert.True(state.GetProperty("canContest").GetBoolean());
        Assert.True(state.GetProperty("pinned").GetBoolean());
        Assert.Equal("Regra 4", state.GetProperty("rule").GetString());
        Assert.False((await JsonOf(await asOther.GetAsync(url))).GetProperty("canContest").GetBoolean());

        var contest = $"/api/v1/teams/{team}/contest";
        var longText = "A exclusão foi injusta porque o jogador estava inscrito só numa equipa.";
        Assert.Equal(HttpStatusCode.BadRequest, (await asLeader.PostAsJsonAsync(contest, new { message = "curto" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await asOther.PostAsJsonAsync(contest, new { message = longText })).StatusCode);
        var admin1 = await SessionAsync("admin");
        var admin2 = await SessionAsync("admin");
        _email.Sent.Clear();
        Assert.Equal(HttpStatusCode.Created, (await asLeader.PostAsJsonAsync(contest, new { message = longText })).StatusCode);
        Assert.Contains(_email.Sent, e => e.Subject.Contains("contestação", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(HttpStatusCode.Conflict, (await asLeader.PostAsJsonAsync(contest, new { message = longText })).StatusCode);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'team.contested' AND target_id = @T", new { T = team.ToString() }));
        Assert.True((await JsonOf(await asLeader.GetAsync(url))).GetProperty("pinned").GetBoolean());

        var list = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/team-contests?status=open", admin1));
        var item = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("team").GetProperty("id").GetGuid() == team);
        Assert.Equal("pending", item.GetProperty("status").GetString());
        Assert.Equal(1000, item.GetProperty("refundCents").GetInt32());
        var id = item.GetProperty("id").GetGuid();
        var baseUrl = $"/api/v1/staff/team-contests/{id}";

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, baseUrl + "/propose", admin1, new { decision = "accept", note = "" })).StatusCode);
        var noReauth = await SessionAsync("admin", reauth: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, baseUrl + "/propose", noReauth, new { decision = "accept", note = "Ok" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, baseUrl + "/propose", admin1, new { decision = "accept", note = "A exclusão não se justificava." })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, baseUrl + "/propose", admin2, new { decision = "reject", note = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, baseUrl + "/confirm", admin1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, baseUrl + "/oppose", admin1)).StatusCode);

        // O 2.º admin contraria: volta a pendente e a proposta desaparece.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, baseUrl + "/oppose", admin2, new { note = "Quero rever" })).StatusCode);
        Assert.Equal("pending", await ScalarAsync<string>("SELECT status FROM team_contests WHERE id = @I", new { I = id }));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, baseUrl + "/confirm", admin1)).StatusCode);

        // Agora o admin 2 propõe e o admin 1 confirma.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, baseUrl + "/propose", admin2, new { decision = "accept", note = "Reconhecemos o erro." })).StatusCode);
        var done = await SendAsync(HttpMethod.Post, baseUrl + "/confirm", admin1);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(1000, (await JsonOf(done)).GetProperty("refundCents").GetInt32());

        Assert.Equal("excluded", await ScalarAsync<string>("SELECT withdrawn_kind FROM teams WHERE id = @X", new { X = team }));
        Assert.Equal(1000, await ScalarAsync<int>("SELECT amount_cents FROM refunds_due WHERE team_id = @X AND status = 'pending'", new { X = team }));
        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT count(*)::int FROM notifications n JOIN team_members m ON m.user_id = n.user_id AND m.team_id = @X WHERE n.type = 'team_contest_decided'", new { X = team }));
        Assert.Contains("aceite", await ScalarAsync<string>("SELECT data->>'message' FROM notifications WHERE type = 'team_contest_decided' LIMIT 1"));
        foreach (var action in new[] { "team.contest_proposed", "team.contest_proposal_opposed", "team.contest_accepted" })
        {
            Assert.True(await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = @A AND target_id = @T", new { A = action, T = team.ToString() }) >= 1, action);
        }

        var after = await JsonOf(await asLeader.GetAsync(url));
        Assert.False(after.GetProperty("pinned").GetBoolean());
        Assert.Equal("accepted", after.GetProperty("contest").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, baseUrl + "/confirm", admin2)).StatusCode);

        // O gestor vê o estado da contestação na lista de equipas.
        var roster = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{t}/roster", admin1));
        Assert.Equal("accepted", roster.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("id").GetGuid() == team).GetProperty("contest").GetProperty("status").GetString());
    }

    [PgFact]
    public async Task A_rejected_contest_keeps_the_exclusion_without_a_refund()
    {
        var (_, team, leader, _) = await NotifiedExclusionAsync();
        var asLeader = PlayerClient(leader);
        await asLeader.PostAsJsonAsync($"/api/v1/teams/{team}/contest", new { message = "Peço que revejam a exclusão da nossa equipa, por favor." });
        var admin1 = await SessionAsync("admin");
        var admin2 = await SessionAsync("admin");
        var id = await ScalarAsync<Guid>("SELECT id FROM team_contests WHERE team_id = @X", new { X = team });
        await SendAsync(HttpMethod.Post, $"/api/v1/staff/team-contests/{id}/propose", admin1, new { decision = "reject", note = "A regra foi mesmo violada." });
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/team-contests/{id}/confirm", admin2)).StatusCode);

        Assert.Equal("rejected", await ScalarAsync<string>("SELECT status FROM team_contests WHERE id = @I", new { I = id }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM refunds_due WHERE team_id = @X", new { X = team }));
        Assert.Contains("rejeitada", await ScalarAsync<string>("SELECT data->>'message' FROM notifications WHERE type = 'team_contest_decided' LIMIT 1"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'team.contest_rejected' AND target_id = @T", new { T = team.ToString() }));
    }

    [PgFact]
    public async Task Declining_a_late_or_unpaid_exclusion_cannot_be_contested()
    {
        var (_, team, leader, other) = await NotifiedExclusionAsync();
        var asLeader = PlayerClient(leader);
        var msg = "Peço que revejam a exclusão da nossa equipa, por favor.";

        // Recusar contestar: o aviso fixo sai e já não se contesta.
        Assert.Equal(HttpStatusCode.Forbidden, (await PlayerClient(other).PostAsync($"/api/v1/teams/{team}/contest/decline", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await asLeader.PostAsync($"/api/v1/teams/{team}/contest/decline", null)).StatusCode);
        var state = await JsonOf(await asLeader.GetAsync($"/api/v1/teams/{team}/exclusion"));
        Assert.False(state.GetProperty("pinned").GetBoolean());
        Assert.False(state.GetProperty("canContest").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await asLeader.PostAsJsonAsync($"/api/v1/teams/{team}/contest", new { message = msg })).StatusCode);

        // Passados 7 dias já não se contesta.
        var (_, late, lateLeader, _) = await NotifiedExclusionAsync();
        await SqlAsync("UPDATE teams SET withdrawn_at = now() - interval '8 days' WHERE id = @X", new { X = late });
        var lateState = await JsonOf(await PlayerClient(lateLeader).GetAsync($"/api/v1/teams/{late}/exclusion"));
        Assert.False(lateState.GetProperty("canContest").GetBoolean());
        Assert.False(lateState.GetProperty("pinned").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await PlayerClient(lateLeader).PostAsJsonAsync($"/api/v1/teams/{late}/contest", new { message = msg })).StatusCode);

        // Equipa em que ninguém pagou: não há contestação.
        var (_, free, freeLeader, _) = await NotifiedExclusionAsync(paid: false);
        var freeState = await JsonOf(await PlayerClient(freeLeader).GetAsync($"/api/v1/teams/{free}/exclusion"));
        Assert.False(freeState.GetProperty("canContest").GetBoolean());
        Assert.False(freeState.GetProperty("pinned").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await PlayerClient(freeLeader).PostAsJsonAsync($"/api/v1/teams/{free}/contest", new { message = msg })).StatusCode);
    }
}
