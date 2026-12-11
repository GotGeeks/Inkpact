namespace Inkpact.Api.Tests.Testing;

/// <summary>A clock that only moves when a test says so.</summary>
public sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;

    /// <summary>
    /// Today (UTC) at a fixed time of day: a start for a clock the app uses when a test signs in. The session cookie
    /// expires 30 days after the app's time, and the test client's cookie jar checks that against the real clock, so
    /// a fixed date stops the sign-in from working once it is 30 days in the past.
    /// </summary>
    public static DateTimeOffset Today(int hour, int minute = 0) =>
        new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddHours(hour).AddMinutes(minute);
}
