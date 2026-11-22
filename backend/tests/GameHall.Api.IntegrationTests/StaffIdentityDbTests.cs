using Dapper;
using Npgsql;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Fase 10a: modelo de dados da identidade do staff (migração 020). Testes diretos à base de dados:
/// email único entre jogadores e staff, um gestor ativo por clube, clubes que nunca se apagam, role fixo dos jogadores.
/// </summary>
public class StaffIdentityDbTests : DbTest
{
    private async Task<Guid> ClubAsync(string name)
    {
        var id = Guid.NewGuid();
        await using var c = await Src.OpenConnectionAsync();
        await c.ExecuteAsync("INSERT INTO clubs (id, name) VALUES (@Id, @Name)", new { Id = id, Name = name });
        return id;
    }

    private async Task<Guid> StaffAsync(string role, Guid? clubId, string email, string status = "active")
    {
        var id = Guid.NewGuid();
        await using var c = await Src.OpenConnectionAsync();
        await c.ExecuteAsync(
            """
            INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash, status, disabled_at)
            VALUES (@Id, @Role, @ClubId, @Email, 'Staff de teste', 'x', @Status, CASE WHEN @Status = 'disabled' THEN now() END)
            """,
            new { Id = id, Role = role, ClubId = clubId, Email = email, Status = status });
        return id;
    }

    private async Task<string> EmailOfAsync(Guid userId)
    {
        await using var c = await Src.OpenConnectionAsync();
        return await c.QuerySingleAsync<string>("SELECT email FROM users WHERE id = @Id", new { Id = userId });
    }

    [PgFact]
    public async Task A_staff_email_cannot_be_used_by_a_new_player()
    {
        await StaffAsync("admin", null, "staff.unico@teste.pt");

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var c = await Src.OpenConnectionAsync();
            await c.ExecuteAsync(
                """
                INSERT INTO users (id, email, password_hash, display_name, birth_date, role, created_at, updated_at, username, username_tag, gender)
                VALUES (gen_random_uuid(), 'STAFF.UNICO@teste.pt', 'x', 'Jogador', date '1990-01-01', 0, now(), now(), 'jogador.novo', '001', 'male')
                """);
        });

        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("pk_email_registry", ex.ConstraintName);
    }

    [PgFact]
    public async Task A_player_email_cannot_be_used_by_new_staff_not_even_with_other_letter_case()
    {
        var player = await Seed.UserAsync(Src);
        var email = await EmailOfAsync(player);
        var club = await ClubAsync("Clube Um");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => StaffAsync("referee", club, email));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("pk_email_registry", ex.ConstraintName);
    }

    [PgFact]
    public async Task Staff_emails_must_be_lowercase()
    {
        var club = await ClubAsync("Clube Dois");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => StaffAsync("manager", club, "Gestor@Teste.pt"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [PgFact]
    public async Task Changing_a_player_email_to_a_staff_email_is_refused_and_the_old_email_is_freed_after_a_valid_change()
    {
        await StaffAsync("admin", null, "ocupado@teste.pt");
        var player = await Seed.UserAsync(Src);
        var oldEmail = await EmailOfAsync(player);
        await using var c = await Src.OpenConnectionAsync();

        await Assert.ThrowsAsync<PostgresException>(() =>
            c.ExecuteAsync("UPDATE users SET email = 'ocupado@teste.pt' WHERE id = @Id", new { Id = player }));

        await c.ExecuteAsync("UPDATE users SET email = 'livre.agora@teste.pt' WHERE id = @Id", new { Id = player });
        // o email antigo já pode ser usado por staff
        var club = await ClubAsync("Clube Tres");
        await StaffAsync("referee", club, oldEmail);
    }

    [PgFact]
    public async Task Every_existing_and_new_player_is_in_the_email_registry_and_deleting_frees_the_email()
    {
        var player = await Seed.UserAsync(Src);
        await using var c = await Src.OpenConnectionAsync();

        var inRegistry = await c.ExecuteScalarAsync<long>(
            "SELECT count(*) FROM email_registry WHERE owner_type = 'player' AND owner_id = @Id", new { Id = player });
        Assert.Equal(1, inRegistry);

        await c.ExecuteAsync("DELETE FROM users WHERE id = @Id", new { Id = player });

        var after = await c.ExecuteScalarAsync<long>(
            "SELECT count(*) FROM email_registry WHERE owner_type = 'player' AND owner_id = @Id", new { Id = player });
        Assert.Equal(0, after);
    }

    [PgFact]
    public async Task Only_one_active_manager_per_club_and_a_disabled_one_can_be_replaced()
    {
        var club = await ClubAsync("Clube Quatro");
        var first = await StaffAsync("manager", club, "gestor1@teste.pt");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => StaffAsync("manager", club, "gestor2@teste.pt"));
        Assert.Equal("ux_staff_one_active_manager", ex.ConstraintName);

        await using var c = await Src.OpenConnectionAsync();
        await c.ExecuteAsync("UPDATE staff_users SET status = 'disabled', disabled_at = now() WHERE id = @Id", new { Id = first });
        await StaffAsync("manager", club, "gestor2@teste.pt");
    }

    [PgFact]
    public async Task Role_and_club_rules_of_staff_accounts()
    {
        var club = await ClubAsync("Clube Cinco");

        // admin não tem clube; gestor e árbitro têm sempre
        await Assert.ThrowsAsync<PostgresException>(() => StaffAsync("admin", club, "a@teste.pt"));
        await Assert.ThrowsAsync<PostgresException>(() => StaffAsync("manager", null, "m@teste.pt"));
        await Assert.ThrowsAsync<PostgresException>(() => StaffAsync("referee", null, "r@teste.pt"));

        // o papel e o clube de uma conta não mudam
        var other = await ClubAsync("Clube Seis");
        var referee = await StaffAsync("referee", club, "arbitro@teste.pt");
        await using var c = await Src.OpenConnectionAsync();
        await Assert.ThrowsAsync<PostgresException>(() =>
            c.ExecuteAsync("UPDATE staff_users SET club_id = @Other WHERE id = @Id", new { Other = other, Id = referee }));
        await Assert.ThrowsAsync<PostgresException>(() =>
            c.ExecuteAsync("UPDATE staff_users SET role = 'admin', club_id = NULL WHERE id = @Id", new { Id = referee }));
    }

    [PgFact]
    public async Task Clubs_are_never_deleted_and_their_names_are_unique_ignoring_case_and_spaces()
    {
        var club = await ClubAsync("Clube Sete");
        await using var c = await Src.OpenConnectionAsync();

        await Assert.ThrowsAsync<PostgresException>(() => c.ExecuteAsync("DELETE FROM clubs WHERE id = @Id", new { Id = club }));
        await Assert.ThrowsAsync<PostgresException>(() => ClubAsync("  CLUBE sete "));
    }

    [PgFact]
    public async Task Invitations_keep_only_one_pending_per_email_and_must_have_a_consistent_state()
    {
        var club = await ClubAsync("Clube Oito");
        await using var c = await Src.OpenConnectionAsync();
        const string insert =
            """
            INSERT INTO staff_invitations (id, token_hash, email, role, club_id, expires_at)
            VALUES (gen_random_uuid(), @Hash, @Email, 'manager', @Club, now() + interval '72 hours')
            """;

        await c.ExecuteAsync(insert, new { Hash = "h1", Email = "convidado@teste.pt", Club = club });

        var duplicate = await Assert.ThrowsAsync<PostgresException>(() =>
            c.ExecuteAsync(insert, new { Hash = "h2", Email = "convidado@teste.pt", Club = club }));
        Assert.Equal("ux_staff_invitations_pending_email", duplicate.ConstraintName);

        // reenviar: revogar o anterior e criar outro
        await c.ExecuteAsync("UPDATE staff_invitations SET status = 'revoked', revoked_at = now() WHERE token_hash = 'h1'");
        await c.ExecuteAsync(insert, new { Hash = "h2", Email = "convidado@teste.pt", Club = club });

        // «aceite» sem data nem conta é incoerente
        await Assert.ThrowsAsync<PostgresException>(() =>
            c.ExecuteAsync("UPDATE staff_invitations SET status = 'accepted' WHERE token_hash = 'h2'"));
    }

    [PgFact]
    public async Task Players_always_have_role_zero()
    {
        var player = await Seed.UserAsync(Src);
        await using var c = await Src.OpenConnectionAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            c.ExecuteAsync("UPDATE users SET role = 3 WHERE id = @Id", new { Id = player }));

        Assert.Equal("ck_users_player_only", ex.ConstraintName);
    }
}
