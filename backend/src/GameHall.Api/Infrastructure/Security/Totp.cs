using System.Security.Cryptography;
using System.Text;

namespace GameHall.Api.Infrastructure.Security;

/// <summary>
/// TOTP (RFC 6238) com HMAC-SHA1, 6 dígitos e intervalos de 30 s: o que a Google Authenticator, Microsoft
/// Authenticator, Authy, 1Password, etc. todas fazem. Funções puras (sem base de dados), testadas com os
/// vetores do próprio RFC.
/// </summary>
public static class Totp
{
    public const int PeriodSeconds = 30;
    public const int Digits = 6;
    public const int SecretBytes = 20;

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    public static long StepOf(DateTime utcNow) =>
        new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).ToUnixTimeSeconds() / PeriodSeconds;

    public static string Code(byte[] secret, long step, int digits = Digits)
    {
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(secret, counter);

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];

        var mod = 1;
        for (var i = 0; i < digits; i++)
        {
            mod *= 10;
        }

        return (binary % mod).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }

    /// <summary>
    /// Procura o código no intervalo atual e nos vizinhos (±<paramref name="window"/>, para relógios ligeiramente
    /// desfasados). Só aceita intervalos MAIORES que <paramref name="lastUsedStep"/>: o mesmo código nunca serve duas vezes.
    /// Devolve o intervalo que bateu certo, ou null.
    /// </summary>
    public static long? Validate(byte[] secret, string? submitted, DateTime utcNow, long? lastUsedStep, int window = 1)
    {
        if (submitted is null)
        {
            return null;
        }

        var clean = submitted.Replace(" ", "").Replace("-", "");
        if (clean.Length != Digits || !clean.All(char.IsAsciiDigit))
        {
            return null;
        }

        var current = StepOf(utcNow);
        long? match = null;

        // Percorre sempre todos os intervalos (sem sair ao primeiro) e compara em tempo constante.
        for (var s = current - window; s <= current + window; s++)
        {
            var expected = Encoding.ASCII.GetBytes(Code(secret, s));
            if (CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(clean)) &&
                (lastUsedStep is null || s > lastUsedStep))
            {
                match = s;
            }
        }

        return match;
    }

    public static string ToBase32(byte[] data)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        }

        return sb.ToString();
    }

    /// <summary>URI otpauth:// que as apps leem do código QR (o painel desenha o QR no browser: o segredo não passa por terceiros).</summary>
    public static string OtpAuthUri(string issuer, string account, byte[] secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}" +
        $"?secret={ToBase32(secret)}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={PeriodSeconds}";
}
