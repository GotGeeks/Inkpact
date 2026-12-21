using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Push;

/// <summary>The server's VAPID key pair (RFC 8292) in use: the signing key, and its public key as browsers get it.</summary>
public sealed class VapidKey : IDisposable
{
    private VapidKey(ECDsa key, byte[] publicKey)
    {
        Key = key;
        PublicKey = publicKey;
        PublicKeyText = Base64Url.EncodeToString(publicKey);
    }

    public ECDsa Key { get; }

    /// <summary>Uncompressed, 65 bytes.</summary>
    public byte[] PublicKey { get; }

    /// <summary>The public key in base64url: the browser's <c>applicationServerKey</c>, and the <c>k</c> of every request.</summary>
    public string PublicKeyText { get; }

    public static VapidKey Create(out byte[] privateKey)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        privateKey = key.ExportParameters(includePrivateParameters: true).D!;
        return new VapidKey(key, PushEncryption.ExportPublicKey(key));
    }

    public static VapidKey Import(byte[] publicKey, byte[] privateKey)
    {
        var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = privateKey,
            Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..] },
        });
        return new VapidKey(key, publicKey);
    }

    /// <summary>
    /// The token a push service checks (RFC 8292, section 2): an ES256 JWT naming the push service's origin, when it stops
    /// counting, and who the server is.
    /// </summary>
    public string CreateToken(string audience, string subject, DateTimeOffset expires)
    {
        var header = Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8);
        var claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = audience,
            ["exp"] = expires.ToUnixTimeSeconds(),
            ["sub"] = subject,
        }));
        var signingInput = $"{header}.{claims}";
        // ECDsa signs in the IEEE P1363 form (r and s, 32 bytes each), which is what JWS asks for ES256.
        var signature = Key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256);
        return $"{signingInput}.{Base64Url.EncodeToString(signature)}";
    }

    public void Dispose() => Key.Dispose();
}

/// <summary>
/// Reads the server's VAPID key pair, and makes it on first use. Kept for the app's life once read: it never changes, since
/// every browser's subscription was made with its public key.
/// </summary>
public sealed class PushKeyStore(IServiceScopeFactory scopes, TimeProvider time) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private VapidKey? _key;

    public async Task<VapidKey> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_key is { } known)
        {
            return known;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return _key ??= await LoadOrCreateAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<VapidKey> LoadOrCreateAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        if (await db.PushKeys.AsNoTracking().SingleOrDefaultAsync(cancellationToken) is { } stored)
        {
            return VapidKey.Import(stored.PublicKey, stored.PrivateKey);
        }

        var created = VapidKey.Create(out var privateKey);
        db.PushKeys.Add(new PushKey { PublicKey = created.PublicKey, PrivateKey = privateKey, CreatedAt = time.GetUtcNow() });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return created;
        }
        catch (DbUpdateException exception) when (Auth.AuthEndpoints.IsSerializationOrUniqueViolation(exception))
        {
            // Another instance of the app made one first (a second container on the same database): theirs counts.
            created.Dispose();
            db.ChangeTracker.Clear();
            var theirs = await db.PushKeys.AsNoTracking().SingleAsync(cancellationToken);
            return VapidKey.Import(theirs.PublicKey, theirs.PrivateKey);
        }
    }

    public void Dispose()
    {
        _key?.Dispose();
        _gate.Dispose();
    }
}
