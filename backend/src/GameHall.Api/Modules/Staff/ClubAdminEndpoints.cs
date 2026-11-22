using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

/// <summary>Clubes para o admin (fase 12b). Só administradores com MFA feito; o autor vem sempre da sessão.</summary>
public static class ClubAdminEndpoints
{
    public static void MapClubAdminEndpoints(this RouteGroupBuilder g)
    {
        g.MapGet("/clubs", async (ClubAdminService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(ct) }))
            .RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapPost("/clubs", async (CreateClubRequest req, HttpContext ctx, ClubAdminService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.CreateAsync(StaffSessionContext.From(ctx.User), audit.ActorOf(ctx), req, ct);
            return outcome.IsOk
                ? Results.Created($"/api/v1/staff/clubs/{outcome.Value!.Club.Id}", outcome.Value)
                : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");

        g.MapPost("/clubs/{id:guid}/resend-invitation", async (
            Guid id, ResendInvitationRequest? req, HttpContext ctx, ClubAdminService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.ResendAsync(StaffSessionContext.From(ctx.User), audit.ActorOf(ctx), id, req?.ManagerEmail, ct);
            return outcome.IsOk ? Results.Ok(outcome.Value) : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");
    }
}
