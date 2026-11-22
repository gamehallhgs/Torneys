using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;

namespace GameHall.Api.Modules.Staff;

/// <summary>
/// Implementação de <see cref="IWebAuthn"/> sobre a biblioteca Fido2NetLib (v4). É o ÚNICO ficheiro que a conhece.
/// Configuração (RP ID, nome, origens) em <c>Staff:Passkeys</c>. Passkeys com verificação do utilizador obrigatória,
/// sem atestação (a chave pública basta) e só ES256/RS256.
/// </summary>
public sealed class Fido2WebAuthn(IFido2 fido2) : IWebAuthn
{
    public string BeginRegistration(byte[] userHandle, string name, string displayName, IReadOnlyList<byte[]> existingCredentialIds)
    {
        var options = fido2.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = userHandle, Name = name, DisplayName = displayName },
            ExcludeCredentials = existingCredentialIds.Select(id => new PublicKeyCredentialDescriptor(id)).ToList(),
            AuthenticatorSelection = new AuthenticatorSelection
            {
                ResidentKey = ResidentKeyRequirement.Preferred,
                UserVerification = UserVerificationRequirement.Required
            },
            AttestationPreference = AttestationConveyancePreference.None,
            PubKeyCredParams = [PubKeyCredParam.ES256, PubKeyCredParam.RS256]
        });

        return options.ToJson();
    }

    public async Task<NewPasskey?> FinishRegistrationAsync(
        string optionsJson, string attestationJson, Func<byte[], CancellationToken, Task<bool>> isCredentialIdUnique, CancellationToken ct)
    {
        try
        {
            var attestation = JsonSerializer.Deserialize<AuthenticatorAttestationRawResponse>(attestationJson);
            var options = CredentialCreateOptions.FromJson(optionsJson);
            if (attestation is null || options is null)
            {
                return null;
            }

            var result = await fido2.MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = attestation,
                OriginalOptions = options,
                IsCredentialIdUniqueToUserCallback = (args, token) => isCredentialIdUnique(args.CredentialId, token)
            }, ct);

            return new NewPasskey(result.Id, result.PublicKey, result.SignCount, result.AaGuid);
        }
        catch (Exception ex) when (ex is Fido2VerificationException or JsonException or FormatException)
        {
            return null;
        }
    }

    public string BeginAssertion(IReadOnlyList<byte[]> credentialIds)
    {
        var options = fido2.GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = credentialIds.Select(id => new PublicKeyCredentialDescriptor(id)).ToList(),
            UserVerification = UserVerificationRequirement.Required
        });

        return options.ToJson();
    }

    public async Task<PasskeyAssertion?> FinishAssertionAsync(
        string optionsJson, string assertionJson, byte[] storedPublicKey, uint storedSignCount,
        Func<byte[], byte[]?, bool> isOwner, CancellationToken ct)
    {
        try
        {
            var assertion = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(assertionJson);
            var options = AssertionOptions.FromJson(optionsJson);
            if (assertion is null || options is null)
            {
                return null;
            }

            var result = await fido2.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = assertion,
                OriginalOptions = options,
                StoredPublicKey = storedPublicKey,
                StoredSignatureCounter = storedSignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (args, token) => Task.FromResult(isOwner(args.CredentialId, args.UserHandle))
            }, ct);

            return new PasskeyAssertion(result.CredentialId, result.SignCount);
        }
        catch (Exception ex) when (ex is Fido2VerificationException or JsonException or FormatException)
        {
            return null;
        }
    }
}
