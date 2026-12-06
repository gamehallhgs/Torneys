using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Images;
using GameHall.Api.Modules.Staff;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Fase 13b: rascunhos de torneio (gestor escreve, admin lê), pela API de verdade. Cada sessão é criada diretamente
/// na base de dados (já com MFA feito e, se pedido, com reautenticação recente).
/// </summary>
[Collection("Api")]
public class TournamentDraftHttpTests : IAsyncLifetime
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

    private async Task<Guid> VenueOfAsync(Who manager, string name = "Pavilhão Norte")
    {
        var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/venues", manager,
            new { name, address = "Rua do Desporto 12", district = "Porto", municipality = "Matosinhos" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await JsonOf(res)).GetProperty("id").GetGuid();
    }

    // Datas relativas a hoje: as inscrições têm de abrir e fechar depois de agora.
    private static string Day(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd");
    private static string At(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    private static object Draft(Guid venue, string name = "Taça de Inverno", object? over = null)
    {
        var d = new Dictionary<string, object?>
        {
            ["name"] = name, ["description"] = "Torneio de inverno", ["sport"] = "football7", ["format"] = "groups_knockout",
            ["hasThirdPlace"] = true, ["tiebreakers"] = new[] { "points", "goal_difference" }, ["gender"] = "mixed",
            ["minAge"] = 16, ["maxAge"] = null, ["minTeams"] = 2, ["maxTeams"] = 8, ["minPlayersPerTeam"] = 7, ["maxPlayersPerTeam"] = 12, ["entryFeeCents"] = 6000,
            ["startsOn"] = Day(40), ["endsOn"] = Day(41), ["registrationOpensAt"] = At(2),
            ["registrationClosesAt"] = At(30), ["venueId"] = venue, ["rules"] = new[] { "Chegar 15 minutos antes.", "Caneleiras obrigatórias." },
        };
        if (over is not null)
        {
            foreach (var p in over.GetType().GetProperties())
            {
                d[char.ToLowerInvariant(p.Name[0]) + p.Name[1..]] = p.GetValue(over);
            }
        }

        return d;
    }

    private async Task<Guid> CreateAsync(Who m, Guid venue, string name = "Taça de Inverno")
    {
        var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue, name));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await JsonOf(res)).GetProperty("id").GetGuid();
    }

    [PgFact]
    public async Task A_manager_creates_a_draft_that_copies_the_venue_and_the_default_commission()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var d = await JsonOf(res);

        Assert.Equal("draft", d.GetProperty("status").GetString());
        Assert.Equal("Pavilhão Norte", d.GetProperty("locationName").GetString());
        Assert.Equal("Porto", d.GetProperty("district").GetString());
        Assert.Equal("Matosinhos", d.GetProperty("municipality").GetString());
        Assert.Equal(15m, d.GetProperty("commissionPercent").GetDecimal());
        Assert.Equal(new[] { "Chegar 15 minutos antes.", "Caneleiras obrigatórias." }, d.GetProperty("rules").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("1. Chegar 15 minutos antes.\n2. Caneleiras obrigatórias.",
            await ScalarAsync<string>("SELECT rules_text FROM tournaments WHERE id = @Id", new { Id = d.GetProperty("id").GetGuid() }));
        Assert.Equal(m.Id, await ScalarAsync<Guid>("SELECT created_by FROM tournaments WHERE id = @Id", new { Id = d.GetProperty("id").GetGuid() }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.draft_created'"));
    }

    [PgFact]
    public async Task Drafts_are_hidden_from_players_and_from_the_admin_tournament_list()
    {
        var m = await SessionAsync("manager");
        var id = await CreateAsync(m, await VenueOfAsync(m));
        var admin = await SessionAsync("admin");

        var list = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/tournaments", admin));
        Assert.DoesNotContain(list.GetProperty("items").EnumerateArray(), t => t.GetProperty("id").GetGuid() == id);
        var drafts = await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/tournament-drafts", admin));
        Assert.Contains(drafts.GetProperty("items").EnumerateArray(), t => t.GetProperty("id").GetGuid() == id);
    }

    [PgFact]
    public async Task A_manager_edits_and_deletes_his_draft_with_audit()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var other = await VenueOfAsync(m, "Campo B");
        var id = await CreateAsync(m, venue);

        var put = await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", m,
            Draft(other, "Taça de Verão", new { Rules = new[] { "Uma só regra." }, EntryFeeCents = 0 }));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var d = await JsonOf(put);
        Assert.Equal("Taça de Verão", d.GetProperty("name").GetString());
        Assert.Equal("Campo B", d.GetProperty("locationName").GetString());
        Assert.Equal(0, d.GetProperty("entryFeeCents").GetInt32());
        Assert.Equal(15m, d.GetProperty("commissionPercent").GetDecimal()); // o gestor não a altera

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{id}", m)).StatusCode);
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM tournaments WHERE id = @Id", new { Id = id }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.draft_updated'"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.draft_deleted'"));
    }

    [PgFact]
    public async Task Draft_data_is_validated()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        async Task<JsonElement> Bad(object over)
        {
            var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue, over: over));
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            return (await JsonOf(res)).GetProperty("errors");
        }

        Assert.True((await Bad(new { Name = "x" })).TryGetProperty("name", out _));
        Assert.True((await Bad(new { Sport = "padel" })).TryGetProperty("sport", out _));
        Assert.True((await Bad(new { Format = "swiss" })).TryGetProperty("format", out _));
        Assert.True((await Bad(new { Tiebreakers = new[] { "sorte" } })).TryGetProperty("tiebreakers", out _));
        Assert.True((await Bad(new { MinAge = 12 })).TryGetProperty("minAge", out _));
        Assert.True((await Bad(new { MaxAge = 14 })).TryGetProperty("maxAge", out _));
        Assert.True((await Bad(new { MaxTeams = 1 })).TryGetProperty("maxTeams", out _));
        Assert.True((await Bad(new { MinTeams = 1 })).TryGetProperty("minTeams", out _));
        Assert.True((await Bad(new { MinTeams = (int?)null })).TryGetProperty("minTeams", out _));
        Assert.True((await Bad(new { MinTeams = 6, MaxTeams = 4 })).TryGetProperty("maxTeams", out _)); // máximo abaixo do mínimo
        Assert.True((await Bad(new { MaxPlayersPerTeam = 5 })).TryGetProperty("maxPlayersPerTeam", out _));
        Assert.True((await Bad(new { EntryFeeCents = -1 })).TryGetProperty("entryFeeCents", out _));
        Assert.True((await Bad(new { EndsOn = Day(30) })).TryGetProperty("endsOn", out _));
        Assert.True((await Bad(new { RegistrationClosesAt = At(60) })).TryGetProperty("registrationClosesAt", out _));
        Assert.True((await Bad(new { RegistrationOpensAt = At(35) })).TryGetProperty("registrationOpensAt", out _));
        // Datas já passadas (13b-2): nem a abertura nem o fecho podem ser anteriores a agora.
        Assert.True((await Bad(new { RegistrationOpensAt = At(-1) })).TryGetProperty("registrationOpensAt", out _));
        Assert.True((await Bad(new { RegistrationClosesAt = At(-1) })).TryGetProperty("registrationClosesAt", out _));
        Assert.True((await Bad(new { Tiebreakers = Array.Empty<string>() })).TryGetProperty("tiebreakers", out _));
        Assert.True((await Bad(new { Tiebreakers = new[] { "points", "points" } })).TryGetProperty("tiebreakers", out _));
        Assert.True((await Bad(new { Format = "double_elimination" })).TryGetProperty("format", out _));
        Assert.True((await Bad(new { Format = "league", HasThirdPlace = true })).TryGetProperty("hasThirdPlace", out _));
        Assert.True((await Bad(new { Rules = new[] { "ok ok", "" } })).TryGetProperty("rules", out _));
        Assert.True((await Bad(new { VenueId = (Guid?)null })).TryGetProperty("venueId", out _));
        // Mínimo de jogadores por modalidade (13c-2): futebol 11 não aceita equipas de 7, futsal não aceita 4.
        Assert.True((await Bad(new { Sport = "football11" })).TryGetProperty("minPlayersPerTeam", out _));
        Assert.True((await Bad(new { Sport = "football9", MinPlayersPerTeam = 8 })).TryGetProperty("minPlayersPerTeam", out _));
        Assert.True((await Bad(new { Sport = "futsal", MinPlayersPerTeam = 4, MaxPlayersPerTeam = 10 })).TryGetProperty("minPlayersPerTeam", out _));
    }

    [PgFact]
    public async Task The_minimum_of_each_sport_is_accepted()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        foreach (var (sport, min) in new[] { ("football11", 11), ("football9", 9), ("football7", 7), ("futsal", 5) })
        {
            var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m,
                Draft(venue, $"Torneio {sport}", new { Sport = sport, MinPlayersPerTeam = min, MaxPlayersPerTeam = min + 5 }));
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var d = await JsonOf(res);
            Assert.Equal(min, d.GetProperty("minPlayersPerTeam").GetInt32());
            // O clube só pode ter 3 torneios em simultâneo: apaga o rascunho antes do seguinte.
            Assert.Equal(HttpStatusCode.NoContent,
                (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{d.GetProperty("id").GetGuid()}", m)).StatusCode);
        }
    }

    [PgFact]
    public async Task The_venue_must_be_an_active_venue_of_the_own_club()
    {
        var a = await SessionAsync("manager");
        var b = await SessionAsync("manager");
        var venueA = await VenueOfAsync(a);
        var venueB = await VenueOfAsync(b);

        var foreign = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", a, Draft(venueB));
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.True((await JsonOf(foreign)).GetProperty("errors").TryGetProperty("venueId", out _));

        await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{venueA}/archive", a);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", a, Draft(venueA))).StatusCode);
    }

    [PgFact]
    public async Task Clubs_are_isolated_and_the_admin_and_referee_cannot_write()
    {
        var a = await SessionAsync("manager");
        var b = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var referee = await SessionAsync("referee");
        var venueA = await VenueOfAsync(a);
        var id = await CreateAsync(a, venueA);

        Assert.Equal(0, (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/tournament-drafts", b))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/staff/tournament-drafts/{id}", b)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", b, Draft(await VenueOfAsync(b)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{id}", b)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/staff/tournament-drafts/{id}", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", admin, Draft(venueA))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", admin, Draft(venueA))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{id}", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/v1/staff/tournament-drafts", referee)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/v1/staff/tournament-drafts", null)).StatusCode);
    }

    [PgFact]
    public async Task A_published_tournament_cannot_be_edited_or_deleted_as_a_draft_and_a_suspended_club_is_read_only()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var id = await CreateAsync(m, venue);

        await SqlAsync("UPDATE tournaments SET status = 'registration_open' WHERE id = @Id", new { Id = id });
        var put = await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", m, Draft(venue));
        Assert.Equal(HttpStatusCode.Conflict, put.StatusCode);
        Assert.Equal("tournament_not_draft", (await JsonOf(put)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{id}", m)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/staff/tournament-drafts/{id}", m)).StatusCode);

        await SqlAsync("UPDATE tournaments SET status = 'draft' WHERE id = @Id", new { Id = id });
        await SqlAsync("UPDATE clubs SET status = 'suspended', suspended_at = now() WHERE id = (SELECT club_id FROM staff_users WHERE id = @Id)", new { Id = m.Id });
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/v1/staff/tournament-drafts", m)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{id}", m)).StatusCode);
    }

    [PgFact]
    public async Task League_and_league_knockout_formats_are_accepted_and_the_tiebreaker_order_is_kept()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);

        var league = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m,
            Draft(venue, "Liga de Inverno", new { Format = "league", HasThirdPlace = false, Tiebreakers = new[] { "wins", "points", "fair_play" } }));
        Assert.Equal(HttpStatusCode.Created, league.StatusCode);
        var d = await JsonOf(league);
        Assert.Equal(new[] { "wins", "points", "fair_play" }, d.GetProperty("tiebreakers").EnumerateArray().Select(x => x.GetString()).ToArray());

        var lk = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue, "Liga + Taça", new { Format = "league_knockout", HasThirdPlace = true }));
        Assert.Equal(HttpStatusCode.Created, lk.StatusCode);
    }

    [PgFact]
    public async Task A_club_cannot_have_more_than_the_limit_of_simultaneous_tournaments()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var first = await CreateAsync(m, venue, "Torneio Um");
        await CreateAsync(m, venue, "Torneio Dois");
        await CreateAsync(m, venue, "Torneio Três");

        var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue, "Torneio Quatro"));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("tournament_limit_reached", (await JsonOf(res)).GetProperty("code").GetString());

        // Terminado ou cancelado deixa de contar; apagar um rascunho também.
        await SqlAsync("UPDATE tournaments SET status = 'finished' WHERE id = @Id", new { Id = first });
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue, "Torneio Quatro"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue, "Torneio Cinco"))).StatusCode);

        // O limite é uma definição global: com 4 já deixa criar mais um (o admin altera por pedido; aqui vai direto à tabela).
        await SqlAsync("UPDATE platform_settings SET value = '5' WHERE key = 'max_tournaments_per_club'");
        try
        {
            Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m, Draft(venue, "Torneio Cinco"))).StatusCode);
        }
        finally
        {
            await SqlAsync("UPDATE platform_settings SET value = '3' WHERE key = 'max_tournaments_per_club'"); // a base de dados é partilhada
        }
    }

    [PgFact]
    public async Task The_limit_is_per_club()
    {
        var a = await SessionAsync("manager");
        var b = await SessionAsync("manager");
        var venueA = await VenueOfAsync(a);
        for (var i = 1; i <= 3; i++)
        {
            await CreateAsync(a, venueA, "Torneio A" + i);
        }

        var venueB = await VenueOfAsync(b);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", b, Draft(venueB, "Torneio B1"))).StatusCode);
    }

    [PgFact]
    public async Task The_club_audit_shows_venue_and_draft_changes_and_hides_other_clubs()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var other = await SessionAsync("manager");
        var clubId = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });

        var venue = await VenueOfAsync(m, "Pavilhão Auditado");
        var draft = await CreateAsync(m, venue, "Torneio Auditado");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{draft}", m, Draft(venue, "Torneio Auditado 2"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{draft}", m)).StatusCode);
        await VenueOfAsync(other, "Pavilhão De Outro");

        var res = await SendAsync(HttpMethod.Get, $"/api/v1/staff/audit?clubId={clubId}&limit=200", admin);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var actions = (await JsonOf(res)).GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Contains("venue.created", actions);
        Assert.Contains("tournament.draft_created", actions);
        Assert.Contains("tournament.draft_updated", actions);
        Assert.Contains("tournament.draft_deleted", actions);

        // nada de outro clube e todas as linhas ligadas ao clube têm o clube preenchido
        var otherClub = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { other.Id });
        Assert.NotEqual(clubId, otherClub);
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE club_id = @C AND target_id = @T", new { C = otherClub, T = venue.ToString() }));
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE action IN ('venue.created','tournament.draft_created') AND target_id IN (@V, @D) AND club_id IS NULL",
            new { V = venue.ToString(), D = draft.ToString() }));
    }

    private static byte[] Png(int w = 800, int h = 400)
    {
        using var img = new Image<Rgba32>(w, h, new Rgba32(10, 120, 200, 255));
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string url, Who who, byte[]? body = null, string contentType = "image/png")
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            req.Content = new ByteArrayContent(body);
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        }

        if (method != HttpMethod.Get)
        {
            req.Headers.TryAddWithoutValidation("Origin", PanelOrigin);
            req.Headers.TryAddWithoutValidation("X-CSRF-Token", who.Csrf);
        }

        req.Headers.TryAddWithoutValidation("Cookie", who.Cookie);
        return await NewClient().SendAsync(req);
    }

    [PgFact]
    public async Task The_manager_uploads_replaces_and_removes_the_cover_and_everybody_in_scope_can_see_it()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var other = await SessionAsync("manager");
        var draft = await CreateAsync(m, await VenueOfAsync(m), "Torneio Com Capa");
        var url = $"/api/v1/staff/tournament-drafts/{draft}/cover";
        var storage = _factory!.Services.GetRequiredService<IImageStorage>();

        var up = await RawAsync(HttpMethod.Put, url, m, Png(3000, 2000));
        Assert.Equal(HttpStatusCode.OK, up.StatusCode);
        var dto = await JsonOf(up);
        Assert.True(dto.GetProperty("hasCover").GetBoolean());
        var key1 = dto.GetProperty("coverKey").GetGuid();

        var full = await RawAsync(HttpMethod.Get, url, m);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal("image/webp", full.Content.Headers.ContentType!.MediaType);
        using (var img = Image.Load(await full.Content.ReadAsByteArrayAsync()))
        {
            Assert.Equal(1600, img.Width);
        }

        var thumb = await RawAsync(HttpMethod.Get, url + "?size=thumb", admin);
        Assert.Equal(HttpStatusCode.OK, thumb.StatusCode);
        using (var img = Image.Load(await thumb.Content.ReadAsByteArrayAsync()))
        {
            Assert.Equal(480, img.Width);
        }

        // outro clube não vê; sem sessão não vê
        Assert.Equal(HttpStatusCode.NotFound, (await RawAsync(HttpMethod.Get, url, other)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().GetAsync(url)).StatusCode);

        // trocar: a chave muda e os ficheiros antigos desaparecem
        var again = await RawAsync(HttpMethod.Put, url, m, Png());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var key2 = (await JsonOf(again)).GetProperty("coverKey").GetGuid();
        Assert.NotEqual(key1, key2);
        Assert.Null(await storage.ReadAsync($"cover_{key1:N}.webp", default));
        Assert.NotNull(await storage.ReadAsync($"cover_{key2:N}.webp", default));

        // remover
        var del = await RawAsync(HttpMethod.Delete, url, m);
        Assert.Equal(HttpStatusCode.OK, del.StatusCode);
        Assert.False((await JsonOf(del)).GetProperty("hasCover").GetBoolean());
        Assert.Null(await storage.ReadAsync($"cover_{key2:N}.webp", default));
        Assert.Equal(HttpStatusCode.NotFound, (await RawAsync(HttpMethod.Get, url, m)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RawAsync(HttpMethod.Delete, url, m)).StatusCode);

        var clubId = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var actions = (await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/audit?clubId={clubId}&limit=200", admin)))
            .GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Equal(2, actions.Count(a => a == "tournament.draft_cover_set"));
        Assert.Contains("tournament.draft_cover_removed", actions);
    }

    [PgFact]
    public async Task The_cover_rejects_what_is_not_an_image_or_is_too_big_or_comes_from_the_wrong_role()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var other = await SessionAsync("manager");
        var draft = await CreateAsync(m, await VenueOfAsync(m), "Torneio Capa Invalida");
        var url = $"/api/v1/staff/tournament-drafts/{draft}/cover";

        // texto com o tipo de uma imagem: a validação é pelo conteúdo
        var fake = await RawAsync(HttpMethod.Put, url, m, System.Text.Encoding.UTF8.GetBytes("isto não é uma imagem"), "image/png");
        Assert.Equal(HttpStatusCode.BadRequest, fake.StatusCode);
        Assert.Equal("image_invalid", (await JsonOf(fake)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await RawAsync(HttpMethod.Put, url, m, [], "image/png")).StatusCode);

        // GIF não é aceite
        using (var gif = new Image<Rgba32>(10, 10))
        using (var ms = new MemoryStream())
        {
            gif.SaveAsGif(ms);
            Assert.Equal(HttpStatusCode.BadRequest, (await RawAsync(HttpMethod.Put, url, m, ms.ToArray(), "image/gif")).StatusCode);
        }

        var big = await RawAsync(HttpMethod.Put, url, m, new byte[CoverImageProcessor.MaxBytes + 1]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.Equal("image_too_large", (await JsonOf(big)).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await RawAsync(HttpMethod.Put, url, admin, Png())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RawAsync(HttpMethod.Put, url, other, Png())).StatusCode);
        Assert.Null(await ScalarAsync<Guid?>("SELECT cover_key FROM tournaments WHERE id = @Id", new { Id = draft }));
    }

    [PgFact]
    public async Task Deleting_a_draft_deletes_its_cover_files()
    {
        var m = await SessionAsync("manager");
        var draft = await CreateAsync(m, await VenueOfAsync(m), "Torneio Para Apagar");
        Assert.Equal(HttpStatusCode.OK, (await RawAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{draft}/cover", m, Png())).StatusCode);
        var key = await ScalarAsync<Guid>("SELECT cover_key FROM tournaments WHERE id = @Id", new { Id = draft });
        var storage = _factory!.Services.GetRequiredService<IImageStorage>();
        Assert.NotNull(await storage.ReadAsync($"cover_{key:N}.webp", default));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/v1/staff/tournament-drafts/{draft}", m)).StatusCode);
        Assert.Null(await storage.ReadAsync($"cover_{key:N}.webp", default));
        Assert.Null(await storage.ReadAsync($"cover_{key:N}_thumb.webp", default));
    }

    // ---------- 13c-1: publicar, equipas inscritas, primeiro pagamento ----------

    [PgFact]
    public async Task The_first_tournament_of_a_club_needs_one_admin_and_the_next_ones_publish_directly()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var venue = await VenueOfAsync(m);
        var first = await CreateAsync(m, venue, "Torneio Primeiro");
        var clubId = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });

        var d = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/tournament-drafts/{first}", m));
        Assert.True(d.GetProperty("needsApproval").GetBoolean());

        // gestor pede; o admin é avisado; um segundo pedido igual é recusado
        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{first}/publish", m);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var body = await JsonOf(res);
        Assert.True(body.GetProperty("requested").GetBoolean());
        var reqId = body.GetProperty("request").GetProperty("id").GetGuid();
        Assert.Equal("tournament_publish", body.GetProperty("request").GetProperty("kind").GetString());
        Assert.Equal("draft", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = first }));
        Assert.True((await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/tournament-drafts/{first}", m))).GetProperty("publishPending").GetBoolean());
        var again = await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{first}/publish", m);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("request_already_open", (await JsonOf(again)).GetProperty("code").GetString());

        // um admin aprova, sem reautenticação
        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", await SessionAsync("admin", reauth: false));
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = first }));
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT published_at FROM tournaments WHERE id = @Id", new { Id = first }));
        Assert.Contains(_email.Sent, e => e.To == m.Email && e.Subject.Contains("aceite"));

        // o segundo torneio do clube publica-se logo
        var second = await CreateAsync(m, venue, "Torneio Segundo");
        Assert.False((await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/tournament-drafts/{second}", m))).GetProperty("needsApproval").GetBoolean());
        var direct = await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{second}/publish", m);
        Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
        Assert.True((await JsonOf(direct)).GetProperty("published").GetBoolean());
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = second }));
        var twice = await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{second}/publish", m);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal("tournament_not_draft", (await JsonOf(twice)).GetProperty("code").GetString());

        // auditoria do clube: pedido, aprovação e publicações
        var actions = (await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/audit?clubId={clubId}&limit=200", admin)))
            .GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Equal(2, actions.Count(a => a == "tournament.published"));
        Assert.Contains("staff.request_created", actions);
        Assert.Contains("staff.request_approved", actions);

        // a lista dos torneios publicados do clube (e só desse clube)
        var mine = (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/club-tournaments", m))).GetProperty("items");
        Assert.Equal(2, mine.GetArrayLength());
        var other = await SessionAsync("manager");
        Assert.Equal(0, (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/club-tournaments", other))).GetProperty("items").GetArrayLength());
    }

    [PgFact]
    public async Task The_manager_asks_to_suspend_a_tournament_and_one_admin_decides_without_reauth()
    {
        var m = await SessionAsync("manager");
        var other = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var clubId = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var t = await Seed.TournamentAsync(_db.Source, club: clubId, name: "Torneio do Pavilhão");
        var body = new { kind = "tournament_suspend_request", targetId = t, reason = "Pavilhão indisponível" };

        // Antes do 1.º pagamento não se suspende (cancela-se): o pedido é recusado.
        var early = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", m, body);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("invalid_target", (await JsonOf(early)).GetProperty("code").GetString());
        await SqlAsync("UPDATE tournaments SET first_payment_at = now() WHERE id = @Id", new { Id = t });

        // só o gestor do próprio clube pede; um admin usa o pedido normal (dois admins)
        Assert.False((await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", admin, body)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", other, body)).StatusCode);

        var created = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", m, body);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var reqId = (await JsonOf(created)).GetProperty("id").GetGuid();
        Assert.Null(await ScalarAsync<DateTime?>("SELECT suspended_at FROM tournaments WHERE id = @Id", new { Id = t }));
        var again = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", m, body);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", await SessionAsync("admin", reauth: false));
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT suspended_at FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Equal("Pavilhão indisponível", await ScalarAsync<string>("SELECT suspension_reason FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Contains(_email.Sent, e => e.To == m.Email);

        // já suspenso: novo pedido recusado
        var twice = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", m, body);
        Assert.False(twice.IsSuccessStatusCode);
    }

    [PgFact]
    public async Task Publishing_is_refused_when_the_dates_or_the_venue_went_stale_or_the_wrong_role_asks()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var other = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var id = await CreateAsync(m, venue, "Torneio Velho");

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{id}/publish", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{id}/publish", other)).StatusCode);

        await SqlAsync("UPDATE tournaments SET registration_closes_at = now() - interval '1 hour' WHERE id = @Id", new { Id = id });
        var late = await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{id}/publish", m);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("publish_closes_in_past", (await JsonOf(late)).GetProperty("code").GetString());

        await SqlAsync("UPDATE tournaments SET registration_closes_at = now() + interval '10 days' WHERE id = @Id", new { Id = id });
        await SqlAsync("UPDATE venues SET archived_at = now() WHERE id = @V", new { V = venue });
        var noVenue = await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{id}/publish", m);
        Assert.Equal(HttpStatusCode.Conflict, noVenue.StatusCode);
        Assert.Equal("publish_venue_unavailable", (await JsonOf(noVenue)).GetProperty("code").GetString());
        Assert.Equal("draft", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = id }));
    }

    [PgFact]
    public async Task A_manager_cannot_archive_a_venue_used_by_a_published_tournament_but_the_admin_can()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var venue = await VenueOfAsync(m);
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var id = await CreateAsync(m, venue, "Torneio No Local");
        async Task<bool> Archived() => await ScalarAsync<bool>("SELECT archived_at IS NOT NULL FROM venues WHERE id = @V", new { V = venue });

        // Um rascunho não bloqueia: a publicação volta a verificar o local.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{venue}/archive", m)).StatusCode);
        Assert.True(await Archived());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{venue}/restore", m)).StatusCode);

        // Publicado (e não terminado nem cancelado): o gestor não arquiva.
        var archivedBefore = await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'venue.archived'");
        await SqlAsync("UPDATE tournaments SET status = 'registration_open', published_at = now() WHERE id = @Id", new { Id = id });
        var blocked = await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{venue}/archive", m);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var err = await JsonOf(blocked);
        Assert.Equal("venue_in_use", err.GetProperty("code").GetString());
        Assert.Contains("Torneio No Local", err.GetProperty("title").GetString());
        Assert.Contains("suspensão", err.GetProperty("title").GetString());
        Assert.False(await Archived());
        Assert.Equal(archivedBefore, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'venue.archived'"));

        // O admin continua a poder (com motivo): o torneio fica com o local indisponível.
        var byAdmin = await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{club}/venues/{venue}/archive", admin, new { reason = "Local interditado" });
        Assert.Equal(HttpStatusCode.OK, byAdmin.StatusCode);
        Assert.True(await Archived());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/clubs/{club}/venues/{venue}/restore", admin, new { reason = "Reaberto" })).StatusCode);

        // Terminado ou cancelado: já não está em uso.
        foreach (var done in new[] { "finished", "cancelled" })
        {
            await SqlAsync("UPDATE tournaments SET status = @S WHERE id = @Id", new { S = done, Id = id });
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{venue}/archive", m)).StatusCode);
            Assert.True(await Archived());
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{venue}/restore", m)).StatusCode);
        }
    }

    // ---------- 13c-2: editar um torneio publicado ----------

    /// <summary>Um torneio publicado do gestor (como se já tivesse sido aprovado). <paramref name="opened"/> = as inscrições já abriram.</summary>
    private async Task<Guid> PublishedAsync(Who m, Guid venue, string name = "Taça Publicada", bool opened = false)
    {
        var id = await CreateAsync(m, venue, name);
        await SqlAsync(
            "UPDATE tournaments SET status = 'registration_open', published_at = now(), registration_opens_at = CASE WHEN @Opened THEN now() - interval '1 day' ELSE registration_opens_at END WHERE id = @Id",
            new { Id = id, Opened = opened });
        return id;
    }

    /// <summary>O corpo de um PUT igual ao torneio gravado (como o painel faz), com alguns campos alterados.</summary>
    private async Task<Dictionary<string, JsonElement>> EditBodyAsync(Who m, Guid id, object? over = null)
    {
        var detail = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{id}", m));
        var t = detail.GetProperty("tournament");
        var body = new Dictionary<string, JsonElement>();
        foreach (var k in new[]
                 {
                     "name", "description", "sport", "format", "hasThirdPlace", "tiebreakers", "gender", "minAge", "maxAge", "minTeams", "maxTeams",
                     "minPlayersPerTeam", "maxPlayersPerTeam", "entryFeeCents", "startsOn", "endsOn", "registrationOpensAt",
                     "registrationClosesAt", "venueId", "extraVenueIds", "rules",
                 })
        {
            body[k] = t.GetProperty(k).Clone();
        }

        if (over is not null)
        {
            foreach (var p in over.GetType().GetProperties())
            {
                body[char.ToLowerInvariant(p.Name[0]) + p.Name[1..]] = JsonSerializer.SerializeToElement(p.GetValue(over));
            }
        }

        return body;
    }

    private Task<int> NoticesAsync(Guid user) =>
        ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = 'tournament_changed'", new { U = user });

    [PgFact]
    public async Task The_manager_edits_a_published_tournament_before_the_first_payment_and_only_relevant_changes_warn_the_players()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var id = await PublishedAsync(m, venue);
        var player = await Seed.UserAsync(_db.Source, displayName: "Jogadora Equipa");
        await Seed.TeamAsync(_db.Source, id, host: player, name: "Equipa Já Inscrita"); // a líder entra como jogadora

        var detail = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{id}", m));
        Assert.True(detail.GetProperty("canEdit").GetBoolean());
        Assert.False(detail.GetProperty("hasPayments").GetBoolean());
        Assert.Equal(0, detail.GetProperty("lockedFields").GetArrayLength());

        // Preço e fim das inscrições afetam a participação: avisa.
        var res = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { EntryFeeCents = 7500, RegistrationClosesAt = At(35) }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await JsonOf(res);
        Assert.True(body.GetProperty("notified").GetBoolean());
        var changed = body.GetProperty("changed").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("entryFeeCents", changed);
        Assert.Contains("registrationClosesAt", changed);
        Assert.Equal(7500, await ScalarAsync<int>("SELECT entry_fee_cents FROM tournaments WHERE id = @Id", new { Id = id }));
        Assert.Equal(1, await NoticesAsync(player));
        var text = await ScalarAsync<string>("SELECT data->>'message' FROM notifications WHERE user_id = @U AND type = 'tournament_changed'", new { U = player });
        Assert.Contains("Taça Publicada", text);
        Assert.Contains("preço e datas das inscrições", text);

        // Só o nome e a descrição: não afeta a participação, não avisa ninguém.
        var cosmetic = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { Name = "Taça Publicada 2", Description = "Nova descrição" }));
        Assert.Equal(HttpStatusCode.OK, cosmetic.StatusCode);
        Assert.False((await JsonOf(cosmetic)).GetProperty("notified").GetBoolean());
        Assert.Equal(1, await NoticesAsync(player));

        // Sem alterações: nada se grava nem se avisa.
        var same = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Empty((await JsonOf(same)).GetProperty("changed").EnumerateArray());

        // Auditoria do clube, com o antes e o depois só dos campos alterados.
        Assert.Equal(2, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.updated' AND target_id = @Id", new { Id = id.ToString() }));
        var audit = await ScalarAsync<string>(
            "SELECT after_data::text FROM staff_audit_log WHERE action = 'tournament.updated' AND target_id = @Id ORDER BY id LIMIT 1", new { Id = id.ToString() });
        Assert.Contains("7500", audit);
        Assert.DoesNotContain("Taça Publicada 2", audit);
    }

    [PgFact]
    public async Task Edits_are_refused_for_drafts_other_clubs_admins_and_tournaments_that_already_ended()
    {
        var m = await SessionAsync("manager");
        var other = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var venue = await VenueOfAsync(m);
        var id = await PublishedAsync(m, venue);
        var body = await EditBodyAsync(m, id, new { Name = "Outro Nome" });

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", admin, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", other, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{id}", other)).StatusCode);

        // Um rascunho edita-se pelo caminho dos rascunhos.
        var draft = await CreateAsync(m, venue, "Ainda Rascunho");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{draft}", m, body)).StatusCode);

        foreach (var status in new[] { "ongoing", "finished", "cancelled" })
        {
            await SqlAsync("UPDATE tournaments SET status = @S WHERE id = @Id", new { S = status, Id = id });
            var res = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, body);
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            Assert.Equal("tournament_not_editable", (await JsonOf(res)).GetProperty("code").GetString());
        }

        // Suspenso: não se edita até ser retomado.
        await SqlAsync("UPDATE tournaments SET status = 'registration_open', suspended_at = now(), suspended_by = @By, suspension_reason = 'Teste' WHERE id = @Id", new { Id = id, By = admin.Id });
        var suspended = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, body);
        Assert.Equal(HttpStatusCode.Conflict, suspended.StatusCode);
        Assert.Equal("tournament_suspended", (await JsonOf(suspended)).GetProperty("code").GetString());
        Assert.False((await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{id}", m))).GetProperty("canEdit").GetBoolean());
    }

    [PgFact]
    public async Task The_registration_opening_date_does_not_change_once_registrations_opened()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var id = await PublishedAsync(m, venue, opened: true);

        // Voltar a guardar como está (a abertura é no passado) funciona.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id, new { Name = "Nome Novo" }))).StatusCode);
        // Alterar a abertura já não.
        var res = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id, new { RegistrationOpensAt = At(1) }));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.True((await JsonOf(res)).GetProperty("errors").TryGetProperty("registrationOpensAt", out _));
        // Prolongar o fim das inscrições sim.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id, new { RegistrationClosesAt = At(35) }))).StatusCode);

        // Enquanto não abriram, a abertura pode mudar (mas continua a ter de ser depois de agora).
        var future = await PublishedAsync(m, venue, "Torneio Futuro");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{future}", m, await EditBodyAsync(m, future, new { RegistrationOpensAt = At(5) }))).StatusCode);
        var past = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{future}", m, await EditBodyAsync(m, future, new { RegistrationOpensAt = At(-1) }));
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
    }

    [PgFact]
    public async Task After_the_first_payment_only_the_fields_not_locked_in_the_settings_can_change()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var venue2 = await VenueOfAsync(m, "Pavilhão Sul");
        var id = await PublishedAsync(m, venue);
        var player = await Seed.UserAsync(_db.Source);
        var team = await Seed.TeamAsync(_db.Source, id, host: player, confirmed: true); // a líder entra já paga: o gatilho regista o 1.º pagamento
        Assert.NotNull(await ScalarAsync<DateTime?>("SELECT first_payment_at FROM tournaments WHERE id = @Id", new { Id = id }));

        var detail = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{id}", m));
        Assert.True(detail.GetProperty("hasPayments").GetBoolean());
        var locked = detail.GetProperty("lockedFields").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("entryFeeCents", locked);
        Assert.Contains("venueId", locked);
        Assert.Contains("rules", locked);
        Assert.DoesNotContain("name", locked);
        Assert.DoesNotContain("startsOn", locked);

        // Por omissão estão todos bloqueados: preço, local e regras recusam-se com o erro por campo.
        var refused = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { EntryFeeCents = 9000, VenueId = venue2, Rules = new[] { "Regra nova." } }));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var err = await JsonOf(refused);
        Assert.Equal("tournament_field_locked", err.GetProperty("code").GetString());
        foreach (var f in new[] { "entryFeeCents", "venueId", "rules" })
        {
            Assert.True(err.GetProperty("errors").TryGetProperty(f, out _), f);
        }

        Assert.Equal(6000, await ScalarAsync<int>("SELECT entry_fee_cents FROM tournaments WHERE id = @Id", new { Id = id }));

        // Início e fim do torneio só mudam por pedido ao admin; o fim das inscrições só se adia.
        var dates = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { StartsOn = Day(45), EndsOn = Day(46), RegistrationClosesAt = At(20) }));
        Assert.Equal(HttpStatusCode.BadRequest, dates.StatusCode);
        var dateErrors = (await JsonOf(dates)).GetProperty("errors");
        foreach (var f in new[] { "startsOn", "endsOn", "registrationClosesAt" })
        {
            Assert.True(dateErrors.TryGetProperty(f, out _), f);
        }

        Assert.Equal(0, await NoticesAsync(player));

        // Nome e adiar o fim das inscrições: mudam, e o adiamento avisa a equipa.
        var ok = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { Name = "Taça Com Pagamentos", RegistrationClosesAt = At(35) }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(1, await NoticesAsync(player));

        // O admin tira o preço da lista: passa a poder mudar (o 1.º pagamento continua registado).
        await SqlAsync("INSERT INTO platform_settings (key, value) VALUES ('locked_fields', 'sport') ON CONFLICT (key) DO UPDATE SET value = 'sport'");
        await SqlAsync("DELETE FROM teams WHERE id = @T", new { T = team }); // o 1.º pagamento nunca se desfaz: first_payment_at fica
        var price = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id, new { EntryFeeCents = 9000 }));
        Assert.Equal(HttpStatusCode.OK, price.StatusCode);
    }

    [PgFact]
    public async Task An_edit_cannot_leave_the_registered_teams_inconsistent_with_the_tournament()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var id = await PublishedAsync(m, venue);
        var leader = await Seed.UserAsync(_db.Source);
        // Equipa fechada com a vaga reservada (ainda sem pagamentos) e 9 jogadores.
        var team = await Seed.TeamAsync(_db.Source, id, host: leader, reserved: true);
        for (var i = 0; i < 8; i++)
        {
            await Seed.MemberAsync(_db.Source, team, id, await Seed.UserAsync(_db.Source));
        }

        Assert.Equal(9, await ScalarAsync<int>("SELECT count(*)::int FROM team_members WHERE team_id = @T", new { T = team }));
        Assert.Null(await ScalarAsync<DateTime?>("SELECT first_payment_at FROM tournaments WHERE id = @Id", new { Id = id }));

        async Task Refused(object over, string field)
        {
            var res = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id, over));
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            var body = await JsonOf(res);
            Assert.Equal("tournament_has_teams", body.GetProperty("code").GetString());
            Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), field);
        }

        await Refused(new { Gender = "female" }, "gender");
        await Refused(new { MinAge = 18 }, "minAge");
        await Refused(new { Sport = "football9", MinPlayersPerTeam = 9, MaxPlayersPerTeam = 12 }, "sport");
        await Refused(new { MaxPlayersPerTeam = 8 }, "maxPlayersPerTeam"); // há uma equipa com 9
        await Refused(new { MinPlayersPerTeam = 10, MaxPlayersPerTeam = 12 }, "minPlayersPerTeam"); // a equipa fechada tem 9
        await Refused(new { EntryFeeCents = 9000 }, "entryFeeCents"); // equipa fechada com a quota do preço antigo

        // Mais duas equipas com vaga: 3 vagas ocupadas, não se pode baixar para 2.
        await Seed.TeamAsync(_db.Source, id, reserved: true);
        await Seed.TeamAsync(_db.Source, id, reserved: true);
        await Refused(new { MaxTeams = 2 }, "maxTeams");

        // O que não choca com nada passa: 3 vagas (= as ocupadas) e máximo 9 (= a maior equipa).
        var ok = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { MaxTeams = 3, MaxPlayersPerTeam = 9 }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [PgFact]
    public async Task Before_the_first_payment_the_dates_change_freely_until_two_days_before_the_start_and_everyone_is_pushed()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var id = await PublishedAsync(m, venue);
        var leader = await Seed.UserAsync(_db.Source);
        var joined = await Seed.UserAsync(_db.Source);
        var team = await Seed.TeamAsync(_db.Source, id, host: leader);      // equipa em formação, ninguém pagou
        await Seed.MemberAsync(_db.Source, team, id, joined);
        string P(string day, string time) => $"{day}T{time}Z";

        // Início e fim mudam livremente (ainda não há pagamentos).
        var res = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { StartsOn = Day(50), EndsOn = Day(52) }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        // Quem está numa equipa, mesmo sem ter pago, é avisado (push + central).
        Assert.Equal(1, await NoticesAsync(leader));
        Assert.Equal(1, await NoticesAsync(joined));

        // O fim das inscrições vai, no máximo, até à meia-noite de 2 dias antes do início (dia 50 → até ao fim do dia 48).
        var late = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { RegistrationClosesAt = P(Day(49), "10:00:00") }));
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.True((await JsonOf(late)).GetProperty("errors").TryGetProperty("registrationClosesAt", out _));
        var okClose = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m,
            await EditBodyAsync(m, id, new { RegistrationClosesAt = P(Day(48), "20:00:00") }));
        Assert.Equal(HttpStatusCode.OK, okClose.StatusCode);
        Assert.Equal(2, await NoticesAsync(leader));
    }

    [PgFact]
    public async Task A_tournament_can_have_several_venues_only_active_ones_of_the_club()
    {
        var m = await SessionAsync("manager");
        var other = await SessionAsync("manager");
        var main = await VenueOfAsync(m);
        var b = await VenueOfAsync(m, "Campo B");
        var c = await VenueOfAsync(m, "Campo C");
        var foreign = await VenueOfAsync(other, "Pavilhão De Outro");

        // O principal repetido nos outros e os repetidos desaparecem; a ordem fica.
        var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/tournament-drafts", m,
            Draft(main, "Com Vários Locais", new { ExtraVenueIds = new[] { c, b, c, main } }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var json = await JsonOf(res);
        Assert.Equal(new[] { c, b }, json.GetProperty("extraVenueIds").EnumerateArray().Select(x => x.GetGuid()).ToArray());
        var id = json.GetProperty("id").GetGuid();

        // Local de outro clube ou arquivado: recusado.
        var bad = await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", m, Draft(main, "Com Vários Locais", new { ExtraVenueIds = new[] { foreign } }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True((await JsonOf(bad)).GetProperty("errors").TryGetProperty("extraVenueIds", out _));
        await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{b}/archive", m);
        var archived = await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", m, Draft(main, "Com Vários Locais", new { ExtraVenueIds = new[] { b } }));
        Assert.Equal(HttpStatusCode.BadRequest, archived.StatusCode);

        // Demasiados locais.
        var many = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray();
        var tooMany = await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", m, Draft(main, "Com Vários Locais", new { ExtraVenueIds = many }));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);

        // Guardar sem os outros locais limpa-os.
        var cleared = await SendAsync(HttpMethod.Put, $"/api/v1/staff/tournament-drafts/{id}", m, Draft(main, "Com Vários Locais", new { ExtraVenueIds = Array.Empty<Guid>() }));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Empty((await JsonOf(cleared)).GetProperty("extraVenueIds").EnumerateArray());
    }

    [PgFact]
    public async Task Changing_the_other_venues_of_a_published_tournament_warns_the_players_and_protects_the_venue_from_archiving()
    {
        var m = await SessionAsync("manager");
        var main = await VenueOfAsync(m);
        var b = await VenueOfAsync(m, "Campo B");
        var id = await PublishedAsync(m, main);
        var leader = await Seed.UserAsync(_db.Source);
        await Seed.TeamAsync(_db.Source, id, host: leader);

        var res = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id, new { ExtraVenueIds = new[] { b } }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await JsonOf(res);
        Assert.Equal(new[] { "extraVenueIds" }, json.GetProperty("changed").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal(1, await NoticesAsync(leader));

        // Igual outra vez: não há alteração nem aviso.
        var same = await SendAsync(HttpMethod.Put, $"/api/v1/staff/club-tournaments/{id}", m, await EditBodyAsync(m, id));
        Assert.Empty((await JsonOf(same)).GetProperty("changed").EnumerateArray());
        Assert.Equal(1, await NoticesAsync(leader));

        // O gestor não arquiva um local que um torneio publicado usa como local extra.
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"/api/v1/staff/venues/{b}/archive", m)).StatusCode);
    }

    [PgFact]
    public async Task The_manager_cancels_before_the_first_payment_and_only_then()
    {
        var m = await SessionAsync("manager");
        var other = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var venue = await VenueOfAsync(m);
        var id = await PublishedAsync(m, venue, "Torneio A Cancelar");
        var leader = await Seed.UserAsync(_db.Source);
        var joined = await Seed.UserAsync(_db.Source);
        var team = await Seed.TeamAsync(_db.Source, id, host: leader, reserved: true); // a pagar, ainda sem pagamentos
        await Seed.MemberAsync(_db.Source, team, id, joined);
        var url = $"/api/v1/staff/club-tournaments/{id}/cancel";

        Assert.True((await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{id}", m))).GetProperty("canCancel").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, url, m, new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, url, other, new { reason = "Local indisponível" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, url, admin, new { reason = "Local indisponível" })).StatusCode);
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = id }));

        var res = await SendAsync(HttpMethod.Post, url, m, new { reason = "O pavilhão ficou indisponível" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = id }));
        Assert.Null(await ScalarAsync<DateTime?>("SELECT reserved_at FROM teams WHERE id = @T", new { T = team })); // a reserva voltou à formação
        foreach (var u in new[] { leader, joined })
        {
            Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = 'tournament_removed'", new { U = u }));
        }

        var text = await ScalarAsync<string>("SELECT data->>'message' FROM notifications WHERE user_id = @U AND type = 'tournament_removed'", new { U = leader });
        Assert.Contains("Torneio A Cancelar", text);
        Assert.Contains("O pavilhão ficou indisponível", text);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.cancelled' AND target_id = @Id", new { Id = id.ToString() }));

        // Já cancelado: nada a fazer (e o estado «cancelled» nunca está nas listas dos jogadores).
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, url, m, new { reason = "Outra vez" })).StatusCode);
    }

    [PgFact]
    public async Task After_the_first_payment_the_manager_can_no_longer_cancel()
    {
        var m = await SessionAsync("manager");
        var venue = await VenueOfAsync(m);
        var id = await PublishedAsync(m, venue);
        var leader = await Seed.UserAsync(_db.Source);
        await Seed.TeamAsync(_db.Source, id, host: leader, confirmed: true); // 1.º pagamento (gatilho)

        Assert.False((await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{id}", m))).GetProperty("canCancel").GetBoolean());
        var res = await SendAsync(HttpMethod.Post, $"/api/v1/staff/club-tournaments/{id}/cancel", m, new { reason = "Já não dá" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("tournament_has_payments", (await JsonOf(res)).GetProperty("code").GetString());
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = id }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE type = 'tournament_removed' AND user_id = @U", new { U = leader }));
    }

    [PgFact]
    public async Task The_approval_fails_cleanly_if_the_draft_went_stale_meanwhile()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var id = await CreateAsync(m, await VenueOfAsync(m), "Torneio Atrasado");
        var reqId = (await JsonOf(await SendAsync(HttpMethod.Post, $"/api/v1/staff/tournament-drafts/{id}/publish", m))).GetProperty("request").GetProperty("id").GetGuid();

        await SqlAsync("UPDATE tournaments SET registration_closes_at = now() - interval '1 hour' WHERE id = @Id", new { Id = id });
        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", admin);
        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal("draft", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = id }));
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM staff_requests WHERE id = @Id", new { Id = reqId }));
    }

    [PgFact]
    public async Task The_manager_and_the_admin_see_the_registered_teams_with_free_slots()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var other = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var t = await Seed.TournamentAsync(_db.Source, maxTeams: 4, club: club, name: "Torneio Com Equipas");
        var leader = await Seed.UserAsync(_db.Source, displayName: "Ana Líder");
        await Seed.TeamAsync(_db.Source, t, host: leader, confirmed: true, name: "Equipa Confirmada");
        var forming = await Seed.UserAsync(_db.Source, displayName: "Rui Formação");
        await Seed.TeamAsync(_db.Source, t, host: forming, name: "Equipa Em Formacao");

        var res = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{t}/teams", m));
        Assert.Equal(1, res.GetProperty("tournament").GetProperty("teamsConfirmed").GetInt32());
        Assert.Equal(2, res.GetProperty("tournament").GetProperty("teamsTotal").GetInt32());
        Assert.Equal(3, res.GetProperty("tournament").GetProperty("freeSlots").GetInt32());
        Assert.True(res.GetProperty("tournament").GetProperty("hasPayments").GetBoolean());
        var teams = res.GetProperty("teams").EnumerateArray().ToList();
        Assert.Equal("Equipa Confirmada", teams[0].GetProperty("name").GetString());
        Assert.Equal("confirmed", teams[0].GetProperty("state").GetString());
        Assert.Equal("Ana Líder", teams[0].GetProperty("leaderName").GetString());
        Assert.Equal("forming", teams[1].GetProperty("state").GetString());

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{t}/teams", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{t}/teams", other)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().GetAsync($"/api/v1/staff/club-tournaments/{t}/teams")).StatusCode);
    }

    [PgFact]
    public async Task The_first_payment_is_recorded_once_and_never_cleared()
    {
        var t = await Seed.TournamentAsync(_db.Source);
        var host = await Seed.UserAsync(_db.Source);
        var team = await Seed.TeamAsync(_db.Source, t, host: host, closedAgo: TimeSpan.FromMinutes(5), reserved: true);
        Assert.Null(await ScalarAsync<DateTime?>("SELECT first_payment_at FROM tournaments WHERE id = @Id", new { Id = t }));

        await SqlAsync("UPDATE team_members SET paid_at = now() - interval '1 hour' WHERE team_id = @T", new { T = team });
        var first = await ScalarAsync<DateTime?>("SELECT first_payment_at FROM tournaments WHERE id = @Id", new { Id = t });
        Assert.NotNull(first);

        // outro pagamento, mais tarde, não muda; e libertar a reserva não desbloqueia
        var second = await Seed.UserAsync(_db.Source);
        await Seed.MemberAsync(_db.Source, team, t, second, paid: true);
        await SqlAsync("UPDATE team_members SET paid_at = NULL WHERE team_id = @T", new { T = team });
        Assert.Equal(first, await ScalarAsync<DateTime?>("SELECT first_payment_at FROM tournaments WHERE id = @Id", new { Id = t }));
    }

    // ---------- 13d-1: torneio à espera de decisão do gestor ----------

    private TournamentDecisionService Decision() => _factory!.Services.GetRequiredService<TournamentDecisionService>();

    /// <summary>Torneio de um clube, com inscrições já fechadas, uma equipa confirmada (que pagou) e o mínimo por atingir.</summary>
    private async Task<(Guid Tournament, Guid Host, Guid Team)> BelowMinimumAsync(Guid clubId, string name = "Taça Curta")
    {
        var t = await Seed.TournamentAsync(_db.Source, status: "registration_closed", club: clubId, name: name, closesIn: TimeSpan.FromHours(-1));
        await SqlAsync("UPDATE tournaments SET starts_on = current_date + 20, ends_on = current_date + 21, min_teams = 2, first_payment_at = now() WHERE id = @Id", new { Id = t });
        var host = await Seed.UserAsync(_db.Source);
        var team = await Seed.TeamAsync(_db.Source, t, host, closedAgo: TimeSpan.FromHours(2), confirmed: true);
        return (t, host, team);
    }

    private Task<bool> AwaitingAsync(Guid t) =>
        ScalarAsync<bool>("SELECT awaiting_decision_at IS NOT NULL FROM tournaments WHERE id = @Id", new { Id = t });

    [PgFact]
    public async Task A_closed_tournament_below_the_minimum_awaits_the_managers_decision_and_the_manager_is_emailed()
    {
        var m = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var (t, _, _) = await BelowMinimumAsync(club);

        // não entram: com o mínimo, ainda abertas, de demonstração, ou com uma reserva a meio do pagamento
        var enough = await Seed.TournamentAsync(_db.Source, status: "registration_closed", club: club, closesIn: TimeSpan.FromHours(-1));
        await Seed.TeamAsync(_db.Source, enough, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromHours(2), confirmed: true);
        await Seed.TeamAsync(_db.Source, enough, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromHours(2), confirmed: true);
        var open = await Seed.TournamentAsync(_db.Source, club: club);
        var demo = await Seed.TournamentAsync(_db.Source, status: "registration_closed", closesIn: TimeSpan.FromHours(-1));
        await SqlAsync("UPDATE tournaments SET is_demo = true WHERE id = @Id", new { Id = demo });
        var paying = await Seed.TournamentAsync(_db.Source, status: "registration_closed", club: club, closesIn: TimeSpan.FromHours(-1));
        await Seed.TeamAsync(_db.Source, paying, await Seed.UserAsync(_db.Source), closedAgo: TimeSpan.FromMinutes(5), reserved: true);

        var first = await Decision().RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, first.Flagged);
        Assert.True(await AwaitingAsync(t));
        Assert.False(await AwaitingAsync(enough));
        Assert.False(await AwaitingAsync(open));
        Assert.False(await AwaitingAsync(demo));
        Assert.False(await AwaitingAsync(paying));
        Assert.Contains(_email.Sent, e => e.To == m.Email && e.Subject.Contains("precisa da tua decisão"));

        // outra volta não repete nada
        var before = _email.Sent.Count;
        var second = await Decision().RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, second.Flagged);
        Assert.Equal(before, _email.Sent.Count);

        // o painel mostra o estado e o prazo de 7 dias
        var item = (await JsonOf(await SendAsync(HttpMethod.Get, "/api/v1/staff/club-tournaments", m))).GetProperty("items")
            .EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == t);
        Assert.NotEqual(JsonValueKind.Null, item.GetProperty("awaitingDecisionAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, item.GetProperty("decisionDeadline").ValueKind);
    }

    [PgFact]
    public async Task The_manager_is_warned_on_day_3_and_day_6_once_each()
    {
        var m = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var (t, _, _) = await BelowMinimumAsync(club);
        await Decision().RunOnceAsync(CancellationToken.None);
        int Reminders() => _email.Sent.Count(e => e.To == m.Email && e.Subject.StartsWith("Lembrete"));

        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Warned);
        await SqlAsync("UPDATE tournaments SET awaiting_decision_at = now() - interval '3 days 1 hour' WHERE id = @Id", new { Id = t });
        Assert.Equal(1, (await Decision().RunOnceAsync(CancellationToken.None)).Warned);
        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Warned);
        Assert.Equal(1, Reminders());

        await SqlAsync("UPDATE tournaments SET awaiting_decision_at = now() - interval '6 days 1 hour' WHERE id = @Id", new { Id = t });
        Assert.Equal(1, (await Decision().RunOnceAsync(CancellationToken.None)).Warned);
        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Warned);
        Assert.Equal(2, Reminders());
        Assert.Equal("registration_closed", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
    }

    [PgFact]
    public async Task Without_a_decision_in_7_days_the_tournament_is_cancelled_refunds_are_recorded_and_teams_are_told()
    {
        var m = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var (t, host, team) = await BelowMinimumAsync(club);
        await Decision().RunOnceAsync(CancellationToken.None);
        var pendingRequest = Guid.NewGuid();
        await SqlAsync(
            """
            INSERT INTO staff_requests (id, kind, requested_by, target_tournament_id, reason, created_at, expires_at)
            VALUES (@Id, 'tournament_cancel_request', @By, @T, 'x', now(), now() + interval '1 day')
            """, new { Id = pendingRequest, By = m.Id, T = t });

        await SqlAsync("UPDATE tournaments SET awaiting_decision_at = now() - interval '6 days 23 hours' WHERE id = @Id", new { Id = t });
        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Cancelled);
        Assert.Equal("registration_closed", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));

        await SqlAsync("UPDATE tournaments SET awaiting_decision_at = now() - interval '7 days 1 minute' WHERE id = @Id", new { Id = t });
        Assert.Equal(1, (await Decision().RunOnceAsync(CancellationToken.None)).Cancelled);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.False(await AwaitingAsync(t));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(team, await ScalarAsync<Guid>("SELECT team_id FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(500, await ScalarAsync<int>("SELECT amount_cents FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Null(await ScalarAsync<Guid?>("SELECT request_id FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = 'tournament_cancelled'", new { U = host }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.cancelled' AND after_data->>'via' = 'auto_cancel'"));
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM staff_requests WHERE id = @Id", new { Id = pendingRequest }));

        // já cancelado: nova volta não repete
        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Cancelled);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
    }

    [PgFact]
    public async Task The_manager_extends_registration_within_the_close_rule_and_members_are_told()
    {
        var m = await SessionAsync("manager");
        var other = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var (t, host, _) = await BelowMinimumAsync(club);
        var url = $"/api/v1/staff/club-tournaments/{t}/extend-registration";
        var good = DateTime.UtcNow.AddDays(5);

        // ainda não está à espera de decisão
        Assert.Equal("tournament_not_awaiting_decision", (await JsonOf(await SendAsync(HttpMethod.Post, url, m, new { registrationClosesAt = good }))).GetProperty("code").GetString());
        await Decision().RunOnceAsync(CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, url, other, new { registrationClosesAt = good })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, url, await SessionAsync("admin"), new { registrationClosesAt = good })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, url, m, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, url, m, new { registrationClosesAt = DateTime.UtcNow.AddMinutes(30) })).StatusCode);
        // o início é daqui a 20 dias: depois do dia anterior ao início já não vale
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, url, m, new { registrationClosesAt = DateTime.UtcNow.AddDays(21) })).StatusCode);
        Assert.True(await AwaitingAsync(t));

        var ok = await SendAsync(HttpMethod.Post, url, m, new { registrationClosesAt = good });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.False(await AwaitingAsync(t));
        Assert.True(await ScalarAsync<bool>("SELECT registration_closes_at > now() + interval '4 days' FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = 'tournament_changed'", new { U = host }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.registration_extended'"));

        // aberto outra vez: o job não o volta a marcar
        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Flagged);
        Assert.Equal("tournament_not_awaiting_decision", (await JsonOf(await SendAsync(HttpMethod.Post, url, m, new { registrationClosesAt = good }))).GetProperty("code").GetString());
    }

    [PgFact]
    public async Task The_managers_cancel_request_needs_an_admin_with_reauth_and_records_the_refunds()
    {
        var m = await SessionAsync("manager");
        var other = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        await SessionAsync("admin"); // um pedido do gestor só se abre com pelo menos 1 admin ativo
        var (t, host, team) = await BelowMinimumAsync(club);
        var body = new { kind = "tournament_cancel_request", targetId = t, reason = "Equipas insuficientes" };

        // só depois de ficar à espera de decisão
        var early = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", m, body);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("invalid_target", (await JsonOf(early)).GetProperty("code").GetString());
        await Decision().RunOnceAsync(CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", other, body)).StatusCode);
        var created = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", m, body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reqId = (await JsonOf(created)).GetProperty("id").GetGuid();
        Assert.Equal("registration_closed", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));

        // sem reautenticação não decide; com ela, sim
        var noReauth = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", await SessionAsync("admin", reauth: false));
        Assert.False(noReauth.IsSuccessStatusCode);
        Assert.Equal("reauth_required", (await JsonOf(noReauth)).GetProperty("code").GetString());
        Assert.Equal("registration_closed", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));

        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", await SessionAsync("admin"));
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal("cancelled", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Equal(team, await ScalarAsync<Guid>("SELECT team_id FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(reqId, await ScalarAsync<Guid>("SELECT request_id FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = 'tournament_cancelled'", new { U = host }));
        Assert.Contains(_email.Sent, e => e.To == m.Email && e.Subject.Contains("aceite", StringComparison.OrdinalIgnoreCase));
    }

    [PgFact]
    public async Task The_managers_cancel_request_is_refused_without_payments()
    {
        var m = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        await SessionAsync("admin"); // um pedido do gestor só se abre com pelo menos 1 admin ativo
        var (t, _, _) = await BelowMinimumAsync(club);
        await SqlAsync("UPDATE tournaments SET first_payment_at = NULL WHERE id = @Id", new { Id = t });
        await Decision().RunOnceAsync(CancellationToken.None);

        // sem pagamentos o gestor cancela logo (13c); o pedido ao admin é só para torneios com pagamentos
        var res = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", m, new { kind = "tournament_cancel_request", targetId = t, reason = "Equipas insuficientes" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("invalid_target", (await JsonOf(res)).GetProperty("code").GetString());
    }

    // ---------- 13d-2: mudar as datas depois do 1.º pagamento ----------

    private DateConfirmationService Confirmations() => _factory!.Services.GetRequiredService<DateConfirmationService>();

    private static DateOnly InDays(int n) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(n);

    /// <summary>Torneio aberto com 1.º pagamento: uma equipa que pagou (líder = PaidHost) e uma ainda em formação (sem pagamentos).</summary>
    private async Task<(Guid T, Guid PaidHost, Guid PaidTeam, Guid FreeHost)> PaidForDatesAsync(Guid club, string name = "Taça das Datas")
    {
        var t = await Seed.TournamentAsync(_db.Source, club: club, name: name, closesIn: TimeSpan.FromDays(5));
        await SqlAsync("UPDATE tournaments SET starts_on = current_date + 20, ends_on = current_date + 21, first_payment_at = now() WHERE id = @Id", new { Id = t });
        var paidHost = await Seed.UserAsync(_db.Source);
        var paid = await Seed.TeamAsync(_db.Source, t, paidHost, closedAgo: TimeSpan.FromHours(2), confirmed: true);
        var freeHost = await Seed.UserAsync(_db.Source);
        await Seed.TeamAsync(_db.Source, t, freeHost);
        return (t, paidHost, paid, freeHost);
    }

    private Task<int> UserNoticesAsync(Guid user, string type) =>
        ScalarAsync<int>("SELECT count(*)::int FROM notifications WHERE user_id = @U AND type = @T", new { U = user, T = type });

    private async Task<Guid> ApprovedDatesRequestAsync(Who manager, Guid t, int startIn = 25, int endIn = 26)
    {
        var created = await SendAsync(HttpMethod.Post, "/api/v1/staff/requests", manager,
            new { kind = "tournament_dates_request", targetId = t, reason = "Pavilhão só livre mais tarde", startsOn = InDays(startIn), endsOn = InDays(endIn) });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reqId = (await JsonOf(created)).GetProperty("id").GetGuid();
        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", await SessionAsync("admin", reauth: false));
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        return reqId;
    }

    [PgFact]
    public async Task The_manager_asks_to_change_the_dates_with_validations_and_one_admin_decides_without_reauth()
    {
        var m = await SessionAsync("manager");
        var other = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var (t, paidHost, _, freeHost) = await PaidForDatesAsync(club);
        object Body(DateOnly s, DateOnly e) => new { kind = "tournament_dates_request", targetId = t, reason = "Pavilhão indisponível", startsOn = s, endsOn = e };
        Task<HttpResponseMessage> Ask(Who who, object body) => SendAsync(HttpMethod.Post, "/api/v1/staff/requests", who, body);

        // permissões
        Assert.Equal(HttpStatusCode.NotFound, (await Ask(other, Body(InDays(25), InDays(26)))).StatusCode);
        Assert.False((await Ask(admin, Body(InDays(25), InDays(26)))).IsSuccessStatusCode);

        // validações: início no passado, fim antes do início, início cedo demais para o fim das inscrições, nada a alterar, em falta
        foreach (var bad in new[] { Body(InDays(-1), InDays(1)), Body(InDays(25), InDays(24)), Body(InDays(6), InDays(7)) })
        {
            var res = await Ask(m, bad);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("validation_error", (await JsonOf(res)).GetProperty("code").GetString());
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(m, new { kind = "tournament_dates_request", targetId = t, reason = "x" })).StatusCode);
        var same = await Ask(m, Body(InDays(20), InDays(21)));
        Assert.Equal(HttpStatusCode.Conflict, same.StatusCode);
        Assert.Equal("invalid_target", (await JsonOf(same)).GetProperty("code").GetString());

        // sem pagamentos o gestor edita as datas diretamente: o pedido é recusado
        await SqlAsync("UPDATE tournaments SET first_payment_at = NULL WHERE id = @Id", new { Id = t });
        Assert.Equal("invalid_target", (await JsonOf(await Ask(m, Body(InDays(25), InDays(26))))).GetProperty("code").GetString());
        await SqlAsync("UPDATE tournaments SET first_payment_at = now() WHERE id = @Id", new { Id = t });

        // pedido válido: nada muda até um admin aprovar (sem reautenticação)
        var created = await Ask(m, Body(InDays(25), InDays(26)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reqId = (await JsonOf(created)).GetProperty("id").GetGuid();
        Assert.True(await ScalarAsync<bool>("SELECT starts_on = current_date + 20 FROM tournaments WHERE id = @Id", new { Id = t }));
        var approve = await SendAsync(HttpMethod.Post, $"/api/v1/staff/requests/{reqId}/approve", await SessionAsync("admin", reauth: false));
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        Assert.True(await ScalarAsync<bool>("SELECT starts_on = current_date + 25 AND ends_on = current_date + 26 FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.dates_changed'"));

        // todos os membros recebem o aviso; só o líder da equipa que pagou recebe o pedido de confirmação (prazo ~48 h)
        Assert.Equal(1, await UserNoticesAsync(paidHost, "tournament_changed"));
        Assert.Equal(1, await UserNoticesAsync(freeHost, "tournament_changed"));
        Assert.Equal(1, await UserNoticesAsync(paidHost, "dates_confirmation"));
        Assert.Equal(0, await UserNoticesAsync(freeHost, "dates_confirmation"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM tournament_date_confirmations WHERE tournament_id = @Id AND status = 'pending'", new { Id = t }));
        Assert.True(await ScalarAsync<bool>(
            "SELECT deadline_at BETWEEN now() + interval '47 hours' AND now() + interval '49 hours' FROM tournament_date_confirmations WHERE tournament_id = @Id", new { Id = t }));

        // enquanto houver equipas por responder não se abre outro pedido de datas
        var again = await Ask(m, Body(InDays(30), InDays(31)));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [PgFact]
    public async Task A_leader_who_confirms_stays_and_one_who_declines_leaves_with_a_full_refund()
    {
        var m = await SessionAsync("manager");
        await SessionAsync("admin");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var (t, stayHost, stayTeam, _) = await PaidForDatesAsync(club);
        var leaveHost = await Seed.UserAsync(_db.Source);
        var leaveTeam = await Seed.TeamAsync(_db.Source, t, leaveHost, closedAgo: TimeSpan.FromHours(1), confirmed: true);
        var reqId = await ApprovedDatesRequestAsync(m, t);
        async Task<Guid> ConfOf(Guid team) => await ScalarAsync<Guid>("SELECT id FROM tournament_date_confirmations WHERE team_id = @T", new { T = team });
        var stay = await ConfOf(stayTeam);
        var leave = await ConfOf(leaveTeam);

        // só o líder da equipa responde; a resposta é obrigatória
        Assert.Equal("confirmation_not_found", (await Confirmations().AnswerAsync(leaveHost, stay, true, CancellationToken.None))!.Code);
        Assert.Equal("validation_error", (await Confirmations().AnswerAsync(stayHost, stay, null, CancellationToken.None))!.Code);

        Assert.Null(await Confirmations().AnswerAsync(stayHost, stay, true, CancellationToken.None));
        Assert.Equal("confirmed", await ScalarAsync<string>("SELECT status FROM tournament_date_confirmations WHERE id = @Id", new { Id = stay }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM teams WHERE id = @Id", new { Id = stayTeam }));
        Assert.Equal("confirmation_answered", (await Confirmations().AnswerAsync(stayHost, stay, false, CancellationToken.None))!.Code);
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM refunds_due WHERE team_id = @Id", new { Id = stayTeam }));

        Assert.Null(await Confirmations().AnswerAsync(leaveHost, leave, false, CancellationToken.None));
        Assert.Equal("declined", await ScalarAsync<string>("SELECT status FROM tournament_date_confirmations WHERE id = @Id", new { Id = leave }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM teams WHERE id = @Id", new { Id = leaveTeam }));
        Assert.Equal(500, await ScalarAsync<int>("SELECT amount_cents FROM refunds_due WHERE tournament_id = @Id AND team_name = (SELECT team_name FROM tournament_date_confirmations WHERE id = @C)", new { Id = t, C = leave }));
        Assert.Equal("pending", await ScalarAsync<string>("SELECT status FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(reqId, await ScalarAsync<Guid>("SELECT request_id FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(1, await UserNoticesAsync(leaveHost, "team_eliminated"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM staff_audit_log WHERE action = 'tournament.team_left_after_dates_change'"));
    }

    [PgFact]
    public async Task A_leader_who_does_not_answer_in_time_leaves_and_the_admin_can_adjust_the_deadline()
    {
        var m = await SessionAsync("manager");
        await SessionAsync("admin");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var (t, host, team, _) = await PaidForDatesAsync(club);
        await ApprovedDatesRequestAsync(m, t);
        var url = $"/api/v1/staff/club-tournaments/{t}/date-confirmations";
        var deadline = $"{url}/deadline";

        // o admin ajusta o prazo (o gestor não); o prazo passa a contar a partir de agora
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, deadline, m, new { hours = 72 })).StatusCode);
        var admin = await SessionAsync("admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, deadline, admin, new { hours = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, deadline, admin, new { hours = 500 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, deadline, admin, new { hours = 72 })).StatusCode);
        Assert.True(await ScalarAsync<bool>("SELECT deadline_at > now() + interval '71 hours' FROM tournament_date_confirmations WHERE team_id = @T", new { T = team }));

        // o gestor e o admin veem as confirmações; outro gestor não
        var seen = (await JsonOf(await SendAsync(HttpMethod.Get, url, m))).GetProperty("items");
        Assert.Equal(1, seen.GetArrayLength());
        Assert.Equal("pending", seen[0].GetProperty("status").GetString());
        Assert.Equal(1, (await JsonOf(await SendAsync(HttpMethod.Get, url, admin))).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await JsonOf(await SendAsync(HttpMethod.Get, url, await SessionAsync("manager")))).GetProperty("items").GetArrayLength());

        // ainda dentro do prazo: nada acontece
        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Expired);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM teams WHERE id = @Id", new { Id = team }));

        // prazo ultrapassado sem resposta
        await SqlAsync("UPDATE tournament_date_confirmations SET deadline_at = now() - interval '1 minute' WHERE team_id = @T", new { T = team });
        Assert.Equal(1, (await Decision().RunOnceAsync(CancellationToken.None)).Expired);
        Assert.Equal("expired", await ScalarAsync<string>("SELECT status FROM tournament_date_confirmations WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM teams WHERE id = @Id", new { Id = team }));
        Assert.Equal(500, await ScalarAsync<int>("SELECT amount_cents FROM refunds_due WHERE tournament_id = @Id", new { Id = t }));
        Assert.Equal(1, await UserNoticesAsync(host, "team_eliminated"));
        Assert.Equal(0, (await Decision().RunOnceAsync(CancellationToken.None)).Expired);

        // tarde demais para responder
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, deadline, admin, new { hours = 24 })).StatusCode);
    }

    // ---------- 14j: capa de um torneio já publicado ----------

    [PgFact]
    public async Task The_manager_changes_and_removes_the_cover_of_a_published_tournament_and_it_is_audited()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var other = await SessionAsync("manager");
        var clubId = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var t = await Seed.TournamentAsync(_db.Source, club: clubId, name: "Torneio Publicado Com Capa");
        var url = $"/api/v1/staff/club-tournaments/{t}/cover";
        var storage = _factory!.Services.GetRequiredService<IImageStorage>();

        var up = await RawAsync(HttpMethod.Put, url, m, Png(2400, 1200));
        Assert.Equal(HttpStatusCode.OK, up.StatusCode);
        var key1 = (await JsonOf(up)).GetProperty("coverKey").GetGuid();
        Assert.NotNull(await storage.ReadAsync($"cover_{key1:N}.webp", default));
        Assert.Equal(HttpStatusCode.OK, (await RawAsync(HttpMethod.Get, url + "?size=thumb", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RawAsync(HttpMethod.Get, url, other)).StatusCode);

        var again = await RawAsync(HttpMethod.Put, url, m, Png());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var key2 = (await JsonOf(again)).GetProperty("coverKey").GetGuid();
        Assert.NotEqual(key1, key2);
        Assert.Null(await storage.ReadAsync($"cover_{key1:N}.webp", default));
        Assert.Null(await storage.ReadAsync($"cover_{key1:N}_thumb.webp", default));

        var del = await RawAsync(HttpMethod.Delete, url, m);
        Assert.Equal(HttpStatusCode.OK, del.StatusCode);
        Assert.False((await JsonOf(del)).GetProperty("hasCover").GetBoolean());
        Assert.Null(await storage.ReadAsync($"cover_{key2:N}.webp", default));
        Assert.Equal(HttpStatusCode.NotFound, (await RawAsync(HttpMethod.Delete, url, m)).StatusCode);

        // ninguém é avisado por mudar a capa
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM notifications"));
        var actions = (await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/audit?clubId={clubId}&limit=200", admin)))
            .GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Equal(2, actions.Count(a => a == "tournament.cover_set"));
        Assert.Contains("tournament.cover_removed", actions);
    }

    [PgFact]
    public async Task The_cover_of_a_published_tournament_is_closed_to_admins_other_clubs_and_finished_or_suspended_tournaments()
    {
        var m = await SessionAsync("manager");
        var clubId = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var t = await Seed.TournamentAsync(_db.Source, club: clubId, name: "Torneio Com Regras");
        var url = $"/api/v1/staff/club-tournaments/{t}/cover";

        Assert.Equal(HttpStatusCode.Forbidden, (await RawAsync(HttpMethod.Put, url, await SessionAsync("admin"), Png())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RawAsync(HttpMethod.Put, url, await SessionAsync("manager"), Png())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RawAsync(HttpMethod.Put, url, m, System.Text.Encoding.UTF8.GetBytes("não é imagem"))).StatusCode);

        await SqlAsync("UPDATE tournaments SET suspended_at = now(), suspended_by = @By, suspension_reason = 'teste' WHERE id = @T", new { T = t, By = m.Id });
        Assert.Equal(HttpStatusCode.Conflict, (await RawAsync(HttpMethod.Put, url, m, Png())).StatusCode);

        await SqlAsync("UPDATE tournaments SET suspended_at = NULL, suspended_by = NULL, suspension_reason = NULL, status = 'finished' WHERE id = @T", new { T = t });
        Assert.Equal(HttpStatusCode.Conflict, (await RawAsync(HttpMethod.Put, url, m, Png())).StatusCode);
        Assert.Null(await ScalarAsync<Guid?>("SELECT cover_key FROM tournaments WHERE id = @T", new { T = t }));
    }

    // ---------- 15a: jogadores de cada equipa ----------

    [PgFact]
    public async Task The_manager_and_the_admin_see_the_players_of_a_team_and_every_view_is_audited()
    {
        var m = await SessionAsync("manager");
        var admin = await SessionAsync("admin");
        var other = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var t = await Seed.TournamentAsync(_db.Source, club: club, name: "Torneio Com Jogadores");
        var leader = await Seed.UserAsync(_db.Source, gender: "female", age: 40, displayName: "Ana Líder");
        var team = await Seed.TeamAsync(_db.Source, t, host: leader, name: "Equipa Dos Jogadores");
        var young = await Seed.UserAsync(_db.Source, gender: "male", age: 17, displayName: "Rui Júnior");
        await Seed.MemberAsync(_db.Source, team, t, young, paid: true);
        var url = $"/api/v1/staff/club-tournaments/{t}/teams/{team}/members";

        var res = await JsonOf(await SendAsync(HttpMethod.Get, url, m));
        var members = res.GetProperty("members").EnumerateArray().ToList();
        Assert.Equal(2, members.Count);
        Assert.Equal("Ana Líder", members[0].GetProperty("name").GetString());
        Assert.True(members[0].GetProperty("isLeader").GetBoolean());
        Assert.Equal(40, members[0].GetProperty("age").GetInt32());
        Assert.Equal("female", members[0].GetProperty("gender").GetString());
        Assert.Equal("Rui Júnior", members[1].GetProperty("name").GetString());
        Assert.False(members[1].GetProperty("isLeader").GetBoolean());
        Assert.Equal(17, members[1].GetProperty("age").GetInt32());
        Assert.True(members[1].GetProperty("paid").GetBoolean());
        Assert.False(res.GetProperty("team").GetProperty("withdrawn").GetBoolean());
        Assert.False(members[0].TryGetProperty("email", out _));
        Assert.False(members[0].TryGetProperty("birthDate", out _));

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, url, admin)).StatusCode);
        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT count(*)::int FROM staff_audit_log WHERE action = 'team.members_viewed' AND target_id = @T AND club_id = @C",
            new { T = team.ToString(), C = club }));

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, url, other)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewClient().GetAsync(url)).StatusCode);
        var elsewhere = await Seed.TournamentAsync(_db.Source, club: club, name: "Outro Torneio");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{elsewhere}/teams/{team}/members", m)).StatusCode);
    }

    [PgFact]
    public async Task A_withdrawn_team_is_still_listed_with_its_reason()
    {
        var m = await SessionAsync("manager");
        var club = await ScalarAsync<Guid>("SELECT club_id FROM staff_users WHERE id = @Id", new { m.Id });
        var t = await Seed.TournamentAsync(_db.Source, club: club, name: "Torneio Com Saidas");
        var team = await Seed.TeamAsync(_db.Source, t, host: await Seed.UserAsync(_db.Source), name: "Equipa Que Saiu");
        await SqlAsync(
            "UPDATE teams SET withdrawn_at = now(), withdrawn_kind = 'manager', withdrawn_reason = 'Faltou ao calendário' WHERE id = @T", new { T = team });

        var res = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{t}/teams", m));
        var item = res.GetProperty("teams").EnumerateArray().Single();
        Assert.True(item.GetProperty("withdrawn").GetBoolean());
        Assert.Equal("Faltou ao calendário", item.GetProperty("withdrawnReason").GetString());

        var members = await JsonOf(await SendAsync(HttpMethod.Get, $"/api/v1/staff/club-tournaments/{t}/teams/{team}/members", m));
        Assert.True(members.GetProperty("team").GetProperty("withdrawn").GetBoolean());
    }
}
