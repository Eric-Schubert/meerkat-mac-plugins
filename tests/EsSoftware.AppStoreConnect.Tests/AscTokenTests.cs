using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using EsSoftware.MacDev.Tests;

namespace EsSoftware.AppStoreConnect.Tests;

public sealed class AscTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_token_is_signed_with_the_key_as_apple_asks()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentials = new AscCredentials(Harness.IssuerId, Harness.KeyId, key.ExportPkcs8PrivateKeyPem());

        var parts = AscTokens.Create(credentials, Now).Split('.');

        Assert.Equal(3, parts.Length);
        Assert.Equal("""{"alg":"ES256","kid":"2X9R4HXF34","typ":"JWT"}""", Decode(parts[0]));
        var issued = Now.ToUnixTimeSeconds();
        Assert.Equal(
            $$"""{"iss":"{{Harness.IssuerId}}","iat":{{issued}},"exp":{{issued + 900}},"aud":"appstoreconnect-v1"}""",
            Decode(parts[1]));
        var signature = Base64Url.DecodeFromChars(parts[2]);
        Assert.Equal(64, signature.Length);
        Assert.True(key.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"),
            signature,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.DoesNotContain('=', string.Concat(parts));
    }

    [Fact]
    public void An_individual_key_signs_as_the_user()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentials = new AscCredentials(string.Empty, Harness.KeyId, key.ExportPkcs8PrivateKeyPem());

        var payload = Decode(AscTokens.Create(credentials, Now).Split('.')[1]);

        Assert.StartsWith("""{"sub":"user","iat":""", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("iss", payload, StringComparison.Ordinal);
    }

    [Fact]
    public void The_token_is_reused_until_a_minute_before_it_expires()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentials = new AscCredentials(Harness.IssuerId, Harness.KeyId, key.ExportPkcs8PrivateKeyPem());
        var time = new FakeTimeProvider(Now);
        var tokens = new AscTokens(time);

        var first = tokens.Get(credentials);
        time.Now = Now.AddMinutes(13).AddSeconds(59);
        var later = tokens.Get(credentials);
        time.Now = Now.AddMinutes(14);
        var renewed = tokens.Get(credentials);

        Assert.Same(first, later);
        Assert.NotEqual(first, renewed);
        Assert.NotEqual(renewed, tokens.Get(credentials with { KeyId = "OTHERKEY12" }));
    }

    [Fact]
    public void Only_a_private_p256_key_is_accepted()
    {
        using var valid = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var larger = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var rsa = RSA.Create(2048);

        Assert.Null(AscKey.Check(valid.ExportPkcs8PrivateKeyPem()));
        Assert.Null(AscKey.Check(valid.ExportECPrivateKeyPem()));
        Assert.NotNull(AscKey.Check(valid.ExportSubjectPublicKeyInfoPem()));
        Assert.NotNull(AscKey.Check(larger.ExportPkcs8PrivateKeyPem()));
        Assert.NotNull(AscKey.Check(rsa.ExportPkcs8PrivateKeyPem()));
        Assert.NotNull(AscKey.Check("Bundle identifier: app.packbay.ios"));
    }

    [Fact]
    public void The_credentials_never_show_the_key()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentials = new AscCredentials(Harness.IssuerId, Harness.KeyId, key.ExportPkcs8PrivateKeyPem());

        Assert.DoesNotContain("PRIVATE KEY", credentials.ToString(), StringComparison.Ordinal);
    }

    private static string Decode(string part) => Encoding.UTF8.GetString(Base64Url.DecodeFromChars(part));
}
