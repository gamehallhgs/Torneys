using Dapper;
using Npgsql;

namespace GameHall.Api.Modules.Notifications;

/// <summary>Textos dos avisos de suspensão e retoma de um torneio (funções puras, testáveis).</summary>
public static class SuspensionTexts
{
    public const string SuspendedTitle = "Torneio suspenso";
    public const string ResumedTitle = "Torneio retomado";
    public const string CancelledTitle = "Torneio cancelado";

    public static string Cancelled(string tournamentName, string reason) =>
        $"O torneio «{tournamentName}» foi cancelado pela organização. Motivo: {reason.Trim()}. " +
        "Se a tua equipa já tinha pago, o reembolso fica registado e a GameHall trata dele.";

    public static string Suspended(string tournamentName, string reason) =>
        $"O torneio «{tournamentName}» foi suspenso pela organização. Motivo: {reason.Trim()}. " +
        "Se tinhas uma reserva por pagar, foi cancelada e não foi cobrado nada. Avisamos-te quando houver novidades.";

    public static string Resumed(string tournamentName, DateTime? newRegistrationDeadline) =>
        newRegistrationDeadline is { } d
            ? $"O torneio «{tournamentName}» foi retomado. As inscrições ficam abertas até {d.ToUniversalTime():dd/MM/yyyy} (hora UTC)."
            : $"O torneio «{tournamentName}» foi retomado.";
}

/// <summary>
/// Avisa os jogadores com equipa no torneio (as equipas de demonstração nunca avisam ninguém) quando ele é suspenso ou
/// retomado. Grava na central de notificações, na mesma transação da ação; o push e o email saem depois, pelo
/// <see cref="NotificationDispatcher"/>.
/// </summary>
public static class TournamentSuspensionNotices
{
    public static async Task NotifyMembersAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournamentId, string type, string title,
        Func<string, string> message, CancellationToken ct)
    {
        var name = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT name FROM tournaments WHERE id = @Id", new { Id = tournamentId }, transaction: tx, cancellationToken: ct));
        if (name is null)
        {
            return;
        }

        var users = (await conn.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT DISTINCT m.user_id FROM team_members m JOIN teams t ON t.id = m.team_id
            WHERE m.tournament_id = @Id AND NOT t.is_demo
            """,
            new { Id = tournamentId }, transaction: tx, cancellationToken: ct))).ToList();
        var data = new InfoEventData(tournamentId, name, null, title, message(name));
        foreach (var u in users)
        {
            await NotificationStore.InsertInfoAsync(conn, tx, u, type, data);
        }
    }
}
