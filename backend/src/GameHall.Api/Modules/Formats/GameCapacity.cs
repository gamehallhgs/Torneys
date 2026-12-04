namespace GameHall.Api.Modules.Formats;

/// <summary>
/// Quantos jogos cabem (14f-1b), lógica pura. Duração de um jogo no calendário = 2 partes + intervalo (15 min) + margem
/// (20 min por defeito, ajustável). Jogos por campo num dia = minutos disponíveis ÷ duração, arredondado para baixo.
/// </summary>
public static class GameCapacity
{
    public const int IntervalMinutes = 15;
    public const int DefaultMarginMinutes = 20;
    public const int MaxMarginMinutes = 120;

    /// <summary>Minutos de cada parte por modalidade (F7 2×25, F9 2×30, F11 2×45, futsal 2×20).</summary>
    public static int? PartMinutes(string? modality) => modality switch
    {
        "f7" => 25,
        "f9" => 30,
        "f11" => 45,
        "futsal" => 20,
        _ => null,
    };

    public static int SlotMinutes(int partMinutes, int marginMinutes) => (2 * partMinutes) + IntervalMinutes + marginMinutes;

    public static int SlotMinutes(int partMinutes, int breakMinutes, int marginMinutes) => (2 * partMinutes) + breakMinutes + marginMinutes;

    public static int GamesPerField(int windowMinutes, int slotMinutes) =>
        windowMinutes <= 0 || slotMinutes <= 0 ? 0 : windowMinutes / slotMinutes;

    /// <summary>«HH:mm» → minutos desde a meia-noite.</summary>
    public static bool TryParseTime(string? text, out int minutes)
    {
        minutes = 0;
        if (text is not { Length: 5 } || text[2] != ':'
            || !int.TryParse(text.AsSpan(0, 2), out var h) || !int.TryParse(text.AsSpan(3, 2), out var m)
            || h is < 0 or > 23 || m is < 0 or > 59)
        {
            return false;
        }

        minutes = (h * 60) + m;
        return true;
    }
}
