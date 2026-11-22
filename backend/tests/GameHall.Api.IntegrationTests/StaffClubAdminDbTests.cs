using Dapper;
using Npgsql;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>Fase 12b: migração 026 (dados mínimos do clube e convites de transferência), direto à base de dados.</summary>
public class StaffClubAdminDbTests : DbTest
{
    [PgFact]
    public async Task A_club_keeps_its_contact_and_place_fields_and_refuses_empty_or_oversized_ones()
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO clubs (id, name, contact_email, district, municipality, parish) VALUES (@Id, 'Clube A', 'a@b.pt', 'Braga', 'Guimarães', 'Azurém')",
            new { Id = id });

        var empty = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync("UPDATE clubs SET district = '   ' WHERE id = @Id", new { Id = id }));
        Assert.Equal("23514", empty.SqlState);

        var long101 = new string('x', 101);
        var tooLong = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync("UPDATE clubs SET parish = @V WHERE id = @Id", new { Id = id, V = long101 }));
        Assert.Equal("23514", tooLong.SqlState);

        // as colunas novas são opcionais: os clubes antigos (sem estes dados) continuam válidos
        await ExecAsync("INSERT INTO clubs (id, name) VALUES (@Id, 'Clube Antigo')", new { Id = Guid.NewGuid() });
    }

    [PgFact]
    public async Task Only_manager_invitations_can_point_to_an_existing_account()
    {
        var club = Guid.NewGuid();
        var staff = Guid.NewGuid();
        await ExecAsync("INSERT INTO clubs (id, name) VALUES (@Id, 'Clube T')", new { Id = club });
        await ExecAsync(
            "INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash) VALUES (@Id, 'manager', @Club, 'm@teste.pt', 'M', 'x')",
            new { Id = staff, Club = club });

        await ExecAsync(
            "INSERT INTO staff_invitations (id, token_hash, email, role, club_id, for_staff_id, expires_at) VALUES (gen_random_uuid(), 'h1', 'novo@teste.pt', 'manager', @Club, @Staff, now() + interval '1 day')",
            new { Club = club, Staff = staff });

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(
            "INSERT INTO staff_invitations (id, token_hash, email, role, club_id, for_staff_id, expires_at) VALUES (gen_random_uuid(), 'h2', 'ref@teste.pt', 'referee', @Club, @Staff, now() + interval '1 day')",
            new { Club = club, Staff = staff }));
        Assert.Equal("ck_staff_invitations_transfer_manager", ex.ConstraintName);
    }
}
