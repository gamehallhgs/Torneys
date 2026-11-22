using Dapper;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>SQL do staff: convites, contas e sessões. Nunca recebe tokens ou palavras-passe em claro (só hashes).</summary>
public sealed class StaffStore(NpgsqlDataSource db)
{
    // ---------- Convites ----------

    public async Task<StaffInvitationRow?> FindInvitationAsync(string tokenHash, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<StaffInvitationRow>(new CommandDefinition(
            """
            SELECT i.id, i.email, i.role, i.club_id, c.name AS club_name, i.status, i.expires_at
            FROM staff_invitations i
            LEFT JOIN clubs c ON c.id = i.club_id
            WHERE i.token_hash = @Hash
            """,
            new { Hash = tokenHash }, cancellationToken: ct));
    }

    /// <summary>
    /// Aceita o convite: cria a conta e marca o convite como usado, na mesma transação (uso único).
    /// O convite fica bloqueado (FOR UPDATE) para dois pedidos em simultâneo não criarem duas contas.
    /// </summary>
    public async Task<AcceptInvitationResult> AcceptInvitationAsync(
        string tokenHash, string displayName, string passwordHash, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var invitation = await conn.QuerySingleOrDefaultAsync<StaffInvitationRow>(new CommandDefinition(
            "SELECT id, email, role, club_id, status, expires_at, for_staff_id FROM staff_invitations WHERE token_hash = @Hash FOR UPDATE",
            new { Hash = tokenHash }, transaction: tx, cancellationToken: ct));

        if (invitation is null || invitation.Status != "pending" || invitation.ExpiresAt <= now)
        {
            return AcceptInvitationResult.InvalidInvitation;
        }

        var staffId = invitation.ForStaffId ?? Guid.NewGuid();
        if (invitation.ForStaffId is { } transferred)
        {
            // Transferência: a conta já existe (mesma linha, mesmo historial). Só entra quem tem o convite, e só se a conta
            // ainda estiver à espera dele (palavra-passe inutilizada pela transferência).
            var updated = await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE staff_users SET display_name = @DisplayName, password_hash = @PasswordHash, updated_at = @Now
                WHERE id = @Id AND email = @Email AND status = 'active' AND password_hash = @Locked
                """,
                new { Id = transferred, invitation.Email, DisplayName = displayName, PasswordHash = passwordHash, Now = now, Locked = ManagerTransferAction.LockedPasswordHash },
                transaction: tx, cancellationToken: ct));
            if (updated == 0)
            {
                await tx.RollbackAsync(ct);
                return AcceptInvitationResult.InvalidInvitation;
            }
        }
        else
        {
            try
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash, created_at, updated_at)
                    VALUES (@Id, @Role, @ClubId, @Email, @DisplayName, @PasswordHash, @Now, @Now)
                    """,
                    new
                    {
                        Id = staffId,
                        invitation.Role,
                        invitation.ClubId,
                        invitation.Email,
                        DisplayName = displayName,
                        PasswordHash = passwordHash,
                        Now = now
                    },
                    transaction: tx, cancellationToken: ct));
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                // A transação já está abortada; o convite continua pendente (nada foi gravado).
                await tx.RollbackAsync(ct);
                return ex.ConstraintName == "ux_staff_one_active_manager"
                    ? AcceptInvitationResult.ManagerExists
                    : AcceptInvitationResult.EmailInUse;
            }
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_invitations SET status = 'accepted', accepted_at = @Now, accepted_staff_id = @StaffId WHERE id = @Id",
            new { Now = now, StaffId = staffId, invitation.Id }, transaction: tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return AcceptInvitationResult.Ok;
    }

    // ---------- Contas ----------

    public async Task<StaffUserRow?> FindStaffByEmailAsync(string email, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<StaffUserRow>(new CommandDefinition(
            """
            SELECT u.id, u.role, u.club_id, c.name AS club_name, c.status AS club_status, u.email, u.display_name,
                   u.password_hash, u.status, u.failed_login_count, u.locked_until
            FROM staff_users u
            LEFT JOIN clubs c ON c.id = u.club_id
            WHERE u.email = @Email
            """,
            new { Email = email }, cancellationToken: ct));
    }

    public async Task SetLoginFailuresAsync(Guid staffId, int failures, DateTime? lockedUntil, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_users SET failed_login_count = @Failures, locked_until = @LockedUntil, updated_at = @Now WHERE id = @Id",
            new { Failures = failures, LockedUntil = lockedUntil, Now = now, Id = staffId }, cancellationToken: ct));
    }

    public async Task SetPasswordHashAsync(Guid staffId, string passwordHash, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_users SET password_hash = @Hash, updated_at = @Now WHERE id = @Id",
            new { Hash = passwordHash, Now = now, Id = staffId }, cancellationToken: ct));
    }

    // ---------- Clubes ----------

    public async Task<ClubRow?> FindClubAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ClubRow>(new CommandDefinition(
            "SELECT id, name, status FROM clubs WHERE id = @Id", new { Id = id }, cancellationToken: ct));
    }

    // ---------- Sessões ----------

    /// <summary>
    /// Cria uma sessão respeitando o limite de sessões em simultâneo. Tudo numa transação com a conta
    /// bloqueada (FOR UPDATE): dois logins em simultâneo da mesma conta nunca passam do limite.
    /// Primeiro marca como terminadas as sessões já expiradas; se ainda houver demasiadas, termina as
    /// menos recentes (motivo «replaced»). Devolve quantas sessões terminou por causa do limite.
    /// </summary>
    public async Task<int> CreateSessionAsync(
        StaffSessionRow row, int maxSessions, DateTime idleCutoff, DateTime absoluteCutoff, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await conn.ExecuteAsync(new CommandDefinition(
            "SELECT 1 FROM staff_users WHERE id = @Id FOR UPDATE",
            new { Id = row.StaffId }, transaction: tx, cancellationToken: ct));

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE staff_sessions SET ended_at = @Now, ended_reason = 'expired'
            WHERE staff_id = @Id AND ended_at IS NULL AND (created_at <= @AbsoluteCutoff OR last_seen_at <= @IdleCutoff)
            """,
            new { Now = row.CreatedAt, Id = row.StaffId, AbsoluteCutoff = absoluteCutoff, IdleCutoff = idleCutoff },
            transaction: tx, cancellationToken: ct));

        var open = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM staff_sessions WHERE staff_id = @Id AND ended_at IS NULL ORDER BY last_seen_at, created_at",
            new { Id = row.StaffId }, transaction: tx, cancellationToken: ct))).ToList();

        var toEnd = open.Take(Math.Max(0, open.Count - (maxSessions - 1))).ToArray();
        if (toEnd.Length > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE staff_sessions SET ended_at = @Now, ended_reason = 'replaced' WHERE id = ANY(@Ids)",
                new { Now = row.CreatedAt, Ids = toEnd }, transaction: tx, cancellationToken: ct));
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO staff_sessions (id, staff_id, token_hash, state, created_at, last_seen_at, ip_hash, user_agent)
            VALUES (@Id, @StaffId, @TokenHash, 'pending_mfa', @CreatedAt, @LastSeenAt, @IpHash, @UserAgent)
            """,
            row, transaction: tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return toEnd.Length;
    }

    public async Task<StaffSessionView?> FindSessionAsync(string tokenHash, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<StaffSessionView>(new CommandDefinition(
            """
            SELECT s.id AS session_id, s.staff_id, s.state, s.created_at, s.last_seen_at,
                   u.role, u.club_id, c.name AS club_name, c.status AS club_status,
                   u.status AS user_status, u.email, u.display_name, s.reauth_at
            FROM staff_sessions s
            JOIN staff_users u ON u.id = s.staff_id
            LEFT JOIN clubs c ON c.id = u.club_id
            WHERE s.token_hash = @Hash AND s.ended_at IS NULL
            """,
            new { Hash = tokenHash }, cancellationToken: ct));
    }

    public async Task TouchSessionAsync(Guid sessionId, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_sessions SET last_seen_at = @Now WHERE id = @Id AND ended_at IS NULL",
            new { Now = now, Id = sessionId }, cancellationToken: ct));
    }

    public async Task EndSessionAsync(Guid sessionId, string reason, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_sessions SET ended_at = @Now, ended_reason = @Reason WHERE id = @Id AND ended_at IS NULL",
            new { Now = now, Reason = reason, Id = sessionId }, cancellationToken: ct));
    }
}
