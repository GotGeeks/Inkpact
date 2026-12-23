namespace Inkpact.Data.Upgrade;

/// <summary>
/// A dump was not made. The message can hold the words of <c>pg_dump</c>: for the console of an upgrade that stops, never for a
/// log line or an answer of the app, which use <see cref="ToolMissing"/> and <see cref="ExitCode"/>.
/// </summary>
public class BackupFailedException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>There is no <c>pg_dump</c> to run.</summary>
    public bool ToolMissing { get; init; }

    /// <summary>What <c>pg_dump</c> ended with, when it ran and failed.</summary>
    public int? ExitCode { get; init; }
}
