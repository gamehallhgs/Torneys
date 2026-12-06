namespace GameHall.Api.Infrastructure.Email;

/// <summary>Emails em texto simples (sem HTML: mais seguros e sem rastreio).</summary>
public static class EmailTemplates
{
    public static (string Subject, string Body) VerifyEmail(string name, string code, int minutes) => (
        "O teu código de verificação GameHall",
        $"""
        Olá {name},

        O teu código de verificação é: {code}

        O código expira em {minutes} minutos. Se não criaste uma conta no GameHall Torneios, ignora este email.
        """);

    public static (string Subject, string Body) AlreadyRegistered(string name) => (
        "Tentativa de registo com o teu email",
        $"""
        Olá {name},

        Alguém tentou criar uma conta no GameHall Torneios com este email, mas já existe uma conta associada.

        Se foste tu, inicia sessão normalmente ou usa "Esqueci-me da palavra-passe". Se não foste tu, podes ignorar esta mensagem.
        """);

    public static (string Subject, string Body) ResetPassword(string name, string code, int minutes) => (
        "Código para repor a palavra-passe",
        $"""
        Olá {name},

        Recebemos um pedido para repor a palavra-passe da tua conta. O teu código é: {code}

        O código expira em {minutes} minutos. Se não fizeste este pedido, ignora este email: a tua palavra-passe não foi alterada.
        """);

    public static (string Subject, string Body) PasswordChanged(string name) => (
        "A tua palavra-passe foi alterada",
        $"""
        Olá {name},

        A palavra-passe da tua conta GameHall foi alterada e todas as sessões foram terminadas.

        Se não foste tu, repõe a palavra-passe de imediato e contacta o suporte.
        """);

    public static (string Subject, string Body) AccountLocked(string name, int minutes) => (
        "A tua conta foi bloqueada temporariamente",
        $"""
        Olá {name},

        Houve várias tentativas falhadas de início de sessão na tua conta. Por segurança, bloqueámo-la durante {minutes} minutos.

        Se não foste tu, considera repor a palavra-passe.
        """);

    public static (string Subject, string Body) StaffLoginCode(string name, string code, int minutes) => (
        "O teu código de acesso ao painel GameHall",
        $"""
        Olá {name},

        O teu código de acesso ao painel é: {code}

        O código expira em {minutes} minutos e só pode ser usado uma vez. Se não foste tu a pedi-lo, alguém conhece a tua palavra-passe: altera-a e avisa o teu clube.
        """);

    public static (string Subject, string Body) StaffRequestOpened(string adminName, string requesterName, string action, string reason, int hours) => (
        "Pedido por aprovar no painel GameHall",
        $"""
        Olá {adminName},

        {requesterName} pediu para {action}.

        Motivo indicado: {reason}

        Este pedido precisa da aprovação de outro administrador (tu). Abre o painel, confirma a tua identidade e aprova ou rejeita.
        Expira em {hours} horas. Se não reconheces este pedido, rejeita-o e fala com {requesterName}.
        """);

    public static (string Subject, string Body) TeamContestOpened(string adminName, string teamName, string tournament, string leader, string message) => (
        "Nova contestação de uma equipa excluída",
        $"""
        Olá {adminName},

        {leader}, líder da equipa «{teamName}», contestou a exclusão do torneio «{tournament}».

        Texto da contestação:
        {message}

        Abre o painel (Contestações): um administrador propõe a decisão e outro confirma.
        """);

    public static (string Subject, string Body) TeamContestProposed(string adminName, string proposer, string teamName, string tournament, bool accept) => (
        "Contestação por confirmar no painel GameHall",
        $"""
        Olá {adminName},

        {proposer} propôs {(accept ? "ACEITAR" : "REJEITAR")} a contestação da equipa «{teamName}» (torneio «{tournament}»).

        Falta a confirmação de outro administrador (tu): abre o painel, em Contestações, confirma a tua identidade e confirma ou contraria.
        """);

    public static (string Subject, string Body) StaffRequestDecided(string name, string action, bool approved, string? note)
    {
        var result = approved ? "aceite por um administrador. Já podes ver o resultado no painel." : "rejeitado por um administrador.";
        var extra = string.IsNullOrWhiteSpace(note) ? "" : "Nota do administrador: " + note;
        return (
            approved ? "O teu pedido foi aceite no painel GameHall" : "O teu pedido foi rejeitado no painel GameHall",
            $"""
            Olá {name},

            O teu pedido para {action} foi {result}

            {extra}
            """);
    }

    public static (string Subject, string Body) VenueArchivedByAdmin(string name, string venue, string reason) => (
        "Um local do teu clube foi arquivado por um administrador",
        $"""
        Olá {name},

        Um administrador do GameHall arquivou o local «{venue}» do teu clube.

        Motivo indicado: {reason}

        O local deixa de poder ser escolhido em novos torneios. Para o recuperares, abre o painel, vai a «Locais» e usa «Pedir recuperação»: um administrador vai analisar o pedido.
        """);

    public static (string Subject, string Body) ManagerInvitation(string clubName, string link, int hours) => (
        $"Convite para gerir o clube {clubName} no GameHall",
        $"""
        Olá,

        Foste convidado(a) para ser o gestor do clube {clubName} no painel do GameHall Torneios.

        Abre esta ligação para escolheres o teu nome e a tua palavra-passe e configurares a segurança da conta:
        {link}

        A ligação é pessoal, só pode ser usada uma vez e expira em {hours} horas. Se não esperavas este convite, ignora esta mensagem.
        """);

    public static (string Subject, string Body) ManagerTransferInvitation(string clubName, string link, int hours) => (
        $"A conta de gestor do clube {clubName} foi transferida para ti",
        $"""
        Olá,

        A GameHall transferiu para ti a conta de gestor do clube {clubName} no painel do GameHall Torneios.

        Abre esta ligação para escolheres o teu nome e a tua palavra-passe e configurares a segurança da conta:
        {link}

        A ligação é pessoal, só pode ser usada uma vez e expira em {hours} horas. Se não esperavas este email, ignora-o e avisa a GameHall.
        """);

    public static (string Subject, string Body) AccountDeleted(string name) => (
        "A tua conta foi eliminada",
        $"""
        Olá {name},

        Confirmamos que a tua conta no GameHall Torneios foi eliminada e os teus dados pessoais foram anonimizados.
        """);

    public static (string Subject, string Body) TournamentAwaitingDecision(string tournamentName, DateTime deadlineUtc) => (
        $"O torneio «{tournamentName}» precisa da tua decisão",
        $"""
        Olá,

        As inscrições do torneio «{tournamentName}» terminaram sem o número mínimo de equipas confirmadas. As equipas que não chegaram a fechar foram eliminadas.

        Tens até {deadlineUtc:dd/MM/yyyy HH:mm} (UTC) para decidires, no painel:
        - prolongar as inscrições (dentro do limite permitido pela data de início do torneio); ou
        - pedir o cancelamento com reembolso (decidido pela GameHall).

        Se não decidires, o torneio é cancelado automaticamente nessa data e os reembolsos a quem já pagou ficam registados.
        """);

    public static (string Subject, string Body) TournamentDecisionReminder(string tournamentName, int daysPassed, int daysLeft, DateTime deadlineUtc) => (
        $"Lembrete: o torneio «{tournamentName}» continua à espera da tua decisão",
        $"""
        Olá,

        Já passaram {daysPassed} dias desde o fim das inscrições do torneio «{tournamentName}», que não atingiu o número mínimo de equipas. Faltam {daysLeft} dia(s) para o cancelamento automático ({deadlineUtc:dd/MM/yyyy HH:mm} UTC).

        No painel podes prolongar as inscrições ou pedir o cancelamento com reembolso.
        """);
}
