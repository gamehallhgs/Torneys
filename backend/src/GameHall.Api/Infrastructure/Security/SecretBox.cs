using System.Security.Cryptography;
using System.Text;

namespace GameHall.Api.Infrastructure.Security;

/// <summary>
/// Cifra segredos pequenos (os segredos TOTP) com AES-256-GCM. A chave deriva (HKDF) de <c>Security:StaffMfaKey</c>,
/// uma chave PRÓPRIA, separada do pepper das palavras-passe. O texto guardado é <c>v1:base64(nonce|etiqueta|cifrado)</c>.
/// Os "dados associados" prendem o segredo ao seu registo: copiar o cifrado de uma linha para outra deixa de decifrar.
/// </summary>
public sealed class SecretBox
{
    private const string Version = "v1";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _key;

    public SecretBox(string key)
    {
        _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(key), 32,
            salt: null, info: Encoding.UTF8.GetBytes("gamehall-staff-mfa-secretbox-v1"));
    }

    public string Encrypt(byte[] plain, string associatedData)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(associatedData));

        var blob = new byte[NonceSize + TagSize + cipher.Length];
        nonce.CopyTo(blob, 0);
        tag.CopyTo(blob, NonceSize);
        cipher.CopyTo(blob, NonceSize + TagSize);
        return $"{Version}:{Convert.ToBase64String(blob)}";
    }

    /// <summary>Devolve null se o texto está adulterado, tem outra chave ou outros dados associados.</summary>
    public byte[]? TryDecrypt(string stored, string associatedData)
    {
        if (!stored.StartsWith(Version + ":", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var blob = Convert.FromBase64String(stored[(Version.Length + 1)..]);
            if (blob.Length < NonceSize + TagSize)
            {
                return null;
            }

            var plain = new byte[blob.Length - NonceSize - TagSize];
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(blob.AsSpan(0, NonceSize), blob.AsSpan(NonceSize + TagSize), blob.AsSpan(NonceSize, TagSize),
                plain, Encoding.UTF8.GetBytes(associatedData));
            return plain;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
