using Xunit;
using System.Net;
using GameHall.Api.Infrastructure.Push;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Voting;

namespace GameHall.Api.Tests;

/// <summary>Quem recebe o quê: push só nos tipos combinados, email em três, votação só na app.</summary>
public class DeliveryRulesTests
{
    [Fact]
    public void Push_is_exactly_the_agreed_types()
    {
        Assert.Equivalent(
            new[]
            {
                "team_invite", "join_request", "team_confirmed", "slot_reserved", "reservation_expiring",
                "reservation_expired", "game_starting", "game_changed", "tournament_suspended", "tournament_resumed", "tournament_cancelled", "tournament_changed", "tournament_removed", "dates_confirmation", "team_excluded", "team_contest_decided"
            },
            NotificationTypes.PushTypes);
    }

    [Fact]
    public void Email_is_expiring_confirmed_slot_reserved_and_tournament_suspension()
    {
        Assert.Equivalent(
            new[] { "reservation_expiring", "team_confirmed", "slot_reserved", "tournament_suspended", "tournament_resumed", "tournament_cancelled", "team_excluded", "team_contest_decided" },
            NotificationTypes.EmailTypes);
    }

    [Theory]
    [InlineData("voting_opened")]
    [InlineData("voting_second_round")]
    [InlineData("voting_results")]
    public void Voting_never_leaves_the_app(string type)
    {
        Assert.DoesNotContain(type, NotificationTypes.PushTypes);
        Assert.DoesNotContain(type, NotificationTypes.EmailTypes);
        Assert.Contains(type, NotificationTypes.InfoTypes);
    }

    [Fact]
    public void A_changed_tournament_goes_to_the_app_and_push_but_not_email()
    {
        Assert.Contains("tournament_changed", NotificationTypes.InfoTypes);
        Assert.Contains("tournament_changed", NotificationTypes.PushTypes);
        Assert.DoesNotContain("tournament_changed", NotificationTypes.EmailTypes);
        Assert.Contains("tournament_removed", NotificationTypes.InfoTypes);
        Assert.Contains("tournament_removed", NotificationTypes.PushTypes);
        Assert.DoesNotContain("tournament_removed", NotificationTypes.EmailTypes);
        Assert.Contains("dates_confirmation", NotificationTypes.InfoTypes);
        Assert.Contains("dates_confirmation", NotificationTypes.PushTypes);
        Assert.DoesNotContain("dates_confirmation", NotificationTypes.EmailTypes);
    }

    [Fact]
    public void Email_types_are_a_subset_of_push_types()
    {
        Assert.All(NotificationTypes.EmailTypes, t => Assert.Contains(t, NotificationTypes.PushTypes));
    }

    [Theory]
    [InlineData(new string[0], "sem votos")]
    [InlineData(new[] { "Ana" }, "Ana")]
    [InlineData(new[] { "Ana", "Rui" }, "Ana e Rui (empate)")]
    [InlineData(new[] { "Ana", "Rui", "Bruno" }, "Ana, Rui e Bruno (empate)")]
    public void Winners_text(string[] names, string expected) => Assert.Equal(expected, VotingTexts.Winners(names));

    [Fact]
    public void Results_text_names_the_winners_and_skips_empty_categories()
    {
        var both = VotingTexts.Results("Taça X", ["Ana"], ["Bruno"]);
        Assert.Contains("Melhor jogador: Ana", both);
        Assert.Contains("Melhor guarda-redes: Bruno", both);

        var onlyPlayer = VotingTexts.Results("Taça X", ["Ana"], []);
        Assert.DoesNotContain("guarda-redes", onlyPlayer);
    }

    [Fact]
    public void Push_texts_are_short_and_name_who_and_where()
    {
        Assert.Equal("Rui convidou-te para a equipa Tubarões.", PushTexts.Invite("Rui", "Tubarões"));
        Assert.Equal("Rui quer entrar na equipa Tubarões.", PushTexts.Request("Rui", "Tubarões"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}", true)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"status":"INVALID_ARGUMENT","message":"The registration token is not a valid FCM registration token"}}""", true)]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"details":[{"errorCode":"UNREGISTERED"}]}}""", true)]
    [InlineData(HttpStatusCode.InternalServerError, "oops", false)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"status":"INVALID_ARGUMENT","message":"Invalid JSON payload"}}""", false)]
    public void Dead_tokens_are_detected(HttpStatusCode status, string body, bool dead) =>
        Assert.Equal(dead, FcmPushSender.IsDeadToken(status, body));

    [Fact]
    public void A_team_exclusion_goes_to_the_app_push_and_email_and_says_why()
    {
        Assert.Contains("team_excluded", NotificationTypes.InfoTypes);
        Assert.Contains("team_excluded", NotificationTypes.PushTypes);
        Assert.Contains("team_excluded", NotificationTypes.EmailTypes);
        Assert.Equal(30, TeamExclusionNotices.UndoSeconds);

        var text = ExclusionTexts.TeamExcluded("Taça", "Águias", " Jogador duplicado ", "Regra 4");
        Assert.Contains("«Águias»", text);
        Assert.Contains("Motivo: Jogador duplicado.", text);
        Assert.Contains("Regra violada: Regra 4.", text);
        Assert.Contains("contacta a GameHall", text);
        Assert.DoesNotContain("Regra violada", ExclusionTexts.TeamExcluded("Taça", "Águias", "Motivo", null));
    }

    [Fact]
    public void The_contest_answer_goes_to_the_app_push_and_email_and_quotes_the_admins_reply()
    {
        Assert.Contains("team_contest_decided", NotificationTypes.InfoTypes);
        Assert.Contains("team_contest_decided", NotificationTypes.PushTypes);
        Assert.Contains("team_contest_decided", NotificationTypes.EmailTypes);
        Assert.Equal(7, GameHall.Api.Modules.Teams.TeamContestEndpoints.ContestDays);

        var accepted = ContestTexts.Accepted("Taça", "Águias", 1250, " Foi um erro. ");
        Assert.Contains("foi aceite", accepted);
        Assert.Contains("12,50", accepted);
        Assert.Contains("Resposta da GameHall: Foi um erro.", accepted);
        Assert.DoesNotContain("reembolsada (", ContestTexts.Accepted("Taça", "Águias", 0, "Ok"));
        var rejected = ContestTexts.Rejected("Taça", "Águias", "A regra foi violada.");
        Assert.Contains("foi rejeitada", rejected);
        Assert.Contains("A exclusão mantém-se", rejected);
    }
}
