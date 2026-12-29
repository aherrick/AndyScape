using System.Text.Json.Serialization;

namespace AndyScape.Models;

public enum PauseReason
{
    None,
    User,

    /// <summary>The background was changed outside AndyScape, so that choice stays until the user resumes.</summary>
    DesktopChanged,
}

/// <summary>Where the rotation stands. Saved after every change, so a restart carries on from here.</summary>
public sealed class RotationState
{
    /// <summary>False until the user first starts it. Until then photos are only previewed and the desktop is left alone.</summary>
    public bool Started { get; set; }

    public PauseReason Pause { get; set; }

    public DateTimeOffset? NextChangeUtc { get; set; }

    public Photo? Current { get; set; }

    /// <summary>Photos already on disk, next first. A change replaces the list, since several threads read it.</summary>
    public IReadOnlyList<Photo> Upcoming { get; set; } = [];

    /// <summary>What Windows last reported as the background after a change of ours, or when the user resumed.</summary>
    public IReadOnlyList<string> Baseline { get; set; } = [];

    /// <summary>What all the virtual desktops had at that time.</summary>
    public IReadOnlyList<string> AllDesktops { get; set; } = [];

    /// <summary>
    /// What Windows called the lock screen's picture after we last changed it, or "" when it's our turn to, as at first. Null when
    /// it's left alone, since it was switched off or something else was chosen for it. That has to be saved too: without a value,
    /// it would be our turn again.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? LockScreen { get; set; } = "";
}
