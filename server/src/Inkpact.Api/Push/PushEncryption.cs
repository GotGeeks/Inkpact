using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Inkpact.Api.Push;

/// <summary>
/// The encryption of a push message (RFC 8291, <c>aes128gcm</c> of RFC 8188), so the push service carries only ciphertext:
/// it never sees a page's title. One record, as a push message is at most 4,096 bytes.
/// </summary>
public static class PushEncryption
{
    /// <summary>The record size written in the header; one record holds the whole message.</summary>
    public const int RecordSize = 4096;

    /// <summary>The salt (16), the record size (4), the key's length (1) and the sender's public key (65).</summary>
    public const int HeaderLength = 16 + 4 + 1 + PublicKeyLength;

    /// <summary>A P-256 public key, uncompressed: 0x04, then X and Y of 32 bytes each.</summary>
    public const int PublicKeyLength = 65;

    public const int AuthSecretLength = 16;

    private const int TagLength = 16;

    /// <summary>
    /// The longest message: what push services take (4,096 bytes) less the header, the record's delimiter and the tag.
    /// </summary>
    public const int MaxPlaintextLength = RecordSize - HeaderLength - 1 - TagLength;

    private static readonly byte[] KeyInfoLabel = Encoding.ASCII.GetBytes("WebPush: info\0");
    private static readonly byte[] CekInfo = Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0");
    private static readonly byte[] NonceInfo = Encoding.ASCII.GetBytes("Content-Encoding: nonce\0");

    /// <summary>The message for one browser, with a key pair and a salt of its own.</summary>
    /// <param name="plaintext">At most <see cref="MaxPlaintextLength"/> bytes.</param>
    /// <param name="receiverPublicKey">The subscription's <c>p256dh</c>.</param>
    /// <param name="authSecret">The subscription's <c>auth</c>.</param>
    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> receiverPublicKey, ReadOnlySpan<byte> authSecret)
    {
        using var sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var salt = RandomNumberGenerator.GetBytes(16);
        return Encrypt(plaintext, receiverPublicKey, authSecret, sender, salt);
    }

    /// <summary>The same with the sender's key pair and the salt given, for RFC 8291's worked example.</summary>
    internal static byte[] Encrypt(
        ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> receiverPublicKey, ReadOnlySpan<byte> authSecret, ECDiffieHellman sender, byte[] salt)
    {
        if (plaintext.Length > MaxPlaintextLength)
        {
            throw new ArgumentException($"A push message holds at most {MaxPlaintextLength} bytes.", nameof(plaintext));
        }

        if (authSecret.Length != AuthSecretLength || salt.Length != 16)
        {
            throw new ArgumentException("The authentication secret and the salt are 16 bytes each.");
        }

        var receiverKey = receiverPublicKey.ToArray();
        using var receiver = ImportPublicKey(receiverKey)
            ?? throw new ArgumentException("Not an uncompressed P-256 public key.", nameof(receiverPublicKey));
        var senderKey = ExportPublicKey(sender);

        // RFC 8291, section 3.4: the shared secret and the authentication secret make the input keying material.
        var ecdhSecret = sender.DeriveRawSecretAgreement(receiver.PublicKey);
        var prkKey = HKDF.Extract(HashAlgorithmName.SHA256, ecdhSecret, authSecret.ToArray());
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, [.. KeyInfoLabel, .. receiverKey, .. senderKey]);

        // RFC 8188, section 2.2: the content encryption key and the nonce, from the salt.
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, CekInfo);
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, NonceInfo);

        // The one record is the last: the message, then the delimiter 0x02, and no padding.
        var recordLength = plaintext.Length + 1;
        var body = new byte[HeaderLength + recordLength + TagLength];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16, 4), RecordSize);
        body[20] = PublicKeyLength;
        senderKey.CopyTo(body, 21);

        var record = new byte[recordLength];
        plaintext.CopyTo(record);
        record[^1] = 0x02;
        using var aes = new AesGcm(cek, TagLength);
        aes.Encrypt(nonce, record, body.AsSpan(HeaderLength, recordLength), body.AsSpan(HeaderLength + recordLength, TagLength));
        return body;
    }

    /// <summary>Whether these bytes are a P-256 public key a message can be encrypted for: uncompressed, and on the curve.</summary>
    public static bool IsPublicKey(ReadOnlySpan<byte> key)
    {
        using var imported = ImportPublicKey(key.ToArray());
        return imported is not null;
    }

    /// <summary>The key, or null when it is not an uncompressed point on P-256 (the import checks the curve).</summary>
    internal static ECDiffieHellman? ImportPublicKey(byte[] key)
    {
        if (key.Length != PublicKeyLength || key[0] != 0x04)
        {
            return null;
        }

        try
        {
            return ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = key[1..33], Y = key[33..] },
            });
        }
        catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
        {
            // A point off the curve: OpenSSL reports a CryptographicException, Windows (CNG) a PlatformNotSupportedException.
            return null;
        }
    }

    internal static byte[] ExportPublicKey(ECAlgorithm key)
    {
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        return [0x04, .. point.X!, .. point.Y!];
    }
}
