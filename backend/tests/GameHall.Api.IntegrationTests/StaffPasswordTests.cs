using GameHall.Api.Common;
using GameHall.Api.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>Fase 10b: hash do staff com pepper versionado e política de 14 caracteres (sem base de dados).</summary>
public class StaffPasswordTests
{
    private static StaffPasswordHasher Hasher(string pepper, int version, Dictionary<string, string>? old = null)
    {
        var options = Options.Create(new SecurityOptions { Pepper = pepper, PepperVersion = version, OldPeppers = old ?? new() });
        return new StaffPasswordHasher(new PasswordHasher(options), options);
    }

    [Fact]
    public void A_hash_carries_the_pepper_version_and_verifies_only_the_right_password()
    {
        var hasher = Hasher("pepper-um-0123456789", 1);

        var hash = hasher.Hash("uma-palavra-passe-longa");

        Assert.StartsWith("pp1:$argon2id$", hash);
        Assert.True(hasher.Verify("uma-palavra-passe-longa", hash));
        Assert.False(hasher.Verify("outra-palavra-passe-longa", hash));
        Assert.False(hasher.NeedsRehash(hash));
        Assert.False(hasher.Verify("x", "lixo"));
        Assert.False(hasher.Verify("x", "pp1:lixo"));
    }

    [Fact]
    public void Rotating_the_pepper_keeps_old_hashes_valid_and_asks_for_a_rehash()
    {
        var oldHasher = Hasher("pepper-um-0123456789", 1);
        var oldHash = oldHasher.Hash("uma-palavra-passe-longa");

        var rotated = Hasher("pepper-dois-0123456789", 2, new() { ["1"] = "pepper-um-0123456789" });

        Assert.True(rotated.Verify("uma-palavra-passe-longa", oldHash));
        Assert.True(rotated.NeedsRehash(oldHash));
        var newHash = rotated.Hash("uma-palavra-passe-longa");
        Assert.StartsWith("pp2:$argon2id$", newHash);
        Assert.False(rotated.NeedsRehash(newHash));
        Assert.True(rotated.Verify("uma-palavra-passe-longa", newHash));
    }

    [Fact]
    public void A_hash_from_an_unknown_pepper_version_never_verifies()
    {
        var hash = Hasher("pepper-um-0123456789", 1).Hash("uma-palavra-passe-longa");

        var withoutOld = Hasher("pepper-tres-0123456789", 3);

        Assert.False(withoutOld.Verify("uma-palavra-passe-longa", hash));
    }

    [Fact]
    public void The_player_and_staff_hashes_are_not_interchangeable()
    {
        var options = Options.Create(new SecurityOptions { Pepper = "pepper-um-0123456789" });
        var player = new PasswordHasher(options);
        var staff = new StaffPasswordHasher(player, options);

        Assert.False(staff.Verify("uma-palavra-passe-longa", player.Hash("uma-palavra-passe-longa")));
    }

    [Fact]
    public void Staff_passwords_need_fourteen_characters_while_players_keep_twelve()
    {
        Assert.Contains("too_short", PasswordPolicy.Validate("abcd-efgh-ij1", null, null, PasswordPolicy.StaffMinLength));   // 13
        Assert.DoesNotContain("too_short", PasswordPolicy.Validate("abcd-efgh-ij12", null, null, PasswordPolicy.StaffMinLength));   // 14
        Assert.DoesNotContain("too_short", PasswordPolicy.Validate("abcd-efgh-i1", null, null));   // 12: chega para jogadores
        Assert.Contains("14", PasswordPolicy.Describe("too_short", PasswordPolicy.StaffMinLength));
    }
}
