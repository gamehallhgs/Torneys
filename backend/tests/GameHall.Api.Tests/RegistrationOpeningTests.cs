using GameHall.Api.Modules.Payments;
using GameHall.Api.Modules.Teams;
using GameHall.Api.Modules.Tournaments;
using Xunit;

namespace GameHall.Api.Tests;

public class RegistrationOpeningTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("registration_open", false, 1, "registration_not_open")] // publicado, abre daqui a 1 h
    [InlineData("registration_open", false, -1, "registration_open")]    // já abriu
    [InlineData("registration_open", false, null, "registration_open")]  // sem data: abre logo
    [InlineData("registration_open", true, 1, "suspended")]              // suspenso sobrepõe-se
    [InlineData("registration_closed", false, 1, "registration_closed")] // só o estado «aberto» é afetado
    [InlineData("ongoing", false, 1, "ongoing")]
    public void Effective_status_follows_the_opening_date(string status, bool suspended, int? opensInHours, string expected)
    {
        DateTime? opens = opensInHours is { } h ? Now.AddHours(h) : null;
        Assert.Equal(expected, TournamentRules.EffectiveStatus(status, suspended, opens, Now));
    }

    [Fact]
    public void Nobody_can_create_a_team_before_registrations_open()
    {
        Assert.Equal("registration_closed", TournamentRules.WhyCannotCreateTeam("registration_not_open", 0, 8, 13, null, 30));
        Assert.Null(TournamentRules.WhyCannotCreateTeam("registration_open", 0, 8, 13, null, 30));
    }

    [Fact]
    public void Team_rows_use_the_same_rule()
    {
        var gate = new TournamentGateRow { Status = "registration_open", RegistrationOpensAt = DateTime.UtcNow.AddHours(2) };
        Assert.Equal("registration_not_open", gate.EffectiveStatus);
        var team = new TeamInfoRow { TournamentStatus = "registration_open", RegistrationOpensAt = DateTime.UtcNow.AddHours(-2) };
        Assert.Equal("registration_open", team.EffectiveStatus);
    }

    [Fact]
    public async Task The_fake_payment_provider_accepts_and_gives_a_reference()
    {
        var ok = await new FakePaymentProvider().ChargeAsync(new PaymentRequest(Guid.NewGuid(), Guid.NewGuid(), 500, "x"), default);
        Assert.True(ok.Succeeded);
        Assert.StartsWith("fake-", ok.Reference);
        Assert.False((await new FakePaymentProvider().ChargeAsync(new PaymentRequest(Guid.NewGuid(), Guid.NewGuid(), -1, "x"), default)).Succeeded);
    }
}
