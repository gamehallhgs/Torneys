using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Email;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Motor de pedidos com aprovação por dois admins (fase 12a). Regras (docs/PAINEL_DECISOES.md 2):
///  - quem abre o pedido nunca o aprova nem rejeita (código e CHECK na base de dados);
///  - aprovar exige uma prova recente de identidade (reautenticação) de quem aprova;
///  - o pedido expira (por defeito 24 h, definição <c>staff_request_expiry_hours</c>);
///  - só se abre um pedido havendo pelo menos 2 admins ativos;
///  - aprovar executa a ação e escreve a auditoria na MESMA transação.
/// A expiração é «preguiçosa»: corre sempre que se abre, lista ou lê pedidos (não precisa de um trabalho em segundo plano).
/// </summary>
public sealed class StaffRequestService(
    NpgsqlDataSource db,
    StaffSettingsProvider settings,
    StaffAudit audit,
    IEnumerable<IStaffRequestAction> actions,
    IEmailSender email,
    TimeProvider clock,
    ILogger<StaffRequestService> log)
{
    private const string SelectRow =
        """
        SELECT r.id, r.kind, r.status, r.requested_by, rq.display_name AS requested_by_name, r.target_staff_id,
               r.target_club_id, r.target_tournament_id, r.target_venue_id,
               COALESCE(t.display_name, c.name, tn.name, v.name) AS target_name, t.email AS target_email, r.reason, r.payload::text AS payload, r.created_at, r.expires_at,
               r.decided_by, r.decision_note, r.executed_at, r.closed_at, r.failure_code
        FROM staff_requests r
        JOIN staff_users rq ON rq.id = r.requested_by
        LEFT JOIN staff_users t ON t.id = r.target_staff_id
        LEFT JOIN clubs c ON c.id = r.target_club_id
        LEFT JOIN tournaments tn ON tn.id = r.target_tournament_id
        LEFT JOIN venues v ON v.id = r.target_venue_id
        """;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private IStaffRequestAction? ActionFor(string kind) => actions.FirstOrDefault(a => a.Kind == kind);

    private static Outcome<StaffRequestDto> Fail(ApiError e) => Outcome<StaffRequestDto>.Fail(e);

    // ---------- Abrir ----------

    public async Task<Outcome<StaffRequestDto>> CreateAsync(
        StaffSessionContext s, StaffActor actor, CreateStaffRequest req, CancellationToken ct)
    {
        var fields = new Dictionary<string, string[]>();
        var kind = req.Kind?.Trim() ?? "";
        var action = ActionFor(kind);
        if (action is null)
        {
            fields["kind"] = ["Tipo de pedido desconhecido."];
        }

        var reason = req.Reason?.Trim() ?? "";
        if (reason.Length is 0 or > 1000)
        {
            fields["reason"] = ["Indica o motivo (até 1000 caracteres)."];
        }

        var targetEmail = req.TargetEmail?.Trim().ToLowerInvariant() ?? "";
        if (action is null or { TargetType: TargetTypes.Staff } && targetEmail.Length is 0 or > 254)
        {
            fields["targetEmail"] = ["Indica o email da conta."];
        }

        if (action is { TargetType: not TargetTypes.Staff and not TargetTypes.Platform } && req.TargetId is null)
        {
            fields["targetId"] = ["Indica o clube ou o torneio."];
        }

        var payload = action?.BuildPayload(req, fields);
        if (fields.Count > 0 || action is null)
        {
            return Fail(ApiError.Validation(fields));
        }

        if ((s.Role != "admin" && s.Role != "manager") || action.ManagerRequest != (s.Role == "manager"))
        {
            return Fail(RequestErrors.WrongRole);
        }

        await ExpireDueAsync(ct);
        var cfg = await settings.GetAsync(ct);
        var now = Now;
        var expiresAt = now.AddHours(cfg.RequestExpiryHours);
        var id = Guid.NewGuid();

        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var target = action.TargetType == TargetTypes.Platform
                ? StaffTarget.PlatformTarget
                : action.TargetType == TargetTypes.Staff
                ? await conn.QuerySingleOrDefaultAsync<StaffTarget>(new CommandDefinition(
                    "SELECT id, role, status, club_id, display_name, email FROM staff_users WHERE email = @Email",
                    new { Email = targetEmail }, transaction: tx, cancellationToken: ct))
                : await LoadTargetAsync(conn, tx, action.TargetType, req.TargetId!.Value, ct);
            if (target is null)
            {
                return Fail(RequestErrors.TargetNotFound);
            }

            if (action.ManagerRequest && (actor.ClubId is null || target.ClubId != actor.ClubId))
            {
                return Fail(RequestErrors.TargetNotFound); // um gestor só pede sobre o seu clube
            }

            var activeAdmins = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*) FROM staff_users WHERE role = 'admin' AND status = 'active'",
                transaction: tx, cancellationToken: ct));
            if (activeAdmins < (action.ManagerRequest ? 1 : 2))
            {
                return Fail(RequestErrors.NotEnoughAdmins);
            }

            var invalid = action.Validate(s.StaffId, target);
            if (invalid is not null)
            {
                return Fail(invalid);
            }

            var preCheck = await action.PreCheckAsync(conn, tx, payload, target, ct);
            if (preCheck is not null)
            {
                return Fail(preCheck);
            }

            try
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO staff_requests (id, kind, requested_by, target_staff_id, target_club_id, target_tournament_id, target_venue_id, reason, payload, created_at, expires_at)
                    VALUES (@Id, @Kind, @RequestedBy, @StaffTarget, @ClubTarget, @TournamentTarget, @VenueTarget, @Reason, @Payload::jsonb, @Now, @ExpiresAt)
                    """,
                    new
                    {
                        Id = id, Kind = kind, RequestedBy = s.StaffId,
                        StaffTarget = action.TargetType == TargetTypes.Staff ? target.Id : (Guid?)null,
                        ClubTarget = action.TargetType == TargetTypes.Club ? target.Id : (Guid?)null,
                        TournamentTarget = action.TargetType == TargetTypes.Tournament ? target.Id : (Guid?)null,
                        VenueTarget = action.TargetType == TargetTypes.Venue ? target.Id : (Guid?)null,
                        Reason = reason, Payload = payload ?? "{}", Now = now, ExpiresAt = expiresAt
                    },
                    transaction: tx, cancellationToken: ct));
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Fail(RequestErrors.AlreadyOpen);
            }

            await audit.AppendAsync(conn, tx, actor,
                new AuditEntry("staff.request_created", "staff_request", id.ToString(),
                    After: new { kind, targetType = action.TargetType, targetId = target.Id, expiresAt }, Reason: reason, ClubId: target.ClubId), ct);
            await tx.CommitAsync(ct);
        }

        var row = (await FindAsync(id, ct))!;
        await NotifyOtherAdminsAsync(action, row, cfg.RequestExpiryHours, ct);
        return Outcome<StaffRequestDto>.Ok(StaffRequestDto.From(row));
    }

    // ---------- Ler ----------

    public async Task<IReadOnlyList<StaffRequestDto>> ListAsync(string? status, int limit, CancellationToken ct)
    {
        await ExpireDueAsync(ct);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<StaffRequestRow>(new CommandDefinition(
            SelectRow + "\nWHERE (@Status::text IS NULL OR r.status = @Status) ORDER BY r.created_at DESC, r.id LIMIT @Limit",
            new { Status = status, Limit = limit }, cancellationToken: ct));
        return rows.Select(StaffRequestDto.From).ToList();
    }

    public async Task<StaffRequestDto?> GetAsync(Guid id, CancellationToken ct)
    {
        await ExpireDueAsync(ct);
        var row = await FindAsync(id, ct);
        return row is null ? null : StaffRequestDto.From(row);
    }

    // ---------- Decidir ----------

    public async Task<Outcome<StaffRequestDto>> ApproveAsync(StaffSessionContext s, StaffActor actor, Guid id, CancellationToken ct)
    {
        var cfg = await settings.GetAsync(ct);
        var managerKind = await IsManagerRequestAsync(id, ct); // um admin chega e não pede reautenticação (salvo ManagerNeedsReauth)
        if (!managerKind && (s.ReauthAt is not { } reauth || Now - reauth > TimeSpan.FromMinutes(cfg.ReauthMinutes)))
        {
            return Fail(MfaErrors.ReauthRequired);
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var row = await LockAsync(conn, tx, id, ct);
        if (row is null)
        {
            return Fail(RequestErrors.NotFound);
        }

        if (row.Status != RequestStatus.Pending)
        {
            return Fail(RequestErrors.NotPending);
        }

        var now = Now;
        if (row.ExpiresAt <= now)
        {
            await CloseAsync(conn, tx, row.Id, RequestStatus.Expired, null, now, StaffAudit.System(), "staff.request_expired", ct);
            await tx.CommitAsync(ct);
            return Fail(RequestErrors.Expired);
        }

        if (row.RequestedBy == s.StaffId)
        {
            return Fail(RequestErrors.CannotDecideOwn);
        }

        var action = ActionFor(row.Kind);
        var target = row.TargetStaffId is { } staffId ? await LoadTargetAsync(conn, tx, TargetTypes.Staff, staffId, ct)
            : row.TargetClubId is { } clubId ? await LoadTargetAsync(conn, tx, TargetTypes.Club, clubId, ct)
            : row.TargetTournamentId is { } tournamentId ? await LoadTargetAsync(conn, tx, TargetTypes.Tournament, tournamentId, ct)
            : row.TargetVenueId is { } venueId ? await LoadTargetAsync(conn, tx, TargetTypes.Venue, venueId, ct)
            : action?.TargetType == TargetTypes.Platform ? StaffTarget.PlatformTarget
            : null;
        var requesterActive = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            $"SELECT EXISTS (SELECT 1 FROM staff_users WHERE id = @Id AND role = '{(action?.ManagerRequest == true ? "manager" : "admin")}' AND status = 'active')",
            new { Id = row.RequestedBy }, transaction: tx, cancellationToken: ct));

        string? failure = null;
        if (action is null || target is null)
        {
            failure = "unknown_action";
        }
        else if (!requesterActive)
        {
            failure = "requester_inactive";
        }
        else
        {
            failure = action.Validate(row.RequestedBy, target)?.Code;
        }

        var hooks = new ActionHooks();
        if (failure is null)
        {
            failure = (await action!.ExecuteAsync(conn, tx, row, target!, actor, audit, now, hooks, ct))?.Code;
        }

        if (failure is not null)
        {
            // Sem efeito: o pedido fecha-se (cancelado, com o motivo) e fica registado. Nada foi alterado pela ação.
            await CloseAsync(conn, tx, row.Id, RequestStatus.Cancelled, failure, now, StaffAudit.System(), "staff.request_invalidated", ct);
            await tx.CommitAsync(ct);
            return Fail(RequestErrors.NoLongerValid);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_requests SET status = 'executed', decided_by = @By, executed_at = @Now, closed_at = @Now WHERE id = @Id",
            new { By = s.StaffId, Now = now, Id = row.Id }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, actor,
            new AuditEntry("staff.request_approved", "staff_request", row.Id.ToString(),
                After: new { kind = row.Kind, targetId = target!.Id }, ClubId: target.ClubId), ct);
        await tx.CommitAsync(ct);

        // Efeitos de fora da base de dados (ex.: emails) só depois de a transação estar gravada; se falharem, fica no log.
        foreach (var after in hooks.AfterCommit)
        {
            try
            {
                await after(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Falhou um passo depois de aprovar o pedido {RequestId}.", row.Id);
            }
        }

        var approved = (await FindAsync(id, ct))!;
        if (action!.ManagerRequest)
        {
            await NotifyRequesterAsync(action, approved, approved: true, ct);
        }

        return Outcome<StaffRequestDto>.Ok(StaffRequestDto.From(approved));
    }

    public async Task<Outcome<StaffRequestDto>> RejectAsync(
        StaffSessionContext s, StaffActor actor, Guid id, string? note, CancellationToken ct)
    {
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note is { Length: > 1000 })
        {
            return Fail(ApiError.Validation(new Dictionary<string, string[]> { ["note"] = ["A nota pode ter até 1000 caracteres."] }));
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var row = await LockAsync(conn, tx, id, ct);
        if (row is null)
        {
            return Fail(RequestErrors.NotFound);
        }

        if (row.Status != RequestStatus.Pending)
        {
            return Fail(RequestErrors.NotPending);
        }

        var now = Now;
        if (row.ExpiresAt <= now)
        {
            await CloseAsync(conn, tx, row.Id, RequestStatus.Expired, null, now, StaffAudit.System(), "staff.request_expired", ct);
            await tx.CommitAsync(ct);
            return Fail(RequestErrors.Expired);
        }

        if (row.RequestedBy == s.StaffId)
        {
            return Fail(RequestErrors.CannotDecideOwn);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_requests SET status = 'rejected', decided_by = @By, decision_note = @Note, closed_at = @Now WHERE id = @Id",
            new { By = s.StaffId, Note = note, Now = now, Id = row.Id }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, actor,
            new AuditEntry("staff.request_rejected", "staff_request", row.Id.ToString(),
                After: new { kind = row.Kind, targetId = row.TargetStaffId ?? row.TargetClubId ?? row.TargetTournamentId ?? row.TargetVenueId }, Reason: note), ct);
        await tx.CommitAsync(ct);

        var rejected = (await FindAsync(id, ct))!;
        if (ActionFor(row.Kind) is { ManagerRequest: true } managerAction)
        {
            await NotifyRequesterAsync(managerAction, rejected, approved: false, ct);
        }

        return Outcome<StaffRequestDto>.Ok(StaffRequestDto.From(rejected));
    }

    public async Task<Outcome<StaffRequestDto>> CancelAsync(StaffSessionContext s, StaffActor actor, Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var row = await LockAsync(conn, tx, id, ct);
        if (row is null)
        {
            return Fail(RequestErrors.NotFound);
        }

        if (row.Status != RequestStatus.Pending)
        {
            return Fail(RequestErrors.NotPending);
        }

        if (row.RequestedBy != s.StaffId)
        {
            return Fail(RequestErrors.OnlyRequesterCancels);
        }

        await CloseAsync(conn, tx, row.Id, RequestStatus.Cancelled, null, Now, actor, "staff.request_cancelled", ct);
        await tx.CommitAsync(ct);

        return Outcome<StaffRequestDto>.Ok(StaffRequestDto.From((await FindAsync(id, ct))!));
    }

    // ---------- Expiração e apoio ----------

    /// <summary>Fecha como «expirado» os pedidos por decidir cujo prazo passou (e regista-o na auditoria, autor «system»).</summary>
    public async Task ExpireDueAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var ids = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "UPDATE staff_requests SET status = 'expired', closed_at = @Now WHERE status = 'pending' AND expires_at <= @Now RETURNING id",
            new { Now }, transaction: tx, cancellationToken: ct))).ToList();
        foreach (var id in ids)
        {
            await audit.AppendAsync(conn, tx, StaffAudit.System(),
                new AuditEntry("staff.request_expired", "staff_request", id.ToString()), ct);
        }

        await tx.CommitAsync(ct);
    }

    private async Task CloseAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, string status, string? failure, DateTime now,
        StaffActor actor, string auditAction, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_requests SET status = @Status, closed_at = @Now, failure_code = @Failure WHERE id = @Id",
            new { Status = status, Now = now, Failure = failure, Id = id }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, actor,
            new AuditEntry(auditAction, "staff_request", id.ToString(), After: failure is null ? null : new { failure }), ct);
    }

    private static async Task<StaffRequestRow?> LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<StaffRequestRow>(new CommandDefinition(
            """
            SELECT id, kind, status, requested_by, target_staff_id, target_club_id, target_tournament_id, target_venue_id, reason,
                   payload::text AS payload, created_at, expires_at,
                   decided_by, decision_note, executed_at, closed_at, failure_code
            FROM staff_requests WHERE id = @Id FOR UPDATE
            """,
            new { Id = id }, transaction: tx, cancellationToken: ct));

    /// <summary>
    /// Carrega (e bloqueia, para as ações que mudam o alvo) a conta, o clube ou o torneio sobre o qual o pedido atua.
    /// Clube e torneio usam o mesmo formato de <see cref="StaffTarget"/>: Role = «club» / «tournament»; Status do torneio =
    /// o do torneio ou «suspended».
    /// </summary>
    private static async Task<StaffTarget?> LoadTargetAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string type, Guid id, CancellationToken ct)
    {
        var sql = type switch
        {
            TargetTypes.Club =>
                "SELECT id, 'club' AS role, status, id AS club_id, name AS display_name, '' AS email FROM clubs WHERE id = @Id",
            TargetTypes.Tournament =>
                """
                SELECT id, 'tournament' AS role, CASE WHEN suspended_at IS NOT NULL THEN 'suspended' ELSE status END AS status,
                       club_id, name AS display_name, '' AS email, (first_payment_at IS NOT NULL) AS has_payments,
                       EXISTS (SELECT 1 FROM clubs c WHERE c.id = tournaments.club_id AND c.status = 'suspended') AS club_suspended,
                       (awaiting_decision_at IS NOT NULL) AS awaiting_decision
                FROM tournaments WHERE id = @Id
                """,
            TargetTypes.Venue =>
                """
                SELECT id, 'venue' AS role,
                       CASE WHEN archived_at IS NULL THEN 'active' WHEN archived_by_role = 'admin' THEN 'archived_by_admin' ELSE 'archived' END AS status,
                       club_id, name AS display_name, '' AS email
                FROM venues WHERE id = @Id FOR UPDATE
                """,
            _ => "SELECT id, role, status, club_id, display_name, email FROM staff_users WHERE id = @Id"
        };
        return await conn.QuerySingleOrDefaultAsync<StaffTarget>(new CommandDefinition(sql, new { Id = id }, transaction: tx, cancellationToken: ct));
    }

    private async Task<StaffRequestRow?> FindAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<StaffRequestRow>(new CommandDefinition(
            SelectRow + "\nWHERE r.id = @Id", new { Id = id }, cancellationToken: ct));
    }

    private async Task<bool> IsManagerRequestAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var kind = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT kind FROM staff_requests WHERE id = @Id", new { Id = id }, cancellationToken: ct));
        return kind is not null && ActionFor(kind) is { ManagerRequest: true, ManagerNeedsReauth: false };
    }

    /// <summary>Avisa por email quem abriu o pedido (o gestor) de que foi aceite ou rejeitado. Se falhar, fica no log.</summary>
    private async Task NotifyRequesterAsync(IStaffRequestAction action, StaffRequestRow row, bool approved, CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var to = await conn.QuerySingleOrDefaultAsync<AdminContact>(new CommandDefinition(
                "SELECT email, display_name FROM staff_users WHERE id = @Id", new { Id = row.RequestedBy }, cancellationToken: ct));
            if (to is null)
            {
                return;
            }

            var (subject, body) = EmailTemplates.StaffRequestDecided(
                to.DisplayName, action.DescribeForRequester(row.TargetName ?? "o local"), approved, row.DecisionNote);
            await email.SendAsync(to.Email, subject, body, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Não foi possível avisar o gestor da decisão do pedido {RequestId}.", row.Id);
        }
    }

    private sealed class AdminContact
    {
        public string Email { get; set; } = "";
        public string DisplayName { get; set; } = "";
    }

    /// <summary>Avisa por email os OUTROS admins ativos. Se o email falhar, o pedido existe na mesma (fica no log).</summary>
    private async Task NotifyOtherAdminsAsync(IStaffRequestAction action, StaffRequestRow row, int hours, CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            var admins = (await conn.QueryAsync<AdminContact>(new CommandDefinition(
                "SELECT email, display_name FROM staff_users WHERE role = 'admin' AND status = 'active' AND id <> @Id",
                new { Id = row.RequestedBy }, cancellationToken: ct))).ToList();

            foreach (var a in admins)
            {
                var (subject, body) = EmailTemplates.StaffRequestOpened(
                    a.DisplayName, row.RequestedByName, action.Describe(row.TargetName ?? "uma conta"), row.Reason, hours);
                try
                {
                    await email.SendAsync(a.Email, subject, body, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Não foi possível avisar um admin por email do pedido {RequestId}.", row.Id);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Não foi possível avisar os admins do pedido {RequestId}.", row.Id);
        }
    }
}
