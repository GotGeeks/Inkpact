using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inkpact.Api.Push;

namespace Inkpact.Api.Tests.Push;

/// <summary>The token a push service checks (RFC 8292): an ES256 JWT of the server's VAPID key.</summary>
public class VapidTests
{
    private static readonly DateTimeOffset Expires = new(2026, 12, 20, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_token_names_the_push_service_its_expiry_and_the_subject_and_is_signed_by_the_key()
    {
        using var key = VapidKey.Create(out _);

        var token = key.CreateToken("https://fcm.googleapis.com", "mailto:admin@example.org", Expires);

        var parts = token.Split('.');
        parts.Length.ShouldBe(3);
        var header = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[0])).RootElement;
        header.GetProperty("typ").GetString().ShouldBe("JWT");
        header.GetProperty("alg").GetString().ShouldBe("ES256");
        var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1])).RootElement;
        claims.GetProperty("aud").GetString().ShouldBe("https://fcm.googleapis.com");
        claims.GetProperty("exp").GetInt64().ShouldBe(Expires.ToUnixTimeSeconds());
        claims.GetProperty("sub").GetString().ShouldBe("mailto:admin@example.org");

        var signature = Base64Url.DecodeFromChars(parts[2]);
        signature.Length.ShouldBe(64, "r and s, 32 bytes each (JWS, not DER)");
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = key.PublicKey[1..33], Y = key.PublicKey[33..] },
        });
        verifier.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), signature, HashAlgorithmName.SHA256).ShouldBeTrue();
    }

    [Fact]
    public void A_key_pair_is_a_p256_key_whose_public_key_browsers_subscribe_with()
    {
        using var created = VapidKey.Create(out var privateKey);

        created.PublicKey.Length.ShouldBe(65);
        created.PublicKey[0].ShouldBe((byte)0x04);
        privateKey.Length.ShouldBe(32);
        created.PublicKeyText.ShouldBe(Base64Url.EncodeToString(created.PublicKey));
        PushEncryption.IsPublicKey(created.PublicKey).ShouldBeTrue();
    }

    [Fact]
    public void An_imported_key_signs_as_the_one_it_was_stored_from()
    {
        using var created = VapidKey.Create(out var privateKey);
        using var imported = VapidKey.Import(created.PublicKey, privateKey);

        var token = imported.CreateToken("https://web.push.apple.com", "https://notes.example.org", Expires);

        var parts = token.Split('.');
        created.Key.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256).ShouldBeTrue();
        imported.PublicKeyText.ShouldBe(created.PublicKeyText);
    }
}
