using System.Text.Encodings.Web;
using GameHall.Api.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Esquema de autenticação do staff: lê o cookie de sessão e valida-o na base de dados. É independente do JWT dos
/// jogadores: as rotas do staff só aceitam este esquema, e as dos jogadores não aceitam o cookie.
/// </summary>
public sealed class StaffSessionHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    StaffSessionService sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var cookie = Request.Cookies[sessions.CookieName];
        if (string.IsNullOrEmpty(cookie))
        {
            return AuthenticateResult.NoResult();
        }

        var principal = await sessions.ValidateAsync(cookie, Context.RequestAborted);
        return principal is null
            ? AuthenticateResult.Fail("Sessão de staff inválida ou expirada.")
            : AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}

/// <summary>
/// Proteção dos pedidos de escrita (POST, PUT, PATCH, DELETE) do staff, contra CSRF:
///  1. o cabeçalho Origin tem de ser uma das origens do painel (Staff:AllowedOrigins; vazio = recusa tudo);
///  2. se há sessão, o cabeçalho X-CSRF-Token tem de ser o token dessa sessão.
/// Os pedidos de leitura (GET) não são afetados.
/// </summary>
public sealed class StaffRequestGuard(IOptions<StaffOptions> options, StaffSessionService sessions) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var method = http.Request.Method;

        if (HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method))
        {
            var origin = http.Request.Headers.Origin.ToString().TrimEnd('/');
            var allowed = options.Value.AllowedOrigins.Any(a =>
                string.Equals(a.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase));
            if (origin.Length == 0 || !allowed)
            {
                return StaffErrors.BadOrigin.ToResult();
            }

            var sessionId = http.User.FindFirst(StaffSessionService.ClaimSessionId)?.Value;
            if (sessionId is not null &&
                !sessions.IsCsrfValid(sessionId, http.Request.Headers["X-CSRF-Token"].ToString()))
            {
                return StaffErrors.CsrfFailed.ToResult();
            }
        }

        return await Next(http, context, next);
    }

    /// <summary>
    /// Modo só de leitura: o gestor de um clube suspenso não pode escrever (só ler), exceto nos endpoints marcados com
    /// <see cref="AllowWhenClubSuspendedAttribute"/> (MFA, fim de sessão, abrir pedidos). Os árbitros nem sequer entram.
    /// </summary>
    private static async ValueTask<object?> Next(HttpContext http, EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var method = http.Request.Method;
        var isWrite = HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

        if (isWrite &&
            StaffScope.RoleOf(http.User) == "manager" &&
            http.User.FindFirst(StaffSessionService.ClaimClubStatus)?.Value == "suspended" &&
            http.GetEndpoint()?.Metadata.GetMetadata<AllowWhenClubSuspendedAttribute>() is null)
        {
            return StaffErrors.ClubSuspended.ToResult();
        }

        return await next(context);
    }
}
