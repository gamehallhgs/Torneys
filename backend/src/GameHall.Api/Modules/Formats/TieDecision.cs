namespace GameHall.Api.Modules.Formats;

public sealed record Score(int A, int B);

/// <summary>
/// Resultado de um confronto. <see cref="DecidedBy"/>: «aggregate» (resultado ou agregado), «extra_time» ou «penalties».
/// <see cref="Needs"/>: o que falta jogar («extra_time» ou «penalties») quando ainda não há vencedor.
/// </summary>
public sealed record TieOutcome(string? Winner, string? DecidedBy, string? Needs, int AggregateA, int AggregateB);

public sealed class DecisionException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Quem passa num confronto da eliminatória (14d), lógica pura. Regra fixa (decisão do Hugo, 2026-11-30): resultado (ou agregado
/// da ida e volta); se empatar, prolongamento (se estiver ligado no torneio); se continuar, penáltis. Os penáltis são sempre o
/// último recurso e não há sorteio, golos fora nem cartões. Vale também para o 3.º lugar e a final.
/// </summary>
public static class TieDecision
{
    public static TieOutcome Decide(
        string teamA, string teamB, IReadOnlyList<Score> legs, bool extraTimeEnabled, Score? extraTime, Score? penalties)
    {
        if (string.IsNullOrWhiteSpace(teamA) || string.IsNullOrWhiteSpace(teamB) || string.Equals(teamA.Trim(), teamB.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new DecisionException("invalid_teams", "Indica duas equipas diferentes.");
        }

        if (legs.Count is not (1 or 2))
        {
            throw new DecisionException("invalid_legs", "Um confronto tem 1 jogo (jogo único) ou 2 (ida e volta).");
        }

        if (legs.Any(l => l.A < 0 || l.B < 0) || extraTime is { A: < 0 } or { B: < 0 } || penalties is { A: < 0 } or { B: < 0 })
        {
            throw new DecisionException("invalid_score", "Os golos não podem ser negativos.");
        }

        var a = legs.Sum(l => l.A);
        var b = legs.Sum(l => l.B);
        if (a != b)
        {
            Reject(extraTime, penalties, "O resultado não está empatado, por isso não há prolongamento nem penáltis.");
            return new TieOutcome(a > b ? teamA : teamB, "aggregate", null, a, b);
        }

        if (extraTimeEnabled)
        {
            if (extraTime is null)
            {
                if (penalties is not null)
                {
                    throw new DecisionException("penalties_before_extra_time", "Os penáltis só se jogam depois do prolongamento.");
                }

                return new TieOutcome(null, null, "extra_time", a, b);
            }

            var ea = a + extraTime.A;
            var eb = b + extraTime.B;
            if (ea != eb)
            {
                if (penalties is not null)
                {
                    throw new DecisionException("unexpected_penalties", "O prolongamento já decidiu: não há penáltis.");
                }

                return new TieOutcome(ea > eb ? teamA : teamB, "extra_time", null, a, b);
            }
        }
        else if (extraTime is not null)
        {
            throw new DecisionException("unexpected_extra_time", "Este torneio não tem prolongamento: vai-se direto aos penáltis.");
        }

        if (penalties is null)
        {
            return new TieOutcome(null, null, "penalties", a, b);
        }

        if (penalties.A == penalties.B)
        {
            throw new DecisionException("invalid_penalties", "Os penáltis não podem acabar empatados.");
        }

        return new TieOutcome(penalties.A > penalties.B ? teamA : teamB, "penalties", null, a, b);
    }

    private static void Reject(Score? extraTime, Score? penalties, string message)
    {
        if (extraTime is not null)
        {
            throw new DecisionException("unexpected_extra_time", message);
        }

        if (penalties is not null)
        {
            throw new DecisionException("unexpected_penalties", message);
        }
    }
}
