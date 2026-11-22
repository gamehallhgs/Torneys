namespace GameHall.Api.Common;

public sealed class JwtOptions
{
    public const string Section = "Jwt";

    public string Issuer { get; set; } = "gamehall";
    public string Audience { get; set; } = "gamehall-app";
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
    public int RefreshFamilyMaxDays { get; set; } = 90;
}

public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>Segredo do servidor usado para "temperar" palavras-passe e assinar códigos/IPs (HMAC).</summary>
    public string Pepper { get; set; } = "";

    /// <summary>Versão do pepper atual. Guardada nos hashes do staff para permitir rodar o pepper sem perder logins.</summary>
    public int PepperVersion { get; set; } = 1;

    /// <summary>Peppers antigos por versão (ex.: "1": "segredo-antigo"). Os hashes do staff com versão antiga continuam a validar e são refeitos no login.</summary>
    public Dictionary<string, string> OldPeppers { get; set; } = new();
    /// <summary>
    /// Chave PRÓPRIA do MFA do staff (separada do pepper): cifra os segredos TOTP (AES-GCM) e assina os códigos de
    /// recuperação e de email. Se mudar, os TOTP já registados deixam de funcionar (é preciso `make staff-reset-mfa`).
    /// </summary>
    public string StaffMfaKey { get; set; } = "";

    /// <summary>Erros de MFA numa sessão antes de ela ser terminada (e a conta bloqueada LockoutMinutes).</summary>
    public int MfaMaxFailures { get; set; } = 5;
    public bool CheckPwnedPasswords { get; set; } = true;
    public bool TrustProxyHeaders { get; set; } = false;
    public int MinimumAge { get; set; } = 13;
    public int MaxFailedLogins { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public int EmailCodeMinutes { get; set; } = 15;
    public int EmailCodeMaxAttempts { get; set; } = 5;
    public int EmailResendSeconds { get; set; } = 60;
}

public sealed class StaffOptions
{
    public const string Section = "Staff";

    /// <summary>Origens do painel (ex.: https://gestao.gamehall.pt). Pedidos de escrita ao staff sem uma destas origens são recusados.</summary>
    public string[] AllowedOrigins { get; set; } = [];

    public PasskeyOptions Passkeys { get; set; } = new();
}

/// <summary>
/// Passkeys (WebAuthn). <c>RpId</c> é o domínio a que as passkeys ficam presas: em produção TEM de ser
/// <c>gestao.gamehall.pt</c> (mudá-lo depois invalida todas as passkeys registadas). Em desenvolvimento usa-se
/// <c>localhost</c>, e as passkeys registadas aí são descartáveis.
/// </summary>
public sealed class PasskeyOptions
{
    public string RpId { get; set; } = "localhost";
    public string RpName { get; set; } = "GameHall Gestão";
    public string[] Origins { get; set; } = [];
    public int MaxPerAccount { get; set; } = 5;
}

public sealed class SmtpOptions
{
    public const string Section = "Smtp";

    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1025;
    public bool UseTls { get; set; } = false;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "no-reply@gamehall.local";
    public string FromName { get; set; } = "GameHall Torneios";
}

public sealed class LegalOptions
{
    public const string Section = "Legal";

    /// <summary>Sobe a versão sempre que o texto muda de forma relevante: os utilizadores terão de voltar a aceitar.</summary>
    public string TermsVersion { get; set; } = "1.0.0";
    public string PrivacyVersion { get; set; } = "1.0.0";
}
