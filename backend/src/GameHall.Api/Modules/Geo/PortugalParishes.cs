using System.Reflection;
using System.Text.Json;

namespace GameHall.Api.Modules.Geo;

/// <summary>
/// Freguesias por distrito e concelho, lidas do ficheiro embutido <c>freguesias.json</c> (formato
/// <c>{ "Braga": { "Guimarães": ["Azurém", "..."] } }</c>, a partir da CAOP).
/// Enquanto um concelho não tiver freguesias no ficheiro, a freguesia é texto livre; quando tiver, passa a ser uma lista fechada.
/// </summary>
public sealed class PortugalParishes
{
    private readonly Dictionary<string, Dictionary<string, string[]>> _data;

    private PortugalParishes(Dictionary<string, Dictionary<string, string[]>> data) => _data = data;

    public static PortugalParishes Default { get; } = LoadEmbedded();

    public static PortugalParishes FromJson(string json)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string[]>>>(json) ?? [];
        var data = new Dictionary<string, Dictionary<string, string[]>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (district, municipalities) in raw)
        {
            var inner = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var (municipality, parishes) in municipalities)
            {
                inner[municipality] = parishes.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct().Order(StringComparer.CurrentCulture).ToArray();
            }

            data[district] = inner;
        }

        return new PortugalParishes(data);
    }

    private static PortugalParishes LoadEmbedded()
    {
        using var stream = typeof(PortugalParishes).Assembly.GetManifestResourceStream("freguesias.json");
        if (stream is null)
        {
            return FromJson("{}");
        }

        using var reader = new StreamReader(stream);
        return FromJson(reader.ReadToEnd());
    }

    /// <summary>As freguesias conhecidas do concelho (vazio se ainda não houver lista para ele).</summary>
    public IReadOnlyList<string> For(string? district, string? municipality) =>
        district is not null && municipality is not null
        && _data.TryGetValue(district.Trim(), out var m) && m.TryGetValue(municipality.Trim(), out var list)
            ? list
            : [];

    /// <summary>O nome certo (com a grafia da lista) se a freguesia existir no concelho; null se não existir.</summary>
    public string? Canonical(string? district, string? municipality, string? parish) =>
        For(district, municipality).FirstOrDefault(p => string.Equals(p, parish?.Trim(), StringComparison.OrdinalIgnoreCase));
}
