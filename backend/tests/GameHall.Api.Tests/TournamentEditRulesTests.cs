using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Staff;
using Xunit;

namespace GameHall.Api.Tests;

/// <summary>13c-2: que campos o 1.º pagamento bloqueia e o que avisa os jogadores quando o gestor edita um torneio.</summary>
public class TournamentEditRulesTests
{
    private static readonly Guid Venue = Guid.NewGuid();

    private static DraftRow Row() => new()
    {
        Name = "Taça", Description = "Descrição", Sport = "football7", Format = "league", HasThirdPlace = false,
        Tiebreakers = ["points", "goal_difference"], Gender = "mixed", MinAge = 16, MaxAge = null, MaxTeams = 8,
        MinPlayersPerTeam = 7, MaxPlayersPerTeam = 12, EntryFeeCents = 6000, StartsOn = new DateOnly(2027, 1, 10),
        EndsOn = new DateOnly(2027, 1, 11), RegistrationOpensAt = new DateTime(2026, 12, 1, 9, 0, 30, DateTimeKind.Utc),
        RegistrationClosesAt = new DateTime(2027, 1, 5, 20, 0, 0, DateTimeKind.Utc), DefaultVenueId = Venue,
        RulesText = "1. Chegar cedo\n2. Caneleiras",
    };

    private static DraftRequest Same(DraftRow b) => new(
        b.Name, b.Description, b.Sport, b.Format, b.HasThirdPlace, b.Tiebreakers, b.Gender, b.MinAge, b.MaxAge, b.MaxTeams,
        b.MinPlayersPerTeam, b.MaxPlayersPerTeam, b.EntryFeeCents, b.StartsOn, b.EndsOn, b.RegistrationOpensAt, b.RegistrationClosesAt,
        b.DefaultVenueId, DraftRules.Parse(b.RulesText), b.MinTeams);

    private static readonly string[] Rules = ["Chegar cedo", "Caneleiras"];

    [Fact]
    public void Min_and_max_teams_are_reported_and_a_missing_maximum_means_no_limit()
    {
        var b = Row();
        Assert.Equal(new[] { "minTeams" }, TournamentEditFields.Changed(b, Same(b) with { MinTeams = 4 }, Rules, Venue));
        Assert.Equal(new[] { "maxTeams" }, TournamentEditFields.Changed(b, Same(b) with { MaxTeams = null }, Rules, Venue));
        b.MaxTeams = null;
        Assert.Empty(TournamentEditFields.Changed(b, Same(b), Rules, Venue));
    }

    [Fact]
    public void A_new_start_date_counts_as_a_date_change_and_warns_the_players()
    {
        var b = Row();
        var changed = TournamentEditFields.Changed(b, Same(b) with { StartsOn = b.StartsOn.AddDays(1) }, Rules, Venue);
        Assert.Equal(new[] { "startsOn" }, changed);
        Assert.Equal(new[] { "datas do torneio" }, TournamentEditFields.NoticeOf(changed));
    }

    [Fact]
    public void An_identical_request_changes_nothing()
    {
        var b = Row();
        Assert.Empty(TournamentEditFields.Changed(b, Same(b), Rules, Venue));
    }

    [Fact]
    public void Dates_are_compared_by_the_minute_because_the_panel_only_sends_minutes()
    {
        var b = Row();
        // 09:00:30 gravado, 09:00:00 enviado pelo painel: é a mesma data.
        var r = Same(b) with { RegistrationOpensAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc) };
        Assert.Empty(TournamentEditFields.Changed(b, r, Rules, Venue));
        var other = Same(b) with { RegistrationOpensAt = new DateTime(2026, 12, 1, 9, 1, 0, DateTimeKind.Utc) };
        Assert.Equal(new[] { "registrationOpensAt" }, TournamentEditFields.Changed(b, other, Rules, Venue));
    }

    [Fact]
    public void Each_changed_field_is_reported_by_its_form_name()
    {
        var b = Row();
        var r = Same(b) with
        {
            Name = "Outro", EntryFeeCents = 7000, VenueId = Guid.NewGuid(), MinAge = 18, Tiebreakers = ["goal_difference", "points"],
        };
        var changed = TournamentEditFields.Changed(b, r, ["Só uma regra"], r.VenueId!.Value);
        Assert.Equivalent(new[] { "name", "entryFeeCents", "venueId", "minAge", "tiebreakers", "rules" }, changed);
    }

    [Fact]
    public void The_locked_settings_expand_to_the_form_fields()
    {
        var locked = TournamentEditFields.FormFieldsLockedBy(["price", "location", "age_group", "commission"]);
        Assert.Equivalent(new[] { "entryFeeCents", "venueId", "extraVenueIds", "minAge", "maxAge" }, locked);
        Assert.DoesNotContain("name", TournamentEditFields.FormFieldsLockedBy(PlatformConfigKeys.AllLockable));
        Assert.DoesNotContain("startsOn", TournamentEditFields.FormFieldsLockedBy(PlatformConfigKeys.AllLockable));
        Assert.Empty(TournamentEditFields.FormFieldsLockedBy([]));
    }

    [Fact]
    public void Every_lockable_setting_that_has_a_form_field_is_mapped()
    {
        // «commission» não está no formulário do gestor (só o admin a altera); todos os outros têm campo.
        var mapped = TournamentEditFields.All.Where(f => f.Lock is not null).Select(f => f.Lock!).Distinct().ToList();
        foreach (var key in PlatformConfigKeys.AllLockable.Where(k => k != "commission"))
        {
            Assert.Contains(key, mapped);
        }
    }

    [Fact]
    public void Only_changes_that_affect_participation_warn_the_players()
    {
        Assert.Empty(TournamentEditFields.NoticeOf(["name", "description", "maxTeams"]));
        Assert.Equal(new[] { "preço", "datas das inscrições" }, TournamentEditFields.NoticeOf(["registrationClosesAt", "entryFeeCents", "name"]));
        // «formato» aparece uma só vez mesmo que mudem vários campos do formato.
        Assert.Equal(new[] { "formato" }, TournamentEditFields.NoticeOf(["format", "hasThirdPlace", "tiebreakers"]));
    }

    [Theory]
    [InlineData("preço", "preço")]
    [InlineData("preço,local", "preço e local")]
    [InlineData("datas do torneio,preço,local", "datas do torneio, preço e local")]
    public void The_notice_lists_what_changed(string what, string expected)
    {
        var text = SuspensionTexts.Changed("Taça", what.Split(','));
        Assert.Contains($"«Taça» foi alterado pela organização: {expected}.", text);
    }
}
