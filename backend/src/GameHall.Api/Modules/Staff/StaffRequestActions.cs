using System.Text.Json;
using Dapper;
using GameHall.Api.Common;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Uma ação que só se executa depois de dois admins a aprovarem. Cada tipo de pedido é uma destas classes: o motor
/// (<see cref="StaffRequestService"/>) trata de pedir, aprovar, expirar e auditar; a ação só diz o que valida e o que faz.
/// Tudo corre na transação da aprovação: ou a ação e o registo na auditoria acontecem, ou não acontece nada.
/// </summary>
public interface IStaffRequestAction
{
    string Kind { get; }

    /// <summary>Sobre o quê atua: uma conta de staff (por defeito), um clube ou um torneio.</summary>
    string TargetType => TargetTypes.Staff;

    /// <summary>
    /// Pedido aberto por um GESTOR e decidido por UM admin, sem reautenticação (ex.: recuperar um local arquivado pelo admin).
    /// Por defeito não: os pedidos são de um admin e precisam de outro, com reautenticação.
    /// </summary>
    bool ManagerRequest => false;

    /// <summary>
    /// Só para pedidos de gestor: o admin que decide tem de se reautenticar (ex.: cancelar com reembolsos). O motor só tem
    /// aprovação de UM admin; a reautenticação é o reforço que corresponde ao «dois admins» pedido (ver 13d-1).
    /// </summary>
    bool ManagerNeedsReauth => false;

    /// <summary>Frase para o email ao gestor quando o pedido é decidido, ex.: «recuperar o local Pavilhão».</summary>
    string DescribeForRequester(string targetName) => Describe(targetName);

    /// <summary>Frase para o email aos outros admins, ex.: «repor o MFA de Ana».</summary>
    string Describe(string targetName);

    /// <summary>Valida o pedido (quando é aberto e outra vez quando é aprovado). Null = pode seguir.</summary>
    ApiError? Validate(Guid requesterId, StaffTarget target);

    /// <summary>Executa a ação. Devolve um erro (sem ter alterado nada) se já não puder executar; null = feito.</summary>
    Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct);

    /// <summary>Lê e valida os dados extra do pedido (ex.: um email). Devolve o JSON a guardar em <c>payload</c> (null = nada).</summary>
    string? BuildPayload(CreateStaffRequest req, Dictionary<string, string[]> fields) => null;

    /// <summary>Verificações à base de dados ao abrir o pedido, para dar o erro logo (ex.: email já usado). Null = pode seguir.</summary>
    Task<ApiError?> PreCheckAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? payload, StaffTarget target, CancellationToken ct) =>
        Task.FromResult<ApiError?>(null);
}

/// <summary>Passos que só correm depois de a transação da aprovação estar gravada (enviar emails, por exemplo).</summary>
public sealed class ActionHooks
{
    public List<Func<CancellationToken, Task>> AfterCommit { get; } = [];
}

/// <summary>Repor o MFA de uma conta (perdeu a app e os códigos): equivale a <c>make staff-reset-mfa</c>, mas com dois admins.</summary>
public sealed class MfaResetAction : IStaffRequestAction
{
    public string Kind => RequestKinds.MfaReset;

    public string Describe(string targetName) => $"repor o MFA de {targetName}";

    public ApiError? Validate(Guid requesterId, StaffTarget target)
    {
        if (target.Id == requesterId)
        {
            return RequestErrors.InvalidTarget("Não podes pedir a reposição do teu próprio MFA: tem de ser outro administrador a pedir.");
        }

        return target.Status == "active" ? null : RequestErrors.InvalidTarget("A conta está desativada.");
    }

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var arg = new { Id = target.Id, Now = now };
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM staff_mfa_methods WHERE staff_id = @Id", arg, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM staff_recovery_codes WHERE staff_id = @Id", arg, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_sessions SET ended_at = @Now, ended_reason = 'revoked' WHERE staff_id = @Id AND ended_at IS NULL",
            arg, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_users SET failed_login_count = 0, locked_until = NULL, updated_at = @Now WHERE id = @Id",
            arg, transaction: tx, cancellationToken: ct));

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("staff.mfa_reset", "staff_user", target.Id.ToString(),
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy },
                Reason: request.Reason, ClubId: target.ClubId), ct);
        return null;
    }
}

/// <summary>Desativar a conta de um administrador (inclui o admin que sai). Nunca deixa a plataforma sem administradores.</summary>
public sealed class AdminDisableAction : IStaffRequestAction
{
    public string Kind => RequestKinds.AdminDisable;

    public string Describe(string targetName) => $"desativar a conta de administrador de {targetName}";

    public ApiError? Validate(Guid requesterId, StaffTarget target)
    {
        if (target.Role != "admin")
        {
            return RequestErrors.InvalidTarget("Só se pode usar este pedido em contas de administrador.");
        }

        return target.Status == "active" ? null : RequestErrors.InvalidTarget("A conta já está desativada.");
    }

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        // Bloqueia todos os admins ativos (por ordem de id): duas desativações em simultâneo não deixam a plataforma sem admins.
        var admins = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM staff_users WHERE role = 'admin' AND status = 'active' ORDER BY id FOR UPDATE",
            transaction: tx, cancellationToken: ct))).ToList();
        if (admins.Count < 2 || !admins.Contains(target.Id))
        {
            return RequestErrors.NotEnoughAdmins;
        }

        var arg = new { Id = target.Id, Now = now };
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_users SET status = 'disabled', disabled_at = @Now, updated_at = @Now WHERE id = @Id",
            arg, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_sessions SET ended_at = @Now, ended_reason = 'revoked' WHERE staff_id = @Id AND ended_at IS NULL",
            arg, transaction: tx, cancellationToken: ct));

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("staff.disabled", "staff_user", target.Id.ToString(),
                Before: new { status = "active" },
                After: new { status = "disabled", via = "request", requestId = request.Id, requestedBy = request.RequestedBy },
                Reason: request.Reason, ClubId: target.ClubId), ct);
        return null;
    }
}

/// <summary>
/// Transferir a conta do gestor de um clube para outra pessoa (sai, adoece...). A conta continua a ser a MESMA linha
/// (o historial e a auditoria mantêm-se): muda o email, a palavra-passe fica inutilizada, o MFA é apagado, as sessões
/// terminam e o novo titular recebe um convite (72 h) para escolher nome e palavra-passe.
/// </summary>
public sealed class ManagerTransferAction(StaffInvitationMailer mailer) : IStaffRequestAction
{
    /// <summary>Palavra-passe «inutilizada»: não é um hash válido, por isso ninguém consegue entrar até aceitar o convite.</summary>
    public const string LockedPasswordHash = "!";

    public string Kind => RequestKinds.ManagerTransfer;

    public string Describe(string targetName) => $"transferir a conta de gestor de {targetName} para outra pessoa";

    public string? BuildPayload(CreateStaffRequest req, Dictionary<string, string[]> fields)
    {
        var newEmail = req.NewEmail?.Trim().ToLowerInvariant() ?? "";
        if (!StaffEmail.IsValid(newEmail))
        {
            fields["newEmail"] = ["Indica o email do novo titular da conta."];
            return null;
        }

        return JsonSerializer.Serialize(new { newEmail });
    }

    private static string? NewEmailOf(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.TryGetProperty("newEmail", out var e) ? e.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public ApiError? Validate(Guid requesterId, StaffTarget target)
    {
        if (target.Role != "manager")
        {
            return RequestErrors.InvalidTarget("Só se pode transferir a conta de um gestor.");
        }

        return target.Status == "active" ? null : RequestErrors.InvalidTarget("A conta do gestor está desativada.");
    }

    public async Task<ApiError?> PreCheckAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? payload, StaffTarget target, CancellationToken ct)
    {
        var newEmail = payload is null ? null : NewEmailOf(payload);
        if (newEmail is null)
        {
            return RequestErrors.InvalidTarget("Falta o email do novo titular.");
        }

        if (newEmail == target.Email)
        {
            return RequestErrors.InvalidTarget("O novo email é igual ao atual.");
        }

        return await StaffInvitationSql.CheckEmailFreeAsync(conn, tx, newEmail, DateTime.UtcNow, ct);
    }

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var newEmail = NewEmailOf(request.Payload);
        if (newEmail is null || target.ClubId is not { } clubId)
        {
            return RequestErrors.InvalidTarget("O pedido está incompleto.");
        }

        var notFree = await StaffInvitationSql.CheckEmailFreeAsync(conn, tx, newEmail, now, ct);
        if (notFree is not null)
        {
            return notFree;
        }

        var arg = new { Id = target.Id, Now = now, Email = newEmail, Locked = LockedPasswordHash };
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE staff_users
            SET email = @Email, display_name = 'Novo titular (convite por aceitar)', password_hash = @Locked,
                failed_login_count = 0, locked_until = NULL, updated_at = @Now
            WHERE id = @Id
            """,
            arg, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM staff_mfa_methods WHERE staff_id = @Id", arg, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM staff_recovery_codes WHERE staff_id = @Id", arg, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_sessions SET ended_at = @Now, ended_reason = 'revoked' WHERE staff_id = @Id AND ended_at IS NULL",
            arg, transaction: tx, cancellationToken: ct));

        var (token, hash) = StaffInvitationMailer.NewToken();
        var invitationId = await StaffInvitationSql.InsertManagerInvitationAsync(conn, tx, newEmail, clubId, approver.StaffId ?? request.RequestedBy, target.Id, hash, now, ct);
        var clubName = await conn.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT name FROM clubs WHERE id = @Id", new { Id = clubId }, transaction: tx, cancellationToken: ct)) ?? "";

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("staff.manager_transferred", "staff_user", target.Id.ToString(),
                Before: new { email = target.Email },
                After: new { email = newEmail, invitationId, via = "request", requestId = request.Id, requestedBy = request.RequestedBy },
                Reason: request.Reason, ClubId: clubId), ct);

        hooks.AfterCommit.Add(async c => await mailer.SendManagerInvitationAsync(newEmail, clubName, token, transfer: true, c));
        return null;
    }
}
