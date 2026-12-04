using Dapper;
using GameHall.Api.Common;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Recuperar um local arquivado PELO ADMINISTRADOR (fase 13a-4). Aberto pelo gestor do clube, decidido por UM admin
/// (sem reautenticação). Um local que o próprio gestor arquivou continua a ser recuperado por ele, sem pedido.
/// </summary>
public sealed class VenueRestoreAction : IStaffRequestAction
{
    public string Kind => RequestKinds.VenueRestore;

    public string TargetType => TargetTypes.Venue;

    public bool ManagerRequest => true;

    public string Describe(string targetName) => $"recuperar o local «{targetName}» (arquivado por um administrador)";

    public string DescribeForRequester(string targetName) => $"recuperar o local «{targetName}»";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status switch
        {
            "archived_by_admin" => null,
            "active" => RequestErrors.InvalidTarget("O local já está ativo."),
            _ => RequestErrors.InvalidTarget("Só se pede a recuperação de locais arquivados por um administrador."),
        };

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        // Verifica antes de escrever: uma violação do índice único deixaria a transação inutilizável (e o pedido sem fechar).
        var nameTaken = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            """
            SELECT EXISTS (
              SELECT 1 FROM venues o JOIN venues v ON v.id = @Id
              WHERE o.club_id = v.club_id AND lower(o.name) = lower(v.name) AND o.archived_at IS NULL AND o.id <> v.id)
            """,
            new { Id = target.Id }, transaction: tx, cancellationToken: ct));
        if (nameTaken)
        {
            return VenueErrors.NameTaken; // já existe outro local ativo com o mesmo nome
        }

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE venues SET archived_at = NULL, archived_by_role = NULL, archived_by = NULL, archive_reason = NULL, updated_at = @Now
            WHERE id = @Id
            """,
            new { Id = target.Id, Now = now }, transaction: tx, cancellationToken: ct));

        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("venue.restored", "venue", target.Id.ToString(),
                Before: new { Name = target.DisplayName },
                After: new { via = "request", requestId = request.Id, requestedBy = request.RequestedBy },
                Reason: request.Reason, ClubId: target.ClubId), ct);
        return null;
    }
}
