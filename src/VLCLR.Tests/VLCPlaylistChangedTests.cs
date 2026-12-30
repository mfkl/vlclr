using System.Runtime.InteropServices;
using VLCLR.Native.Interop;
using VLCLR.Types;
using Xunit;

namespace VLCLR.Tests;

/// <summary>Calls the listener callbacks as VLC does, and checks what Changed raises.</summary>
public unsafe class VLCPlaylistChangedTests
{
    [Fact]
    public void Each_callback_raises_its_change()
    {
        var changes = new List<VLCPlaylistChange>();
        var playlist = new VLCPlaylist(0, 0, new VLCLogger(0));
        playlist.Changed += changes.Add;
        GCHandle handle = GCHandle.Alloc(playlist);
        try
        {
            void* data = (void*)GCHandle.ToIntPtr(handle);
            PlaylistCallbacks callbacks = VLCPlaylist.CreateCallbacks();

            callbacks.OnItemsReset(null, null, 7, data);
            callbacks.OnItemsAdded(null, 2, null, 3, data);
            callbacks.OnItemsMoved(null, 1, 2, 4, data);
            callbacks.OnItemsRemoved(null, 5, 1, data);
            callbacks.OnItemsUpdated(null, 6, null, 1, data);
            callbacks.OnCurrentIndexChanged(null, -1, data);
        }
        finally
        {
            handle.Free();
        }

        Assert.Equal(
        [
            new(VLCPlaylistChangeKind.Reset, 0, 7),
            new(VLCPlaylistChangeKind.Added, 2, 3),
            new(VLCPlaylistChangeKind.Moved, 1, 2, 4),
            new(VLCPlaylistChangeKind.Removed, 5, 1),
            new(VLCPlaylistChangeKind.Updated, 6, 1),
            new(VLCPlaylistChangeKind.CurrentIndex, -1, 1),
        ], changes);
    }

    [Fact]
    public void A_change_without_a_handler_is_ignored()
    {
        GCHandle handle = GCHandle.Alloc(new VLCPlaylist(0, 0, new VLCLogger(0)));
        VLCPlaylist.CreateCallbacks().OnItemsReset(null, null, 0, (void*)GCHandle.ToIntPtr(handle));
        handle.Free();
    }
}
