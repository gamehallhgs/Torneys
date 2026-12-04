using GameHall.Api.Modules.Staff;
using GameHall.Api.Modules.Tournaments;
using Xunit;

namespace GameHall.Api.Tests;

/// <summary>13d-2: regras das novas datas de um torneio.</summary>
public class TournamentDateRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    /// <summary>Fim das inscrições no limite permitido para um início a 10/12.</summary>
    private static DateTime CloseFor(DateOnly start) => TournamentRules.LatestRegistrationClose(start);

    [Fact]
    public void Valid_dates_have_no_errors()
    {
        var start = new DateOnly(2026, 12, 10);
        Assert.Empty(TournamentDateRules.Validate(start, start.AddDays(2), CloseFor(start).AddDays(-3), Today));
    }

    [Fact]
    public void The_start_must_be_in_the_future()
    {
        var f = TournamentDateRules.Validate(Today, Today.AddDays(1), DateTime.UtcNow.AddDays(-5), Today);
        Assert.True(f.ContainsKey("startsOn"));
        Assert.Contains("futuro", f["startsOn"][0]);
    }

    [Fact]
    public void The_end_cannot_be_before_the_start_but_can_be_the_same_day()
    {
        var start = new DateOnly(2026, 12, 10);
        var close = CloseFor(start).AddDays(-3);
        Assert.True(TournamentDateRules.Validate(start, start.AddDays(-1), close, Today).ContainsKey("endsOn"));
        Assert.Empty(TournamentDateRules.Validate(start, start, close, Today));
    }

    [Fact]
    public void The_start_must_respect_the_registration_close_rule()
    {
        // inscrições a fechar a 8/12 às 12:00; um início a 9/12 já não cumpre (limite = 23:59 de 7/12)
        var closes = TournamentRules.LisbonToUtc(new DateOnly(2026, 12, 8), new TimeOnly(12, 0));
        Assert.True(TournamentDateRules.Validate(new DateOnly(2026, 12, 9), new DateOnly(2026, 12, 9), closes, Today).ContainsKey("startsOn"));
        Assert.Empty(TournamentDateRules.Validate(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10), closes, Today));
    }

    [Fact]
    public void Missing_dates_are_reported()
    {
        var f = TournamentDateRules.Validate(null, null, DateTime.UtcNow, Today);
        Assert.True(f.ContainsKey("startsOn") && f.ContainsKey("endsOn"));
    }

    [Fact]
    public void The_texts_name_the_tournament_and_the_range()
    {
        Assert.Equal("10/12/2026", TournamentDateRules.Range(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10)));
        Assert.Equal("10/12/2026 a 12/12/2026", TournamentDateRules.Range(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 12)));
        Assert.Contains("Taça", DateChangeTexts.Changed("Taça", "a", "b"));
        Assert.Contains("reembolso total", DateChangeTexts.Confirm("Taça", "Leões", "a", "b", DateTime.UtcNow.AddHours(48)));
        Assert.Contains("não confirmou", DateChangeTexts.Left("Taça", "Leões", true));
    }
}
