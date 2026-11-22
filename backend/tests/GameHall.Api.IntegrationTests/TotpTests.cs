using System.Text;
using GameHall.Api.Infrastructure.Security;
using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>Fase 10c: TOTP (vetores oficiais do RFC 6238) e cifra dos segredos. Não precisam de base de dados.</summary>
public class TotpTests
{
    private static readonly byte[] Rfc = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void Matches_the_rfc_6238_test_vectors(long unixSeconds, string expected) =>
        Assert.Equal(expected, Totp.Code(Rfc, unixSeconds / 30, digits: 8));

    [Fact]
    public void Base32_matches_the_rfc_secret() =>
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.ToBase32(Rfc));

    [Fact]
    public void Accepts_neighbour_steps_but_not_far_ones_and_never_the_same_step_twice()
    {
        var now = new DateTime(2026, 11, 19, 12, 0, 10, DateTimeKind.Utc);
        var step = Totp.StepOf(now);

        Assert.Equal(step, Totp.Validate(Rfc, Totp.Code(Rfc, step), now, null));
        Assert.Equal(step - 1, Totp.Validate(Rfc, Totp.Code(Rfc, step - 1), now, null));
        Assert.Equal(step + 1, Totp.Validate(Rfc, Totp.Code(Rfc, step + 1), now, null));
        Assert.Null(Totp.Validate(Rfc, Totp.Code(Rfc, step + 3), now, null));
        Assert.Null(Totp.Validate(Rfc, Totp.Code(Rfc, step - 3), now, null));

        // código já usado (ou mais antigo que o último aceite) é recusado
        Assert.Null(Totp.Validate(Rfc, Totp.Code(Rfc, step), now, step));
        Assert.Null(Totp.Validate(Rfc, Totp.Code(Rfc, step - 1), now, step));
        Assert.Equal(step + 1, Totp.Validate(Rfc, Totp.Code(Rfc, step + 1), now, step));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    public void Rejects_malformed_codes(string? code) =>
        Assert.Null(Totp.Validate(Rfc, code, DateTime.UtcNow, null));

    [Fact]
    public void Accepts_codes_typed_with_a_space_or_a_dash()
    {
        var now = DateTime.UtcNow;
        var code = Totp.Code(Rfc, Totp.StepOf(now));

        Assert.NotNull(Totp.Validate(Rfc, code[..3] + " " + code[3..], now, null));
        Assert.NotNull(Totp.Validate(Rfc, code[..3] + "-" + code[3..], now, null));
    }

    [Fact]
    public void Secret_box_round_trips_and_refuses_tampering_other_keys_and_other_records()
    {
        var box = new SecretBox("uma-chave-de-teste-com-mais-de-32-caracteres");
        var enc = box.Encrypt(Rfc, "registo-1");

        Assert.DoesNotContain("12345678901234567890", enc);
        Assert.Equal(Rfc, box.TryDecrypt(enc, "registo-1"));
        Assert.Null(box.TryDecrypt(enc, "registo-2"));
        Assert.Null(new SecretBox("outra-chave-de-teste-com-mais-de-32-caracteres").TryDecrypt(enc, "registo-1"));

        var bytes = Convert.FromBase64String(enc[3..]);
        bytes[^1] ^= 1;
        Assert.Null(box.TryDecrypt("v1:" + Convert.ToBase64String(bytes), "registo-1"));
        Assert.Null(box.TryDecrypt("lixo", "registo-1"));
        Assert.NotEqual(enc, box.Encrypt(Rfc, "registo-1"));   // nonce novo de cada vez
    }
}
