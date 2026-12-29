namespace AndyScape.Models;

/// <summary>What the user chose. Starting with Windows isn't here: Windows holds that, so it's read from there.</summary>
public sealed class Settings
{
    public int IntervalMinutes { get; set; } = 30;

    /// <summary>Only dark photos from 7 PM to 7 AM.</summary>
    public bool DarkAtNight { get; set; }

    /// <summary>The categories switched on, the user's own among them.</summary>
    public IReadOnlyList<string> Categories { get; set; } = PhotoCategory.Shipped;

    public IReadOnlyList<PhotoFolder> Folders { get; set; } = [];

    /// <summary>Sources the user added to the ones that ship.</summary>
    public IReadOnlyList<PhotoSource> OwnSources { get; set; } = [];

    /// <summary>IDs of sources that are switched off.</summary>
    public IReadOnlyList<string> SourcesOff { get; set; } = [];

    /// <summary>IDs of photos never to show again.</summary>
    public IReadOnlyList<string> Hidden { get; set; } = [];

    /// <summary>The version the user said no to, so there are no more notifications about it.</summary>
    public string? DeclinedVersion { get; set; }
}

/// <summary>A folder of the user's own photos.</summary>
public sealed record PhotoFolder(string Path, bool IncludeSubfolders = true, bool Enabled = true);
