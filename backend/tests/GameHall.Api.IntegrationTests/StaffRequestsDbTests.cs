using Dapper;
using Npgsql;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// Fase 12a: modelo de dados dos pedidos ao admin (migração 025). Testes diretos à base de dados:
/// quem pede nunca decide, estados coerentes, um só pedido aberto por tipo e conta, validade positiva.
/// </summary>
public class StaffRequestsDbTests : DbTest
{
    private async Task<Guid> AdminAsync()
    {
        var id = Guid.NewGuid();
        await using var c = await Src.OpenConnectionAsync();
        await c.ExecuteAsync(
            "INSERT INTO staff_users (id, role, email, display_name, password_hash) VALUES (@Id, 'admin', @Email, 'Admin de teste', 'x')",
            new { Id = id, Email = $"a{id:N}@teste.pt" });
        return id;
    }

    private async Task<Guid> InsertAsync(Guid by, Guid target, string status = "pending", Guid? decidedBy = null,
        bool executed = false, bool closed = false, int expiresInHours = 24, string kind = "mfa_reset")
    {
        var id = Guid.NewGuid();
        await using var c = await Src.OpenConnectionAsync();
        await c.ExecuteAsync(
            """
            INSERT INTO staff_requests (id, kind, status, requested_by, target_staff_id, reason, created_at, expires_at, decided_by, executed_at, closed_at)
            VALUES (@Id, @Kind, @Status, @By, @Target, 'motivo', now(), now() + make_interval(hours => @Hours), @Decided,
                    CASE WHEN @Executed THEN now() END, CASE WHEN @Closed THEN now() END)
            """,
            new { Id = id, Kind = kind, Status = status, By = by, Target = target, Hours = expiresInHours, Decided = decidedBy, Executed = executed, Closed = closed });
        return id;
    }

    private static async Task<PostgresException> FailsAsync(Func<Task> act) => await Assert.ThrowsAsync<PostgresException>(act);

    [PgFact]
    public async Task A_valid_open_request_is_accepted_and_the_default_expiry_setting_is_24_hours()
    {
        var a = await AdminAsync();
        var b = await AdminAsync();
        await InsertAsync(a, b);

        await using var c = await Src.OpenConnectionAsync();
        Assert.Equal("24", await c.ExecuteScalarAsync<string>("SELECT value FROM platform_settings WHERE key = 'staff_request_expiry_hours'"));
    }

    [PgFact]
    public async Task The_requester_can_never_be_the_decider()
    {
        var a = await AdminAsync();
        var b = await AdminAsync();
        var ex = await FailsAsync(() => InsertAsync(a, b, "executed", decidedBy: a, executed: true, closed: true));
        Assert.Equal("23514", ex.SqlState);
        Assert.Equal("ck_staff_requests_two_people", ex.ConstraintName);

        // outro admin decide: aceite
        await InsertAsync(a, b, "executed", decidedBy: b, executed: true, closed: true);
    }

    [PgTheory]
    [InlineData("pending", true, false, false)]      // aberto não tem decisão
    [InlineData("executed", false, true, true)]      // executado precisa de decisor
    [InlineData("rejected", true, false, false)]     // rejeitado sem data de fecho
    [InlineData("cancelled", true, false, true)]     // cancelado não tem decisor
    [InlineData("expired", false, false, false)]     // expirado sem data de fecho
    public async Task Incoherent_states_are_refused(string status, bool withDecider, bool executed, bool closed)
    {
        var a = await AdminAsync();
        var b = await AdminAsync();
        var ex = await FailsAsync(() => InsertAsync(a, b, status, withDecider ? b : null, executed, closed));
        Assert.Equal("ck_staff_requests_state", ex.ConstraintName);
    }

    [PgFact]
    public async Task Only_one_open_request_per_kind_and_target_but_it_can_be_reopened_after_closing()
    {
        var a = await AdminAsync();
        var b = await AdminAsync();
        var first = await InsertAsync(a, b);

        var dup = await FailsAsync(() => InsertAsync(a, b));
        Assert.Equal("23505", dup.SqlState);
        Assert.Equal("ux_staff_requests_open", dup.ConstraintName);

        // outro tipo para a mesma conta: pode
        await InsertAsync(a, b, kind: "admin_disable");

        await using (var c = await Src.OpenConnectionAsync())
        {
            await c.ExecuteAsync("UPDATE staff_requests SET status = 'cancelled', closed_at = now() WHERE id = @Id", new { Id = first });
        }

        await InsertAsync(a, b);   // fechado o primeiro, já pode abrir outro
    }

    [PgFact]
    public async Task Expiry_must_be_after_creation_and_a_blank_reason_is_refused()
    {
        var a = await AdminAsync();
        var b = await AdminAsync();
        var ex = await FailsAsync(() => InsertAsync(a, b, expiresInHours: 0));
        Assert.Equal("ck_staff_requests_expiry", ex.ConstraintName);

        await using var c = await Src.OpenConnectionAsync();
        var blank = await FailsAsync(() => c.ExecuteAsync(
            "INSERT INTO staff_requests (id, kind, requested_by, target_staff_id, reason, created_at, expires_at) VALUES (@Id, 'mfa_reset', @A, @B, '   ', now(), now() + interval '1 hour')",
            new { Id = Guid.NewGuid(), A = a, B = b }));
        Assert.Equal("23514", blank.SqlState);
    }
}
