namespace GameHall.Api.Modules.Formats;

public sealed record LeagueAdvancePlan(int Qualified, IReadOnlyList<string> Seeds, KnockoutPlan Bracket);

/// <summary>
/// Liga + eliminatória (14c-3), lógica pura: os <c>topK</c> primeiros da liga entram na eliminatória por classificação
/// (1.º contra o último, 2.º contra o penúltimo…). Lugares simbólicos «1.º classificado»… Se <c>topK</c> não é potência de 2,
/// passam direto por defeito os melhores classificados (o gestor pode mudar para ao acaso ou à mão).
/// </summary>
public static class LeagueAdvance
{
    /// <summary>Quantos podem passar: de 2 até ao número de equipas.</summary>
    public static IReadOnlyList<int> ValidTopK(int teams) =>
        teams < 2 ? new List<int>() : Enumerable.Range(2, teams - 1).ToList();

    public static string Label(int position) => $"{position}.º classificado";

    public static LeagueAdvancePlan Plan(
        int teams, int topK, AdvanceByeMode byeMode, IReadOnlyList<string>? manualByes, bool thirdPlace, bool twoLegs,
        LegHosting hosting, int seed)
    {
        if (!ValidTopK(teams).Contains(topK))
        {
            throw new AdvanceException("invalid_top_k", $"Com {teams} equipas, podem passar de 2 a {teams}.");
        }

        var seeds = Enumerable.Range(1, topK).Select(Label).ToList();
        try
        {
            var byes = KnockoutBracket.PickByes(
                seeds,
                byeMode switch { AdvanceByeMode.Random => ByeMode.Random, AdvanceByeMode.Manual => ByeMode.Manual, _ => ByeMode.Registration },
                manualByes,
                seed);
            // Os byes ficam pela ordem da classificação.
            var byeSet = byes.ToHashSet(StringComparer.Ordinal);
            var ordered = seeds.Where(byeSet.Contains).ToList();
            var bracket = KnockoutBracket.Build(seeds, ordered, thirdPlace, PairingMode.Registration, seed, twoLegs, hosting, null);
            return new LeagueAdvancePlan(topK, seeds, bracket);
        }
        catch (KnockoutException e)
        {
            throw new AdvanceException(e.Code, e.Message);
        }
    }
}
