using GameHall.Api.Modules.Teams;
using GameHall.Api.Modules.Tournaments;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>Fase 12c-1: um torneio suspenso não aceita ações das equipas e os trabalhos em segundo plano ignoram-no.</summary>
public class SuspensionRulesTests : DbTest
{
    private async Task SuspendAsync(Guid tournament)
    {
        var admin = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO staff_users (id, role, email, display_name, password_hash) VALUES (@Id, 'admin', @Email, 'Admin', 'x')",
            new { Id = admin, Email = $"a{admin:N}@teste.pt" });
        await ExecAsync(
            "UPDATE tournaments SET suspended_at = now(), suspended_by = @A, suspension_reason = 'teste' WHERE id = @Id",
            new { Id = tournament, A = admin });
    }

    [PgFact]
    public async Task A_suspended_tournament_does_not_accept_new_teams()
    {
        var t = await Seed.TournamentAsync(Src);
        await SuspendAsync(t);

        var r = await Teams().CreateTeamAsync(await Seed.UserAsync(Src), t, new CreateTeamRequest("Os Tubarões", "#E53935"), CancellationToken.None);

        Assert.False(r.IsOk);
        Assert.Equal("tournament_suspended", r.Error?.Code);
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM teams WHERE tournament_id = @Id", new { Id = t }));
    }

    [PgFact]
    public async Task Registration_job_ignores_a_suspended_tournament_past_its_deadline()
    {
        var t = await Seed.TournamentAsync(Src, closesIn: TimeSpan.FromHours(-1));
        var open = await Seed.TeamAsync(Src, t, await Seed.UserAsync(Src));
        await SuspendAsync(t);

        await new RegistrationLifecycleService(Src, Config(), NullLogger<RegistrationLifecycleService>.Instance)
            .RunOnceAsync(CancellationToken.None);

        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = t }));
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM teams WHERE id = @Id", new { Id = open }));
    }

    [PgFact]
    public async Task Reservation_sweep_ignores_a_suspended_tournament()
    {
        var t = await Seed.TournamentAsync(Src);
        var team = await Seed.TeamAsync(Src, t, await Seed.UserAsync(Src), closedAgo: TimeSpan.FromHours(1));
        await SuspendAsync(t);

        await Reservations().SweepAsync(t, CancellationToken.None);

        Assert.Null(await ScalarAsync<DateTime?>("SELECT reserved_at FROM teams WHERE id = @Id", new { Id = team }));
    }
}
