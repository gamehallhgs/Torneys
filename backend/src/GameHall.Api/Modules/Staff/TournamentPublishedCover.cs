using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Images;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Capa de um torneio já publicado (14j). O gestor do clube troca ou remove a capa enquanto o torneio não estiver terminado,
/// cancelado nem suspenso; não se avisa ninguém (uma imagem não muda a participação). O admin só vê.
/// Mesmas regras da capa do rascunho: JPG, PNG ou WebP até 5 MB, redimensionada e sem metadados.
/// </summary>
public static class TournamentPublishedCoverEndpoints
{
    private sealed class CoverInfo
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public bool Suspended { get; set; }
        public Guid? CoverKey { get; set; }
    }

    private static readonly ApiError WrongStatus = new(StatusCodes.Status409Conflict, "cover_wrong_status",
        "Já não se pode mudar a capa de um torneio terminado ou cancelado.");

    private const string InfoSql =
        """
        SELECT id, name, status, (suspended_at IS NOT NULL) AS suspended, cover_key
        FROM tournaments
        WHERE id = @Id AND status <> 'draft' AND (@Club::uuid IS NULL OR club_id = @Club)
        """;

    private static ApiError? CheckEditable(CoverInfo t)
    {
        if (t.Status is "finished" or "cancelled")
        {
            return WrongStatus;
        }

        return t.Suspended ? WithdrawalErrors.Suspended : null;
    }

    public static void MapPublishedCoverEndpoints(this RouteGroupBuilder g)
    {
        g.MapPut("/club-tournaments/{id:guid}/cover", async (
            Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, IImageStorage images, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return StaffErrors.NotFound.ToResult();
            }

            if (ctx.Request.ContentLength > CoverImageProcessor.MaxBytes)
            {
                return TournamentDraftEndpoints.ImageTooLarge.ToResult();
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > CoverImageProcessor.MaxBytes)
                {
                    return TournamentDraftEndpoints.ImageTooLarge.ToResult();
                }
            }

            var processed = buffer.Length == 0 ? null : CoverImageProcessor.Process(buffer.ToArray());
            if (processed is null)
            {
                return TournamentDraftEndpoints.ImageInvalid.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<CoverInfo>(new CommandDefinition(
                InfoSql + " FOR UPDATE", new { Id = id, Club = (Guid?)club }, transaction: tx, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckEditable(t) is { } blocked)
            {
                return blocked.ToResult();
            }

            var key = Guid.NewGuid();
            await images.SaveAsync(TournamentDraftEndpoints.CoverFile(key, false), processed.Full, ct);
            await images.SaveAsync(TournamentDraftEndpoints.CoverFile(key, true), processed.Thumb, ct);
            try
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE tournaments SET cover_key = @Key, updated_at = now() WHERE id = @Id",
                    new { Key = key, Id = id }, transaction: tx, cancellationToken: ct));
                await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                    new AuditEntry("tournament.cover_set", "tournament", id.ToString(), ClubId: club,
                        Before: new { hadCover = t.CoverKey != null }, After: new { name = t.Name, bytes = processed.Full.Length }), ct);
                await tx.CommitAsync(ct);
            }
            catch
            {
                await TournamentDraftEndpoints.DeleteCoverFilesAsync(images, key);
                throw;
            }

            await TournamentDraftEndpoints.DeleteCoverFilesAsync(images, t.CoverKey);
            return Results.Ok(new { hasCover = true, coverKey = key });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapDelete("/club-tournaments/{id:guid}/cover", async (
            Guid id, HttpContext ctx, NpgsqlDataSource db, StaffAudit audit, IImageStorage images, CancellationToken ct) =>
        {
            if (StaffScope.ClubIdOf(ctx.User) is not { } club)
            {
                return StaffErrors.NotFound.ToResult();
            }

            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var t = await conn.QuerySingleOrDefaultAsync<CoverInfo>(new CommandDefinition(
                InfoSql + " FOR UPDATE", new { Id = id, Club = (Guid?)club }, transaction: tx, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (CheckEditable(t) is { } blocked)
            {
                return blocked.ToResult();
            }

            if (t.CoverKey is null)
            {
                return TournamentDraftEndpoints.NoCover.ToResult();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE tournaments SET cover_key = NULL, updated_at = now() WHERE id = @Id", new { Id = id }, transaction: tx, cancellationToken: ct));
            await audit.AppendAsync(conn, tx, audit.ActorOf(ctx),
                new AuditEntry("tournament.cover_removed", "tournament", id.ToString(), ClubId: club,
                    Before: new { name = t.Name, hadCover = true }), ct);
            await tx.CommitAsync(ct);
            await TournamentDraftEndpoints.DeleteCoverFilesAsync(images, t.CoverKey);
            return Results.Ok(new { hasCover = false, coverKey = (Guid?)null });
        }).RequireAuthorization(StaffSessionService.PolicyManager);

        g.MapGet("/club-tournaments/{id:guid}/cover", async (
            Guid id, string? size, HttpContext ctx, NpgsqlDataSource db, IImageStorage images, CancellationToken ct) =>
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
            var t = await conn.QuerySingleOrDefaultAsync<CoverInfo>(new CommandDefinition(
                InfoSql, new { Id = id, Club = club }, cancellationToken: ct));
            if (t is null)
            {
                return DraftErrors.NotFound.ToResult();
            }

            if (t.CoverKey is not { } key)
            {
                return TournamentDraftEndpoints.NoCover.ToResult();
            }

            var bytes = await images.ReadAsync(TournamentDraftEndpoints.CoverFile(key, size == "thumb"), ct);
            if (bytes is null)
            {
                return TournamentDraftEndpoints.NoCover.ToResult();
            }

            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.File(bytes, "image/webp");
        }).RequireAuthorization(StaffSessionService.PolicyAny);
    }
}
