// VLC Video Filter Base Class
// Provides a base class for video filter plugins with lifecycle management
// VLC Version: 4.0.6

using System.Runtime.InteropServices;
using VLCLR.Module;
using VLCLR.Native;

namespace VLCLR.Plugin;

/// <summary>
/// Base class for video filter plugins. Handles lifecycle, state management,
/// and error handling. Subclass and override ProcessFrame().
/// </summary>
public abstract class VLCVideoFilterBase : IDisposable
{
    private nint _filterPtr;
    private long _frameCount;
    private bool _initialized;
    private bool _firstFrame = true;
    private bool _disposed;

    private VLCFilterContext _context;
    private GCHandle _filterOpsHandle;
    private VLCFilterOperations _filterOps;
    private readonly FrameAllocationMeter? _allocations =
        VLCLRFeatures.FrameAllocationCheck ? new() : null;

    /// <summary>
    /// Current frame count (increments each frame).
    /// </summary>
    protected long FrameCount => Interlocked.Read(ref _frameCount);

    /// <summary>
    /// Whether the filter is initialized.
    /// </summary>
    protected bool IsInitialized => _initialized;

    /// <summary>
    /// Access to filter context (format, logger, etc.).
    /// </summary>
    protected VLCFilterContext Context => _context;

    /// <summary>
    /// Called when filter opens. Override to perform custom initialization.
    /// Base implementation does nothing. Return false to fail open.
    /// </summary>
    /// <param name="context">The filter context with format and logging access</param>
    protected virtual bool OnOpen(VLCFilterContext context) => true;

    /// <summary>
    /// Called when filter closes. Override to perform custom cleanup.
    /// Base implementation does nothing.
    /// </summary>
    protected virtual void OnClose() { }

    /// <summary>
    /// Called when video format changes or flush is requested.
    /// Override to reset any frame-specific state.
    /// </summary>
    protected virtual void OnFlush() { }

    /// <summary>
    /// Process a video frame. Override to implement filter logic.
    /// </summary>
    /// <param name="frame">The video frame to process (in-place modification).</param>
    protected virtual void ProcessFrame(VLCFrame frame) { }

    /// <summary>
    /// Processes a frame and selects the picture returned to VLC.
    /// Override this for out-of-place GPU filters. A newly allocated output
    /// receives the input properties (<see cref="SetOutputProperties"/>) and
    /// the input is released by the base.
    /// </summary>
    /// <param name="frame">The input frame owned by the callback.</param>
    /// <returns>The input picture, a newly allocated output picture, or zero.</returns>
    protected virtual nint ProcessFrameToOutput(VLCFrame frame)
    {
        ProcessFrame(frame);
        return frame.NativePtr;
    }

    /// <summary>
    /// Sets the properties (date, field flags, ...) of the picture that
    /// <see cref="ProcessFrameToOutput"/> returned in place of the input,
    /// before the input is released. The base copies them all from the input
    /// (picture_CopyProperties); override to change some of them afterwards,
    /// for example to give a delayed picture its own date.
    /// </summary>
    /// <param name="output">The picture returned to VLC.</param>
    /// <param name="input">The input picture of this call.</param>
    protected virtual void SetOutputProperties(nint output, nint input)
        => VLCCore.PictureCopyProperties(output, input);

    /// <summary>
    /// Called on first frame. Override for one-time setup that needs frame info.
    /// </summary>
    /// <param name="frame">The first video frame</param>
    protected virtual void OnFirstFrame(VLCFrame frame) { }

    /// <summary>
    /// Internal: Called by the Open callback to initialize the filter.
    /// </summary>
    /// <param name="filterPtr">Pointer to filter_t</param>
    /// <param name="filterVideo">Function pointer for FilterVideo callback</param>
    /// <param name="close">Function pointer for Close callback</param>
    /// <param name="flush">Optional function pointer for Flush callback</param>
    /// <returns>0 on success, non-zero on failure</returns>
    public unsafe int InternalOpen(nint filterPtr, delegate* unmanaged<nint, nint, nint> filterVideo,
        delegate* unmanaged<nint, void> close, delegate* unmanaged<nint, void> flush = null)
    {
        try
        {
            _filterPtr = filterPtr;
            _context = new VLCFilterContext(filterPtr);

            // Log filter opening
            VLCBuild.Log(_context.Logger);
            _context.Logger.Info($"[VLCLR] Opening video filter: {GetType().Name}");
            _context.Logger.Info($"[VLCLR] Format: {_context.Width}x{_context.Height} {_context.ChromaString}");

            // Call derived class initialization
            if (!OnOpen(_context))
            {
                _context.Logger.Error($"[VLCLR] Filter {GetType().Name} OnOpen() returned false");
                return -1;
            }

            // Set up filter operations
            _filterOps = new VLCFilterOperations
            {
                FilterVideo = (nint)filterVideo,
                Close = (nint)close,
                Flush = flush != null ? (nint)flush : 0,
            };

            // Pin the operations struct
            _filterOpsHandle = GCHandle.Alloc(_filterOps, GCHandleType.Pinned);
            _context.SetOperations(_filterOpsHandle.AddrOfPinnedObject());

            _initialized = true;
            _context.Logger.Info($"[VLCLR] Filter {GetType().Name} initialized successfully");

            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                _context.Logger.Error($"[VLCLR] Exception in filter Open: {ex.Message}");
            }
            catch
            {
                // Ignore logging failures
            }
            return -1;
        }
    }

    /// <summary>
    /// Internal: Called by the FilterVideo callback to process a frame.
    /// Handles exception safety - on error, returns the input picture unchanged.
    /// </summary>
    /// <param name="filterPtr">Pointer to filter_t</param>
    /// <param name="picturePtr">Pointer to picture_t</param>
    /// <returns>The picture pointer (same as input for in-place filters)</returns>
    public nint InternalFilterVideo(nint filterPtr, nint picturePtr)
    {
        try
        {
            if (!_initialized || picturePtr == 0)
                return picturePtr;

            _allocations?.BeginFrame();
            var frame = new VLCFrame(picturePtr, _context);

            // Handle first frame
            if (_firstFrame)
            {
                _firstFrame = false;
                OnFirstFrame(frame);
            }

            // Process the frame
            nint outputPicture = ProcessFrameToOutput(frame);

            // Increment frame count
            Interlocked.Increment(ref _frameCount);

            if (outputPicture != picturePtr)
            {
                if (outputPicture != 0)
                {
                    SetOutputProperties(outputPicture, picturePtr);
                }
                VLCCore.PictureRelease(picturePtr);
            }

            _allocations?.EndFrame();
            return outputPicture;
        }
        catch (Exception ex)
        {
            // Log error but don't crash - return picture unchanged
            try
            {
                _context.Logger.Error($"[VLCLR] Exception in FilterVideo: {ex.Message}");
            }
            catch
            {
                // Ignore logging failures
            }

            // Only the frame itself can throw: count it, exception and message included.
            _allocations?.EndFrame();
            return picturePtr;
        }
    }

    /// <summary>
    /// Internal: Called by the Close callback to clean up.
    /// </summary>
    /// <param name="filterPtr">Pointer to filter_t</param>
    public void InternalClose(nint filterPtr)
    {
        try
        {
            _allocations?.Stop();
            _context.Logger.Info($"[VLCLR] Closing video filter: {GetType().Name} (processed {FrameCount} frames)");
            ReportAllocations();

            OnClose();

            // Free pinned operations
            if (_filterOpsHandle.IsAllocated)
            {
                _filterOpsHandle.Free();
            }

            _initialized = false;
        }
        catch (Exception ex)
        {
            try
            {
                _context.Logger.Error($"[VLCLR] Exception in filter Close: {ex.Message}");
            }
            catch
            {
                // Ignore logging failures
            }
        }
    }

    /// <summary>
    /// Logs what the frames allocated on the managed heap after the warm-up:
    /// a warning when they allocated anything (see <see cref="FrameAllocationMeter"/>).
    /// </summary>
    private void ReportAllocations()
    {
        if (_allocations is null)
            return;

        string message = $"[VLCLR] {GetType().Name}: {_allocations.Summary()}";
        if (_allocations.IsAllocationFree)
        {
            _context.Logger.Info(message);
        }
        else
        {
            _context.Logger.Warning(message);
        }
    }

    /// <summary>
    /// Internal: Called by the Flush callback.
    /// </summary>
    /// <param name="filterPtr">Pointer to filter_t</param>
    public void InternalFlush(nint filterPtr)
    {
        try
        {
            OnFlush();
            _firstFrame = true; // Reset first frame flag on flush
            _allocations?.Restart();
        }
        catch (Exception ex)
        {
            try
            {
                _context.Logger.Error($"[VLCLR] Exception in filter Flush: {ex.Message}");
            }
            catch
            {
                // Ignore logging failures
            }
        }
    }

    /// <summary>
    /// Disposes the filter instance.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Disposes managed and unmanaged resources.
    /// </summary>
    /// <param name="disposing">True if called from Dispose(), false from finalizer</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;

        if (disposing)
        {
            // Clean up managed resources
        }

        // Clean up unmanaged resources
        if (_filterOpsHandle.IsAllocated)
        {
            _filterOpsHandle.Free();
        }

        _disposed = true;
    }

    /// <summary>
    /// Finalizer.
    /// </summary>
    ~VLCVideoFilterBase()
    {
        Dispose(false);
    }
}
