namespace GameHall.Api.Modules.Staff;

public sealed record NewPasskey(byte[] CredentialId, byte[] PublicKey, uint SignCount, Guid AaGuid);

public sealed record PasskeyAssertion(byte[] CredentialId, uint SignCount);

/// <summary>
/// A fronteira com a biblioteca de WebAuthn. Tudo o que é criptografia de passkeys (atestação, assinatura, origem,
/// RP ID, contador) vive atrás desta interface; o resto do sistema só conhece estes métodos. As funções devolvem
/// <c>null</c> quando a verificação falha (resposta inválida, desafio errado, origem errada...).
/// </summary>
public interface IWebAuthn
{
    /// <summary>Opções de registo (JSON para o browser; é também o que se guarda para verificar a resposta).</summary>
    string BeginRegistration(byte[] userHandle, string name, string displayName, IReadOnlyList<byte[]> existingCredentialIds);

    Task<NewPasskey?> FinishRegistrationAsync(
        string optionsJson, string attestationJson, Func<byte[], CancellationToken, Task<bool>> isCredentialIdUnique, CancellationToken ct);

    /// <summary>Opções de autenticação, com a verificação do utilizador (PIN/biometria) obrigatória.</summary>
    string BeginAssertion(IReadOnlyList<byte[]> credentialIds);

    Task<PasskeyAssertion?> FinishAssertionAsync(
        string optionsJson, string assertionJson, byte[] storedPublicKey, uint storedSignCount,
        Func<byte[], byte[]?, bool> isOwner, CancellationToken ct);
}
