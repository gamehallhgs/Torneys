using GameHall.Api.Modules.Formats;
using System.Globalization;
using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Rotas do staff (/api/v1/staff/...). Duas portas separadas: aqui só vale o cookie de sessão do staff,
/// nunca o JWT dos jogadores. TODAS as rotas desta pasta declaram a política ou AllowAnonymous de forma explícita.
/// </summary>
public static class StaffEndpoints
{
    public static void MapStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/staff").AddEndpointFilter<StaffRequestGuard>();

        // ----- Sem sessão -----

        g.MapPost("/invitations/inspect", async (InvitationTokenRequest req, StaffAuthService svc, CancellationToken ct) =>
        {
            var outcome = await svc.InspectInvitationAsync(req.Token, ct);
            return outcome.IsOk ? Results.Ok(outcome.Value) : outcome.Error!.ToResult();
        }).AllowAnonymous().RequireRateLimiting("auth");

        g.MapPost("/invitations/accept", async (AcceptInvitationRequest req, StaffAuthService svc, CancellationToken ct) =>
        {
            var error = await svc.AcceptInvitationAsync(req, ct);
            return error is null ? Results.NoContent() : error.ToResult();
        }).AllowAnonymous().RequireRateLimiting("auth");

        g.MapPost("/login", async (
            StaffLoginRequest req, StaffAuthService svc, StaffSessionService sessions, StaffAudit audit, HttpContext ctx, CancellationToken ct) =>
        {
            var outcome = await svc.LoginAsync(req, ctx.Ip(), ctx.Request.Headers.UserAgent.ToString(), ct);
            if (!outcome.IsOk)
            {
                return outcome.Error!.ToResult();
            }

            ctx.Response.Cookies.Append(sessions.CookieName, outcome.Value.Token, sessions.NewCookieOptions());

            var account = outcome.Value.Body.Account;
            await audit.TryAppendAsync(
                new StaffActor(account.Id, account.Role, account.Club?.Id, null, audit.IpHash(ctx.Ip())),
                new AuditEntry("staff.login", "staff_user", account.Id.ToString()), ct);
            return Results.Ok(outcome.Value.Body);
        }).AllowAnonymous().RequireRateLimiting("auth");

        // ----- Com sessão de staff (qualquer estado, incluindo pending_mfa) -----

        g.MapGet("/session", (HttpContext ctx, StaffSessionService sessions) =>
            Results.Ok(BuildSessionResponse(ctx, sessions))).RequireAuthorization(StaffSessionService.Policy);

        g.MapPost("/logout", async (HttpContext ctx, StaffSessionService sessions, StaffAudit audit, CancellationToken ct) =>
        {
            if (Guid.TryParse(ctx.User.FindFirst(StaffSessionService.ClaimSessionId)?.Value, out var sessionId))
            {
                await sessions.EndAsync(sessionId, "logout", ct);
                await audit.TryAppendAsync(audit.ActorOf(ctx), new AuditEntry("staff.logout", "staff_session", sessionId.ToString()), ct);
            }

            ctx.Response.Cookies.Delete(sessions.CookieName, sessions.NewCookieOptions());
            return Results.NoContent();
        }).RequireAuthorization(StaffSessionService.Policy).WithMetadata(new AllowWhenClubSuspendedAttribute());

        g.MapMfaEndpoints();
        g.MapStaffDataEndpoints();
        g.MapStaffRequestEndpoints();
        g.MapClubAdminEndpoints();
        g.MapTournamentAdminEndpoints();
        g.MapAuditViewEndpoints();
        g.MapPlatformSettingsEndpoints();
        g.MapVenueEndpoints();
        g.MapTournamentDraftEndpoints();
        g.MapTournamentPublishEndpoints();
        g.MapPublishedCoverEndpoints();
        g.MapTournamentEditEndpoints();
        g.MapTournamentAdminCancelEndpoints();
        g.MapStaffDateConfirmationEndpoints();
        g.MapFormatsEndpoints();
        g.MapTournamentGameEndpoints();
        g.MapDurationEndpoints();
        g.MapWithdrawalEndpoints();
        g.MapStandingsEndpoints();
        g.MapTeamContestStaffEndpoints();
    }

    internal static StaffSessionResponse BuildSessionResponse(HttpContext ctx, StaffSessionService sessions, string? state = null)
    {
        var user = ctx.User;
        string Claim(string type) => user.FindFirst(type)?.Value ?? "";

        var sessionId = Guid.Parse(Claim(StaffSessionService.ClaimSessionId));
        StaffClubDto? club = Guid.TryParse(Claim(StaffSessionService.ClaimClubId), out var clubId)
            ? new StaffClubDto(clubId, Claim(StaffSessionService.ClaimClubName), Claim(StaffSessionService.ClaimClubStatus))
            : null;

        return new StaffSessionResponse(
            state ?? Claim(StaffSessionService.ClaimState),
            sessions.CsrfFor(sessionId),
            new StaffAccountDto(
                Guid.Parse(Claim(StaffSessionService.ClaimStaffId)),
                Claim(StaffSessionService.ClaimEmail),
                Claim(StaffSessionService.ClaimName),
                Claim(StaffSessionService.ClaimRole),
                club),
            DateTime.Parse(Claim(StaffSessionService.ClaimExpiresAt), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            int.Parse(Claim(StaffSessionService.ClaimIdleMinutes), CultureInfo.InvariantCulture));
    }
}
