using System.Text.Json;
using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Primeiras rotas do staff que mostram dados do painel (todas só de leitura, com MFA feito):
///  - <c>GET clubs/{id}</c>: qualquer papel, mas gestor e árbitro só veem o PRÓPRIO clube (outro = 404);
///  - <c>GET audit</c>: só admin.
/// </summary>
public static class StaffDataEndpoints
{
    public static void MapStaffDataEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/clubs/{clubId:guid}", async (Guid clubId, HttpContext ctx, StaffStore store, CancellationToken ct) =>
        {
            var scoped = StaffScope.Resolve(ctx.User, clubId);
            var club = scoped is null ? null : await store.FindClubAsync(scoped.Value, ct);
            return club is null
                ? StaffErrors.NotFound.ToResult()
                : Results.Ok(new StaffClubDto(club.Id, club.Name, club.Status));
        }).RequireAuthorization(StaffSessionService.PolicyAny);

        g.MapGet("/audit", async (Guid? clubId, long? before, int? limit, StaffAudit audit, CancellationToken ct) =>
        {
            var rows = await audit.ListAsync(clubId, before, Math.Clamp(limit ?? 50, 1, 100), ct);
            return Results.Ok(new
            {
                items = rows.Select(r => new
                {
                    r.Id,
                    r.At,
                    r.ActorId,
                    r.ActorRole,
                    r.ClubId,
                    r.Action,
                    r.TargetType,
                    r.TargetId,
                    Before = Parse(r.BeforeData),
                    After = Parse(r.AfterData),
                    r.Reason,
                    r.SessionId
                }),
                next = rows.Count == Math.Clamp(limit ?? 50, 1, 100) ? rows[^1].Id : (long?)null
            });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);
    }

    private static JsonElement? Parse(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
}
