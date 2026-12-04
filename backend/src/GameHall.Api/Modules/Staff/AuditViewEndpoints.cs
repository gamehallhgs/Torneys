using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Filtros da vista de auditoria (fase 12d-1). Tudo opcional e cumulativo (E).</summary>
public sealed record AuditFilter(
    string? Action, string? Actor, string? TargetType, string? TargetId, DateTime? From, DateTime? To, long? BeforeId, Guid? ClubId = null);

public sealed class AuditViewRow
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string ActorRole { get; set; } = "";
    public string? ActorEmail { get; set; }
    public string? ActorName { get; set; }
    public string? ClubName { get; set; }
    public string Action { get; set; } = "";
    public string TargetType { get; set; } = "";
    public string? TargetId { get; set; }
    public string? Reason { get; set; }
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
}

/// <summary>Texto para CSV: aspas duplicadas e prefixo « ' » contra «injeção de fórmulas» no Excel (= + - @).</summary>
public static class AuditCsv
{
    public static string Cell(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && (v[0] is '=' or '+' or '-' or '@' or '\t' or '\r'))
        {
            v = "'" + v;
        }

        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    public static string Build(IEnumerable<AuditViewRow> rows)
    {
        var sb = new StringBuilder("﻿");
        sb.Append("id,data_utc,autor,papel,clube,acao,tipo_alvo,alvo,motivo,antes,depois\r\n");
        foreach (var r in rows)
        {
            sb.Append(string.Join(',',
                r.Id.ToString(CultureInfo.InvariantCulture),
                Cell(r.At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
                Cell(r.ActorEmail ?? "sistema"), Cell(r.ActorRole), Cell(r.ClubName), Cell(r.Action),
                Cell(r.TargetType), Cell(r.TargetId), Cell(r.Reason), Cell(r.BeforeJson), Cell(r.AfterJson)));
            sb.Append("\r\n");
        }

        return sb.ToString();
    }
}

/// <summary>Vista da auditoria para o admin (fase 12d-1): só leitura, filtros, exportação CSV (que também fica registada).</summary>
public static class AuditViewEndpoints
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;
    private const int MaxExport = 5000;

    public static void MapAuditViewEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/audit", async (
            string? action, string? actor, string? targetType, string? targetId, DateTime? from, DateTime? to,
            long? beforeId, long? before, Guid? clubId, int? limit, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var size = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
            var filter = new AuditFilter(Clean(action), Clean(actor), Clean(targetType), Clean(targetId), from, to, beforeId ?? before, clubId);
            var rows = await QueryAsync(db, filter, size + 1, ct);
            var hasMore = rows.Count > size;
            var page = rows.Take(size).ToList();
            return Results.Ok(new
            {
                items = page.Select(ToDto),
                nextBefore = hasMore ? page[^1].Id : (long?)null,
                next = hasMore ? page[^1].Id : (long?)null, // compatível com a rota antiga (10d)
            });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapGet("/audit/actions", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var items = await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT DISTINCT action FROM staff_audit_log ORDER BY action", cancellationToken: ct));
            return Results.Ok(new { items });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapGet("/audit/export", async (
            string? action, string? actor, string? targetType, string? targetId, DateTime? from, DateTime? to, Guid? clubId,
            HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, CancellationToken ct) =>
        {
            var filter = new AuditFilter(Clean(action), Clean(actor), Clean(targetType), Clean(targetId), from, to, null, clubId);
            var rows = await QueryAsync(db, filter, MaxExport, ct);
            await audit.TryAppendAsync(audit.ActorOf(ctx),
                new AuditEntry("audit.exported", "audit_log", null,
                    After: new { rows = rows.Count, filter.Action, filter.Actor, filter.TargetType, filter.TargetId, filter.From, filter.To, filter.ClubId }), ct);
            var name = $"auditoria-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv";
            return Results.File(Encoding.UTF8.GetBytes(AuditCsv.Build(rows)), "text/csv; charset=utf-8", name);
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static object ToDto(AuditViewRow r) => new
    {
        r.Id,
        r.At,
        r.ActorRole,
        r.ActorEmail,
        r.ActorName,
        r.ClubName,
        r.Action,
        r.TargetType,
        r.TargetId,
        r.Reason,
        Before = Parse(r.BeforeJson),
        After = Parse(r.AfterJson),
    };

    private static JsonElement? Parse(string? json) =>
        json is null ? null : JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>Mais recente primeiro (por id, que cresce com o tempo). Pesquisa de autor: parte do email, sem distinguir maiúsculas.</summary>
    public static async Task<List<AuditViewRow>> QueryAsync(NpgsqlDataSource db, AuditFilter f, int limit, CancellationToken ct)
    {
        var sql = new StringBuilder(
            """
            SELECT a.id, a.at, a.actor_role, u.email AS actor_email, u.display_name AS actor_name, c.name AS club_name,
                   a.action, a.target_type, a.target_id, a.reason, a.before_data::text AS before_json, a.after_data::text AS after_json
            FROM staff_audit_log a
            LEFT JOIN staff_users u ON u.id = a.actor_id
            LEFT JOIN clubs c ON c.id = a.club_id
            WHERE true
            """);
        var p = new DynamicParameters();
        if (f.Action is not null) { sql.Append(" AND a.action = @Action"); p.Add("Action", f.Action); }
        if (f.TargetType is not null) { sql.Append(" AND a.target_type = @TargetType"); p.Add("TargetType", f.TargetType); }
        if (f.TargetId is not null) { sql.Append(" AND a.target_id = @TargetId"); p.Add("TargetId", f.TargetId); }
        if (f.From is not null) { sql.Append(" AND a.at >= @From"); p.Add("From", f.From.Value.ToUniversalTime()); }
        if (f.To is not null) { sql.Append(" AND a.at < @To"); p.Add("To", f.To.Value.ToUniversalTime()); }
        if (f.ClubId is not null) { sql.Append(" AND a.club_id = @ClubId"); p.Add("ClubId", f.ClubId); }
        if (f.BeforeId is not null) { sql.Append(" AND a.id < @BeforeId"); p.Add("BeforeId", f.BeforeId); }
        if (f.Actor is not null)
        {
            sql.Append(" AND u.email ILIKE @Actor ESCAPE '\\'");
            p.Add("Actor", "%" + f.Actor.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
        }

        sql.Append(" ORDER BY a.id DESC LIMIT @Limit");
        p.Add("Limit", limit);
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<AuditViewRow>(new CommandDefinition(sql.ToString(), p, cancellationToken: ct))).ToList();
    }
}
