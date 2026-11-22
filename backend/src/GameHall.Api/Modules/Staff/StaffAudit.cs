using System.Text.Json;
using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Quem fez a ação. <c>Role</c> = «system» (sem StaffId) para comandos no servidor.</summary>
public sealed record StaffActor(Guid? StaffId, string Role, Guid? ClubId, Guid? SessionId, string? IpHash);

/// <summary>Uma linha da auditoria. <c>ClubId</c> vazio = usa o clube do próprio autor.</summary>
public sealed record AuditEntry(
    string Action,
    string TargetType,
    string? TargetId = null,
    object? Before = null,
    object? After = null,
    string? Reason = null,
    Guid? ClubId = null);

public sealed class AuditRow
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid? ActorId { get; set; }
    public string ActorRole { get; set; } = "";
    public Guid? ClubId { get; set; }
    public string Action { get; set; } = "";
    public string TargetType { get; set; } = "";
    public string? TargetId { get; set; }
    public string? BeforeData { get; set; }
    public string? AfterData { get; set; }
    public string? Reason { get; set; }
    public Guid? SessionId { get; set; }
}

/// <summary>
/// Auditoria do staff (tabela append-only). Há duas formas de escrever:
///  - <c>AppendAsync(conn, tx, ...)</c>: na MESMA transação da alteração (é a que as ações de negócio devem usar: ou
///    muda e fica registado, ou nada acontece);
///  - <c>TryAppendAsync(...)</c>: logo DEPOIS de uma ação de segurança (login, MFA...), sem partir o pedido se falhar.
/// </summary>
public sealed class StaffAudit(
    NpgsqlDataSource db, IOptions<SecurityOptions> options, TimeProvider clock, ILogger<StaffAudit> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _pepper = options.Value.Pepper;

    public static StaffActor System() => new(null, "system", null, null, null);

    public static StaffActor ActorOf(StaffSessionContext s, Guid? clubId, string? ipHash = null) =>
        new(s.StaffId, s.Role, clubId, s.SessionId, ipHash);

    /// <summary>O autor de um pedido com sessão de staff (tudo vem das claims, validadas na base de dados).</summary>
    public StaffActor ActorOf(HttpContext ctx)
    {
        var s = StaffSessionContext.From(ctx.User);
        return ActorOf(s, StaffScope.ClubIdOf(ctx.User), IpHash(ctx.Ip()));
    }

    public string IpHash(string ip) => Hashing.Hmac(_pepper, "ip", ip)[..16];

    public async Task AppendAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, StaffActor actor, AuditEntry e, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO staff_audit_log
              (at, actor_id, actor_role, club_id, action, target_type, target_id, before_data, after_data, reason, ip_hash, session_id)
            VALUES
              (@At, @ActorId, @ActorRole, @ClubId, @Action, @TargetType, @TargetId,
               CAST(@Before AS jsonb), CAST(@After AS jsonb), @Reason, @IpHash, @SessionId)
            """,
            new
            {
                At = clock.GetUtcNow().UtcDateTime,
                ActorId = actor.StaffId,
                ActorRole = actor.Role,
                ClubId = e.ClubId ?? actor.ClubId,
                e.Action,
                e.TargetType,
                e.TargetId,
                Before = e.Before is null ? null : JsonSerializer.Serialize(e.Before, Json),
                After = e.After is null ? null : JsonSerializer.Serialize(e.After, Json),
                e.Reason,
                actor.IpHash,
                actor.SessionId
            },
            transaction: tx, cancellationToken: ct));
    }

    /// <summary>Para eventos de segurança já ocorridos: se a escrita falhar fica só no log de erros.</summary>
    public async Task TryAppendAsync(StaffActor actor, AuditEntry e, CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            await AppendAsync(conn, null, actor, e, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Falha ao escrever a auditoria ({Action}).", e.Action);
        }
    }

    /// <summary>Lista a auditoria, a mais recente primeiro. <paramref name="beforeId"/> serve de cursor.</summary>
    public async Task<IReadOnlyList<AuditRow>> ListAsync(Guid? clubId, long? beforeId, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<AuditRow>(new CommandDefinition(
            """
            SELECT id, at, actor_id, actor_role, club_id, action, target_type, target_id,
                   before_data::text AS before_data, after_data::text AS after_data, reason, session_id
            FROM staff_audit_log
            WHERE (@ClubId::uuid IS NULL OR club_id = @ClubId) AND (@BeforeId::bigint IS NULL OR id < @BeforeId)
            ORDER BY id DESC
            LIMIT @Limit
            """,
            new { ClubId = clubId, BeforeId = beforeId, Limit = limit }, cancellationToken: ct))).ToList();
    }
}
