using Fido2NetLib;
using GameHall.Api.Common;
using Microsoft.Extensions.Options;
using GameHall.Api.Infrastructure.Email;
using GameHall.Api.Infrastructure.Push;
using GameHall.Api.Infrastructure.Security;
using GameHall.Api.Modules.Images;
using GameHall.Api.Modules.Payments;
using GameHall.Api.Modules.Auth;
using GameHall.Api.Modules.Games;
using GameHall.Api.Modules.Geo;
using GameHall.Api.Modules.Legal;
using GameHall.Api.Modules.Me;
using GameHall.Api.Modules.Notifications;
using GameHall.Api.Modules.Staff;
using GameHall.Api.Modules.Teams;
using GameHall.Api.Modules.Tournaments;
using GameHall.Api.Modules.Voting;

namespace GameHall.Api;

/// <summary>
/// Um sítio só para ver (e mudar) o que cada módulo regista: serviços, tarefas em segundo plano e rotas.
/// Para criar um módulo novo (ex.: gestor, árbitro, pagamentos): pasta em Modules/, um método AddXModule aqui
/// e um MapXModule com as rotas. Os módulos falam entre si por serviços/lojas, nunca por SQL de outro módulo.
/// </summary>
public static class ModuleRegistration
{
    public static IServiceCollection AddAuthModule(this IServiceCollection s)
    {
        s.AddSingleton<AuthStore>();
        s.AddSingleton<UsernameStore>();
        s.AddSingleton<PasswordHasher>();
        s.AddSingleton<TokenService>();
        s.AddSingleton<IEmailSender, SmtpEmailSender>();
        s.AddScoped<AuthService>();
        return s;
    }

    public static IServiceCollection AddStaffModule(this IServiceCollection s, IConfiguration config)
    {
        s.AddSingleton<StaffPasswordHasher>();
        s.AddSingleton(sp => new SecretBox(sp.GetRequiredService<IOptions<SecurityOptions>>().Value.StaffMfaKey));
        s.AddSingleton<StaffStore>();
        s.AddFido2(o =>
        {
            // Lido aqui para não depender da ordem dos serviços: Staff:Passkeys (ver PasskeyOptions).
            var p = config.GetSection(StaffOptions.Section).GetSection("Passkeys").Get<PasskeyOptions>() ?? new PasskeyOptions();
            o.ServerDomain = p.RpId;
            o.ServerName = p.RpName;
            o.Origins = new HashSet<string>(p.Origins);
        });
        s.AddScoped<IWebAuthn, Fido2WebAuthn>(); // IFido2 é scoped: quem o consome não pode ser singleton
        s.AddSingleton<StaffMfaStore>();
        s.AddScoped<StaffPasskeyService>();
        s.AddOptions<StorageOptions>().BindConfiguration("Storage");
        s.AddSingleton<IImageStorage, LocalImageStorage>();
        s.AddSingleton<StaffAudit>();
        s.AddSingleton<StaffMfaService>();
        s.AddSingleton<StaffSettingsProvider>();
        s.AddSingleton<StaffSessionService>();
        s.AddScoped<StaffAuthService>();
        // Pedidos com aprovação por dois admins (12a). O serviço é scoped por segurança de tempos de vida; as ações não têm estado.
        s.AddSingleton<IStaffRequestAction, MfaResetAction>();
        s.AddSingleton<IStaffRequestAction, AdminDisableAction>();
        s.AddSingleton<IStaffRequestAction, ManagerTransferAction>();
        s.AddSingleton<IStaffRequestAction, ClubSuspendAction>();
        s.AddSingleton<IStaffRequestAction, ClubReactivateAction>();
        s.AddSingleton<IStaffRequestAction, TournamentSuspendAction>();
        s.AddSingleton<IStaffRequestAction, TournamentResumeAction>();
        s.AddSingleton<IStaffRequestAction, TournamentCancelAction>();
        s.AddSingleton<IStaffRequestAction, SettingsChangeAction>();
        s.AddSingleton<IStaffRequestAction, VenueRestoreAction>();
        s.AddSingleton<IStaffRequestAction, TournamentPublishAction>();
        s.AddSingleton<IStaffRequestAction, TournamentSuspendRequestAction>();
        s.AddSingleton<IStaffRequestAction, TournamentCancelRequestAction>();
        s.AddSingleton<IStaffRequestAction, TournamentDatesChangeAction>();
        s.AddSingleton<StaffInvitationMailer>();
        s.AddScoped<StaffRequestService>();
        s.AddScoped<ClubAdminService>();
        return s;
    }

    public static IServiceCollection AddLegalModule(this IServiceCollection s)
    {
        s.AddSingleton<LegalDocuments>();
        return s;
    }

    public static IServiceCollection AddTournamentsModule(this IServiceCollection s)
    {
        s.AddSingleton<TournamentStore>();
        s.AddHostedService<TournamentLifecycleService>();
        return s;
    }

    public static IServiceCollection AddGamesModule(this IServiceCollection s)
    {
        s.AddSingleton<GameStore>();
        s.AddSingleton<GameStartingService>();
        s.AddHostedService(sp => sp.GetRequiredService<GameStartingService>());
        return s;
    }

    public static IServiceCollection AddTeamsModule(this IServiceCollection s)
    {
        s.AddSingleton<TeamStore>();
        s.AddSingleton<IPaymentProvider, FakePaymentProvider>();
        s.AddScoped<TeamService>();
        s.AddSingleton<ReservationService>();
        s.AddHostedService<ReservationWorker>();
        s.AddHostedService<RegistrationLifecycleService>();
        s.AddSingleton<DateConfirmationService>();
        s.AddSingleton<TournamentDecisionService>();
        s.AddHostedService(sp => sp.GetRequiredService<TournamentDecisionService>());
        return s;
    }

    public static IServiceCollection AddVotingModule(this IServiceCollection s)
    {
        s.AddSingleton<VotingStore>();
        s.AddScoped<VotingService>();
        s.AddSingleton<VotingNotificationService>();
        s.AddHostedService(sp => sp.GetRequiredService<VotingNotificationService>());
        return s;
    }

    public static IServiceCollection AddNotificationsModule(this IServiceCollection s)
    {
        s.AddSingleton<NotificationStore>();
        s.AddSingleton<NotificationDispatcher>();
        s.AddHostedService(sp => sp.GetRequiredService<NotificationDispatcher>());
        return s;
    }

    public static WebApplication MapModules(this WebApplication app)
    {
        app.MapLegalEndpoints();
        app.MapAuthEndpoints();
        app.MapStaffEndpoints();
        app.MapMeEndpoints();
        app.MapUsernameEndpoints();
        app.MapTournamentEndpoints();
        app.MapGameEndpoints();
        app.MapVotingEndpoints();
        app.MapGeoEndpoints();
        app.MapTeamEndpoints();
        app.MapTeamContestEndpoints();
        app.MapDateConfirmationEndpoints();
        app.MapNotificationEndpoints();
        return app;
    }
}
