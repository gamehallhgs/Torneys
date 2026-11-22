using Dapper;
using Npgsql;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>Fase 12c-1: modelo de dados da suspensão (migração 027), testado diretamente na base de dados.</summary>
public class SuspensionDbTests : DbTest
{
    private async Task<Guid> AdminAsync()
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO staff_users (id, role, email, display_name, password_hash) VALUES (@Id, 'admin', @Email, 'Admin de teste', 'x')",
            new { Id = id, Email = $"a{id:N}@teste.pt" });
        return id;
    }

    private async Task<Guid> ClubAsync()
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO clubs (id, name) VALUES (@Id, @Name)", new { Id = id, Name = "Clube " + id.ToString("N") });
        return id;
    }

    private Task InsertRequestAsync(Guid by, Guid? staff, Guid? club, Guid? tournament, string kind) => ExecAsync(
        """
        INSERT INTO staff_requests (id, kind, requested_by, target_staff_id, target_club_id, target_tournament_id, reason, created_at, expires_at)
        VALUES (@Id, @Kind, @By, @Staff, @Club, @T, 'motivo', now(), now() + interval '24 hours')
        """,
        new { Id = Guid.NewGuid(), Kind = kind, By = by, Staff = staff, Club = club, T = tournament });

    private static async Task FailsAsync(Func<Task> act) => await Assert.ThrowsAsync<PostgresException>(act);

    [PgFact]
    public async Task A_suspension_needs_all_its_fields_and_a_suspendable_status()
    {
        var admin = await AdminAsync();
        var open = await Seed.TournamentAsync(Src);
        var draft = await Seed.TournamentAsync(Src, status: "draft");

        // só a data: incoerente
        await FailsAsync(() => ExecAsync("UPDATE tournaments SET suspended_at = now() WHERE id = @Id", new { Id = open }));
        // rascunho não se suspende
        await FailsAsync(() => ExecAsync(
            "UPDATE tournaments SET suspended_at = now(), suspended_by = @A, suspension_reason = 'x' WHERE id = @Id", new { Id = draft, A = admin }));
        // completo e em estado válido
        await ExecAsync(
            "UPDATE tournaments SET suspended_at = now(), suspended_by = @A, suspension_reason = 'x' WHERE id = @Id", new { Id = open, A = admin });
        Assert.Equal("registration_open", await ScalarAsync<string>("SELECT status FROM tournaments WHERE id = @Id", new { Id = open }));
    }

    [PgFact]
    public async Task A_request_has_exactly_one_target()
    {
        var admin = await AdminAsync();
        var other = await AdminAsync();
        var club = await ClubAsync();
        var t = await Seed.TournamentAsync(Src);

        await InsertRequestAsync(admin, null, club, null, "club_suspend");
        await InsertRequestAsync(admin, null, null, t, "tournament_suspend");
        await InsertRequestAsync(admin, other, null, null, "mfa_reset");

        await FailsAsync(() => InsertRequestAsync(admin, null, null, null, "club_suspend"));        // sem alvo
        await FailsAsync(() => InsertRequestAsync(admin, other, club, null, "club_suspend"));       // dois alvos
    }

    [PgFact]
    public async Task Only_one_open_request_per_kind_and_target()
    {
        var admin = await AdminAsync();
        var club = await ClubAsync();
        var t = await Seed.TournamentAsync(Src);

        await InsertRequestAsync(admin, null, club, null, "club_suspend");
        await FailsAsync(() => InsertRequestAsync(admin, null, club, null, "club_suspend"));
        await InsertRequestAsync(admin, null, club, null, "club_reactivate");   // outro tipo: pode

        await InsertRequestAsync(admin, null, null, t, "tournament_suspend");
        await FailsAsync(() => InsertRequestAsync(admin, null, null, t, "tournament_suspend"));
    }
}
