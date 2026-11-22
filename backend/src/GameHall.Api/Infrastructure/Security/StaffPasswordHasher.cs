using System.Globalization;
using System.Text;
using GameHall.Api.Common;
using Microsoft.Extensions.Options;

namespace GameHall.Api.Infrastructure.Security;

/// <summary>
/// Hash das palavras-passe do staff: o mesmo Argon2id dos jogadores, mas o hash guardado leva a
/// <b>versão do pepper</b> à frente: <c>pp1:$argon2id$v=19$m=65536,t=3,p=2$sal$hash</c>.
/// Assim, para rodar o pepper basta passar o antigo para <c>Security:OldPeppers</c> (com a sua versão),
/// subir <c>Security:PepperVersion</c> e pôr o novo em <c>Security:Pepper</c>: os hashes antigos continuam a
/// validar e são refeitos com o pepper novo no próximo login.
/// </summary>
public sealed class StaffPasswordHasher
{
    private const string Prefix = "pp";

    private readonly PasswordHasher _inner;
    private readonly int _currentVersion;
    private readonly Dictionary<int, byte[]> _peppers = new();

    public StaffPasswordHasher(PasswordHasher inner, IOptions<SecurityOptions> options)
    {
        _inner = inner;
        var o = options.Value;
        _currentVersion = o.PepperVersion;

        foreach (var (key, secret) in o.OldPeppers)
        {
            if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) &&
                version != _currentVersion && !string.IsNullOrEmpty(secret))
            {
                _peppers[version] = Encoding.UTF8.GetBytes(secret);
            }
        }

        // O pepper atual ganha sempre à tabela de antigos.
        _peppers[_currentVersion] = Encoding.UTF8.GetBytes(o.Pepper);
    }

    public string Hash(string password) =>
        $"{Prefix}{_currentVersion.ToString(CultureInfo.InvariantCulture)}:{_inner.Hash(password, _peppers[_currentVersion])}";

    public bool Verify(string password, string stored)
    {
        if (!TryParse(stored, out var version, out var argon) || !_peppers.TryGetValue(version, out var pepper))
        {
            return false;
        }

        return _inner.Verify(password, argon, pepper);
    }

    /// <summary>Gasta o mesmo tempo que uma verificação real (conta inexistente ou bloqueada).</summary>
    public void VerifyDummy(string password) => _inner.VerifyDummy(password);

    /// <summary>True se o pepper é de uma versão antiga ou os parâmetros do Argon2id ficaram fracos.</summary>
    public bool NeedsRehash(string stored) =>
        !TryParse(stored, out var version, out var argon) || version != _currentVersion || _inner.NeedsRehash(argon);

    private static bool TryParse(string stored, out int version, out string argon)
    {
        version = 0;
        argon = "";

        var colon = stored.IndexOf(':');
        if (colon <= Prefix.Length || !stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(stored.AsSpan(Prefix.Length, colon - Prefix.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out version))
        {
            return false;
        }

        argon = stored[(colon + 1)..];
        return true;
    }
}
