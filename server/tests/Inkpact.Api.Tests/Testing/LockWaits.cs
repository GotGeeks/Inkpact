using Npgsql;

namespace Inkpact.Api.Tests.Testing;

/// <summary>For tests of two things at once: the second one has got as far as it can when it waits for a lock of the first.</summary>
internal static class LockWaits
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>Waits until something in this test's database waits for a lock. Fails when <paramref name="second"/> ends without waiting.</summary>
    public static async Task UntilSomethingWaitsAsync(string connectionString, Task second)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var waiting = new NpgsqlCommand(
            "select exists (select 1 from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock')", connection);
        var deadline = DateTime.UtcNow + Patience;
        while (!(bool)(await waiting.ExecuteScalarAsync())!)
        {
            second.IsCompleted.ShouldBeFalse("it did not wait");
            DateTime.UtcNow.ShouldBeLessThan(deadline, "nothing waits for a lock");
            await Task.Delay(10);
        }
    }
}
