using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Primeiras rotas do staff que mostram dados do painel (todas só de leitura, com MFA feito):
///  - <c>GET clubs/{id}</c>: qualquer papel, mas gestor e árbitro só veem o PRÓPRIO clube (outro = 404);
///  (a auditoria, só admin, vive em <see cref="AuditViewEndpoints"/>).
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
    }
}
