using VLCLR;
using VLCLR.Types;

namespace McpRemote;

/// <summary>
/// The latest changes of the playlist, whoever made them: the agent, the user
/// or VLC itself. VLC raises them with the playlist locked, so they are only
/// noted here, and read later by a tool.
/// </summary>
public sealed class PlaylistHistory : IDisposable
{
    private const int Capacity = 100;

    private readonly VLCPlaylist _playlist;
    private readonly Queue<string> _changes = new();

    public PlaylistHistory(VLCPlaylist playlist)
    {
        _playlist = playlist;
        _playlist.Changed += Note;
        _playlist.StartListening();
    }

    /// <summary>The changes since the last call, oldest first.</summary>
    public string[] Take()
    {
        lock (_changes)
        {
            string[] changes = [.. _changes];
            _changes.Clear();
            return changes;
        }
    }

    private void Note(VLCPlaylistChange change)
    {
        string? text = change.Kind switch
        {
            VLCPlaylistChangeKind.Reset => $"The playlist was replaced, cleared, shuffled or sorted: {change.Count} items.",
            VLCPlaylistChangeKind.Added => $"Added {Items(change)}.",
            VLCPlaylistChangeKind.Removed => $"Removed {Items(change)}.",
            VLCPlaylistChangeKind.Moved => $"Moved {Items(change)} to {change.Target + 1}.",
            VLCPlaylistChangeKind.CurrentIndex when change.Index >= 0 => $"Item {change.Index + 1} is now the current one.",
            VLCPlaylistChangeKind.CurrentIndex => "No item is current.",
            _ => null,
        };
        if (text is null)
            return;

        lock (_changes)
        {
            if (_changes.Count == Capacity)
                _changes.Dequeue();
            _changes.Enqueue(text);
        }
    }

    private static string Items(VLCPlaylistChange change)
        => change.Count == 1 ? $"item {change.Index + 1}" : $"items {change.Index + 1} to {change.Index + change.Count}";

    public void Dispose()
    {
        _playlist.StopListening();
        _playlist.Changed -= Note;
    }
}
