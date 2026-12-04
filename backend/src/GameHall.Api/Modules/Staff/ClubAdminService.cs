using GameHall.Api.Modules.Geo;
using Dapper;
using GameHall.Api.Common;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Clubes vistos pelo admin (fase 12b): criar o clube e convidar o gestor num só passo, listar, reenviar o convite.
/// Convites válidos 72 h. Tudo na mesma transação que a auditoria; o email só sai depois de gravado.
/// </summary>
public sealed class ClubAdminService(NpgsqlDataSource db, StaffAudit audit, StaffInvitationMailer mailer, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static Outcome<T> Fail<T>(ApiError e) => Outcome<T>.Fail(e);

    private const string ListSql =
        """
        SELECT c.id, c.name, c.status, c.contact_email, c.district, c.municipality, c.parish, c.created_at,
               m.id AS manager_id, m.display_name AS manager_name, m.email AS manager_email,
               i.email AS invite_email, i.expires_at AS invite_expires_at, (i.for_staff_id IS NOT NULL) AS invite_for_transfer
        FROM clubs c
        LEFT JOIN staff_users m ON m.club_id = c.id AND m.role = 'manager' AND m.status = 'active'
        LEFT JOIN LATERAL (
            SELECT email, expires_at, for_staff_id FROM staff_invitations
            WHERE club_id = c.id AND role = 'manager' AND status = 'pending'
            ORDER BY created_at DESC LIMIT 1) i ON TRUE
        """;

    private ClubSummaryDto ToDto(ClubListRow r) => new(
        r.Id, r.Name, r.Status, r.ContactEmail, r.District, r.Municipality, r.Parish, r.CreatedAt,
        r.ManagerId is { } mid ? new ClubManagerDto(mid, r.ManagerName ?? "", r.ManagerEmail ?? "") : null,
        r.InviteEmail is { } ie && r.InviteExpiresAt is { } ex
            ? new ClubInvitationDto(ie, ex, ex <= Now, r.InviteForTransfer ?? false)
            : null);

    public async Task<IReadOnlyList<ClubSummaryDto>> ListAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<ClubListRow>(new CommandDefinition(ListSql + "\nORDER BY lower(c.name), c.id", cancellationToken: ct));
        return rows.Select(ToDto).ToList();
    }

    private async Task<ClubSummaryDto> GetAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleAsync<ClubListRow>(new CommandDefinition(ListSql + "\nWHERE c.id = @Id", new { Id = id }, cancellationToken: ct));
        return ToDto(row);
    }

    // ---------- Criar clube + convidar o gestor ----------

    public async Task<Outcome<CreatedClubDto>> CreateAsync(StaffSessionContext s, StaffActor actor, CreateClubRequest req, CancellationToken ct)
    {
        var fields = new Dictionary<string, string[]>();
        var name = req.Name?.Trim() ?? "";
        if (name.Length is < 2 or > 120)
        {
            fields["name"] = ["O nome do clube tem de ter entre 2 e 120 caracteres."];
        }

        var contact = req.ContactEmail?.Trim().ToLowerInvariant() ?? "";
        if (!StaffEmail.IsValid(contact))
        {
            fields["contactEmail"] = ["Indica um email de contacto válido."];
        }

        var managerEmail = req.ManagerEmail?.Trim().ToLowerInvariant() ?? "";
        if (!StaffEmail.IsValid(managerEmail))
        {
            fields["managerEmail"] = ["Indica o email do gestor a convidar."];
        }

        string Place(string? value, string key, string label)
        {
            var v = value?.Trim() ?? "";
            if (v.Length is 0 or > 100)
            {
                fields[key] = [$"Indica {label} (até 100 caracteres)."];
            }

            return v;
        }

        var district = Place(req.District, "district", "o distrito");
        var municipality = Place(req.Municipality, "municipality", "o concelho");
        var parish = Place(req.Parish, "parish", "a freguesia");
        if (!fields.ContainsKey("district") && PortugalGeo.Districts.FirstOrDefault(d => string.Equals(d.Name, district, StringComparison.OrdinalIgnoreCase)) is { } known)
        {
            district = known.Name;
            if (!fields.ContainsKey("municipality"))
            {
                var m = known.Municipalities.FirstOrDefault(x => string.Equals(x, municipality, StringComparison.OrdinalIgnoreCase));
                if (m is null)
                {
                    fields["municipality"] = ["Escolhe um concelho deste distrito."];
                }
                else
                {
                    municipality = m;
                    if (!fields.ContainsKey("parish") && PortugalParishes.Default.For(district, municipality).Count > 0)
                    {
                        var p = PortugalParishes.Default.Canonical(district, municipality, parish);
                        if (p is null)
                        {
                            fields["parish"] = ["Escolhe uma freguesia deste concelho."];
                        }
                        else
                        {
                            parish = p;
                        }
                    }
                }
            }
        }
        else if (!fields.ContainsKey("district"))
        {
            fields["district"] = ["Escolhe um distrito da lista."];
        }
        if (fields.Count > 0)
        {
            return Fail<CreatedClubDto>(ApiError.Validation(fields));
        }

        var now = Now;
        var clubId = Guid.NewGuid();
        var (token, hash) = StaffInvitationMailer.NewToken();

        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            try
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO clubs (id, name, contact_email, district, municipality, parish, created_at, updated_at)
                    VALUES (@Id, @Name, @Contact, @District, @Municipality, @Parish, @Now, @Now)
                    """,
                    new { Id = clubId, Name = name, Contact = contact, District = district, Municipality = municipality, Parish = parish, Now = now },
                    transaction: tx, cancellationToken: ct));
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Fail<CreatedClubDto>(ClubErrors.NameTaken);
            }

            var notFree = await StaffInvitationSql.CheckEmailFreeAsync(conn, tx, managerEmail, now, ct);
            if (notFree is not null)
            {
                return Fail<CreatedClubDto>(notFree);
            }

            var invitationId = await StaffInvitationSql.InsertManagerInvitationAsync(conn, tx, managerEmail, clubId, s.StaffId, null, hash, now, ct);

            await audit.AppendAsync(conn, tx, actor,
                new AuditEntry("club.created", "club", clubId.ToString(),
                    After: new { name, contactEmail = contact, district, municipality, parish }, ClubId: clubId), ct);
            await audit.AppendAsync(conn, tx, actor,
                new AuditEntry("staff.invited", "staff_invitation", invitationId.ToString(),
                    After: new { email = managerEmail, role = "manager", expiresAt = now + StaffInvitationMailer.Validity }, ClubId: clubId), ct);
            await tx.CommitAsync(ct);
        }

        var sent = await mailer.SendManagerInvitationAsync(managerEmail, name, token, transfer: false, ct);
        return Outcome<CreatedClubDto>.Ok(new CreatedClubDto(await GetAsync(clubId, ct), sent));
    }

    // ---------- Reenviar o convite ----------

    private sealed class PendingRow
    {
        public Guid Id { get; set; }
        public string Email { get; set; } = "";
        public Guid? ForStaffId { get; set; }
    }

    private sealed class ManagerRow
    {
        public Guid Id { get; set; }
        public string Email { get; set; } = "";
        public string PasswordHash { get; set; } = "";
    }

    public async Task<Outcome<ResentInvitationDto>> ResendAsync(
        StaffSessionContext s, StaffActor actor, Guid clubId, string? requestedEmail, CancellationToken ct)
    {
        var newEmail = string.IsNullOrWhiteSpace(requestedEmail) ? null : requestedEmail.Trim().ToLowerInvariant();
        if (newEmail is not null && !StaffEmail.IsValid(newEmail))
        {
            return Fail<ResentInvitationDto>(ApiError.Validation(new Dictionary<string, string[]> { ["managerEmail"] = ["Email inválido."] }));
        }

        var now = Now;
        var (token, hash) = StaffInvitationMailer.NewToken();
        string clubName;
        string sendTo;
        bool transfer;
        Guid invitationId;

        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var name = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT name FROM clubs WHERE id = @Id FOR UPDATE", new { Id = clubId }, transaction: tx, cancellationToken: ct));
            if (name is null)
            {
                return Fail<ResentInvitationDto>(ClubErrors.NotFound);
            }

            clubName = name;
            var pending = await conn.QuerySingleOrDefaultAsync<PendingRow>(new CommandDefinition(
                """
                SELECT id, email, for_staff_id FROM staff_invitations
                WHERE club_id = @Id AND role = 'manager' AND status = 'pending' ORDER BY created_at DESC LIMIT 1
                """,
                new { Id = clubId }, transaction: tx, cancellationToken: ct));
            var manager = await conn.QuerySingleOrDefaultAsync<ManagerRow>(new CommandDefinition(
                "SELECT id, email, password_hash FROM staff_users WHERE club_id = @Id AND role = 'manager' AND status = 'active'",
                new { Id = clubId }, transaction: tx, cancellationToken: ct));

            Guid? forStaff = null;
            if (pending is not null)
            {
                forStaff = pending.ForStaffId;
                sendTo = pending.Email;
                if (forStaff is null && newEmail is not null)
                {
                    sendTo = newEmail;   // convite normal: pode mudar o email (engano na escrita)
                }
                else if (forStaff is not null && newEmail is not null && newEmail != pending.Email)
                {
                    return Fail<ResentInvitationDto>(ApiError.Validation(new Dictionary<string, string[]>
                    {
                        ["managerEmail"] = ["Num convite de transferência não se muda o email: abre um novo pedido de transferência."]
                    }));
                }

                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE staff_invitations SET status = 'revoked', revoked_at = @Now WHERE id = @Id",
                    new { Id = pending.Id, Now = now }, transaction: tx, cancellationToken: ct));
            }
            else if (manager is not null)
            {
                if (manager.PasswordHash != ManagerTransferAction.LockedPasswordHash)
                {
                    return Fail<ResentInvitationDto>(ClubErrors.HasManager);
                }

                forStaff = manager.Id;    // transferência cujo convite expirou ou foi revogado
                sendTo = manager.Email;
            }
            else
            {
                if (newEmail is null)
                {
                    return Fail<ResentInvitationDto>(ClubErrors.NothingToResend);
                }

                sendTo = newEmail;
            }

            if (forStaff is null)
            {
                var notFree = await StaffInvitationSql.CheckEmailFreeAsync(conn, tx, sendTo, now, ct);
                if (notFree is not null)
                {
                    return Fail<ResentInvitationDto>(notFree);
                }
            }

            transfer = forStaff is not null;
            invitationId = await StaffInvitationSql.InsertManagerInvitationAsync(conn, tx, sendTo, clubId, s.StaffId, forStaff, hash, now, ct);
            await audit.AppendAsync(conn, tx, actor,
                new AuditEntry("staff.invitation_resent", "staff_invitation", invitationId.ToString(),
                    After: new { email = sendTo, role = "manager", transfer, expiresAt = now + StaffInvitationMailer.Validity }, ClubId: clubId), ct);
            await tx.CommitAsync(ct);
        }

        var sent = await mailer.SendManagerInvitationAsync(sendTo, clubName, token, transfer, ct);
        var club = await GetAsync(clubId, ct);
        return Outcome<ResentInvitationDto>.Ok(new ResentInvitationDto(
            club.Invitation ?? new ClubInvitationDto(sendTo, now + StaffInvitationMailer.Validity, false, transfer), sent));
    }
}
