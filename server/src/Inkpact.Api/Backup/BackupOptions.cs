namespace Inkpact.Api.Backup;

/// <summary>The <c>Backup:</c> section of the configuration: the dumps the app makes by itself (run 2.9).</summary>
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>Whether the app makes a dump of the database every day. The administrator can make one by hand either way.</summary>
    public bool Daily { get; set; } = true;

    /// <summary>How many daily dumps stay, and as many made by hand; 0 keeps them all.</summary>
    public int Keep { get; set; } = 7;

    /// <summary>A daily dump is due when the newest one is this old.</summary>
    public TimeSpan Every { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How often the job looks whether one is due.</summary>
    public TimeSpan LookEvery { get; set; } = TimeSpan.FromHours(1);

    /// <summary>When it looks first: soon, so that a server that is never on for an hour gets its dumps too.</summary>
    public TimeSpan FirstLookAfter { get; set; } = TimeSpan.FromMinutes(1);
}
