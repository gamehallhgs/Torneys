using GameHall.Api.Common;
using GameHall.Api.Modules.Staff;
using Npgsql;

namespace GameHall.Api.Modules.Formats;

public sealed record GroupsPreviewRequest(
    int? TeamCount, string[]? Teams, int? GroupCount, int? Legs, string? Distribution, int? Seed, string[][]? Groups);

public sealed record AdvancePreviewRequest(
    int? TeamCount, string[]? Teams, int? GroupCount, int? PerGroup, int? ExtraBest, string? ByeMode, string[]? ByeTeams,
    bool? ThirdPlace, bool? TwoLegs, string? Hosting, int? Seed);

public sealed record LeagueAdvanceRequest(
    int? TeamCount, string[]? Teams, int? TopK, string? ByeMode, string[]? ByeTeams, bool? ThirdPlace, bool? TwoLegs, string? Hosting, int? Seed);

public sealed record GamePayload(
    string? Home, string? Away, int? HomeGoals, int? AwayGoals, int? HomeYellow, int? HomeRed, int? AwayYellow, int? AwayRed);

public sealed record StandingsPreviewRequest(string[]? Teams, GamePayload[]? Games, bool? Neutral, int? QualifyCount);

public sealed record TiePreviewRequest(
    string? TeamA, string? TeamB, Score[]? Legs, bool? ExtraTimeEnabled, Score? ExtraTime, Score? Penalties);

public sealed record DayWindow(string? Start, string? End);

public sealed record ProposalsPreviewRequest(
    int? TeamCount, string? Format, string? Modality, DayWindow[]? Days, int? Fields, int? MarginMinutes,
    int? PartMinutes = null, int? BreakMinutes = null, int? ExtraTimeMinutes = null);

public sealed record LeaguePreviewRequest(int? TeamCount, string[]? Teams, int? Legs, string? Order, int? Seed, int? GameLimit = null);

public sealed record KnockoutPreviewRequest(
    int? TeamCount, string[]? Teams, string? ByeMode, string[]? ByeTeams, string? Pairing, bool? ThirdPlace, int? Seed,
    bool? TwoLegs = null, string? Hosting = null, int[]? SwapTies = null);

/// <summary>
/// Pré-visualização de formatos (14a): só leitura, não grava nada. Serve para o gestor (e para nós) verem o quadro que sairia
/// com N equipas antes de existir a gravação dos jogos (14f).
/// </summary>
public static class FormatsEndpoints
{
    public static void MapFormatsEndpoints(this RouteGroupBuilder g)
    {
        g.MapPost("/formats/knockout/preview", (KnockoutPreviewRequest req) =>
        {
            var fields = new Dictionary<string, string[]>();
            var teams = ParseTeams(req.Teams, req.TeamCount, KnockoutBracket.MinTeams, KnockoutBracket.MaxTeams, fields);

            var byeMode = (req.ByeMode ?? "registration") switch
            {
                "registration" => (ByeMode?)ByeMode.Registration,
                "random" => ByeMode.Random,
                "manual" => ByeMode.Manual,
                _ => null,
            };
            if (byeMode is null)
            {
                fields["byeMode"] = ["Escolhe «ordem de inscrição», «ao acaso» ou «à mão»."];
            }

            var pairing = (req.Pairing ?? "registration") switch
            {
                "registration" => (PairingMode?)PairingMode.Registration,
                "random" => PairingMode.Random,
                _ => null,
            };
            if (pairing is null)
            {
                fields["pairing"] = ["Escolhe «ordem de inscrição» ou «sorteio»."];
            }

            var hosting = (req.Hosting ?? "manual") switch
            {
                "manual" => (LegHosting?)LegHosting.Manual,
                "draw" => LegHosting.Draw,
                _ => null,
            };
            if (hosting is null)
            {
                fields["hosting"] = ["Escolhe «manual» ou «sorteio» para o campo da 1.ª mão."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var seed = req.Seed ?? Random.Shared.Next();
            try
            {
                var byes = KnockoutBracket.PickByes(teams, byeMode!.Value, req.ByeTeams, seed);
                var plan = KnockoutBracket.Build(
                    teams, byes, req.ThirdPlace == true, pairing!.Value, seed, req.TwoLegs == true, hosting!.Value, req.SwapTies);
                return Results.Ok(new
                {
                    seed,
                    size = plan.Size,
                    twoLegs = plan.TwoLegs,
                    teams = plan.Teams,
                    byes = plan.Byes,
                    matchCount = plan.MatchCount,
                    rounds = plan.Rounds.Select(r => new
                    {
                        number = r.Number,
                        label = r.Label,
                        matches = r.Matches.Select(m => new
                        {
                            number = m.Number,
                            thirdPlace = m.ThirdPlace,
                            tie = m.Tie,
                            leg = m.Leg,
                            home = Slot(m.Home),
                            away = Slot(m.Away),
                        }),
                    }),
                });
            }
            catch (KnockoutException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/formats/league/preview", (LeaguePreviewRequest req) =>
        {
            var fields = new Dictionary<string, string[]>();
            var teams = ParseTeams(req.Teams, req.TeamCount, RoundRobin.MinTeams, RoundRobin.MaxTeams, fields);
            var order = (req.Order ?? "registration") switch
            {
                "registration" => (PairingMode?)PairingMode.Registration,
                "random" => PairingMode.Random,
                _ => null,
            };
            if (order is null)
            {
                fields["order"] = ["Escolhe «ordem de inscrição» ou «sorteio»."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var seed = req.Seed ?? Random.Shared.Next();
            try
            {
                if (req.GameLimit is not null && (req.Legs ?? 1) != 1)
                {
                    return new ApiError(StatusCodes.Status400BadRequest, "limit_with_two_legs", "O limite de jogos por equipa não se combina com ida e volta.").ToResult();
                }

                var plan = req.GameLimit is { } limit
                    ? RoundRobin.BuildLimited(teams, limit, order!.Value, seed)
                    : RoundRobin.Build(teams, req.Legs ?? 1, order!.Value, seed);
                return Results.Ok(new
                {
                    seed,
                    teams = plan.Teams,
                    legs = plan.Legs,
                    gameLimit = plan.GameLimit,
                    validLimits = RoundRobin.ValidGameLimits(plan.Teams),
                    order = plan.Order,
                    roundsPerLeg = plan.RoundsPerLeg,
                    matchCount = plan.MatchCount,
                    rounds = plan.Rounds.Select(r => new
                    {
                        number = r.Number,
                        leg = r.Leg,
                        rest = r.Rest,
                        resting = r.Resting ?? (r.Rest is null ? Array.Empty<string>() : new[] { r.Rest }),
                        matches = r.Matches.Select(m => new { number = m.Number, home = m.Home, away = m.Away }),
                    }),
                });
            }
            catch (LeagueException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/formats/groups/preview", (GroupsPreviewRequest req) =>
        {
            var fields = new Dictionary<string, string[]>();
            var distribution = req.Distribution ?? "draw";
            if (distribution is not ("draw" or "manual"))
            {
                fields["distribution"] = ["Escolhe «sorteio» ou «manual»."];
            }

            string[] teams = [];
            if (distribution == "manual")
            {
                if (req.Groups is not { Length: > 0 })
                {
                    fields["groups"] = ["Indica as equipas de cada grupo."];
                }
            }
            else
            {
                teams = ParseTeams(req.Teams, req.TeamCount, GroupStage.MinTeams, GroupStage.MaxTeams, fields);
                if (req.GroupCount is null)
                {
                    fields["groupCount"] = ["Indica o número de grupos."];
                }
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var legs = req.Legs ?? 1;
            if (legs is not (1 or 2))
            {
                return new ApiError(StatusCodes.Status400BadRequest, "invalid_legs", "As voltas têm de ser 1 (uma volta) ou 2 (ida e volta).").ToResult();
            }

            var seed = req.Seed ?? Random.Shared.Next();
            try
            {
                var plan = distribution == "manual"
                    ? GroupStage.Manual(req.Groups!.Select(grp => (IReadOnlyList<string>)(grp ?? Array.Empty<string>()).Select(t => (t ?? "").Trim()).ToList()).ToList(), legs)
                    : GroupStage.Draw(teams, req.GroupCount!.Value, legs, seed);
                return Results.Ok(new
                {
                    seed,
                    teams = plan.Groups.SelectMany(grp => grp.Teams),
                    legs = plan.Legs,
                    groupCount = plan.Groups.Count,
                    validGroupCounts = GroupStage.ValidGroupCounts(plan.Teams),
                    matchCount = plan.MatchCount,
                    groups = plan.Groups.Select(grp => new
                    {
                        name = grp.Name,
                        teams = grp.Teams,
                        matchCount = grp.League.MatchCount,
                        rounds = grp.League.Rounds.Select(r => new
                        {
                            number = r.Number,
                            leg = r.Leg,
                            resting = r.Resting ?? (r.Rest is null ? Array.Empty<string>() : new[] { r.Rest }),
                            matches = r.Matches.Select(m => new { number = m.Number, home = m.Home, away = m.Away }),
                        }),
                    }),
                });
            }
            catch (GroupException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/formats/groups/advance/preview", (AdvancePreviewRequest req) =>
        {
            var fields = new Dictionary<string, string[]>();
            var teams = ParseTeams(req.Teams, req.TeamCount, GroupStage.MinTeams, GroupStage.MaxTeams, fields);
            if (req.GroupCount is null)
            {
                fields["groupCount"] = ["Indica o número de grupos."];
            }

            var byeMode = (req.ByeMode ?? "winners") switch
            {
                "winners" => (AdvanceByeMode?)AdvanceByeMode.BestWinners,
                "random" => AdvanceByeMode.Random,
                "manual" => AdvanceByeMode.Manual,
                _ => null,
            };
            if (byeMode is null)
            {
                fields["byeMode"] = ["Escolhe «melhores 1.º», «ao acaso» ou «à mão»."];
            }

            var hosting = (req.Hosting ?? "manual") switch
            {
                "manual" => (LegHosting?)LegHosting.Manual,
                "draw" => LegHosting.Draw,
                _ => null,
            };
            if (hosting is null)
            {
                fields["hosting"] = ["Escolhe «manual» ou «sorteio» para o campo da 1.ª mão."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var groupCount = req.GroupCount!.Value;
            if (!GroupStage.ValidGroupCounts(teams.Length).Contains(groupCount))
            {
                return new ApiError(StatusCodes.Status400BadRequest, "invalid_group_count", "Número de grupos impossível para este número de equipas.").ToResult();
            }

            var sizes = GroupStage.Sizes(teams.Length, groupCount);
            var seed = req.Seed ?? Random.Shared.Next();
            try
            {
                var plan = GroupAdvance.Plan(
                    sizes, req.PerGroup ?? 2, req.ExtraBest ?? 0, byeMode!.Value, req.ByeTeams, req.ThirdPlace == true,
                    req.TwoLegs == true, hosting!.Value, seed);
                var perGroup = plan.PerGroup;
                return Results.Ok(new
                {
                    seed,
                    groupSizes = sizes,
                    validPerGroup = GroupAdvance.ValidPerGroup(sizes),
                    validExtraBest = GroupAdvance.ValidExtra(sizes, perGroup),
                    qualified = plan.Qualified,
                    perGroup,
                    extraBest = plan.ExtraBest,
                    seeds = plan.Seeds.Select(q => q.Label),
                    sameGroupFirstRound = plan.SameGroupFirstRound,
                    size = plan.Bracket.Size,
                    twoLegs = plan.Bracket.TwoLegs,
                    byes = plan.Bracket.Byes,
                    matchCount = plan.Bracket.MatchCount,
                    rounds = plan.Bracket.Rounds.Select(r => new
                    {
                        number = r.Number,
                        label = r.Label,
                        matches = r.Matches.Select(m => new
                        {
                            number = m.Number,
                            thirdPlace = m.ThirdPlace,
                            tie = m.Tie,
                            leg = m.Leg,
                            home = Slot(m.Home),
                            away = Slot(m.Away),
                        }),
                    }),
                });
            }
            catch (AdvanceException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/formats/league/advance/preview", (LeagueAdvanceRequest req) =>
        {
            var fields = new Dictionary<string, string[]>();
            var teams = ParseTeams(req.Teams, req.TeamCount, 2, RoundRobin.MaxTeams, fields);
            if (req.TopK is null)
            {
                fields["topK"] = ["Indica quantas equipas passam à eliminatória."];
            }

            var byeMode = (req.ByeMode ?? "best") switch
            {
                "best" => (AdvanceByeMode?)AdvanceByeMode.BestWinners,
                "random" => AdvanceByeMode.Random,
                "manual" => AdvanceByeMode.Manual,
                _ => null,
            };
            if (byeMode is null)
            {
                fields["byeMode"] = ["Escolhe «melhores classificados», «ao acaso» ou «à mão»."];
            }

            var hosting = (req.Hosting ?? "manual") switch
            {
                "manual" => (LegHosting?)LegHosting.Manual,
                "draw" => LegHosting.Draw,
                _ => null,
            };
            if (hosting is null)
            {
                fields["hosting"] = ["Escolhe «manual» ou «sorteio» para o campo da 1.ª mão."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var seed = req.Seed ?? Random.Shared.Next();
            try
            {
                var plan = LeagueAdvance.Plan(
                    teams.Length, req.TopK!.Value, byeMode!.Value, req.ByeTeams, req.ThirdPlace == true, req.TwoLegs == true,
                    hosting!.Value, seed);
                return Results.Ok(new
                {
                    seed,
                    validTopK = LeagueAdvance.ValidTopK(teams.Length),
                    qualified = plan.Qualified,
                    seeds = plan.Seeds,
                    size = plan.Bracket.Size,
                    twoLegs = plan.Bracket.TwoLegs,
                    byes = plan.Bracket.Byes,
                    matchCount = plan.Bracket.MatchCount,
                    rounds = plan.Bracket.Rounds.Select(r => new
                    {
                        number = r.Number,
                        label = r.Label,
                        matches = r.Matches.Select(m => new
                        {
                            number = m.Number,
                            thirdPlace = m.ThirdPlace,
                            tie = m.Tie,
                            leg = m.Leg,
                            home = Slot(m.Home),
                            away = Slot(m.Away),
                        }),
                    }),
                });
            }
            catch (AdvanceException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/formats/standings/preview", (StandingsPreviewRequest req) =>
        {
            var fields = new Dictionary<string, string[]>();
            var teams = (req.Teams ?? Array.Empty<string>()).Select(t => (t ?? "").Trim()).ToArray();
            if (teams.Length < 2 || teams.Length > 64)
            {
                fields["teams"] = ["Indica entre 2 e 64 equipas."];
            }
            else if (teams.Any(t => t.Length == 0) || teams.Distinct(StringComparer.Ordinal).Count() != teams.Length)
            {
                fields["teams"] = ["As equipas não podem ter o nome vazio nem repetido."];
            }

            if (req.QualifyCount is { } qc && (qc < 1 || qc > Math.Max(1, teams.Length)))
            {
                fields["qualifyCount"] = ["Indica quantas equipas passam (entre 1 e o número de equipas)."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            var neutral = req.Neutral ?? true;
            try
            {
                var games = (req.Games ?? Array.Empty<GamePayload>())
                    .Select(x => new GameResult(
                        (x.Home ?? "").Trim(), (x.Away ?? "").Trim(), x.HomeGoals ?? 0, x.AwayGoals ?? 0,
                        x.HomeYellow ?? 0, x.HomeRed ?? 0, x.AwayYellow ?? 0, x.AwayRed ?? 0))
                    .ToList();
                var rows = Standings.Compute(teams, games, neutral);
                var qualify = req.QualifyCount;
                return Results.Ok(new
                {
                    neutral,
                    criteria = Standings.CriteriaLabels(neutral),
                    needsManualDecision = rows.Any(r => r.Tied),
                    boundaryTied = qualify is { } k && k < rows.Count && rows[k - 1].Rank == rows[k].Rank,
                    rows = rows.Select(r => new
                    {
                        position = r.Position,
                        rank = r.Rank,
                        tied = r.Tied,
                        team = r.Team,
                        played = r.Played,
                        won = r.Won,
                        drawn = r.Drawn,
                        lost = r.Lost,
                        goalsFor = r.GoalsFor,
                        goalsAgainst = r.GoalsAgainst,
                        goalDifference = r.GoalDifference,
                        points = r.Points,
                        awayGoalsFor = r.AwayGoalsFor,
                        awayWins = r.AwayWins,
                        opponentPoints = r.OpponentPoints,
                        opponentGoalDifference = r.OpponentGoalDifference,
                        opponentGoalsFor = r.OpponentGoalsFor,
                        fairPlay = r.FairPlay,
                        qualified = qualify is { } q && r.Position <= q,
                    }),
                });
            }
            catch (ArgumentException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, "invalid_game", e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/formats/tie/preview", (TiePreviewRequest req) =>
        {
            var fields = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(req.TeamA) || string.IsNullOrWhiteSpace(req.TeamB))
            {
                fields["teams"] = ["Indica as duas equipas."];
            }

            if (req.Legs is not { Length: > 0 })
            {
                fields["legs"] = ["Indica o resultado de pelo menos um jogo."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            try
            {
                var outcome = TieDecision.Decide(
                    req.TeamA!.Trim(), req.TeamB!.Trim(), req.Legs!, req.ExtraTimeEnabled ?? true, req.ExtraTime, req.Penalties);
                return Results.Ok(new
                {
                    winner = outcome.Winner,
                    decidedBy = outcome.DecidedBy,
                    needs = outcome.Needs,
                    aggregateA = outcome.AggregateA,
                    aggregateB = outcome.AggregateB,
                });
            }
            catch (DecisionException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/formats/proposals/preview", async (ProposalsPreviewRequest req, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var fields = new Dictionary<string, string[]>();
            if (req.TeamCount is null)
            {
                fields["teamCount"] = ["Indica o número de equipas."];
            }

            var format = (req.Format ?? "") switch
            {
                "knockout" => (ProposalFormat?)ProposalFormat.Knockout,
                "league" => ProposalFormat.League,
                "groups" => ProposalFormat.GroupsKnockout,
                "league_knockout" => ProposalFormat.LeagueKnockout,
                _ => null,
            };
            if (format is null)
            {
                fields["format"] = ["Escolhe o formato: eliminatória, liga, grupos ou liga + eliminatória."];
            }

            // Capacidade (opcional): modalidade + horário de cada dia + campos (+ margem).
            var wantsCapacity = req.Days is not null || req.Fields is not null || req.Modality is not null;
            var perDay = new List<int>();
            var slot = 0;
            if (wantsCapacity)
            {
                // Durações: as do pedido; o que faltar vem das predefinições da plataforma (margem incluída).
                var sport = MatchDurations.SportOf(req.Modality);
                await using var conn = await db.OpenConnectionAsync(ct);
                var defaults = await DurationSettings.ReadAsync(conn, null, ct);
                var baseDurations = sport is null ? null : defaults.BySport[sport];
                int? part = req.PartMinutes ?? baseDurations?.PartMinutes;
                var brk = req.BreakMinutes ?? baseDurations?.BreakMinutes ?? GameCapacity.IntervalMinutes;
                var margin = req.MarginMinutes ?? defaults.MarginMinutes;
                if (part is null)
                {
                    fields["modality"] = ["Escolhe a modalidade: F7, F9, F11 ou futsal."];
                }
                else if (part is < MatchDurations.MinPart or > MatchDurations.MaxPart)
                {
                    fields["partMinutes"] = [$"O tempo de cada parte vai de {MatchDurations.MinPart} a {MatchDurations.MaxPart} minutos."];
                }
                else if (brk is < MatchDurations.MinBreak or > MatchDurations.MaxBreak)
                {
                    fields["breakMinutes"] = [$"O intervalo vai de {MatchDurations.MinBreak} a {MatchDurations.MaxBreak} minutos."];
                }
                else if (margin is < 0 or > GameCapacity.MaxMarginMinutes)
                {
                    fields["marginMinutes"] = [$"A margem entre jogos vai de 0 a {GameCapacity.MaxMarginMinutes} minutos."];
                }
                else
                {
                    slot = GameCapacity.SlotMinutes(part.Value, brk, margin);
                }

                if (req.Fields is not { } nf || nf < 1 || nf > 50)
                {
                    fields["fields"] = ["Indica entre 1 e 50 campos."];
                }

                if (req.Days is not { Length: > 0 and <= 31 })
                {
                    fields["days"] = ["Indica entre 1 e 31 dias, cada um com hora de início e de fim."];
                }
                else if (slot > 0)
                {
                    foreach (var d in req.Days)
                    {
                        if (!GameCapacity.TryParseTime(d.Start, out var fromMin) || !GameCapacity.TryParseTime(d.End, out var toMin) || toMin <= fromMin)
                        {
                            fields["days"] = ["Cada dia precisa de hora de início e de fim (HH:mm), com o fim depois do início."];
                            break;
                        }

                        perDay.Add(GameCapacity.GamesPerField(toMin - fromMin, slot));
                    }
                }
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            int? capacity = wantsCapacity ? perDay.Sum() * req.Fields!.Value : null;
            try
            {
                var proposals = FormatProposals.Generate(req.TeamCount!.Value, format!.Value, capacity);
                return Results.Ok(new
                {
                    teamCount = req.TeamCount.Value,
                    capacity,
                    slotMinutes = wantsCapacity ? slot : (int?)null,
                    gamesPerFieldPerDay = perDay,
                    extraTimeMinutes = wantsCapacity && format.Value != ProposalFormat.League ? Math.Max(0, req.ExtraTimeMinutes ?? 0) : 0,
                    notes = wantsCapacity && format.Value != ProposalFormat.League && req.ExtraTimeMinutes is > 0
                        ? new[] { $"Com prolongamento, um jogo de eliminatória pode ocupar mais {req.ExtraTimeMinutes} minutos; o calendário reserva só o tempo normal, por isso deixa folga." }
                        : Array.Empty<string>(),
                    proposals = proposals.Select(p => new
                    {
                        key = p.Key,
                        title = p.Title,
                        summary = p.Summary,
                        totalGames = p.TotalGames,
                        minGamesPerTeam = p.MinGamesPerTeam,
                        byes = p.Byes,
                        score = p.Score,
                        warnings = p.Warnings,
                        config = new
                        {
                            groupCount = p.Config.GroupCount,
                            perGroup = p.Config.PerGroup,
                            extraBest = p.Config.ExtraBest,
                            topK = p.Config.TopK,
                            legs = p.Config.Legs,
                            gameLimit = p.Config.GameLimit,
                            twoLegsKnockout = p.Config.TwoLegsKnockout,
                        },
                    }),
                });
            }
            catch (ProposalException e)
            {
                return new ApiError(StatusCodes.Status400BadRequest, e.Code, e.Message).ToResult();
            }
        }).RequireAuthorization(StaffSessionService.PolicyAny);
    }

    private static object Slot(BracketSlot s) => new { kind = s.Kind.ToString().ToLowerInvariant(), team = s.Team, match = s.Match };

    /// <summary>Nomes escritos, ou «Equipa 1..N» a partir de um número. Erros de campo vão para <paramref name="fields"/>.</summary>
    private static string[] ParseTeams(string[]? names, int? count, int min, int max, Dictionary<string, string[]> fields)
    {
        if (names is { Length: > 0 })
        {
            return names.Select(t => (t ?? "").Trim()).ToArray();
        }

        if (count is { } n)
        {
            if (n < min || n > max)
            {
                fields["teamCount"] = [$"Indica entre {min} e {max} equipas."];
                return [];
            }

            return Enumerable.Range(1, n).Select(i => $"Equipa {i}").ToArray();
        }

        fields["teams"] = ["Indica o número de equipas ou os nomes."];
        return [];
    }
}
