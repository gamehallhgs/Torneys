using System.Globalization;
using Dapper;
using GameHall.Api.Modules.Formats;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Predefinições de durações por modalidade e margem do calendário (14h), lidas de <c>platform_settings</c>.</summary>
public sealed record DurationDefaults(int MarginMinutes, IReadOnlyDictionary<string, Durations> BySport);

public static class DurationSettings
{
    private sealed class Row
    {
        public string Key { get; set; } = "";
        public string Value { get; set; } = "";
    }

    public static async Task<DurationDefaults> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var rows = (await conn.QueryAsync<Row>(new CommandDefinition(
            "SELECT key, value FROM platform_settings WHERE key = 'schedule_margin_minutes' OR key ~ '^(part|break|extra_part|extra_pause)_minutes_'",
            transaction: tx, cancellationToken: ct))).ToDictionary(r => r.Key, r => r.Value);

        int Read(string key, int fallback) =>
            rows.TryGetValue(key, out var raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        var margin = Read("schedule_margin_minutes", GameCapacity.DefaultMarginMinutes);
        if (margin is < 0 or > GameCapacity.MaxMarginMinutes)
        {
            margin = GameCapacity.DefaultMarginMinutes;
        }

        var bySport = new Dictionary<string, Durations>();
        foreach (var sport in MatchDurations.Sports)
        {
            var f = MatchDurations.Fallback(sport, false);
            bySport[sport] = new Durations(
                Read($"part_minutes_{sport}", f.PartMinutes), Read($"break_minutes_{sport}", f.BreakMinutes), false,
                Read($"extra_part_minutes_{sport}", f.ExtraPartMinutes), Read($"extra_pause_minutes_{sport}", f.ExtraPauseMinutes));
        }

        return new DurationDefaults(margin, bySport);
    }

    public static object LimitsDto() => new
    {
        partMinutes = new { min = MatchDurations.MinPart, max = MatchDurations.MaxPart },
        breakMinutes = new { min = MatchDurations.MinBreak, max = MatchDurations.MaxBreak },
        extraPartMinutes = new { min = 0, max = MatchDurations.MaxExtraPart },
        extraPauseMinutes = new { min = 0, max = MatchDurations.MaxExtraPause },
        marginMinutes = new { min = 0, max = GameCapacity.MaxMarginMinutes },
    };

    public static object DurationsDto(Durations d) => new
    {
        d.PartMinutes, d.BreakMinutes, d.ExtraTimeEnabled, d.ExtraPartMinutes, d.ExtraPauseMinutes,
    };

    public static void MapDurationEndpoints(this RouteGroupBuilder g)
    {
        // Predefinições por modalidade e margem do calendário (só leitura).
        g.MapGet("/formats/defaults", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var d = await ReadAsync(conn, null, ct);
            return Results.Ok(new
            {
                marginMinutes = d.MarginMinutes,
                sports = d.BySport.ToDictionary(kv => kv.Key, kv => DurationsDto(kv.Value)),
                limits = LimitsDto(),
            });
        }).RequireAuthorization(StaffSessionService.PolicyAny);
    }
}
