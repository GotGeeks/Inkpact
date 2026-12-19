using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Inkpact.Api.Push;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Push;

/// <summary>The encryption of a push message (RFC 8291), byte for byte against the RFC's worked example, and from a browser's end.</summary>
public class PushEncryptionTests
{
    // RFC 8291, section 5 and Appendix A.
    private const string Plaintext = "When I grow up, I want to be a watermelon";
    private const string AuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";
    private const string ReceiverPublicKey = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string SenderPrivateKey = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string SenderPublicKey = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string Salt = "DGv6ra1nlYgDCS1FRnbzlw";

    private const string Message =
        "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27ml"
        + "mlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPT"
        + "pK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    private static byte[] B(string base64Url) => Base64Url.DecodeFromChars(base64Url);

    private static ECDiffieHellman Sender()
    {
        var publicKey = B(SenderPublicKey);
        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = B(SenderPrivateKey),
            Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..] },
        });
    }

    [Fact]
    public void The_rfc_example_is_encrypted_byte_for_byte()
    {
        using var sender = Sender();

        var body = PushEncryption.Encrypt(Encoding.ASCII.GetBytes(Plaintext), B(ReceiverPublicKey), B(AuthSecret), sender, B(Salt));

        Base64Url.EncodeToString(body).ShouldBe(Message);
        // The header (86), the message (41), its delimiter and the tag (16). The RFC's example request says Content-Length: 145,
        // one more than its own body holds.
        body.Length.ShouldBe(144);
    }

    [Fact]
    public void A_browser_decrypts_what_it_is_sent_with_a_new_key_and_salt_each_time()
    {
        using var browser = new TestPushBrowser();
        var message = Encoding.UTF8.GetBytes("""{"type":"test","title":"Boodschappen ☕"}""");

        var first = PushEncryption.Encrypt(message, browser.PublicKey, browser.AuthSecret);
        var second = PushEncryption.Encrypt(message, browser.PublicKey, browser.AuthSecret);

        browser.Decrypt(first).ShouldBe("""{"type":"test","title":"Boodschappen ☕"}""");
        browser.Decrypt(second).ShouldBe(browser.Decrypt(first));
        first[..16].ShouldNotBe(second[..16], "a salt of its own");
        first[21..86].ShouldNotBe(second[21..86], "a key pair of its own");
    }

    [Fact]
    public void The_longest_message_fills_what_a_push_service_takes_and_one_byte_more_is_refused()
    {
        using var browser = new TestPushBrowser();
        var longest = new byte[PushEncryption.MaxPlaintextLength];

        var body = PushEncryption.Encrypt(longest, browser.PublicKey, browser.AuthSecret);

        body.Length.ShouldBe(4096);
        browser.Decrypt(body).Length.ShouldBe(PushEncryption.MaxPlaintextLength);
        Should.Throw<ArgumentException>(() => PushEncryption.Encrypt(new byte[PushEncryption.MaxPlaintextLength + 1], browser.PublicKey, browser.AuthSecret));
    }

    [Fact]
    public void A_public_key_must_be_an_uncompressed_point_on_the_curve()
    {
        var valid = B(ReceiverPublicKey);
        PushEncryption.IsPublicKey(valid).ShouldBeTrue();

        PushEncryption.IsPublicKey(valid[..64]).ShouldBeFalse("too short");
        PushEncryption.IsPublicKey([.. valid, 0]).ShouldBeFalse("too long");
        PushEncryption.IsPublicKey([0x02, .. valid[1..]]).ShouldBeFalse("not the uncompressed form");

        var offCurve = valid.ToArray();
        offCurve[^1] ^= 0x01;
        PushEncryption.IsPublicKey(offCurve).ShouldBeFalse("not on P-256");
        PushEncryption.IsPublicKey(new byte[65]).ShouldBeFalse("all zeros");
    }

    [Fact]
    public void An_authentication_secret_of_another_length_is_refused()
    {
        Should.Throw<ArgumentException>(() => PushEncryption.Encrypt("x"u8, B(ReceiverPublicKey), new byte[15]));
    }
}
