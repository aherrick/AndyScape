namespace AndyScape.Models;

/// <summary>What the user chose. Starting with Windows isn't here: Windows holds that, so it's read from there.</summary>
public sealed class Settings
{
    public int IntervalMinutes { get; set; } = 30;

    public IReadOnlyList<PhotoCategory> Categories { get; set; } = Enum.GetValues<PhotoCategory>();

    public IReadOnlyList<PhotoFolder> Folders { get; set; } = [];

    /// <summary>Sources the user added to the ones that ship.</summary>
    public IReadOnlyList<PhotoSource> OwnSources { get; set; } = [];

    /// <summary>IDs of sources that are switched off.</summary>
    public IReadOnlyList<string> SourcesOff { get; set; } = [];
}

/// <summary>A folder of the user's own photos.</summary>
public sealed record PhotoFolder(string Path, bool IncludeSubfolders = true, bool Enabled = true);
