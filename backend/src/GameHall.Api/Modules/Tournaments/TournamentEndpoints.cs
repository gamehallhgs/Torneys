using GameHall.Api.Common;
using GameHall.Api.Modules.Auth;
using GameHall.Api.Modules.Geo;

namespace GameHall.Api.Modules.Tournaments;

/// <summary>
/// Torneios (leitura, para utilizadores normais). Sem política explícita: aplica-se a política por
/// defeito (sessão iniciada + termos em dia).
/// </summary>
public static class TournamentEndpoints
{
    private static readonly string[] StatusFilters = ["open", "ongoing", "finished", "mine"];

    public static void MapTournamentEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/tournaments");

        g.MapGet("", async (
            string? status, string? scope, DateOnly? from, DateOnly? to, string? sport, string? district, string? municipality,
            int? page, int? pageSize,
            HttpContext ctx, TournamentStore store, CancellationToken ct) =>
        {
            var fields = new Dictionary<string, string[]>();
            if (status is not null && !StatusFilters.Contains(status))
            {
                fields["status"] = ["Estado inválido. Usa: open, ongoing, finished ou mine."];
            }

            if (scope is not null && scope is not ("open" or "ongoing" or "finished"))
            {
                fields["scope"] = ["Usa: open, ongoing ou finished."];
            }

            if (sport is not null && !TournamentRules.Sports.Contains(sport))
            {
                fields["sport"] = ["Modalidade inválida."];
            }

            district = string.IsNullOrWhiteSpace(district) ? null : district.Trim();
            municipality = string.IsNullOrWhiteSpace(municipality) ? null : municipality.Trim();
            if (district is not null && !PortugalGeo.IsDistrict(district))
            {
                fields["district"] = ["Distrito inválido."];
            }
            else if (municipality is not null && !PortugalGeo.IsMunicipality(district, municipality))
            {
                fields["municipality"] = [district is null
                    ? "Indica o distrito do concelho."
                    : "Concelho inválido para este distrito."];
            }

            if (from is not null && to is not null && to < from)
            {
                fields["to"] = ["A data final não pode ser anterior à inicial."];
            }

            if (fields.Count > 0)
            {
                return ApiError.Validation(fields).ToResult();
            }

            // "mine": só os torneios em que o utilizador está numa equipa.
            Guid? memberOf = null;
            if (status == "mine")
            {
                memberOf = ctx.UserId();
                if (memberOf is null)
                {
                    return Results.Unauthorized();
                }
            }

            var p = Math.Max(page ?? 1, 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 50);
            var (rows, total) = await store.ListAsync(
                new TournamentFilter(status, from, to, sport, p, size, memberOf, district, municipality, scope), ct);

            return Results.Ok(new TournamentPageDto(rows.Select(ToSummary).ToList(), total, p, size));
        });

        // Capa do torneio (só publicados). Qualquer utilizador com sessão a pode ver.
        g.MapGet("/{id:guid}/cover", async (Guid id, string? size, HttpContext ctx, TournamentStore store, GameHall.Api.Modules.Images.IImageStorage images, CancellationToken ct) =>
        {
            if (await store.CoverKeyAsync(id, ct) is not { } key)
            {
                return NoCover.ToResult();
            }

            // A capa pode ser trocada: nada de guardar uma hora no navegador com o mesmo endereço. O navegador revalida
            // sempre e a chave da capa serve de ETag (se não mudou, 304 sem reenviar a imagem).
            var etag = $"\"{key:N}{(size == "thumb" ? "-t" : "")}\"";
            ctx.Response.Headers.CacheControl = "private, no-cache";
            ctx.Response.Headers.ETag = etag;
            if (ctx.Request.Headers.IfNoneMatch.ToString() == etag)
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            var file = size == "thumb" ? $"cover_{key:N}_thumb.webp" : $"cover_{key:N}.webp";
            var bytes = await images.ReadAsync(file, ct);
            if (bytes is null)
            {
                return NoCover.ToResult();
            }

            return Results.File(bytes, "image/webp");
        });

        g.MapGet("/{id:guid}", async (
            Guid id, HttpContext ctx, TournamentStore store, AuthStore users, TimeProvider clock, CancellationToken ct) =>
        {
            var row = await store.FindAsync(id, ct);
            if (row is null)
            {
                return NotFound.ToResult();
            }

            var userId = ctx.UserId();
            var user = userId is null ? null : await users.FindUserByIdAsync(userId.Value, ct);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var age = AgeCalculator.AgeOn(user.BirthDate, today);
            var reason = TournamentRules.WhyCannotCreateTeam(
                TournamentRules.EffectiveStatus(row.Status, row.Suspended, row.RegistrationOpensAt, clock.GetUtcNow().UtcDateTime), row.TeamsConfirmed, row.MaxTeams, row.MinAge, row.MaxAge, age, row.Gender, user.Gender);

            // Penalizado por não ter pago a tempo: não entra em nenhuma equipa deste torneio durante 15 minutos.
            if (reason is null && await store.IsPenalizedAsync(id, user.Id, clock.GetUtcNow().UtcDateTime, ct))
            {
                reason = "player_penalized";
            }

            var teams = await store.ListTeamsAsync(id, ct);
            var myTeam = await store.FindMyTeamAsync(id, user.Id, ct);

            return Results.Ok(new TournamentDetailDto(
                ToSummary(row),
                row.Description,
                row.HasThirdPlace,
                row.Tiebreakers,
                row.LocationAddress,
                row.RegistrationOpensAt,
                row.MinPlayersPerTeam,
                row.MaxPlayersPerTeam,
                teams.Select(t => new TeamDto(t.Id, t.Name, t.ColorHex, t.Confirmed, t.IsPrivate, t.State)).ToList(),
                new EligibilityDto(reason is null, reason),
                myTeam?.Id,
                myTeam is null
                    ? null
                    : new MyTeamBriefDto(myTeam.Id, myTeam.Name, myTeam.ColorHex, myTeam.IsHost, myTeam.MembersCount, myTeam.Confirmed),
                string.IsNullOrWhiteSpace(row.RulesText) ? TournamentRules.PlaceholderRules : row.RulesText,
                await store.ExtraVenuesAsync(id, ct)));
        });
    }

    private static readonly ApiError NotFound =
        new(StatusCodes.Status404NotFound, "tournament_not_found", "Torneio não encontrado.");

    private static readonly ApiError NoCover =
        new(StatusCodes.Status404NotFound, "cover_not_found", "Este torneio não tem imagem.");

    private static TournamentSummaryDto ToSummary(TournamentRow r) => new(
        r.Id, r.Name, r.OrganizerName, r.Sport, r.Format, r.Status, r.StartsOn, r.EndsOn,
        r.LocationName, r.District, r.Municipality, r.EntryFeeCents, r.TeamsRegistered, TournamentRules.PublicMax(r.MaxTeams), r.MinAge, r.MaxAge,
        TournamentRules.AgeLabel(r.MinAge, r.MaxAge), r.RegistrationClosesAt,
        r.TeamsConfirmed, r.TeamsReserved >= r.MaxTeams, r.TeamsConfirmed >= r.MaxTeams, r.Gender,
        r.Suspended, r.Suspended ? r.SuspensionReason : null, r.RegistrationOpensAt, r.HasCover, r.MinTeams, r.CoverKey);
}
