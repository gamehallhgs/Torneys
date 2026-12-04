using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Autorização pela API de verdade (o programa completo, contra uma base de dados nova). Os tokens são criados
/// com o TokenService, como o login faz, para não depender do envio de emails.
/// </summary>
[Collection("Api")]
public class AuthorizationHttpTests : IAsyncLifetime
{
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
        _factory = new WebApplicationFactory<Program>();
        _ = _factory.Server;   // a fábrica é preguiçosa: arranca já (e migra) antes de os testes semearem dados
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

    private HttpClient Client(Guid? user = null, bool legalOk = true)
    {
        var client = _factory!.CreateClient();
        if (user is not null)
        {
            var tokens = _factory.Services.GetRequiredService<TokenService>();
            var (token, _) = tokens.CreateAccessToken(new User { Id = user.Value, Role = UserRole.Player }, legalOk);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    [PgFact]
    public async Task Health_is_public()
    {
        var res = await Client().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [PgTheory]
    [InlineData("/api/v1/tournaments")]
    [InlineData("/api/v1/notifications")]
    [InlineData("/api/v1/notifications/unread-count")]
    [InlineData("/api/v1/my/teams")]
    [InlineData("/api/v1/me")]
    public async Task Everything_needs_a_session(string url)
    {
        var res = await Client().GetAsync(url);

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [PgFact]
    public async Task Without_accepting_the_current_terms_only_the_account_endpoints_work()
    {
        var u = await Seed.UserAsync(_db.Source);
        var client = Client(u, legalOk: false);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/tournaments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/notifications")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
    }

    [PgFact]
    public async Task A_valid_session_reads_tournaments_and_its_own_profile()
    {
        var u = await Seed.UserAsync(_db.Source);
        var client = Client(u);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/tournaments")).StatusCode);
        var me = await client.GetFromJsonAsync<UserDto>("/api/v1/me");
        Assert.Equal(u, me!.Id);
        Assert.True(me.PushEnabled);
    }

    [PgFact]
    public async Task A_forged_or_wrong_signed_token_is_refused()
    {
        var client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "eyJhbGciOiJIUzI1NiJ9.e30.assinatura-falsa");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
    }

    [PgFact]
    public async Task Players_cannot_touch_other_players_notifications()
    {
        var a = await Seed.UserAsync(_db.Source);
        var b = await Seed.UserAsync(_db.Source);
        var id = Guid.NewGuid();
        await Dapper.SqlMapper.ExecuteAsync(
            await _db.Source.OpenConnectionAsync(),
            "INSERT INTO notifications (id, user_id, type, data) VALUES (@Id, @U, 'game_changed', '{\"tournamentId\":\"00000000-0000-0000-0000-000000000001\",\"tournamentName\":\"x\",\"title\":\"t\",\"message\":\"m\"}'::jsonb)",
            new { Id = id, U = a });

        var res = await Client(b).DeleteAsync($"/api/v1/notifications/{id}");

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var mine = await Client(a).GetFromJsonAsync<NotificationList>("/api/v1/notifications");
        Assert.Single(mine!.Items);
    }

    private sealed record NotificationList(int UnreadCount, List<object> Items);

    [PgFact]
    public async Task Only_the_leader_can_manage_the_team_and_outsiders_cannot_use_invites()
    {
        var host = await Seed.UserAsync(_db.Source);
        var other = await Seed.UserAsync(_db.Source);
        var t = await Seed.TournamentAsync(_db.Source);
        var team = await Seed.TeamAsync(_db.Source, t, host);
        var client = Client(other);

        var regen = await client.PostAsync($"/api/v1/teams/{team}/invite-code/regenerate", null);
        var close = await client.PostAsJsonAsync($"/api/v1/teams/{team}/close", new { paymentMode = "split" });
        var disband = await client.PostAsync($"/api/v1/teams/{team}/disband", null);
        var accept = await client.PostAsync($"/api/v1/invites/{Guid.NewGuid()}/accept", null);

        Assert.True((int)regen.StatusCode is 403 or 404, regen.StatusCode.ToString());
        Assert.True((int)close.StatusCode is 403 or 404, close.StatusCode.ToString());
        Assert.True((int)disband.StatusCode is 403 or 404, disband.StatusCode.ToString());
        Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
        Assert.Equal(host, await Dapper.SqlMapper.ExecuteScalarAsync<Guid>(
            await _db.Source.OpenConnectionAsync(), "SELECT host_user_id FROM teams WHERE id = @Id", new { Id = team }));
    }

    [PgFact]
    public async Task Push_switch_and_device_tokens_belong_to_the_caller()
    {
        var a = await Seed.UserAsync(_db.Source);
        var b = await Seed.UserAsync(_db.Source);
        var token = "token-do-telemovel-0123456789abcdef";

        Assert.Equal(HttpStatusCode.NoContent, (await Client(a).PostAsJsonAsync("/api/v1/me/devices", new { token, platform = "android" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Client(a).PostAsJsonAsync("/api/v1/me/devices", new { token = "curto", platform = "android" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Client(a).PostAsJsonAsync("/api/v1/me/devices", new { token, platform = "windows" })).StatusCode);

        // Outro utilizador não apaga o token do primeiro.
        await Client(b).PostAsJsonAsync("/api/v1/me/devices/remove", new { token });
        Assert.Equal(1, await Dapper.SqlMapper.ExecuteScalarAsync<int>(
            await _db.Source.OpenConnectionAsync(), "SELECT count(*)::int FROM device_tokens WHERE user_id = @U", new { U = a }));

        var off = await Client(a).PutAsJsonAsync("/api/v1/me/push", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False((await off.Content.ReadFromJsonAsync<UserDto>())!.PushEnabled);

        await Client(a).PostAsJsonAsync("/api/v1/me/devices/remove", new { token });
        Assert.Equal(0, await Dapper.SqlMapper.ExecuteScalarAsync<int>(
            await _db.Source.OpenConnectionAsync(), "SELECT count(*)::int FROM device_tokens WHERE user_id = @U", new { U = a }));
    }

    [PgFact]
    public async Task Next_games_endpoint_needs_a_session_and_returns_the_shape()
    {
        var u = await Seed.UserAsync(_db.Source);
        var t = await Seed.TournamentAsync(_db.Source, status: "ongoing");

        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().GetAsync($"/api/v1/tournaments/{t}/next-games")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(u).GetAsync($"/api/v1/tournaments/{Guid.NewGuid()}/next-games")).StatusCode);
        var ok = await Client(u).GetAsync($"/api/v1/tournaments/{t}/next-games");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("\"next\":null", await ok.Content.ReadAsStringAsync());
    }

    [PgFact]
    public async Task The_tournament_cover_needs_a_session_and_the_summary_says_whether_there_is_one()
    {
        var u = await Seed.UserAsync(_db.Source);
        var t = await Seed.TournamentAsync(_db.Source);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().GetAsync($"/api/v1/tournaments/{t}/cover")).StatusCode);
        var none = await Client(u).GetAsync($"/api/v1/tournaments/{t}/cover?size=thumb");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Contains("cover_not_found", await none.Content.ReadAsStringAsync());
        Assert.Contains("\"hasCover\":false", await Client(u).GetStringAsync($"/api/v1/tournaments/{t}"));

        await Dapper.SqlMapper.ExecuteAsync(
            await _db.Source.OpenConnectionAsync(), "UPDATE tournaments SET cover_key = @K WHERE id = @Id", new { K = Guid.NewGuid(), Id = t });
        Assert.Contains("\"hasCover\":true", await Client(u).GetStringAsync($"/api/v1/tournaments/{t}"));
        // A chave existe mas o ficheiro não: responde 404, não rebenta.
        Assert.Equal(HttpStatusCode.NotFound, (await Client(u).GetAsync($"/api/v1/tournaments/{t}/cover")).StatusCode);
    }

    [PgFact]
    public async Task The_tournament_detail_lists_the_other_venues_in_order()
    {
        var u = await Seed.UserAsync(_db.Source);
        var t = await Seed.TournamentAsync(_db.Source);
        Assert.Contains("\"otherVenues\":[]", await Client(u).GetStringAsync($"/api/v1/tournaments/{t}"));

        var conn = await _db.Source.OpenConnectionAsync();
        foreach (var (name, pos) in new[] { ("Campo B", 1), ("Pavilhão A", 0) })
        {
            await Dapper.SqlMapper.ExecuteAsync(conn,
                """
                WITH v AS (
                  INSERT INTO venues (id, club_id, name, address, district, municipality)
                  SELECT gen_random_uuid(), club_id, @Name, 'Rua do Desporto 12', 'Porto', 'Matosinhos' FROM tournaments WHERE id = @T
                  RETURNING id)
                INSERT INTO tournament_extra_venues (tournament_id, venue_id, position) SELECT @T, id, @Pos FROM v
                """,
                new { T = t, Name = name, Pos = (short)pos });
        }

        var json = await Client(u).GetStringAsync($"/api/v1/tournaments/{t}");
        Assert.True(json.IndexOf("Pavilhão A", StringComparison.Ordinal) < json.IndexOf("Campo B", StringComparison.Ordinal));
        Assert.Contains("\"address\":\"Rua do Desporto 12\"", json);
    }

    [PgFact]
    public async Task A_tournament_without_a_maximum_never_shows_as_full_and_reports_no_limit()
    {
        var u = await Seed.UserAsync(_db.Source);
        var t = await Seed.TournamentAsync(_db.Source, maxTeams: 2);
        await Dapper.SqlMapper.ExecuteAsync(await _db.Source.OpenConnectionAsync(), "UPDATE tournaments SET max_teams = NULL, min_teams = 6 WHERE id = @Id", new { Id = t });
        // 3 equipas com vaga confirmada: com máximo 2 estaria cheio.
        for (var i = 0; i < 3; i++)
        {
            await Seed.TeamAsync(_db.Source, t, confirmed: true);
        }

        var json = await Client(u).GetStringAsync($"/api/v1/tournaments/{t}");
        Assert.Contains("\"maxTeams\":0", json);
        Assert.Contains("\"minTeams\":6", json);
        Assert.Contains("\"isFull\":false", json, StringComparison.OrdinalIgnoreCase);
    }

    [PgFact]
    public async Task Bad_words_are_refused_in_the_display_name()
    {
        var u = await Seed.UserAsync(_db.Source);

        var res = await Client(u).PatchAsJsonAsync("/api/v1/me/name", new { displayName = "Puta Bonita" });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    /// <summary>
    /// Fase 10a: registar-se com o email de um membro do staff tem de responder como um email que já existe
    /// (202, igual ao registo normal) e não pode criar nenhuma conta de jogador.
    /// </summary>
    [PgFact]
    public async Task Registering_with_a_staff_email_answers_like_an_existing_email_and_creates_nothing()
    {
        var legal = _factory!.Services.GetRequiredService<GameHall.Api.Modules.Legal.LegalDocuments>();
        await using (var c = await _db.Source.OpenConnectionAsync())
        {
            await Dapper.SqlMapper.ExecuteAsync(c,
                """
                INSERT INTO staff_users (id, role, email, display_name, password_hash)
                VALUES (gen_random_uuid(), 'admin', 'staff.registo@teste.pt', 'Admin de teste', 'x')
                """);
        }

        HttpResponseMessage Register(string email, string username) => _factory!.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new
        {
            email,
            password = "Correct-Horse-Battery-Staple-77",
            displayName = "Maria Teste",
            birthDate = "1995-05-05",
            acceptTerms = true,
            acceptPrivacy = true,
            termsVersion = legal.Terms.Version,
            privacyVersion = legal.Privacy.Version,
            username,
            gender = "female",
        }).GetAwaiter().GetResult();

        var control = Register("novo.jogador@teste.pt", "maria.controlo");
        Assert.True(control.StatusCode == HttpStatusCode.Accepted, "Registo normal falhou: " + await control.Content.ReadAsStringAsync());

        var staff = Register("Staff.Registo@teste.pt", "maria.staff");

        Assert.Equal(HttpStatusCode.Accepted, staff.StatusCode);
        await using var conn = await _db.Source.OpenConnectionAsync();
        var players = await Dapper.SqlMapper.ExecuteScalarAsync<long>(conn,
            "SELECT count(*) FROM users WHERE email = 'staff.registo@teste.pt'");
        Assert.Equal(0, players);
    }
}
