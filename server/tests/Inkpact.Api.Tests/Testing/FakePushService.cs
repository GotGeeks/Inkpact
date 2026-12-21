using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Inkpact.Api.Push;

namespace Inkpact.Api.Tests.Testing;

/// <summary>One request the server made to a push service, as it arrived.</summary>
public sealed record PushRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>
/// Stands in for every push service: records each request and answers with <see cref="Answer"/> (201 by default). Given to the
/// app as the push client's handler (<see cref="InkpactFactory"/>'s <c>pushService</c>); never disposed by it, as the
/// client factory recycles handlers on its own clock.
/// </summary>
public sealed class FakePushService : HttpMessageHandler
{
    public ConcurrentQueue<PushRequest> Requests { get; } = new();

    /// <summary>The answer to a request; throw from it to fail the way a network does.</summary>
    public Func<PushRequest, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.Created);

    /// <summary>Runs before each answer, as something a person does while the push service takes its time.</summary>
    public Func<PushRequest, Task>? WhileSending { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var received = new PushRequest(request.Method, request.RequestUri!, headers, body);
        Requests.Enqueue(received);
        if (WhileSending is { } whileSending)
        {
            await whileSending(received);
        }

        return Answer(received);
    }

    protected override void Dispose(bool disposing)
    {
    }
}

/// <summary>
/// A browser's side of web push: its key pair and authentication secret, as a subscription gives them to the server, and the
/// decryption of what arrives (RFC 8291 from the receiver's end), to check what the server sent.
/// </summary>
public sealed class TestPushBrowser : IDisposable
{
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public TestPushBrowser(string endpoint = "https://fcm.googleapis.com/fcm/send/test-device")
    {
        Endpoint = endpoint;
        var point = _key.ExportParameters(false).Q;
        PublicKey = [0x04, .. point.X!, .. point.Y!];
        AuthSecret = RandomNumberGenerator.GetBytes(16);
    }

    public string Endpoint { get; }

    public byte[] PublicKey { get; }

    public byte[] AuthSecret { get; }

    /// <summary>The body of <c>POST /api/push/subscriptions</c>, as the client sends <c>PushSubscription.toJSON()</c>.</summary>
    public object Subscription(string locale = "en") => new
    {
        endpoint = Endpoint,
        keys = new { p256dh = Base64Url.EncodeToString(PublicKey), auth = Base64Url.EncodeToString(AuthSecret) },
        locale,
    };

    public string Decrypt(byte[] body)
    {
        var salt = body[..16];
        BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)).ShouldBe((uint)PushEncryption.RecordSize);
        body[20].ShouldBe((byte)65);
        var senderKey = body[21..86];
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = senderKey[1..33], Y = senderKey[33..] },
        });

        var ecdhSecret = _key.DeriveRawSecretAgreement(sender.PublicKey);
        var prkKey = HKDF.Extract(HashAlgorithmName.SHA256, ecdhSecret, AuthSecret);
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, [.. "WebPush: info\0"u8, .. PublicKey, .. senderKey]);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        var ciphertext = body[86..^16];
        var record = new byte[ciphertext.Length];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, ciphertext, body[^16..], record);
        record[^1].ShouldBe((byte)0x02, "the last record ends with its delimiter");
        return Encoding.UTF8.GetString(record[..^1]);
    }

    public void Dispose() => _key.Dispose();
}
