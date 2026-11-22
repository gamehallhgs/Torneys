using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Validação simples de emails (a prova real é o convite chegar).</summary>
public static partial class StaffEmail
{
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex Shape();

    public static bool IsValid(string? email) => email is { Length: > 0 and <= 254 } && Shape().IsMatch(email);
}

/// <summary>Convites de staff: gera o token (só o hash vai para a base de dados) e envia o link por email.</summary>
public sealed class StaffInvitationMailer(IEmailSender email, IOptions<StaffOptions> options, ILogger<StaffInvitationMailer> log)
{
    /// <summary>Validade dos convites (decidido: 72 h).</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromHours(72);

    public static (string Token, string Hash) NewToken()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return (token, Hashing.Sha256Hex(token));
    }

    /// <summary>O painel é a primeira origem permitida (em desenvolvimento, http://localhost:5173).</summary>
    public string LinkFor(string token)
    {
        var baseUrl = options.Value.AllowedOrigins.FirstOrDefault()?.TrimEnd('/') ?? "https://gestao.gamehall.pt";
        return $"{baseUrl}/convite?token={Uri.EscapeDataString(token)}";
    }

    /// <summary>Devolve false se o email falhar (o convite existe na mesma; o admin pode reenviar).</summary>
    public async Task<bool> SendManagerInvitationAsync(string to, string clubName, string token, bool transfer, CancellationToken ct)
    {
        var hours = (int)Validity.TotalHours;
        var (subject, body) = transfer
            ? EmailTemplates.ManagerTransferInvitation(clubName, LinkFor(token), hours)
            : EmailTemplates.ManagerInvitation(clubName, LinkFor(token), hours);
        try
        {
            await email.SendAsync(to, subject, body, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Não foi possível enviar o convite do clube {Club}.", clubName);
            return false;
        }
    }
}

/// <summary>SQL partilhado dos convites (clube novo, reenvio e transferência).</summary>
public static class StaffInvitationSql
{
    /// <summary>
    /// O email tem de estar livre: sem conta (jogador ou staff) e sem convite por aceitar. Um convite pendente mas já
    /// expirado não conta: é revogado aqui, para não bloquear o email para sempre.
    /// </summary>
    public static async Task<ApiError?> CheckEmailFreeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string email, DateTime now, CancellationToken ct)
    {
        if (await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM email_registry WHERE email = @Email)", new { Email = email }, transaction: tx, cancellationToken: ct)))
        {
            return RequestErrors.EmailInUse;
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_invitations SET status = 'revoked', revoked_at = @Now WHERE email = @Email AND status = 'pending' AND expires_at <= @Now",
            new { Email = email, Now = now }, transaction: tx, cancellationToken: ct));

        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM staff_invitations WHERE email = @Email AND status = 'pending')",
            new { Email = email }, transaction: tx, cancellationToken: ct))
            ? RequestErrors.InvitationPending
            : null;
    }

    public static async Task<Guid> InsertManagerInvitationAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string email, Guid clubId, Guid invitedBy, Guid? forStaffId,
        string tokenHash, DateTime now, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO staff_invitations (id, token_hash, email, role, club_id, invited_by, for_staff_id, created_at, expires_at)
            VALUES (@Id, @TokenHash, @Email, 'manager', @ClubId, @InvitedBy, @ForStaffId, @Now, @ExpiresAt)
            """,
            new
            {
                Id = id, TokenHash = tokenHash, Email = email, ClubId = clubId, InvitedBy = invitedBy, ForStaffId = forStaffId,
                Now = now, ExpiresAt = now + StaffInvitationMailer.Validity
            },
            transaction: tx, cancellationToken: ct));
        return id;
    }
}
