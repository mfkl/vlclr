namespace VLCLR.Types;

/// <summary>What happened to the playlist.</summary>
public enum VLCPlaylistChangeKind
{
    /// <summary>The whole content changed: cleared, shuffled or sorted. Count is the new item count.</summary>
    Reset,

    /// <summary>Count items were added at Index.</summary>
    Added,

    /// <summary>Count items moved from Index to Target.</summary>
    Moved,

    /// <summary>Count items were removed at Index.</summary>
    Removed,

    /// <summary>VLC learned more about Count items at Index, such as their title or duration.</summary>
    Updated,

    /// <summary>The current item is now the one at Index, or none when it is -1.</summary>
    CurrentIndex,
}

/// <summary>A change of VLC's playlist, raised by <see cref="VLCPlaylist.Changed"/>.</summary>
/// <param name="Kind">What happened</param>
/// <param name="Index">Index of the first item concerned</param>
/// <param name="Count">Number of items concerned</param>
/// <param name="Target">New index of the first moved item, for <see cref="VLCPlaylistChangeKind.Moved"/></param>
public readonly record struct VLCPlaylistChange(VLCPlaylistChangeKind Kind, long Index, long Count, long Target = -1);
