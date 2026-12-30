using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VLCLR.Types;
using Gen = VLCLR.Native.Interop;

namespace VLCLR;

public sealed unsafe partial class VLCPlaylist
{
    private Gen.PlaylistListenerId* _listener;
    private Gen.PlaylistCallbacks* _callbacks;
    private GCHandle _self;

    /// <summary>
    /// Raised when the playlist changes, once <see cref="StartListening"/> was
    /// called. VLC raises it on the thread that made the change, with the
    /// playlist locked: return quickly, and do not use this class from the
    /// handler, it would wait for that lock forever.
    /// </summary>
    public event Action<VLCPlaylistChange>? Changed;

    /// <summary>
    /// Starts raising <see cref="Changed"/>. Stops with
    /// <see cref="StopListening"/> or <see cref="Dispose"/>.
    /// </summary>
    /// <returns>True on success, false when already listening or on failure</returns>
    public bool StartListening()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_listener != null)
        {
            _logger.Warning(".NET plugin Already listening to playlist events");
            return false;
        }

        // VLC keeps the pointer to the callbacks as long as the listener.
        _callbacks = (Gen.PlaylistCallbacks*)NativeMemory.Alloc((nuint)sizeof(Gen.PlaylistCallbacks));
        *_callbacks = CreateCallbacks();
        _self = GCHandle.Alloc(this);

        var playlist = (Gen.Playlist*)_playlist;
        Gen.VlcPlaylist.Lock(playlist);
        try
        {
            _listener = Gen.VlcPlaylist.AddListener(playlist, _callbacks, (void*)GCHandle.ToIntPtr(_self), 0);
        }
        finally
        {
            Gen.VlcPlaylist.Unlock(playlist);
        }

        if (_listener == null)
        {
            _logger.Error(".NET plugin Failed to add playlist listener");
            FreeCallbacks();
            return false;
        }
        return true;
    }

    /// <summary>
    /// Stops raising <see cref="Changed"/>. No handler runs once it returns.
    /// </summary>
    public void StopListening()
    {
        if (_listener == null)
            return;

        var playlist = (Gen.Playlist*)_playlist;
        Gen.VlcPlaylist.Lock(playlist);
        try
        {
            Gen.VlcPlaylist.RemoveListener(playlist, _listener);
        }
        finally
        {
            Gen.VlcPlaylist.Unlock(playlist);
        }

        _listener = null;
        FreeCallbacks();
    }

    private void FreeCallbacks()
    {
        NativeMemory.Free(_callbacks);
        _callbacks = null;
        _self.Free();
    }

    internal static Gen.PlaylistCallbacks CreateCallbacks() => new()
    {
        OnItemsReset = &OnItemsReset,
        OnItemsAdded = &OnItemsAdded,
        OnItemsMoved = &OnItemsMoved,
        OnItemsRemoved = &OnItemsRemoved,
        OnItemsUpdated = &OnItemsUpdated,
        OnCurrentIndexChanged = &OnCurrentIndexChanged,
    };

    // An exception must not reach VLC.
    private static void Raise(void* userdata, VLCPlaylistChange change)
    {
        if (GCHandle.FromIntPtr((nint)userdata).Target is not VLCPlaylist playlist)
            return;
        try
        {
            playlist.Changed?.Invoke(change);
        }
        catch (Exception ex)
        {
            playlist._logger.Error($".NET plugin Exception in a playlist {change.Kind} handler: {ex.Message}");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnItemsReset(Gen.Playlist* playlist, Gen.PlaylistItem** items, nuint count, void* userdata)
        => Raise(userdata, new(VLCPlaylistChangeKind.Reset, 0, (long)count));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnItemsAdded(Gen.Playlist* playlist, nuint index, Gen.PlaylistItem** items, nuint count, void* userdata)
        => Raise(userdata, new(VLCPlaylistChangeKind.Added, (long)index, (long)count));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnItemsMoved(Gen.Playlist* playlist, nuint index, nuint count, nuint target, void* userdata)
        => Raise(userdata, new(VLCPlaylistChangeKind.Moved, (long)index, (long)count, (long)target));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnItemsRemoved(Gen.Playlist* playlist, nuint index, nuint count, void* userdata)
        => Raise(userdata, new(VLCPlaylistChangeKind.Removed, (long)index, (long)count));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnItemsUpdated(Gen.Playlist* playlist, nuint index, Gen.PlaylistItem** items, nuint count, void* userdata)
        => Raise(userdata, new(VLCPlaylistChangeKind.Updated, (long)index, (long)count));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnCurrentIndexChanged(Gen.Playlist* playlist, nint index, void* userdata)
        => Raise(userdata, new(VLCPlaylistChangeKind.CurrentIndex, index, 1));
}
