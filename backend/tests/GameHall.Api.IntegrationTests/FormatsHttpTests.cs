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

/// <summary>Fase 14a: pré-visualização da eliminatória pela API de verdade (só leitura, sem gravar nada).</summary>
[Collection("Api")]
public class FormatsHttpTests : IAsyncLifetime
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

    private const string Url = "/api/v1/staff/formats/knockout/preview";

    [PgFact]
    public async Task Preview_builds_the_bracket_for_a_manager_and_does_not_write_anything()
    {
        var m = await SessionAsync("manager");
        var games = await ScalarAsync<int>("SELECT count(*)::int FROM games");

        var res = await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 6, thirdPlace = true });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.Equal(8, body.GetProperty("size").GetInt32());
        Assert.Equal(6, body.GetProperty("matchCount").GetInt32());
        Assert.Equal(2, body.GetProperty("byes").GetArrayLength());
        Assert.Equal("Equipa 1", body.GetProperty("byes")[0].GetString());
        Assert.Equal(3, body.GetProperty("rounds").GetArrayLength());
        Assert.Equal(games, await ScalarAsync<int>("SELECT count(*)::int FROM games"));
    }

    [PgFact]
    public async Task Preview_with_a_seed_is_repeatable_and_manual_byes_are_checked()
    {
        var a = await SessionAsync("admin");

        var first = await JsonOf(await SendAsync(HttpMethod.Post, Url, a, new { teamCount = 11, byeMode = "random", pairing = "random", seed = 5 }));
        var second = await JsonOf(await SendAsync(HttpMethod.Post, Url, a, new { teamCount = 11, byeMode = "random", pairing = "random", seed = 5 }));
        Assert.Equal(first.GetProperty("rounds").ToString(), second.GetProperty("rounds").ToString());
        Assert.Equal(5, first.GetProperty("seed").GetInt32());

        var manual = await SendAsync(HttpMethod.Post, Url, a, new { teams = new[] { "A", "B", "C", "D", "E", "F" }, byeMode = "manual", byeTeams = new[] { "E", "F" } });
        Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        Assert.Equal("E", (await JsonOf(manual)).GetProperty("byes")[0].GetString());

        var wrong = await SendAsync(HttpMethod.Post, Url, a, new { teamCount = 6, byeMode = "manual", byeTeams = new[] { "Equipa 1" } });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("wrong_bye_count", (await JsonOf(wrong)).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task Preview_validates_input_and_needs_an_active_staff_session()
    {
        var m = await SessionAsync("manager");

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Url, m, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 8, byeMode = "x" })).StatusCode);
        var third = await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 3, thirdPlace = true });
        Assert.Equal("third_place_unavailable", (await JsonOf(third)).GetProperty("code").GetString());

        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, Url, null, new { teamCount = 8 })).StatusCode);
        var pending = await SessionAsync("manager", active: false);
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, Url, pending, new { teamCount = 8 })).StatusCode);
    }

    private const string LeagueUrl = "/api/v1/staff/formats/league/preview";

    [PgFact]
    public async Task League_preview_builds_the_rounds_and_validates_input()
    {
        var m = await SessionAsync("manager");
        var games = await ScalarAsync<int>("SELECT count(*)::int FROM games");

        var res = await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 5, legs = 2 });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.Equal(20, body.GetProperty("matchCount").GetInt32());
        Assert.Equal(5, body.GetProperty("roundsPerLeg").GetInt32());
        Assert.Equal(10, body.GetProperty("rounds").GetArrayLength());
        Assert.Equal("Equipa 1", body.GetProperty("rounds")[0].GetProperty("rest").GetString());
        Assert.Equal(games, await ScalarAsync<int>("SELECT count(*)::int FROM games"));

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 4, order = "x" })).StatusCode);
        var legs = await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 4, legs = 3 });
        Assert.Equal("invalid_legs", (await JsonOf(legs)).GetProperty("code").GetString());
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, LeagueUrl, null, new { teamCount = 4 })).StatusCode);

        var seeded = await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 7, order = "random", seed = 9 });
        var again = await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 7, order = "random", seed = 9 });
        Assert.Equal((await JsonOf(seeded)).GetProperty("rounds").ToString(), (await JsonOf(again)).GetProperty("rounds").ToString());
    }

    [PgFact]
    public async Task Preview_in_two_legs_keeps_a_single_final_and_hosting_can_be_swapped_or_drawn()
    {
        var m = await SessionAsync("manager");

        var res = await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 8, twoLegs = true, thirdPlace = true });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.True(body.GetProperty("twoLegs").GetBoolean());
        Assert.Equal(14, body.GetProperty("matchCount").GetInt32());
        var last = body.GetProperty("rounds")[2].GetProperty("matches");
        Assert.Equal(0, last[0].GetProperty("leg").GetInt32());
        Assert.True(last[0].GetProperty("thirdPlace").GetBoolean());
        var first = body.GetProperty("rounds")[0].GetProperty("matches");
        Assert.Equal(1, first[0].GetProperty("leg").GetInt32());
        Assert.Equal(2, first[4].GetProperty("leg").GetInt32());

        var swapped = await JsonOf(await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 8, twoLegs = true, swapTies = new[] { 1 } }));
        Assert.Equal("Equipa 8", swapped.GetProperty("rounds")[0].GetProperty("matches")[0].GetProperty("home").GetProperty("team").GetString());

        var drawA = await JsonOf(await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 16, twoLegs = true, hosting = "draw", seed = 3 }));
        var drawB = await JsonOf(await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 16, twoLegs = true, hosting = "draw", seed = 3 }));
        Assert.Equal(drawA.GetProperty("rounds").ToString(), drawB.GetProperty("rounds").ToString());

        var badSwap = await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 8, twoLegs = true, swapTies = new[] { 7 } });
        Assert.Equal("invalid_swap", (await JsonOf(badSwap)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Url, m, new { teamCount = 8, twoLegs = true, hosting = "x" })).StatusCode);
    }

    [PgFact]
    public async Task League_preview_with_a_game_limit_lists_valid_limits_and_refuses_impossible_ones()
    {
        var m = await SessionAsync("manager");

        var res = await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 7, gameLimit = 4, order = "random", seed = 3 });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.Equal(14, body.GetProperty("matchCount").GetInt32());
        Assert.Equal(4, body.GetProperty("gameLimit").GetInt32());
        Assert.Equal("2,4,6", string.Join(",", body.GetProperty("validLimits").EnumerateArray().Select(x => x.GetInt32())));
        Assert.True(body.GetProperty("rounds").GetArrayLength() <= 5);

        var again = await JsonOf(await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 7, gameLimit = 4, order = "random", seed = 3 }));
        Assert.Equal(body.GetProperty("rounds").ToString(), again.GetProperty("rounds").ToString());

        var odd = await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 7, gameLimit = 3 });
        Assert.Equal(HttpStatusCode.BadRequest, odd.StatusCode);
        Assert.Equal("invalid_game_limit", (await JsonOf(odd)).GetProperty("code").GetString());

        var legs = await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 8, gameLimit = 3, legs = 2 });
        Assert.Equal("limit_with_two_legs", (await JsonOf(legs)).GetProperty("code").GetString());

        var full = await JsonOf(await SendAsync(HttpMethod.Post, LeagueUrl, m, new { teamCount = 5 }));
        Assert.Equal("2,4", string.Join(",", full.GetProperty("validLimits").EnumerateArray().Select(x => x.GetInt32())));
    }

    private const string GroupsUrl = "/api/v1/staff/formats/groups/preview";

    [PgFact]
    public async Task Groups_preview_draws_balanced_groups_accepts_manual_groups_and_validates()
    {
        var m = await SessionAsync("manager");
        var games = await ScalarAsync<int>("SELECT count(*)::int FROM games");

        var res = await SendAsync(HttpMethod.Post, GroupsUrl, m, new { teamCount = 10, groupCount = 3, seed = 4 });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.Equal(12, body.GetProperty("matchCount").GetInt32());
        Assert.Equal(3, body.GetProperty("groups").GetArrayLength());
        Assert.Equal(4, body.GetProperty("groups")[0].GetProperty("teams").GetArrayLength());
        Assert.Equal("Grupo A", body.GetProperty("groups")[0].GetProperty("name").GetString());
        Assert.Equal(5, body.GetProperty("validGroupCounts").GetArrayLength());

        var again = await JsonOf(await SendAsync(HttpMethod.Post, GroupsUrl, m, new { teamCount = 10, groupCount = 3, seed = 4 }));
        Assert.Equal(body.GetProperty("groups").ToString(), again.GetProperty("groups").ToString());

        var manual = await SendAsync(HttpMethod.Post, GroupsUrl, m, new
        {
            distribution = "manual", legs = 2,
            groups = new[] { new[] { "A", "B", "C" }, new[] { "D", "E", "F" } },
        });
        Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        Assert.Equal(12, (await JsonOf(manual)).GetProperty("matchCount").GetInt32());

        var unbalanced = await SendAsync(HttpMethod.Post, GroupsUrl, m, new
        {
            distribution = "manual", groups = new[] { new[] { "A", "B", "C", "D" }, new[] { "E", "F" } },
        });
        Assert.Equal("unbalanced_groups", (await JsonOf(unbalanced)).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, GroupsUrl, m, new { teamCount = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, GroupsUrl, m, new { teamCount = 10, groupCount = 3, distribution = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, GroupsUrl, m, new { distribution = "manual" })).StatusCode);
        var tooMany = await SendAsync(HttpMethod.Post, GroupsUrl, m, new { teamCount = 5, groupCount = 3 });
        Assert.Equal("invalid_group_count", (await JsonOf(tooMany)).GetProperty("code").GetString());
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, GroupsUrl, null, new { teamCount = 8, groupCount = 2 })).StatusCode);
        Assert.Equal(games, await ScalarAsync<int>("SELECT count(*)::int FROM games"));
    }

    private const string AdvanceUrl = "/api/v1/staff/formats/groups/advance/preview";

    [PgFact]
    public async Task Group_advance_preview_builds_the_bracket_with_group_places_and_validates()
    {
        var m = await SessionAsync("manager");
        var games = await ScalarAsync<int>("SELECT count(*)::int FROM games");

        var res = await SendAsync(HttpMethod.Post, AdvanceUrl, m, new { teamCount = 10, groupCount = 3, perGroup = 2, seed = 4 });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.Equal(6, body.GetProperty("qualified").GetInt32());
        Assert.Equal(8, body.GetProperty("size").GetInt32());
        Assert.Equal(2, body.GetProperty("byes").GetArrayLength());
        Assert.Equal(0, body.GetProperty("sameGroupFirstRound").GetInt32());
        Assert.Equal(5, body.GetProperty("matchCount").GetInt32());
        Assert.Equal(2, body.GetProperty("validPerGroup").GetArrayLength());
        Assert.StartsWith("1.º Grupo", body.GetProperty("byes")[0].GetString());

        var thirds = await JsonOf(await SendAsync(HttpMethod.Post, AdvanceUrl, m, new { teamCount = 12, groupCount = 4, perGroup = 2, extraBest = 0, byeMode = "random", seed = 2 }));
        Assert.Equal(8, thirds.GetProperty("qualified").GetInt32());

        Assert.Equal("invalid_per_group", (await JsonOf(await SendAsync(HttpMethod.Post, AdvanceUrl, m, new { teamCount = 4, groupCount = 2, perGroup = 2 }))).GetProperty("code").GetString());
        Assert.Equal("invalid_group_count", (await JsonOf(await SendAsync(HttpMethod.Post, AdvanceUrl, m, new { teamCount = 5, groupCount = 3 }))).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, AdvanceUrl, m, new { teamCount = 8 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, AdvanceUrl, m, new { teamCount = 8, groupCount = 2, byeMode = "x" })).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, AdvanceUrl, null, new { teamCount = 8, groupCount = 2 })).StatusCode);
        Assert.Equal(games, await ScalarAsync<int>("SELECT count(*)::int FROM games"));
    }

    private const string LeagueAdvanceUrl = "/api/v1/staff/formats/league/advance/preview";

    [PgFact]
    public async Task League_advance_preview_seeds_the_top_teams_and_validates()
    {
        var m = await SessionAsync("manager");
        var games = await ScalarAsync<int>("SELECT count(*)::int FROM games");

        var res = await SendAsync(HttpMethod.Post, LeagueAdvanceUrl, m, new { teamCount = 12, topK = 6, seed = 3 });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.Equal(6, body.GetProperty("qualified").GetInt32());
        Assert.Equal(8, body.GetProperty("size").GetInt32());
        Assert.Equal(5, body.GetProperty("matchCount").GetInt32());
        Assert.Equal("1.º classificado", body.GetProperty("byes")[0].GetString());
        Assert.Equal(11, body.GetProperty("validTopK").GetArrayLength());

        var withThird = await JsonOf(await SendAsync(HttpMethod.Post, LeagueAdvanceUrl, m, new { teamCount = 8, topK = 4, thirdPlace = true }));
        Assert.Equal(4, withThird.GetProperty("matchCount").GetInt32());

        Assert.Equal("invalid_top_k", (await JsonOf(await SendAsync(HttpMethod.Post, LeagueAdvanceUrl, m, new { teamCount = 8, topK = 9 }))).GetProperty("code").GetString());
        Assert.Equal("third_place_unavailable", (await JsonOf(await SendAsync(HttpMethod.Post, LeagueAdvanceUrl, m, new { teamCount = 8, topK = 3, thirdPlace = true }))).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, LeagueAdvanceUrl, m, new { teamCount = 8 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, LeagueAdvanceUrl, m, new { teamCount = 8, topK = 4, byeMode = "x" })).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, LeagueAdvanceUrl, null, new { teamCount = 8, topK = 4 })).StatusCode);
        Assert.Equal(games, await ScalarAsync<int>("SELECT count(*)::int FROM games"));
    }

    private const string StandingsUrl = "/api/v1/staff/formats/standings/preview";
    private const string TieUrl = "/api/v1/staff/formats/tie/preview";

    [PgFact]
    public async Task Standings_preview_ranks_teams_flags_ties_and_validates()
    {
        var m = await SessionAsync("manager");
        var games = await ScalarAsync<int>("SELECT count(*)::int FROM games");
        var played = new[]
        {
            new { home = "X", away = "P", homeGoals = 2, awayGoals = 1 },
            new { home = "Q", away = "Y", homeGoals = 1, awayGoals = 2 },
        };

        var neutral = await JsonOf(await SendAsync(HttpMethod.Post, StandingsUrl, m, new { teams = new[] { "X", "Y", "P", "Q" }, games = played, qualifyCount = 1 }));
        Assert.True(neutral.GetProperty("neutral").GetBoolean());
        Assert.True(neutral.GetProperty("needsManualDecision").GetBoolean());
        Assert.True(neutral.GetProperty("boundaryTied").GetBoolean());
        Assert.Equal(4, neutral.GetProperty("rows").GetArrayLength());
        Assert.Equal(6, neutral.GetProperty("criteria").GetArrayLength());

        var real = await JsonOf(await SendAsync(HttpMethod.Post, StandingsUrl, m, new { teams = new[] { "X", "Y", "P", "Q" }, games = played, neutral = false, qualifyCount = 1 }));
        Assert.False(real.GetProperty("needsManualDecision").GetBoolean());
        Assert.False(real.GetProperty("boundaryTied").GetBoolean());
        Assert.Equal("Y", real.GetProperty("rows")[0].GetProperty("team").GetString());
        Assert.True(real.GetProperty("rows")[0].GetProperty("qualified").GetBoolean());
        Assert.False(real.GetProperty("rows")[1].GetProperty("qualified").GetBoolean());
        Assert.Equal(8, real.GetProperty("criteria").GetArrayLength());

        var unknown = await SendAsync(HttpMethod.Post, StandingsUrl, m, new { teams = new[] { "X", "Y" }, games = new[] { new { home = "X", away = "Z", homeGoals = 1, awayGoals = 0 } } });
        Assert.Equal("invalid_game", (await JsonOf(unknown)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, StandingsUrl, m, new { teams = new[] { "X" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, StandingsUrl, m, new { teams = new[] { "X", "Y" }, qualifyCount = 0 })).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, StandingsUrl, null, new { teams = new[] { "X", "Y" } })).StatusCode);
        Assert.Equal(games, await ScalarAsync<int>("SELECT count(*)::int FROM games"));
    }

    [PgFact]
    public async Task Tie_preview_decides_by_result_extra_time_then_penalties_and_validates()
    {
        var m = await SessionAsync("manager");

        var aggregate = await JsonOf(await SendAsync(HttpMethod.Post, TieUrl, m, new { teamA = "A", teamB = "B", legs = new[] { new { a = 1, b = 0 }, new { a = 0, b = 2 } } }));
        Assert.Equal("B", aggregate.GetProperty("winner").GetString());
        Assert.Equal("aggregate", aggregate.GetProperty("decidedBy").GetString());

        var level = await JsonOf(await SendAsync(HttpMethod.Post, TieUrl, m, new { teamA = "A", teamB = "B", legs = new[] { new { a = 1, b = 1 } } }));
        Assert.Equal("extra_time", level.GetProperty("needs").GetString());

        var direct = await JsonOf(await SendAsync(HttpMethod.Post, TieUrl, m, new { teamA = "A", teamB = "B", legs = new[] { new { a = 1, b = 1 } }, extraTimeEnabled = false }));
        Assert.Equal("penalties", direct.GetProperty("needs").GetString());

        var pens = await JsonOf(await SendAsync(HttpMethod.Post, TieUrl, m, new
        {
            teamA = "A", teamB = "B", legs = new[] { new { a = 1, b = 1 } }, extraTime = new { a = 0, b = 0 }, penalties = new { a = 4, b = 3 },
        }));
        Assert.Equal(("A", "penalties"), (pens.GetProperty("winner").GetString(), pens.GetProperty("decidedBy").GetString()));

        var early = await SendAsync(HttpMethod.Post, TieUrl, m, new { teamA = "A", teamB = "B", legs = new[] { new { a = 1, b = 1 } }, penalties = new { a = 4, b = 3 } });
        Assert.Equal("penalties_before_extra_time", (await JsonOf(early)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, TieUrl, m, new { teamA = "A", teamB = "B" })).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, TieUrl, null, new { teamA = "A", teamB = "B", legs = new[] { new { a = 1, b = 0 } } })).StatusCode);
    }

    private const string ProposalsUrl = "/api/v1/staff/formats/proposals/preview";

    [PgFact]
    public async Task Proposals_preview_lists_alternatives_warns_about_capacity_and_validates()
    {
        var m = await SessionAsync("manager");
        var games = await ScalarAsync<int>("SELECT count(*)::int FROM games");

        var knock = await JsonOf(await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 8, format = "knockout" }));
        Assert.Equal(2, knock.GetProperty("proposals").GetArrayLength());
        Assert.Equal(7, knock.GetProperty("proposals")[0].GetProperty("totalGames").GetInt32());
        Assert.Equal(13, knock.GetProperty("proposals")[1].GetProperty("totalGames").GetInt32());

        var groups = await JsonOf(await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 12, format = "groups" }));
        Assert.InRange(groups.GetProperty("proposals").GetArrayLength(), 1, 3);
        Assert.True(groups.GetProperty("proposals")[0].GetProperty("config").GetProperty("groupCount").GetInt32() >= 2);

        // F7, margem por defeito (20 min): 85 min por jogo; dois dias das 10:00 às 19:00 = 6 + 6 jogos num campo.
        var days = new[] { new { start = "10:00", end = "19:00" }, new { start = "10:00", end = "19:00" } };
        var cap = await JsonOf(await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 12, format = "league", modality = "f7", fields = 1, days }));
        Assert.Equal(12, cap.GetProperty("capacity").GetInt32());
        Assert.Equal(85, cap.GetProperty("slotMinutes").GetInt32());
        Assert.Equal(2, cap.GetProperty("gamesPerFieldPerDay").GetArrayLength());
        Assert.Equal(2, cap.GetProperty("proposals").GetArrayLength());
        Assert.Equal("Liga, 2 jogos por equipa", cap.GetProperty("proposals")[0].GetProperty("title").GetString());

        var noMargin = await JsonOf(await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 12, format = "league", modality = "f7", fields = 2, marginMinutes = 0, days }));
        Assert.Equal(65, noMargin.GetProperty("slotMinutes").GetInt32());
        Assert.Equal(32, noMargin.GetProperty("capacity").GetInt32()); // 540 ÷ 65 = 8 jogos por campo e dia, × 2 dias × 2 campos

        Assert.Equal("invalid_team_count", (await JsonOf(await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 1, format = "league" }))).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 8 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 8, format = "knockout", modality = "f7" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 8, format = "knockout", modality = "x", fields = 1, days })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, ProposalsUrl, m, new { teamCount = 8, format = "knockout", modality = "f7", fields = 1, days = new[] { new { start = "19:00", end = "10:00" } } })).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, ProposalsUrl, null, new { teamCount = 8, format = "league" })).StatusCode);
        Assert.Equal(games, await ScalarAsync<int>("SELECT count(*)::int FROM games"));
    }
}
