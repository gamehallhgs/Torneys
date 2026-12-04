using System.Text.Json;
using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Games;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

public sealed record TieDecisionRequest(string? Scope, string? Group, Guid[]? TeamIds, string? Reason);

public static class TieErrors
{
    public static readonly ApiError NotOpen = new(StatusCodes.Status409Conflict, "tie_not_open",
        "Essas equipas já não estão empatadas (ou nunca estiveram). Recarrega a classificação.");

    public static readonly ApiError NotComplete = new(StatusCodes.Status409Conflict, "tie_not_complete",
        "Só podes decidir um empate depois de todos os jogos terminarem.");

    public static readonly ApiError DecisionNotFound = new(StatusCodes.Status404NotFound, "tie_decision_not_found",
        "Decisão não encontrada neste torneio.");
}

/// <summary>
/// Classificação vista pelo painel (14i-2): a mesma que a app mostra (ordem de critérios do torneio, campo neutro,
/// empates assinalados), mas já com os jogos gerados que ainda não foram publicados. O gestor do clube e o admin veem.
/// 14i-3: o gestor decide à mão os empates totais (grupos/liga e entre os melhores N-ésimos), só depois de todos os jogos
/// terminarem, com motivo e auditoria. A decisão só vale enquanto o empate for exatamente entre essas equipas.
/// </summary>
public static class TournamentStandingsEndpoints
{
    private sealed class StandingsInfo
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public bool Suspended { get; set; }
        public string Format { get; set; } = "";
        public string[] Tiebreakers { get; set; } = [];
        public bool NeutralField { get; set; } = true;
        public int? PerGroup { get; set; }
        public int? ExtraBest { get; set; }
    }

    private const string InfoSql =
        """
        SELECT id, name, status, (suspended_at IS NOT NULL) AS suspended, format, tiebreakers, neutral_field,
               NULLIF(format_config ->> 'perGroup', '')::int AS per_group, NULLIF(format_config ->> 'extraBest', '')::int AS extra_best
        FROM tournaments
        WHERE id = @Id AND status <> 'draft' AND (@Club::uuid IS NULL OR club_id = @Club)
        """;

    private sealed record Computed(
        IReadOnlyList<StandingsGroupDto> Groups, BestStandingsDto? Best, IReadOnlyList<TieDecisionRow> Decisions,
        IReadOnlyList<StandingTeam> Teams);

    private static async Task<Computed> ComputeAsync(StandingsInfo t, GameStore games, bool withDecisions, CancellationToken ct)
    {
        var (teams, rows, cards) = await games.StandingsDataAsync(t.Id, ct, includeUnpublished: true);
        var all = await games.TieDecisionsAsync(t.Id, ct);
        var used = withDecisions ? all : null;
        var groups = StandingsCalculator.BuildGroups(t.Format, teams, rows, cards, t.Tiebreakers, t.NeutralField, used);
        var best = StandingsCalculator.BuildBest(
            t.Format, groups, rows, cards, t.Tiebreakers, t.NeutralField, t.PerGroup ?? 0, t.ExtraBest ?? 0, used);
        return new Computed(groups, best, all, teams);
    }

    private static ApiError? CheckOpen(StandingsInfo t)
    {
        if (t.Status is not ("registration_closed" or "ongoing"))
        {
            return WithdrawalErrors.WrongStatus;
        }

        return t.Suspended ? WithdrawalErrors.Suspended : null;
    }

    private static ApiError? RequireReason(string? reason, out string clean)
    {
        clean = (reason ?? "").Trim();
        if (clean.Length == 0)
        {
            return ApiError.Validation(new Dictionary<string, string[]> { ["reason"] = ["Indica o motivo."] });
        }

        return clean.Length > 500
            ? ApiError.Validation(new Dictionary<string, string[]> { ["reason"] = ["O motivo tem no máximo 500 caracteres."] })
            : null;
    }

    public static void MapStandingsEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/club-tournaments/{id:guid}/standings", async (
            Guid id, HttpContext ctx, NpgsqlDataSource db, GameStore games, CancellationToken ct) =>
        {
            var role = StaffScope.RoleOf(ctx.User);
            Guid? club = null;
            if (role == "manager")
            {
                club = StaffScope.ClubIdOf(ctx.User);
                if (club is null)
                {
                    return StaffErrors.NotFound.ToResult();
                }
            }
            else if (role != "admin")
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<StandingsInfo>(new CommandDefinition(
                InfoSql, new { Id = id, Club = club }, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            var shown = await ComputeAsync(t, games, true, ct);
            var raw = await ComputeAsync(t, games, false, ct);
            var open = TieDecisions.OpenSets(raw.Groups, raw.Best);
            var names = shown.Teams.ToDictionary(x => x.Id, x => x.Name);
            var decisions = shown.Decisions.Select(d => new
            {
                id = d.Id,
                scope = d.Scope == TieDecisions.BestScope ? "best" : "table",
                group = d.Scope.StartsWith("table:", StringComparison.Ordinal) && d.Scope.Length > 6 ? d.Scope[6..] : null,
                teamIds = d.TeamIds,
                teamNames = d.TeamIds.Select(x => names.TryGetValue(x, out var n) ? n : "?"),
                reason = d.Reason,
                decidedAt = d.DecidedAt,
                // Só tem efeito se as mesmas equipas continuarem empatadas (nesse caso a tabela «crua» ainda as mostra empatadas).
                active = open.ContainsKey((d.Scope, TieDecisions.SetKey(d.TeamIds))),
            });
            var canEdit = role == "manager" && CheckOpen(t) is null;
            return Results.Ok(new
            {
                tiebreakers = t.Tiebreakers,
                neutralField = t.NeutralField,
                canEdit,
                groups = shown.Groups,
                best = shown.Best,
                decisions,
            });
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapPost("/club-tournaments/{id:guid}/standings/decisions", async (
            Guid id, TieDecisionRequest req, HttpContext ctx, NpgsqlDataSource db, GameStore games, StaffAudit audit, TimeProvider clock,
            CancellationToken ct) =>
        {
            var fields = new Dictionary<string, string[]>();
            var scope = (req.Scope ?? "").Trim();
            if (scope is not ("table" or "best"))
            {
                fields["scope"] = ["Indica se o empate é numa tabela ou entre os melhores classificados."];
            }

            var ids = req.TeamIds ?? [];
            if (ids.Length < 2 || ids.Distinct().Count() != ids.Length)
            {
                fields["teamIds"] = ["Indica a ordem de pelo menos duas equipas, sem repetir."];
            }

            if (RequireReason(req.Reason, out var reason) is not null)
            {
                fields["reason"] = [reason.Length > 500 ? "O motivo tem no máximo 500 caracteres." : "Indica o motivo."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<StandingsInfo>(new CommandDefinition(
                InfoSql + " FOR UPDATE", new { Id = id, Club = (Guid?)club }, transaction: tx, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckOpen(t) is { } closed)
            {
                return closed.ToResult();
            }

            var raw = await ComputeAsync(t, games, false, ct);
            var scopeKey = scope == "best" ? TieDecisions.BestScope : TieDecisions.TableScope(string.IsNullOrWhiteSpace(req.Group) ? null : req.Group.Trim());
            var setKey = TieDecisions.SetKey(ids);
            if (!TieDecisions.OpenSets(raw.Groups, raw.Best).TryGetValue((scopeKey, setKey), out var complete))
            {
                return TieErrors.NotOpen.ToResult();
            }

            if (!complete)
            {
                return TieErrors.NotComplete.ToResult();
            }

            var names = raw.Teams.ToDictionary(x => x.Id, x => x.Name);
            var previous = raw.Decisions.FirstOrDefault(d => d.Scope == scopeKey && TieDecisions.SetKey(d.TeamIds) == setKey);
            var now = clock.GetUtcNow().UtcDateTime;
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO tie_decisions (tournament_id, scope, team_set, team_ids, reason, decided_by, decided_at)
                VALUES (@T, @Scope, @Set, @Ids, @Reason, @By, @Now)
                ON CONFLICT (tournament_id, scope, team_set)
                DO UPDATE SET team_ids = EXCLUDED.team_ids, reason = EXCLUDED.reason, decided_by = EXCLUDED.decided_by, decided_at = EXCLUDED.decided_at
                """,
                new { T = id, Scope = scopeKey, Set = setKey, Ids = ids, Reason = reason, By = audit.ActorOf(ctx).StaffId, Now = now },
                transaction: tx, cancellationToken: ct));
            string NameOf(Guid x) => names.TryGetValue(x, out var n) ? n : "?";
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("standings.tie_decided", "tournament", id.ToString(),
                    Before: previous is null ? (object?)null : new { order = previous.TeamIds.Select(NameOf) },
                    After: new { scope = scopeKey, order = ids.Select(NameOf), tournament = t.Name },
                    Reason: reason, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { decided = true });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapDelete("/club-tournaments/{id:guid}/standings/decisions/{decisionId:guid}", async (
            Guid id, Guid decisionId, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<StandingsInfo>(new CommandDefinition(
                InfoSql + " FOR UPDATE", new { Id = id, Club = (Guid?)club }, transaction: tx, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckOpen(t) is { } closed)
            {
                return closed.ToResult();
            }

            var removed = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "DELETE FROM tie_decisions WHERE id = @D AND tournament_id = @T RETURNING scope",
                new { D = decisionId, T = id }, transaction: tx, cancellationToken: ct));
            if (removed is null)
            {
                return TieErrors.DecisionNotFound.ToResult();
            }

            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("standings.tie_cleared", "tournament", id.ToString(),
                    Before: new { scope = removed }, After: new { tournament = t.Name }, ClubId: club), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { removed = true });
        }).RequireAuthorization(StaffSessionService.PolicyManager);
    }
}
