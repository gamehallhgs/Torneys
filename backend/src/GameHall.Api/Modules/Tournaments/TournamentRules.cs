namespace GameHall.Api.Modules.Tournaments;

/// <summary>Regras puras (sem base de dados), fáceis de testar.</summary>
public static class TournamentRules
{
    /// <summary>
    /// Regras do torneio mostradas ao líder ao fechar a equipa. Quando houver painel do gestor, este texto
    /// vem do torneio (tournaments.rules_text); até lá mostra-se este texto de exemplo.
    /// </summary>
    public const string PlaceholderRules =
        "1. Todos os jogadores devem apresentar-se 15 minutos antes da hora do jogo.\n" +
        "2. É obrigatório o uso de caneleiras e de equipamento da cor da equipa.\n" +
        "3. Atrasos superiores a 10 minutos podem dar o jogo como perdido (0-3).\n" +
        "4. Comportamentos antidesportivos podem levar à exclusão da equipa, sem reembolso.\n" +
        "5. As decisões do árbitro são finais.\n" +
        "(Texto de exemplo: as regras reais serão definidas pelo gestor do torneio.)";

    public static readonly string[] Genders = GameHall.Api.Modules.Auth.Genders.Tournament;

    public static readonly string[] Sports = ["football7", "football9", "football11", "futsal"];

    /// <summary>
    /// Mínimo de jogadores por equipa de cada modalidade = número de titulares (decidido em 2026-11-26): ninguém monta um
    /// torneio de futebol 11 com equipas de 7. O máximo continua a ser livre (até 40).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> MinPlayersBySport = new Dictionary<string, int>
    {
        ["football7"] = 7, ["football9"] = 9, ["football11"] = 11, ["futsal"] = 5,
    };

    public static string SportName(string sport) => sport switch
    {
        "football7" => "futebol 7", "football9" => "futebol 9", "football11" => "futebol 11", "futsal" => "futsal", _ => sport,
    };

    /// <summary>"13+", "18+", "16-18"...</summary>
    private static TimeZoneInfo? _lisbon;

    private static TimeZoneInfo Lisbon => _lisbon ??= FindLisbon();

    private static TimeZoneInfo FindLisbon()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        }
        catch (Exception)
        {
            return TimeZoneInfo.Utc; // sem base de fusos no servidor: UTC é o mais próximo
        }
    }

    /// <summary>Hora de Lisboa → UTC.</summary>
    public static DateTime LisbonToUtc(DateOnly day, TimeOnly time) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(time, DateTimeKind.Unspecified), Lisbon);

    public static DateTime UtcToLisbon(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Lisbon);

    /// <summary>
    /// Último instante em que as inscrições podem fechar: a meia-noite (hora de Lisboa) que termina o dia de 2 dias antes
    /// do início, ou seja 00:00 do dia anterior ao início. Dá ao administrador, no mínimo, 1 dia para planear os jogos.
    /// </summary>
    public static DateTime LatestRegistrationClose(DateOnly startsOn) =>
        LisbonToUtc(startsOn.AddDays(-1), TimeOnly.MinValue);

    /// <summary>Sem limite de equipas: internamente é um máximo enorme (o SQL lê <c>COALESCE(max_teams, 2147483647)</c>).</summary>
    public const int Unlimited = int.MaxValue;

    /// <summary>Para o cliente: 0 = sem limite (as apps já escondem o máximo quando é 0).</summary>
    public static int PublicMax(int max) => max == Unlimited ? 0 : max;

    public static string AgeLabel(int minAge, int? maxAge) =>
        maxAge is null ? $"{minAge}+" : $"{minAge}-{maxAge}";

    /// <summary>
    /// O estado que as regras devem usar: «suspended» se estiver suspenso; «registration_not_open» se estiver publicado mas as inscrições
    /// ainda não abriram (o torneio já é visível, mas ninguém se pode inscrever); senão o estado real.
    /// </summary>
    public static string EffectiveStatus(string status, bool suspended, DateTime? registrationOpensAt, DateTime now) =>
        suspended ? "suspended"
        : status == "registration_open" && registrationOpensAt is { } opens && opens.ToUniversalTime() > now ? "registration_not_open"
        : status;

    /// <summary>Estado do torneio e idade (comuns a criar equipa e a entrar numa). Null = pode.</summary>
    public static string? WhyCannotParticipate(
        string status, int minAge, int? maxAge, int userAge, string tournamentGender = "mixed", string? userGender = null)
    {
        if (status != "registration_open")
        {
            return status == "suspended" ? "tournament_suspended" : "registration_closed";
        }

        if (userAge < minAge)
        {
            return "age_too_young";
        }

        if (maxAge is not null && userAge > maxAge)
        {
            return "age_too_old";
        }

        // Torneio masculino só para homens, feminino só para mulheres, etc.; misto aceita todos.
        return Auth.Genders.Allowed(tournamentGender, userGender) ? null : "gender_not_allowed";
    }

    /// <summary>
    /// Devolve null se o utilizador pode criar uma equipa neste torneio; caso contrário o código do motivo.
    /// Criar equipas é ilimitado: só deixa de ser possível quando as equipas CONFIRMADAS (completas e pagas)
    /// já ocupam todas as vagas. A idade conta na data de hoje.
    /// </summary>
    public static string? WhyCannotCreateTeam(
        string status, int teamsConfirmed, int maxTeams, int minAge, int? maxAge, int userAge,
        string tournamentGender = "mixed", string? userGender = null)
    {
        var reason = WhyCannotParticipate(status, minAge, maxAge, userAge, tournamentGender, userGender);
        if (reason is not null)
        {
            return reason;
        }

        return teamsConfirmed >= maxTeams ? "tournament_full" : null;
    }
}
