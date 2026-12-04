using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Pedidos ao admin e aprovação por dois admins (fase 12a). Só administradores, com MFA feito.
/// O corpo nunca diz «quem sou»: o autor vem sempre da sessão.
/// </summary>
public static class StaffRequestEndpoints
{
    public static void MapStaffRequestEndpoints(this RouteGroupBuilder g)
    {
        g.MapPost("/requests", async (CreateStaffRequest req, HttpContext ctx, StaffRequestService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.CreateAsync(StaffSessionContext.From(ctx.User), audit.ActorOf(ctx), req, ct);
            return outcome.IsOk
                ? Results.Created($"/api/v1/staff/requests/{outcome.Value!.Id}", outcome.Value)
                : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyAny).RequireRateLimiting("auth"); // admins e gestores (o serviço confere o papel de cada tipo)

        g.MapGet("/requests", async (string? status, int? limit, StaffRequestService svc, CancellationToken ct) =>
        {
            var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
            string[] known = [RequestStatus.Pending, RequestStatus.Executed, RequestStatus.Rejected, RequestStatus.Cancelled, RequestStatus.Expired];
            if (wanted is not null && !known.Contains(wanted))
            {
                return ApiError.Validation(new Dictionary<string, string[]> { ["status"] = ["Estado desconhecido."] }).ToResult();
            }

            return Results.Ok(new { items = await svc.ListAsync(wanted, Math.Clamp(limit ?? 50, 1, 100), ct) });
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapGet("/requests/{id:guid}", async (Guid id, StaffRequestService svc, CancellationToken ct) =>
        {
            var dto = await svc.GetAsync(id, ct);
            return dto is null ? RequestErrors.NotFound.ToResult() : Results.Ok(dto);
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);

        g.MapPost("/requests/{id:guid}/approve", async (Guid id, HttpContext ctx, StaffRequestService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.ApproveAsync(StaffSessionContext.From(ctx.User), audit.ActorOf(ctx), id, ct);
            return outcome.IsOk ? Results.Ok(outcome.Value) : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");

        g.MapPost("/requests/{id:guid}/reject", async (
            Guid id, RejectStaffRequest? req, HttpContext ctx, StaffRequestService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.RejectAsync(StaffSessionContext.From(ctx.User), audit.ActorOf(ctx), id, req?.Note, ct);
            return outcome.IsOk ? Results.Ok(outcome.Value) : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyAdmin).RequireRateLimiting("auth");

        g.MapPost("/requests/{id:guid}/cancel", async (Guid id, HttpContext ctx, StaffRequestService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.CancelAsync(StaffSessionContext.From(ctx.User), audit.ActorOf(ctx), id, ct);
            return outcome.IsOk ? Results.Ok(outcome.Value) : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.PolicyAdmin);
    }
}
