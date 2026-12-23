namespace Inkpact.Api.Attachments;

/// <summary>Where attachments are kept and how large one may be, from the <c>Attachments</c> configuration section.</summary>
public sealed class AttachmentOptions
{
    public const string SectionName = "Attachments";

    /// <summary>The root of the local store. The image points it at the data volume; a second volume can be mounted here instead.</summary>
    public string Directory { get; set; } = "data/attachments";

    /// <summary>The largest file one upload may be, in bytes.</summary>
    public long MaxFileSize { get; set; } = 50L * 1024 * 1024;

    /// <summary>A hundred years: more is a mistake, and a date that far back cannot always be worked out.</summary>
    internal const int MaxKeepUnusedDays = 36_500;

    /// <summary>How many days a stored file stays after the last page that had it is gone; 0 keeps it for good (run 2.9b).</summary>
    public int KeepUnusedDays { get; set; } = 30;

    /// <summary>False leaves the job out, for tests that run a round themselves.</summary>
    public bool JobEnabled { get; set; } = true;

    /// <summary>How often the job looks for files that no page has.</summary>
    public TimeSpan LookEvery { get; set; } = TimeSpan.FromDays(1);

    /// <summary>When it looks first: soon, as a server that is restarted every night would otherwise never get to it, and after the look at the trash.</summary>
    public TimeSpan FirstLookAfter { get; set; } = TimeSpan.FromMinutes(20);
}
