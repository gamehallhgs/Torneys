namespace GameHall.Api.Modules.Formats;

/// <summary>Durações de um torneio (14h): tempo de cada parte, intervalo e prolongamento. Iguais para todos os jogos do torneio.</summary>
public sealed record Durations(int PartMinutes, int BreakMinutes, bool ExtraTimeEnabled, int ExtraPartMinutes, int ExtraPauseMinutes);

/// <summary>Limites, predefinições de segurança e contas das durações (lógica pura).</summary>
public static class MatchDurations
{
    public const int MinPart = 5;
    public const int MaxPart = 60;
    public const int MinBreak = 0;
    public const int MaxBreak = 30;
    public const int MaxExtraPart = 30;
    public const int MaxExtraPause = 30;

    public static readonly string[] Sports = ["football7", "football9", "football11", "futsal"];

    /// <summary>«f7» → «football7» (e vice-versa o painel usa as duas formas).</summary>
    public static string? SportOf(string? modality) => modality switch
    {
        "f7" => "football7",
        "f9" => "football9",
        "f11" => "football11",
        "futsal" => "futsal",
        _ => null,
    };

    /// <summary>Predefinições de segurança, usadas só se faltarem em <c>platform_settings</c> (FORMATOS_TORNEIO 4c).</summary>
    public static Durations Fallback(string sport, bool extraTime) => sport switch
    {
        "football7" => new Durations(25, 15, extraTime, 5, 5),
        "football9" => new Durations(30, 15, extraTime, 5, 5),
        "football11" => new Durations(45, 15, extraTime, 15, 5),
        _ => new Durations(20, 15, extraTime, 5, 5),
    };

    /// <summary>O prolongamento só existe em torneios com eliminatória.</summary>
    public static bool FormatHasKnockout(string tournamentFormat) => tournamentFormat != "league";

    public static Dictionary<string, string[]> Validate(Durations d)
    {
        var errors = new Dictionary<string, string[]>();
        if (d.PartMinutes is < MinPart or > MaxPart)
        {
            errors["partMinutes"] = [$"O tempo de cada parte vai de {MinPart} a {MaxPart} minutos."];
        }

        if (d.BreakMinutes is < MinBreak or > MaxBreak)
        {
            errors["breakMinutes"] = [$"O intervalo vai de {MinBreak} a {MaxBreak} minutos."];
        }

        if (d.ExtraPartMinutes is < 0 or > MaxExtraPart)
        {
            errors["extraPartMinutes"] = [$"Cada período do prolongamento vai de 0 a {MaxExtraPart} minutos."];
        }
        else if (d.ExtraTimeEnabled && d.ExtraPartMinutes < 1)
        {
            errors["extraPartMinutes"] = ["Com o prolongamento ligado, cada período tem de durar pelo menos 1 minuto."];
        }

        if (d.ExtraPauseMinutes is < 0 or > MaxExtraPause)
        {
            errors["extraPauseMinutes"] = [$"A pausa antes do prolongamento vai de 0 a {MaxExtraPause} minutos."];
        }

        return errors;
    }

    /// <summary>Tempo extra que um jogo de eliminatória pode ainda ocupar: 2 períodos + pausa (0 se o prolongamento estiver desligado).</summary>
    public static int ExtraTimeMinutes(Durations d) => d.ExtraTimeEnabled ? (2 * d.ExtraPartMinutes) + d.ExtraPauseMinutes : 0;

    /// <summary>Tempo que um jogo reserva no calendário: 2 partes + intervalo + margem (o prolongamento só avisa, não reserva).</summary>
    public static int SlotMinutes(Durations d, int marginMinutes) => (2 * d.PartMinutes) + d.BreakMinutes + marginMinutes;
}
