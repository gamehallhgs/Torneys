using System.Security.Claims;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Isolamento entre clubes. Regra única: o clube de um gestor ou árbitro vem SEMPRE da sessão (lida na base de dados em
/// cada pedido), nunca do corpo, da rota ou da query. Só o admin escolhe o clube, explicitamente.
/// Quem pede o clube de outro recebe «não encontrado» (404), igual a um clube que não existe: não se revela nada.
/// </summary>
public static class StaffScope
{
    public static Guid? ClubIdOf(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(StaffSessionService.ClaimClubId)?.Value, out var id) ? id : null;

    public static string? RoleOf(ClaimsPrincipal user) => user.FindFirst(StaffSessionService.ClaimRole)?.Value;

    /// <summary>
    /// O clube sobre o qual o pedido pode atuar. <paramref name="requested"/> é o que o pedido indicou (pode ser null).
    /// Admin: tem de indicar um. Gestor/árbitro: o da sessão; se indicarem outro, recusa-se (null).
    /// </summary>
    public static Guid? Resolve(ClaimsPrincipal user, Guid? requested)
    {
        if (RoleOf(user) == "admin")
        {
            return requested;
        }

        var own = ClubIdOf(user);
        return own is not null && (requested is null || requested == own) ? own : null;
    }
}

/// <summary>Marca (nos endpoints) as escritas que um gestor de um clube SUSPENSO ainda pode fazer (ex.: abrir um pedido).</summary>
public sealed class AllowWhenClubSuspendedAttribute : Attribute;
