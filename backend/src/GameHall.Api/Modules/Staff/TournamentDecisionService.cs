using Dapper;
using GameHall.Api.Infrastructure.Email;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// 13d-1: torneio cujo prazo de inscrições passou sem o mínimo de equipas confirmadas fica «à espera de decisão do gestor».
/// Este trabalho (minuto a minuto): marca esses torneios e avisa o gestor por email; avisa outra vez ao 3.º e ao 6.º dia; ao
/// 7.º dia, sem decisão, cancela o torneio, regista os reembolsos de quem pagou e avisa as equipas (ator «sistema»).
/// O gestor decide antes: prolonga as inscrições, ou pede o cancelamento com reembolso (decide um admin).
/// </summary>
public sealed class TournamentDecisionService(
    NpgsqlDataSource db, StaffAudit audit, DateConfirmationService dates, IEmailSender email, TimeProvider clock, IConfiguration config,
    ILogger<TournamentDecisionService> log) : BackgroundService
{
    public static readonly TimeSpan DecisionWindow = TimeSpan.FromDays(7);
    public static readonly TimeSpan FirstWarning = TimeSpan.FromDays(3);
    public static readonly TimeSpan SecondWarning = TimeSpan.FromDays(6);
    public const string AutoCancelReason = "O torneio não atingiu o número mínimo de equipas e a organização não decidiu em 7 dias";

    private sealed class Flagged
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public Guid ClubId { get; set; }
        public DateTime AwaitingDecisionAt { get; set; }
    }

    public sealed record Result(int Flagged, int Cleared, int Warned, int Cancelled, int Expired = 0);

    /// <summary>Uma volta (também usada pelos testes).</summary>
    public async Task<Result> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var conn = await db.OpenConnectionAsync(ct);

        // 1. Passam a «à espera de decisão»: inscrições fechadas, sem reservas a meio do pagamento e abaixo do mínimo.
        var flagged = (await conn.QueryAsync<Flagged>(new CommandDefinition(
            """
            UPDATE tournaments t
            SET awaiting_decision_at = @Now, decision_warned_day3_at = NULL, decision_warned_day6_at = NULL, updated_at = @Now
            WHERE t.status = 'registration_closed' AND t.suspended_at IS NULL AND NOT t.is_demo
              AND t.awaiting_decision_at IS NULL AND t.registration_closes_at <= @Now
              AND (SELECT count(*) FROM teams x WHERE x.tournament_id = t.id AND x.confirmed_at IS NOT NULL AND NOT x.is_demo) < t.min_teams
              AND NOT EXISTS (SELECT 1 FROM teams x WHERE x.tournament_id = t.id AND x.reserved_at IS NOT NULL AND x.confirmed_at IS NULL AND NOT x.is_demo)
            RETURNING t.id, t.name, t.club_id, t.awaiting_decision_at
            """,
            new { Now = now }, cancellationToken: ct))).ToList();
        foreach (var t in flagged)
        {
            await audit.TryAppendAsync(StaffAudit.System(), new AuditEntry("tournament.awaiting_decision", "tournament", t.Id.ToString(),
                After: new { deadline = t.AwaitingDecisionAt + DecisionWindow }, ClubId: t.ClubId), ct);
            await EmailManagersAsync(conn, t, EmailTemplates.TournamentAwaitingDecision(t.Name, t.AwaitingDecisionAt + DecisionWindow), ct);
        }

        // 2. Chegou entretanto ao mínimo (uma reserva que se confirmou): deixa de esperar.
        var cleared = await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE tournaments t
            SET awaiting_decision_at = NULL, decision_warned_day3_at = NULL, decision_warned_day6_at = NULL, updated_at = @Now
            WHERE t.awaiting_decision_at IS NOT NULL AND t.status = 'registration_closed'
              AND (SELECT count(*) FROM teams x WHERE x.tournament_id = t.id AND x.confirmed_at IS NOT NULL AND NOT x.is_demo) >= t.min_teams
            """,
            new { Now = now }, cancellationToken: ct));

        // 3. Avisos ao 3.º e ao 6.º dia (cada um uma só vez).
        var warned = 0;
        foreach (var (column, after, days) in new[] { ("decision_warned_day3_at", FirstWarning, 3), ("decision_warned_day6_at", SecondWarning, 6) })
        {
            var due = (await conn.QueryAsync<Flagged>(new CommandDefinition(
                $"""
                UPDATE tournaments t SET {column} = @Now
                WHERE t.awaiting_decision_at IS NOT NULL AND t.status = 'registration_closed' AND t.suspended_at IS NULL
                  AND t.{column} IS NULL AND t.awaiting_decision_at <= @Now - @After::interval AND t.awaiting_decision_at > @Now - @Window::interval
                RETURNING t.id, t.name, t.club_id, t.awaiting_decision_at
                """,
                new { Now = now, After = after, Window = DecisionWindow }, cancellationToken: ct))).ToList();
            foreach (var t in due)
            {
                warned++;
                await EmailManagersAsync(conn, t, EmailTemplates.TournamentDecisionReminder(t.Name, days, 7 - days, t.AwaitingDecisionAt + DecisionWindow), ct);
            }
        }

        // 4. 7 dias sem decisão: cancela e regista os reembolsos.
        var expired = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM tournaments WHERE awaiting_decision_at IS NOT NULL AND awaiting_decision_at <= @Limit AND status = 'registration_closed'",
            new { Limit = now - DecisionWindow }, cancellationToken: ct))).ToList();
        var cancelled = 0;
        foreach (var id in expired)
        {
            if (await AutoCancelAsync(conn, id, now, ct))
            {
                cancelled++;
            }
        }

        // 5. 13d-2: líderes que não responderam à mudança de datas a tempo: a equipa sai e o reembolso fica registado.
        var expiredTeams = await dates.ExpireDueAsync(ct);

        return new Result(flagged.Count, cleared, warned, cancelled, expiredTeams);
    }

    private async Task<bool> AutoCancelAsync(NpgsqlConnection conn, Guid id, DateTime now, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await conn.QuerySingleOrDefaultAsync<TournamentState>(new CommandDefinition(
            """
            SELECT status, suspended_at, registration_closes_at, club_id, first_payment_at FROM tournaments
            WHERE id = @Id AND awaiting_decision_at IS NOT NULL FOR UPDATE
            """,
            new { Id = id }, transaction: tx, cancellationToken: ct));
        if (t is null || t.Status != "registration_closed" || t.SuspendedAt is not null)
        {
            return false;
        }

        await TournamentRefunds.CancelAndRecordAsync(conn, tx, id, t.Status, false, AutoCancelReason, null, null, "auto_cancel",
            StaffAudit.System(), audit, now, ct);
        // Um pedido de cancelamento ainda pendente deixa de fazer sentido.
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_requests SET status = 'cancelled', closed_at = @Now WHERE target_tournament_id = @Id AND status = 'pending' AND kind = @Kind",
            new { Id = id, Now = now, Kind = RequestKinds.TournamentCancelRequest }, transaction: tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task EmailManagersAsync(NpgsqlConnection conn, Flagged t, (string Subject, string Body) mail, CancellationToken ct)
    {
        var managers = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT email FROM staff_users WHERE role = 'manager' AND club_id = @Club AND status = 'active'",
            new { Club = t.ClubId }, cancellationToken: ct));
        foreach (var to in managers)
        {
            try
            {
                await email.SendAsync(to, mail.Subject, mail.Body, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Não foi possível avisar o gestor do torneio {TournamentId}.", t.Id);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Lifecycle:Enabled", true))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                var r = await RunOnceAsync(stoppingToken);
                if (r.Flagged + r.Warned + r.Cancelled > 0)
                {
                    log.LogInformation("Torneios à espera de decisão: {Flagged} novo(s), {Warned} aviso(s), {Cancelled} cancelado(s)", r.Flagged, r.Warned, r.Cancelled);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Falha ao tratar torneios à espera de decisão");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
