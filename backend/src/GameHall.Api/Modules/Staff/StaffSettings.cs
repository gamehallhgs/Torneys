using System.Globalization;
using Dapper;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Definições das sessões do staff (tabela platform_settings), com valores por defeito se faltarem.</summary>
public sealed record StaffSettings(
    int IdleMinutesManagerAdmin,
    int IdleMinutesReferee,
    int AbsoluteHours,
    int MaxSessionsManager,
    int MaxSessionsOther,
    int ReauthMinutes,
    int AdminMinMethods,
    int RequestExpiryHours)
{
    public static readonly StaffSettings Defaults = new(30, 120, 12, 2, 10, 5, 1, 24);

    public int IdleMinutesFor(string role) => role == "referee" ? IdleMinutesReferee : IdleMinutesManagerAdmin;

    public int MaxSessionsFor(string role) => role == "manager" ? MaxSessionsManager : MaxSessionsOther;
}

/// <summary>Lê as definições uma vez por 30 segundos (a validação de sessão corre em todos os pedidos).</summary>
public sealed class StaffSettingsProvider(NpgsqlDataSource db, TimeProvider clock)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private StaffSettings _cached = StaffSettings.Defaults;
    private DateTime _loadedAt = DateTime.MinValue;

    public async Task<StaffSettings> GetAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (now - _loadedAt < Ttl)
        {
            return _cached;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (now - _loadedAt < Ttl)
            {
                return _cached;
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var rows = (await conn.QueryAsync<SettingRow>(new CommandDefinition(
                "SELECT key, value FROM platform_settings WHERE key LIKE 'staff_%'", cancellationToken: ct)))
                .ToDictionary(r => r.Key, r => r.Value);

            var d = StaffSettings.Defaults;
            _cached = new StaffSettings(
                Read(rows, "staff_idle_minutes_manager_admin", d.IdleMinutesManagerAdmin),
                Read(rows, "staff_idle_minutes_referee", d.IdleMinutesReferee),
                Read(rows, "staff_absolute_hours", d.AbsoluteHours),
                Read(rows, "staff_max_sessions_manager", d.MaxSessionsManager),
                Read(rows, "staff_max_sessions_other", d.MaxSessionsOther),
                Read(rows, "staff_reauth_minutes", d.ReauthMinutes),
                Read(rows, "staff_admin_min_methods", d.AdminMinMethods),
                Read(rows, "staff_request_expiry_hours", d.RequestExpiryHours));
            _loadedAt = now;
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static int Read(Dictionary<string, string> rows, string key, int fallback) =>
        rows.TryGetValue(key, out var raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : fallback;

    private sealed class SettingRow
    {
        public string Key { get; set; } = "";
        public string Value { get; set; } = "";
    }
}
