// VLC Demuxer Base Class
// Lifecycle, tracks, clock and seeking of a "demux" module
// VLC Version: 4.0.6

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VLCLR.Native;
using Interop = VLCLR.Native.Interop;

namespace VLCLR.Plugin;

/// <summary>
/// Base class for demuxer plugins (capability "demux"), which split a file or
/// a stream into tracks. VLC tries demuxers from the highest score down, or
/// the one named by <c>--demux</c>: <see cref="OnOpen"/> looks at the first
/// bytes, adds the tracks, and refuses what it doesn't know. Then VLC calls
/// <see cref="Demux"/> again and again, each time for a little more data.
/// </summary>
/// <remarks>
/// Every time is in ticks (<see cref="VLCTick"/>, microseconds) from the start
/// of the media, which is 0. VLC calls a demuxer from one thread at a time.
/// </remarks>
public abstract unsafe class VLCDemuxBase : IDisposable
{
    // One table for all instances: VLC never unloads the plugin.
    private static readonly Interop.StreamOperations* Operations = CreateOperations();

    private Interop.Stream* _demux;
    private GCHandle _self;
    private readonly List<VLCTrack> _tracks = [];
    private long _time;
    private long _packetCount;
    private bool _disposed;
    private readonly FrameAllocationMeter? _allocations =
        VLCLRFeatures.FrameAllocationCheck ? new() : null;

    /// <summary>The demuxer's input and logger.</summary>
    protected VLCDemuxContext Context => new((nint)_demux);

    /// <summary>The bytes to demux.</summary>
    protected VLCStream Input => Context.Input;

    /// <summary>
    /// Called when the demuxer opens. Check that the input is in the right
    /// format, with <see cref="VLCStream.Peek"/>, and add its tracks, or return
    /// false: VLC then tries the next demuxer.
    /// </summary>
    protected abstract bool OnOpen(VLCDemuxContext context);

    /// <summary>
    /// Reads a little of the input, about one video frame: call
    /// <see cref="SetClock"/>, then send the data to its track. Runs for every
    /// frame: don't allocate.
    /// </summary>
    /// <returns>False at the end of the input.</returns>
    protected abstract bool Demux();

    /// <summary>The length of the media, or 0 when it is not known.</summary>
    protected virtual long Length => 0;

    /// <summary>Whether <see cref="SeekTo"/> can work, usually <see cref="VLCStream.CanSeek"/>.</summary>
    protected virtual bool CanSeek => false;

    /// <summary>Moves so that the next <see cref="Demux"/> reads what plays at <paramref name="time"/>.</summary>
    /// <param name="time">The time to go to</param>
    /// <param name="precise">False when a close and faster place will do, such as a key frame</param>
    /// <returns>False when it can't; stay at the same place then.</returns>
    protected virtual bool SeekTo(long time, bool precise) => false;

    /// <summary>Called when the demuxer closes.</summary>
    protected virtual void OnClose() { }

    /// <summary>Adds a video track.</summary>
    /// <param name="codec">The codec, or for raw pictures their format: <c>VlcFourcc.Codec*</c></param>
    /// <param name="width">Width in pixels</param>
    /// <param name="height">Height in pixels</param>
    /// <param name="frameRate">Frames per <paramref name="frameRateBase"/> seconds</param>
    /// <param name="frameRateBase">1, or 1001 for rates such as 30000/1001</param>
    /// <param name="sarNum">Width of a pixel, relative to <paramref name="sarDen"/></param>
    /// <param name="sarDen">Height of a pixel</param>
    protected VLCTrack AddVideoTrack(uint codec, int width, int height, int frameRate, int frameRateBase,
        int sarNum = 1, int sarDen = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameRateBase);

        Interop.EsFormat format;
        Interop.EsFormat.Init(&format, (int)Interop.EsFormatCategory.VideoEs, codec);
        Interop.VideoFormat.Setup(&format.Video, codec, width, height, width, height, sarNum, sarDen);
        format.Video.FrameRate = (uint)frameRate;
        format.Video.FrameRateBase = (uint)frameRateBase;
        return AddTrack(&format);
    }

    /// <summary>Adds a track of any kind. VLC copies the format.</summary>
    protected VLCTrack AddTrack(Interop.EsFormat* format)
    {
        Interop.EsOutId* id = Interop.EsOut.Add(_demux->Out, format);
        if (id == null)
            throw new InvalidOperationException("VLC did not add the track.");
        var track = new VLCTrack { Id = (nint)id };
        _tracks.Add(track);
        return track;
    }

    /// <summary>
    /// Tells VLC that everything before <paramref name="time"/> was sent. Call
    /// it before sending the data of that time.
    /// </summary>
    protected void SetClock(long time)
    {
        _time = time;
        Interop.EsOut.SetPcr(_demux->Out, VLCTick.Zero + time);
    }

    /// <summary>
    /// Sends the next <paramref name="size"/> bytes of <see cref="Input"/> to a
    /// track, without copying them through managed memory.
    /// </summary>
    /// <returns>False, with nothing sent, when the input ends before.</returns>
    protected bool SendFromInput(VLCTrack track, int size, long time)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        Interop.Frame* data = Interop.VlcStream.Block(_demux->S, (nuint)size);
        if (data == null)
            return false;
        if (data->BufferSize < (nuint)size)
        {
            Interop.VlcFrame.Release(data);
            return false;
        }
        Send(track, data, time);
        return true;
    }

    /// <summary>Sends a copy of <paramref name="data"/> to a track.</summary>
    protected void Send(VLCTrack track, ReadOnlySpan<byte> data, long time)
    {
        Interop.Frame* copy = Interop.VlcFrame.Alloc((nuint)data.Length);
        if (copy == null)
            throw new OutOfMemoryException();
        data.CopyTo(new Span<byte>(copy->Buffer, data.Length));
        Send(track, copy, time);
    }

    private void Send(VLCTrack track, Interop.Frame* data, long time)
    {
        data->Pts = data->Dts = VLCTick.Zero + time;
        _packetCount++;
        Interop.EsOut.Send(_demux->Out, (Interop.EsOutId*)track.Id, data);
    }

    /// <summary>Internal: called by the generated open callback.</summary>
    /// <returns>0 on success, -1 when the demuxer refused the input.</returns>
    public int InternalOpen(nint demuxPtr)
    {
        _demux = (Interop.Stream*)demuxPtr;
        try
        {
            VLCBuild.Log(Context.Logger);
            if (OnOpen(Context))
            {
                _self = GCHandle.Alloc(this);
                _demux->Sys = (void*)GCHandle.ToIntPtr(_self);
                _demux->Ops = Operations;
                Context.Logger.Info($"[VLCLR] Demuxer {GetType().Name} initialized successfully: {_tracks.Count} tracks");
                return 0;
            }
        }
        catch (Exception ex)
        {
            LogException("Open", ex);
        }

        // The next demuxer VLC tries adds its own.
        foreach (VLCTrack track in _tracks)
            Interop.EsOut.Del(_demux->Out, (Interop.EsOutId*)track.Id);
        DisposeQuietly();
        return -1;
    }

    /// <summary>Internal: called by the generated close callback.</summary>
    public static void InternalClose(nint demuxPtr)
    {
        var demux = (Interop.Stream*)demuxPtr;
        VLCDemuxBase self = Get(demux);
        try
        {
            self._allocations?.Stop();
            VLCLogger logger = self.Context.Logger;
            logger.Info($"[VLCLR] Closing demuxer: {self.GetType().Name} (sent {self._packetCount} packets)");
            if (self._allocations is { IsAllocationFree: true })
                logger.Info($"[VLCLR] {self.GetType().Name}: {self._allocations.Summary()}");
            else if (self._allocations is not null)
                logger.Warning($"[VLCLR] {self.GetType().Name}: {self._allocations.Summary()}");
            self.OnClose();
        }
        catch (Exception ex)
        {
            self.LogException("Close", ex);
        }
        self.DisposeQuietly();
        demux->Sys = null;
        demux->Ops = null;
        self._self.Free();
    }

    private static VLCDemuxBase Get(Interop.Stream* demux)
        => (VLCDemuxBase)GCHandle.FromIntPtr((nint)demux->Sys).Target!;

    // What VLC asks of a demuxer. The queries left null are answered by VLC:
    // not supported.
    private static Interop.StreamOperations* CreateOperations()
    {
        var operations = (Interop.StreamOperations*)NativeMemory.AllocZeroed((nuint)sizeof(Interop.StreamOperations));
        operations->CanSeek = &CanSeekCallback;
        operations->CanPause = &CanPauseCallback;
        operations->CanControlPace = &CanControlPaceCallback;
        operations->SetPauseState = &SetPauseStateCallback;
        operations->Demux.Demux = &DemuxCallback;
        operations->Demux.GetPtsDelay = &GetPtsDelayCallback;
        operations->Demux.GetPosition = &GetPositionCallback;
        operations->Demux.GetLength = &GetLengthCallback;
        operations->Demux.GetTime = &GetTimeCallback;
        operations->Demux.SetPosition = &SetPositionCallback;
        operations->Demux.SetTime = &SetTimeCallback;
        return operations;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DemuxCallback(Interop.Stream* demux)
    {
        VLCDemuxBase self = Get(demux);
        try
        {
            self._allocations?.BeginFrame();
            bool more = self.Demux();
            self._allocations?.EndFrame();
            return more ? Interop.VlcDemux.DemuxerSuccess : Interop.VlcDemux.DemuxerEof;
        }
        catch (Exception ex)
        {
            // Stops the media: the next call would likely fail the same way, forever.
            self.LogException("Demux", ex);
            return Interop.VlcDemux.DemuxerEgeneric;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte CanSeekCallback(Interop.Stream* demux)
    {
        VLCDemuxBase self = Get(demux);
        try
        {
            return self.CanSeek ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            self.LogException("CanSeek", ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long GetLengthCallback(Interop.Stream* demux) => Get(demux).SafeLength();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long GetTimeCallback(Interop.Stream* demux) => Get(demux)._time;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static double GetPositionCallback(Interop.Stream* demux)
    {
        VLCDemuxBase self = Get(demux);
        long length = self.SafeLength();
        if (length > 0)
            return Math.Clamp((double)self._time / length, 0, 1);
        long size = self.Input.Size;
        return size > 0 ? (double)self.Input.Position / size : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int SetTimeCallback(Interop.Stream* demux, long time, byte precise)
        => Get(demux).SafeSeek(time, precise != 0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int SetPositionCallback(Interop.Stream* demux, double position, byte precise)
    {
        VLCDemuxBase self = Get(demux);
        long length = self.SafeLength();
        return length > 0 ? self.SafeSeek((long)(position * length), precise != 0) : -1;
    }

    private long SafeLength()
    {
        try
        {
            return Length;
        }
        catch (Exception ex)
        {
            LogException("Length", ex);
            return 0;
        }
    }

    private int SafeSeek(long time, bool precise)
    {
        try
        {
            time = Math.Max(time, 0);
            if (!SeekTo(time, precise))
                return -1;
            _time = time;
            _allocations?.Restart();
            return 0;
        }
        catch (Exception ex)
        {
            LogException("SeekTo", ex);
            return -1;
        }
    }

    // How the bytes arrive is up to the input: a file waits, a live stream doesn't.

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte CanPauseCallback(Interop.Stream* demux)
        => new VLCStream((nint)demux->S).Ask(Interop.StreamQuery.CanPause) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte CanControlPaceCallback(Interop.Stream* demux)
        => new VLCStream((nint)demux->S).Ask(Interop.StreamQuery.CanControlPace) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetPtsDelayCallback(Interop.Stream* demux, long* delay)
    {
        var args = new VaList();
        args.Add(delay);
        return new VLCStream((nint)demux->S).Control(Interop.StreamQuery.GetPtsDelay, ref args);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int SetPauseStateCallback(Interop.Stream* demux, byte paused)
    {
        var args = new VaList();
        args.Add(paused);
        return new VLCStream((nint)demux->S).Control(Interop.StreamQuery.SetPauseState, ref args);
    }

    private void LogException(string callback, Exception ex)
    {
        try
        {
            Context.Logger.Error($"[VLCLR] Exception in {GetType().Name} {callback}: {ex.Message}");
        }
        catch
        {
            // Ignore logging failures
        }
    }

    private void DisposeQuietly()
    {
        try
        {
            Dispose();
        }
        catch (Exception ex)
        {
            LogException("Dispose", ex);
        }
    }

    /// <summary>Disposes the demuxer instance.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Disposes managed resources.</summary>
    protected virtual void Dispose(bool disposing) { }
}
