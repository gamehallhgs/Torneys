using System.Globalization;
using System.Text.Json;
using Dapper;
using GameHall.Api.Common;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Tournaments;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>Regras das datas de um torneio (13d-2): funções puras, testáveis.</summary>
public static class TournamentDateRules
{
    /// <summary>Erros por campo (vazio = válido). <paramref name="today"/> é o dia de hoje em Lisboa.</summary>
    public static Dictionary<string, string[]> Validate(DateOnly? startsOn, DateOnly? endsOn, DateTime registrationClosesAt, DateOnly today)
    {
        var fields = new Dictionary<string, string[]>();
        if (startsOn is null)
        {
            fields["startsOn"] = ["Indica o novo início."];
        }

        if (endsOn is null)
        {
            fields["endsOn"] = ["Indica o novo fim."];
        }

        if (startsOn is { } s)
        {
            if (s <= today)
            {
                fields["startsOn"] = ["O novo início tem de ser no futuro."];
            }
            else if (registrationClosesAt > TournamentRules.LatestRegistrationClose(s))
            {
                var closes = TournamentRules.UtcToLisbon(registrationClosesAt);
                fields["startsOn"] =
                [
                    $"O início tem de ser pelo menos 2 dias depois do fim das inscrições (que fecham a {closes:dd/MM/yyyy HH:mm}). Escolhe uma data mais tarde.",
                ];
            }
        }

        if (startsOn is { } s2 && endsOn is { } e && e < s2)
        {
            fields["endsOn"] = ["O fim não pode ser antes do início."];
        }

        return fields;
    }

    public static string Range(DateOnly start, DateOnly end) =>
        start == end ? $"{start:dd/MM/yyyy}" : $"{start:dd/MM/yyyy} a {end:dd/MM/yyyy}";
}

public static class DateChangeTexts
{
    public const string ChangedTitle = "Datas do torneio alteradas";
    public const string ConfirmTitle = "Confirma as novas datas";
    public const string LeftTitle = "A equipa saiu do torneio";

    public static string Changed(string tournamentName, string before, string after) =>
        $"As datas do torneio «{tournamentName}» mudaram: de {before} para {after}.";

    public static string Confirm(string tournamentName, string teamName, string before, string after, DateTime deadline) =>
        $"As datas do torneio «{tournamentName}» mudaram: de {before} para {after}. Como líder de «{teamName}», confirma até " +
        $"{TournamentRules.UtcToLisbon(deadline):dd/MM/yyyy HH:mm} se a equipa continua. Se disseres que não, ou não responderes a tempo, " +
        "a equipa sai do torneio e recebe o reembolso total.";

    public static string Left(string tournamentName, string teamName, bool noAnswer) =>
        noAnswer
            ? $"A equipa «{teamName}» saiu do torneio «{tournamentName}» porque o líder não confirmou as novas datas a tempo. O reembolso total fica registado e a GameHall trata dele."
            : $"A equipa «{teamName}» saiu do torneio «{tournamentName}» porque o líder não quis continuar com as novas datas. O reembolso total fica registado e a GameHall trata dele.";
}

/// <summary>
/// 13d-2: o gestor pede para mudar o início/fim de um torneio que já teve pagamentos. Decide UM admin, sem reautenticação.
/// Aprovado: as datas mudam, todos os membros são avisados e o líder de cada equipa que já pagou tem de confirmar que continua
/// (<see cref="DateConfirmations"/>). As equipas sem pagamentos só recebem o aviso.
/// </summary>
public sealed class TournamentDatesChangeAction : IStaffRequestAction
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Kind => RequestKinds.TournamentDatesRequest;
    public string TargetType => TargetTypes.Tournament;
    public bool ManagerRequest => true;

    public string Describe(string targetName) => $"mudar as datas do torneio «{targetName}» (pedido do gestor)";
    public string DescribeForRequester(string targetName) => $"mudar as datas do torneio «{targetName}»";

    public ApiError? Validate(Guid requesterId, StaffTarget target) =>
        target.Status is "registration_open" or "registration_closed" && target.HasPayments && !target.ClubSuspended
            ? null
            : RequestErrors.InvalidTarget("Só se pedem novas datas para um torneio publicado, não suspenso, que ainda não começou e que já teve pagamentos (antes do 1.º pagamento o gestor edita as datas diretamente).");

    public string? BuildPayload(CreateStaffRequest req, Dictionary<string, string[]> fields)
    {
        if (req.StartsOn is null)
        {
            fields["startsOn"] = ["Indica o novo início."];
        }

        if (req.EndsOn is null)
        {
            fields["endsOn"] = ["Indica o novo fim."];
        }

        return fields.Count > 0 ? null : JsonSerializer.Serialize(new { startsOn = req.StartsOn!.Value.ToString("yyyy-MM-dd"), endsOn = req.EndsOn!.Value.ToString("yyyy-MM-dd") }, Json);
    }

    public static (DateOnly Start, DateOnly End)? DatesOf(string? payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload ?? "{}");
            var r = doc.RootElement;
            return r.TryGetProperty("startsOn", out var s) && r.TryGetProperty("endsOn", out var e)
                && DateOnly.TryParseExact(s.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var sd)
                && DateOnly.TryParseExact(e.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ed)
                ? (sd, ed) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class DatesState
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public DateTime? SuspendedAt { get; set; }
        public DateOnly StartsOn { get; set; }
        public DateOnly EndsOn { get; set; }
        public DateTime RegistrationClosesAt { get; set; }
        public DateTime? FirstPaymentAt { get; set; }
    }

    private static Task<DatesState?> LoadAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, bool forUpdate, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<DatesState>(new CommandDefinition(
            "SELECT name, status, suspended_at, starts_on, ends_on, registration_closes_at, first_payment_at FROM tournaments WHERE id = @Id"
            + (forUpdate ? " FOR UPDATE" : ""),
            new { Id = id }, transaction: tx, cancellationToken: ct));

    /// <summary>Erro de validação (400) ou de estado (409); null = pode seguir.</summary>
    private static ApiError? Check(DatesState? t, string? payload, bool pendingConfirmations, DateTime now)
    {
        if (t is null || t.Status is not ("registration_open" or "registration_closed") || t.SuspendedAt is not null || t.FirstPaymentAt is null)
        {
            return RequestErrors.InvalidTarget("O torneio já não está em condições de mudar de datas.");
        }

        if (pendingConfirmations)
        {
            return RequestErrors.InvalidTarget("Ainda há equipas por responder à mudança de datas anterior. Espera que respondam (ou que acabe o prazo).");
        }

        if (DatesOf(payload) is not { } d)
        {
            return RequestErrors.InvalidTarget("Faltam as novas datas.");
        }

        var today = DateOnly.FromDateTime(TournamentRules.UtcToLisbon(now));
        if (t.StartsOn <= today)
        {
            return RequestErrors.InvalidTarget("O torneio já começou: as datas já não se mudam.");
        }

        var fields = TournamentDateRules.Validate(d.Start, d.End, t.RegistrationClosesAt, today);
        if (fields.Count > 0)
        {
            return ApiError.Validation(fields);
        }

        return d.Start == t.StartsOn && d.End == t.EndsOn ? RequestErrors.InvalidTarget("Nada a alterar: as datas pedidas já estão em vigor.") : null;
    }

    private static Task<bool> HasPendingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid tournamentId, CancellationToken ct) =>
        conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM tournament_date_confirmations WHERE tournament_id = @Id AND status = 'pending')",
            new { Id = tournamentId }, transaction: tx, cancellationToken: ct));

    public async Task<ApiError?> PreCheckAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? payload, StaffTarget target, CancellationToken ct) =>
        Check(await LoadAsync(conn, tx, target.Id, false, ct), payload, await HasPendingAsync(conn, tx, target.Id, ct), DateTime.UtcNow);

    public async Task<ApiError?> ExecuteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StaffRequestRow request, StaffTarget target,
        StaffActor approver, StaffAudit audit, DateTime now, ActionHooks hooks, CancellationToken ct)
    {
        var t = await LoadAsync(conn, tx, target.Id, true, ct);
        if (Check(t, request.Payload, await HasPendingAsync(conn, tx, target.Id, ct), now) is { } invalid)
        {
            return invalid;
        }

        var (start, end) = DatesOf(request.Payload)!.Value;
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE tournaments SET starts_on = @S, ends_on = @E, updated_at = @Now WHERE id = @Id",
            new { Id = target.Id, S = start, E = end, Now = now }, transaction: tx, cancellationToken: ct));
        await audit.AppendAsync(conn, tx, approver,
            new AuditEntry("tournament.dates_changed", "tournament", target.Id.ToString(),
                Before: new { startsOn = t!.StartsOn, endsOn = t.EndsOn },
                After: new { startsOn = start, endsOn = end, requestId = request.Id, requestedBy = request.RequestedBy },
                Reason: request.Reason, ClubId: target.ClubId), ct);

        var before = TournamentDateRules.Range(t.StartsOn, t.EndsOn);
        var after = TournamentDateRules.Range(start, end);
        await TournamentSuspensionNotices.NotifyMembersAsync(conn, tx, target.Id, NotificationTypes.TournamentChanged,
            DateChangeTexts.ChangedTitle, name => DateChangeTexts.Changed(name, before, after), ct);
        await DateConfirmations.OpenAsync(conn, tx, target.Id, t.Name, t.StartsOn, t.EndsOn, start, end, request.Id, now, ct);
        return null;
    }
}
