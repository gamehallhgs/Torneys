using Xunit;
using GameHall.Api.Modules.Geo;

namespace GameHall.Api.Tests;

public class PortugalParishesTests
{
    private static readonly PortugalParishes Sample =
        PortugalParishes.FromJson("""{ "Braga": { "Guimarães": ["Creixomil", "Azurém", "Azurém", " "] } }""");

    [Fact]
    public void Lists_are_sorted_trimmed_and_without_duplicates() =>
        Assert.Equal(new[] { "Azurém", "Creixomil" }, Sample.For("Braga", "Guimarães"));

    [Fact]
    public void Lookup_ignores_case_and_returns_the_official_spelling() =>
        Assert.Equal("Azurém", Sample.Canonical("braga", "guimarães", " azurém "));

    [Fact]
    public void Unknown_parish_or_municipality_without_a_list_gives_nothing()
    {
        Assert.Null(Sample.Canonical("Braga", "Guimarães", "Outra"));
        Assert.Empty(Sample.For("Braga", "Braga"));
        Assert.Empty(Sample.For(null, null));
    }

    [Fact]
    public void Every_municipality_has_parishes_in_the_embedded_file()
    {
        foreach (var d in PortugalGeo.Districts)
        {
            foreach (var m in d.Municipalities)
            {
                Assert.True(PortugalParishes.Default.For(d.Name, m).Count > 0, $"sem freguesias: {d.Name} / {m}");
            }
        }
    }
}
