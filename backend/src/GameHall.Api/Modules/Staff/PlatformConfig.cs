using System.Globalization;
using System.Text.Json;
using Dapper;
using GameHall.Api.Common;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Definições críticas da plataforma (fase 12d-2). Guardadas em <c>platform_settings</c>; só se mudam por pedido de dois admins.</summary>
public sealed record PlatformConfig(IReadOnlyList<string> LockedFields, int CorrectionWindowManagerHours, int DefaultCommissionPercent, int MaxTournamentsPerClub = 3)
{
    public static readonly PlatformConfig Defaults = new(PlatformConfigKeys.AllLockable, 48, 15, 3);
}

public static class PlatformConfigKeys
{
    public const string LockedFields = "locked_fields";
    public const string CorrectionWindow = "correction_window_manager_hours";
    public const string DefaultCommission = "default_commission_percent";
    public const string MaxTournaments = "max_tournaments_per_club";

    /// <summary>Campos que podem ficar bloqueados a partir do primeiro pagamento (lista fixa: um nome novo exige código).</summary>
    public static readonly string[] AllLockable =
        ["sport", "age_group", "gender", "price", "format", "players_per_team", "location", "rules", "commission", "min_teams"];

    public const int MinWindowHours = 1;
    public const int MaxWindowHours = 168;
    public const int MinCommission = 0;
    public const int MaxCommission = 100;
    public const int MinTournaments = 1;
    public const int MaxTournamentsLimit = 50;
}

/// <summary>O que o admin pede para mudar; o que vier a null não muda.</summary>
public sealed record SettingsChanges(string[]? LockedFields = null, int? CorrectionWindowManagerHours = null, int? DefaultCommissionPercent = null, int? MaxTournamentsPerClub = null);

public static class PlatformConfigStore
{
    public static async Task<PlatformConfig> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, bool forUpdate, CancellationToken ct)
    {
        var rows = (await conn.QueryAsync<SettingRow>(new CommandDefinition(
            "SELECT key, value FROM platform_settings WHERE key IN ('locked_fields', 'correction_window_manager_hours', 'default_commission_percent', 'max_tournaments_per_club')"
            + (forUpdate ? " ORDER BY key FOR UPDATE" : ""),
            transaction: tx, cancellationToken: ct))).ToDictionary(r => r.Key, r => r.Value);

        var d = PlatformConfig.Defaults;
        var locked = rows.TryGetValue(PlatformConfigKeys.LockedFields, out var raw)
            ? raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(k => PlatformConfigKeys.AllLockable.Contains(k)).Distinct().ToArray()
            : d.LockedFields.ToArray();
        return new PlatformConfig(
            PlatformConfigKeys.AllLockable.Where(k => locked.Contains(k)).ToArray(),
            ReadInt(rows, PlatformConfigKeys.CorrectionWindow, d.CorrectionWindowManagerHours),
            ReadInt(rows, PlatformConfigKeys.DefaultCommission, d.DefaultCommissionPercent),
            ReadInt(rows, PlatformConfigKeys.MaxTournaments, d.MaxTournamentsPerClub));
    }

    private sealed class SettingRow
    {
        public string Key { get; set; } = "";
        public string Value { get; set; } = "";
    }

    private static int ReadInt(Dictionary<string, string> rows, string key, int fallback) =>
        rows.TryGetValue(key, out var raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public static async Task WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string key, string value, DateTime now, CancellationToken ct) =>
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO platform_settings (key, value, updated_at) VALUES (@Key, @Value, @Now)
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = EXCLUDED.updated_at
            """,
            new { Key = key, Value = value, Now = now }, transaction: tx, cancellationToken: ct));

    /// <summary>Valida os pedidos de alteração. Devolve os erros por campo (vazio = válido).</summary>
    public static Dictionary<string, string[]> Validate(SettingsChanges c)
    {
        var errors = new Dictionary<string, string[]>();
        if (c.LockedFields is { } f && f.Any(k => !PlatformConfigKeys.AllLockable.Contains(k)))
        {
            errors["lockedFields"] = ["Há campos desconhecidos na lista."];
        }

        if (c.CorrectionWindowManagerHours is { } h && h is < PlatformConfigKeys.MinWindowHours or > PlatformConfigKeys.MaxWindowHours)
        {
            errors["correctionWindowManagerHours"] = [$"Entre {PlatformConfigKeys.MinWindowHours} e {PlatformConfigKeys.MaxWindowHours} horas."];
        }

        if (c.DefaultCommissionPercent is { } p && p is < PlatformConfigKeys.MinCommission or > PlatformConfigKeys.MaxCommission)
        {
            errors["defaultCommissionPercent"] = [$"Entre {PlatformConfigKeys.MinCommission} % e {PlatformConfigKeys.MaxCommission} %."];
        }

        if (c.MaxTournamentsPerClub is { } m && m is < PlatformConfigKeys.MinTournaments or > PlatformConfigKeys.MaxTournamentsLimit)
        {
            errors["maxTournamentsPerClub"] = [$"Entre {PlatformConfigKeys.MinTournaments} e {PlatformConfigKeys.MaxTournamentsLimit} torneios."];
        }

        return errors;
    }

    /// <summary>Só o que realmente muda face ao valor atual (listas comparadas sem ordem).</summary>
    public static SettingsChanges Effective(SettingsChanges c, PlatformConfig cur) => new(
        c.LockedFields is { } f && !f.Distinct().OrderBy(x => x).SequenceEqual(cur.LockedFields.OrderBy(x => x))
            ? PlatformConfigKeys.AllLockable.Where(k => f.Contains(k)).ToArray() : null,
        c.CorrectionWindowManagerHours is { } h && h != cur.CorrectionWindowManagerHours ? h : null,
        c.DefaultCommissionPercent is { } p && p != cur.DefaultCommissionPercent ? p : null,
        c.MaxTournamentsPerClub is { } m && m != cur.MaxTournamentsPerClub ? m : null);

    public static bool IsEmpty(SettingsChanges c) =>
        c.LockedFields is null && c.CorrectionWindowManagerHours is null && c.DefaultCommissionPercent is null && c.MaxTournamentsPerClub is null;
}

/// <summary>Alterar as definições críticas da plataforma: um pedido, várias alterações, tudo ou nada.</summary>
public sealed class SettingsChangeAction : IStaffRequestAction
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Kind => RequestKinds.SettingsChange;

    public string TargetType => TargetTypes.Platform;

    public string Describe(string targetName) => "alterar as definições da plataforma";

    public ApiError? Validate(Guid requesterId, StaffTarget target) => null;

    public string? BuildPayload(CreateStaffRequest req, Dictionary<string, string[]> fields)
    {
        var c = req.Settings;
        if (c is null || PlatformConfigStore.IsEmpty(c))
        {
            fields["settings"] = ["Indica pelo menos uma alteração."];
            return null;
        }

        foreach (var (k, v) in PlatformConfigStore.Validate(c))
        {
            fields[k] = v;
        }

        return fields.Count > 0 ? null : JsonSerializer.Serialize(new { changes = c }, Json);
    }

    public static SettingsChanges? ChangesOf(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.TryGetProperty("changes", out var e) ? e.Deserialize<SettingsChanges>(Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<ApiError?> PreCheckAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? payload, StaffTarget target, CancellationToken ct)
    {
        var changes = payload is null ? null : ChangesOf(payload);
        if (changes is null)
        {
            return RequestErrors.InvalidTarget("Falta a lista de alterações.");
        }

        var cur = await PlatformConfigStore.ReadAsync(conn, tx, false, ct);
        return PlatformConfigStore.IsEmpty(PlatformConfigStore.Effective(changes, cur))
            ? RequestErrors.InvalidTarget("Nada a alterar: os valores pedidos já estão em vigor.")
            : null;
    }

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var asked = ChangesOf(request.Payload);
        if (asked is null || PlatformConfigStore.Validate(asked).Count > 0)
        {
            return RequestErrors.InvalidTarget("O pedido está incompleto.");
        }

        var before = await PlatformConfigStore.ReadAsync(conn, tx, true, ct);
        var changes = PlatformConfigStore.Effective(asked, before);
        if (PlatformConfigStore.IsEmpty(changes))
        {
            return RequestErrors.InvalidTarget("Nada a alterar.");
        }

        if (changes.LockedFields is { } f)
        {
            await PlatformConfigStore.WriteAsync(conn, tx, PlatformConfigKeys.LockedFields, string.Join(',', f), now, ct);
        }

        if (changes.CorrectionWindowManagerHours is { } h)
        {
            await PlatformConfigStore.WriteAsync(conn, tx, PlatformConfigKeys.CorrectionWindow, h.ToString(CultureInfo.InvariantCulture), now, ct);
        }

        if (changes.DefaultCommissionPercent is { } p)
        {
            await PlatformConfigStore.WriteAsync(conn, tx, PlatformConfigKeys.DefaultCommission, p.ToString(CultureInfo.InvariantCulture), now, ct);
        }

        if (changes.MaxTournamentsPerClub is { } mt)
        {
            await PlatformConfigStore.WriteAsync(conn, tx, PlatformConfigKeys.MaxTournaments, mt.ToString(CultureInfo.InvariantCulture), now, ct);
        }

        var after = await PlatformConfigStore.ReadAsync(conn, tx, false, ct);
        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("settings.changed", "platform_settings", null,
                Before: new
                {
                    lockedFields = changes.LockedFields is null ? null : before.LockedFields,
                    correctionWindowManagerHours = changes.CorrectionWindowManagerHours is null ? (int?)null : before.CorrectionWindowManagerHours,
                    defaultCommissionPercent = changes.DefaultCommissionPercent is null ? (int?)null : before.DefaultCommissionPercent,
                    maxTournamentsPerClub = changes.MaxTournamentsPerClub is null ? (int?)null : before.MaxTournamentsPerClub,
                },
                After: new
                {
                    lockedFields = changes.LockedFields is null ? null : after.LockedFields,
                    correctionWindowManagerHours = changes.CorrectionWindowManagerHours is null ? (int?)null : after.CorrectionWindowManagerHours,
                    defaultCommissionPercent = changes.DefaultCommissionPercent is null ? (int?)null : after.DefaultCommissionPercent,
                    maxTournamentsPerClub = changes.MaxTournamentsPerClub is null ? (int?)null : after.MaxTournamentsPerClub,
                    via = "request", requestId = request.Id, requestedBy = request.RequestedBy,
                },
                Reason: request.Reason), ct);
        return null;
    }
}

public static class PlatformSettingsEndpoints
{
    public static void MapPlatformSettingsEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/settings", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var cfg = await PlatformConfigStore.ReadAsync(conn, null, false, ct);
            var pending = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "SELECT id FROM staff_requests WHERE kind = 'settings_change' AND status = 'pending' AND expires_at > now() LIMIT 1", cancellationToken: ct));
            return Results.Ok(new
            {
                lockedFields = cfg.LockedFields,
                correctionWindowManagerHours = cfg.CorrectionWindowManagerHours,
                defaultCommissionPercent = cfg.DefaultCommissionPercent,
                maxTournamentsPerClub = cfg.MaxTournamentsPerClub,
                allLockableFields = PlatformConfigKeys.AllLockable,
                limits = new
                {
                    correctionWindowHours = new { min = PlatformConfigKeys.MinWindowHours, max = PlatformConfigKeys.MaxWindowHours },
                    commissionPercent = new { min = PlatformConfigKeys.MinCommission, max = PlatformConfigKeys.MaxCommission },
                    maxTournamentsPerClub = new { min = PlatformConfigKeys.MinTournaments, max = PlatformConfigKeys.MaxTournamentsLimit },
                },
                pendingRequestId = pending,
            });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);
    }
}
