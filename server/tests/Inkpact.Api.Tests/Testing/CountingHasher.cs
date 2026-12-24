using Inkpact.Api.Auth;

namespace Inkpact.Api.Tests.Testing;

/// <summary>The real hasher, counting its verifications; and pauses after a check and before a hash, for a change to slip in.</summary>
public sealed class CountingHasher : IPasswordHasher
{
    private readonly Argon2PasswordHasher _inner = new();
    private int _verifications;
    private int _dummyVerifications;

    public int Verifications => _verifications;

    public int DummyVerifications => _dummyVerifications;

    public Func<Task>? BeforeHash { get; set; }

    public Func<Task>? AfterVerify { get; set; }

    /// <summary>Every hash is old, as after the parameters changed: a login upgrades it.</summary>
    public bool RehashAll { get; set; }

    public string Hash(string password)
    {
        BeforeHash?.Invoke().GetAwaiter().GetResult();
        return _inner.Hash(password);
    }

    public bool Verify(string hash, string password)
    {
        Interlocked.Increment(ref _verifications);
        var right = _inner.Verify(hash, password);
        AfterVerify?.Invoke().GetAwaiter().GetResult();
        return right;
    }

    public bool NeedsRehash(string hash) => RehashAll || _inner.NeedsRehash(hash);

    public void VerifyDummy(string password)
    {
        Interlocked.Increment(ref _verifications);
        Interlocked.Increment(ref _dummyVerifications);
        _inner.VerifyDummy(password);
    }
}
