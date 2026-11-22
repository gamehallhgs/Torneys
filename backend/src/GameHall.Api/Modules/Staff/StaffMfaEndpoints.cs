using GameHall.Api.Common;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Rotas de MFA do staff (/api/v1/staff/mfa/...). Ficam no mesmo grupo (mesma guarda de Origin e CSRF).
///  - «pending»: só com a sessão ainda sem MFA; «active»: só com MFA feito; «qualquer»: ambas.
/// </summary>
public static class StaffMfaEndpoints
{
    public static void MapMfaEndpoints(this RouteGroupBuilder g)
    {
        // O MFA e o fim de sessão continuam a funcionar com o clube suspenso (gestor em modo só de leitura).
        var mfa = g.MapGroup("/mfa").WithMetadata(new AllowWhenClubSuspendedAttribute());

        // qualquer estado
        mfa.MapGet("/status", async (HttpContext ctx, StaffMfaService svc, CancellationToken ct) =>
            Results.Ok(await svc.StatusAsync(StaffSessionContext.From(ctx.User), ct)))
            .RequireAuthorization(StaffSessionService.Policy);

        mfa.MapPost("/totp/enroll", async (HttpContext ctx, StaffMfaService svc, CancellationToken ct) =>
        {
            var outcome = await svc.BeginTotpAsync(StaffSessionContext.From(ctx.User), ct);
            return outcome.IsOk ? Results.Ok(outcome.Value) : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.Policy).RequireRateLimiting("auth");

        mfa.MapPost("/totp/confirm", async (
            MfaCodeRequest req, HttpContext ctx, StaffMfaService svc, StaffSessionService sessions, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.ConfirmTotpAsync(StaffSessionContext.From(ctx.User), req.Code, ct);
            if (!outcome.IsOk)
            {
                return Failed(outcome.Error!, ctx, sessions);
            }

            var (body, activation) = outcome.Value;
            await audit.TryAppendAsync(audit.ActorOf(ctx), new AuditEntry("staff.totp_enrolled", "staff_user",
                StaffSessionContext.From(ctx.User).StaffId.ToString(), After: new { recoveryCodesIssued = body.RecoveryCodes is not null }), ct);
            if (activation is not null)
            {
                ctx.Response.Cookies.Append(sessions.CookieName, activation.NewToken, sessions.NewCookieOptions());
            }

            return Results.Ok(body);
        }).RequireAuthorization(StaffSessionService.Policy).RequireRateLimiting("auth");

        mfa.MapPost("/email/send", async (HttpContext ctx, StaffMfaService svc, CancellationToken ct) =>
        {
            var error = await svc.SendEmailCodeAsync(StaffSessionContext.From(ctx.User), ct);
            return error is null ? Results.NoContent() : error.ToResult();
        }).RequireAuthorization(StaffSessionService.Policy).RequireRateLimiting("sensitive");

        mfa.MapPasskeyEndpoints();

        // só pending
        mfa.MapPost("/verify", async (
            MfaVerifyRequest req, HttpContext ctx, StaffMfaService svc, StaffSessionService sessions, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.VerifyAsync(StaffSessionContext.From(ctx.User), req, ct);
            if (!outcome.IsOk)
            {
                return Failed(outcome.Error!, ctx, sessions);
            }

            await audit.TryAppendAsync(audit.ActorOf(ctx), new AuditEntry("staff.mfa_verified", "staff_session",
                StaffSessionContext.From(ctx.User).SessionId.ToString(), After: new { method = req.Method }), ct);
            ctx.Response.Cookies.Append(sessions.CookieName, outcome.Value!.NewToken, sessions.NewCookieOptions());
            return Results.Ok(StaffEndpoints.BuildSessionResponse(ctx, sessions, "active"));
        }).RequireAuthorization(StaffSessionService.PolicyPending).RequireRateLimiting("auth");

        // só active
        mfa.MapPost("/reauth", async (
            MfaVerifyRequest req, HttpContext ctx, StaffMfaService svc, StaffSessionService sessions, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.ReauthAsync(StaffSessionContext.From(ctx.User), req, ct);
            if (!outcome.IsOk)
            {
                return Failed(outcome.Error!, ctx, sessions);
            }

            await audit.TryAppendAsync(audit.ActorOf(ctx), new AuditEntry("staff.reauth", "staff_session",
                StaffSessionContext.From(ctx.User).SessionId.ToString()), ct);
            return Results.Ok(outcome.Value);
        }).RequireAuthorization(StaffSessionService.PolicyAny).RequireRateLimiting("auth");

        mfa.MapPost("/recovery-codes/regenerate", async (HttpContext ctx, StaffMfaService svc, StaffAudit audit, CancellationToken ct) =>
        {
            var outcome = await svc.RegenerateRecoveryCodesAsync(StaffSessionContext.From(ctx.User), ct);
            if (!outcome.IsOk)
            {
                return outcome.Error!.ToResult();
            }

            await audit.TryAppendAsync(audit.ActorOf(ctx), new AuditEntry("staff.recovery_codes_regenerated", "staff_user",
                StaffSessionContext.From(ctx.User).StaffId.ToString()), ct);
            return Results.Ok(outcome.Value);
        }).RequireAuthorization(StaffSessionService.PolicyAny).RequireRateLimiting("sensitive");
    }

    /// <summary>Quando as falhas terminaram a sessão, limpa também o cookie no browser.</summary>
    private static IResult Failed(ApiError error, HttpContext ctx, StaffSessionService sessions)
    {
        if (error.Code == MfaErrors.TooManyFailures.Code)
        {
            ctx.Response.Cookies.Delete(sessions.CookieName, sessions.NewCookieOptions());
        }

        return error.ToResult();
    }
}

/// <summary>Rotas das passkeys (WebAuthn) dentro de /api/v1/staff/mfa/passkey/...</summary>
public static class StaffPasskeyEndpoints
{
    public static void MapPasskeyEndpoints(this RouteGroupBuilder mfa)
    {
        var pk = mfa.MapGroup("/passkey");

        pk.MapPost("/register/options", async (HttpContext ctx, StaffPasskeyService svc, CancellationToken ct) =>
        {
            var outcome = await svc.BeginRegistrationAsync(StaffSessionContext.From(ctx.User), ct);
            return outcome.IsOk ? Results.Content(outcome.Value, "application/json") : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.Policy).RequireRateLimiting("auth");

        pk.MapPost("/register/finish", async (
            PasskeyFinishRequest req, HttpContext ctx, StaffPasskeyService svc, StaffSessionService sessions, StaffAudit audit, CancellationToken ct) =>
        {
            var s = StaffSessionContext.From(ctx.User);
            var outcome = await svc.FinishRegistrationAsync(s, req, ct);
            if (!outcome.IsOk)
            {
                if (outcome.Error!.Code == MfaErrors.TooManyFailures.Code)
                {
                    ctx.Response.Cookies.Delete(sessions.CookieName, sessions.NewCookieOptions());
                }

                return outcome.Error.ToResult();
            }

            var (body, activation) = outcome.Value;
            await audit.TryAppendAsync(audit.ActorOf(ctx), new AuditEntry("staff.passkey_registered", "staff_user", s.StaffId.ToString(),
                After: new { label = req.Label, recoveryCodesIssued = body.RecoveryCodes is not null }), ct);
            if (activation is not null)
            {
                ctx.Response.Cookies.Append(sessions.CookieName, activation.NewToken, sessions.NewCookieOptions());
            }

            return Results.Ok(body);
        }).RequireAuthorization(StaffSessionService.Policy).RequireRateLimiting("auth");

        pk.MapPost("/options", async (HttpContext ctx, StaffPasskeyService svc, CancellationToken ct) =>
        {
            var outcome = await svc.BeginAssertionAsync(StaffSessionContext.From(ctx.User), ct);
            return outcome.IsOk ? Results.Content(outcome.Value, "application/json") : outcome.Error!.ToResult();
        }).RequireAuthorization(StaffSessionService.Policy).RequireRateLimiting("auth");

        pk.MapPost("/verify", async (
            PasskeyAssertRequest req, HttpContext ctx, StaffPasskeyService svc, StaffSessionService sessions, StaffAudit audit, CancellationToken ct) =>
        {
            var s = StaffSessionContext.From(ctx.User);
            var outcome = await svc.VerifyAssertionAsync(s, req, ct);
            if (!outcome.IsOk)
            {
                if (outcome.Error!.Code == MfaErrors.TooManyFailures.Code)
                {
                    ctx.Response.Cookies.Delete(sessions.CookieName, sessions.NewCookieOptions());
                }

                return outcome.Error.ToResult();
            }

            var (activation, validUntil) = outcome.Value;
            await audit.TryAppendAsync(audit.ActorOf(ctx),
                new AuditEntry(activation is null ? "staff.reauth" : "staff.mfa_verified", "staff_session", s.SessionId.ToString(),
                    After: new { method = "passkey" }), ct);

            if (activation is null)
            {
                return Results.Ok(new ReauthResponse(validUntil!.Value));
            }

            ctx.Response.Cookies.Append(sessions.CookieName, activation.NewToken, sessions.NewCookieOptions());
            return Results.Ok(StaffEndpoints.BuildSessionResponse(ctx, sessions, "active"));
        }).RequireAuthorization(StaffSessionService.Policy).RequireRateLimiting("auth");
    }
}
