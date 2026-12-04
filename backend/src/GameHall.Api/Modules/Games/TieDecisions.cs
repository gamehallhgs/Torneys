namespace GameHall.Api.Modules.Games;

/// <summary>
/// Desempate manual (14i-3): chaves dos conjuntos de equipas empatadas. Uma decisão do gestor só vale para o conjunto
/// exato de equipas que está empatado nesse momento.
/// </summary>
public static class TieDecisions
{
    public const string BestScope = "best";

    public static string TableScope(string? group) => "table:" + (group ?? "");

    public static string SetKey(IEnumerable<Guid> ids) =>
        string.Join(',', ids.Select(i => i.ToString()).OrderBy(x => x, StringComparer.Ordinal));

    /// <summary>
    /// Os empates totais que ainda estão por decidir, por <c>scope</c> e conjunto de equipas; o valor diz se o grupo
    /// (ou, nos melhores N-ésimos, todos os grupos) já tem todos os jogos terminados. Calcular SEM decisões.
    /// </summary>
    public static IReadOnlyDictionary<(string Scope, string Set), bool> OpenSets(
        IReadOnlyList<StandingsGroupDto> groups, BestStandingsDto? best)
    {
        var map = new Dictionary<(string, string), bool>();
        foreach (var g in groups)
        {
            foreach (var set in g.Rows.Where(r => r.TieGroup is not null).GroupBy(r => r.TieGroup))
            {
                map[(TableScope(g.Name), SetKey(set.Select(r => r.TeamId)))] = g.Complete;
            }
        }

        if (best is not null)
        {
            foreach (var set in best.Rows.Where(r => r.TieGroup is not null).GroupBy(r => r.TieGroup))
            {
                map[(BestScope, SetKey(set.Select(r => r.TeamId)))] = best.Complete;
            }
        }

        return map;
    }
}
