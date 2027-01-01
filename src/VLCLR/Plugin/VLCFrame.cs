// VLC Frame wrapper
// Provides safe access to video frame data
// VLC Version: 4.0.6

using System.Runtime.CompilerServices;
using VLCLR.Native;

namespace VLCLR.Plugin;

/// <summary>
/// Provides safe access to video frame data.
/// This is a ref struct to ensure stack allocation and zero GC pressure in the hot path.
/// </summary>
public readonly ref struct VLCFrame
{
    private readonly nint _picturePtr;
    private readonly VLCFilterContext _context;

    /// <summary>
    /// Creates a frame wrapper from a native picture pointer.
    /// </summary>
    /// <param name="picturePtr">Pointer to picture_t</param>
    /// <param name="context">The filter context</param>
    public VLCFrame(nint picturePtr, VLCFilterContext context)
    {
        _picturePtr = picturePtr;
        _context = context;
    }

    /// <summary>
    /// Gets the native picture pointer for advanced use.
    /// </summary>
    public nint NativePtr => _picturePtr;

    /// <summary>
    /// Gets whether this frame is valid (has a non-null picture pointer).
    /// </summary>
    public bool IsValid => _picturePtr != 0;

    /// <summary>
    /// Gets the filter context associated with this frame.
    /// </summary>
    public VLCFilterContext Context => _context;

    /// <summary>
    /// Gets the pointer to plane 0 pixels (the main/Y plane).
    /// </summary>
    public nint Pixels => GetPlane(0).Pixels;

    /// <summary>
    /// Gets the pitch (bytes per line) for plane 0.
    /// </summary>
    public int Pitch => GetPlane(0).Pitch;

    /// <summary>
    /// Gets the visible pitch (bytes per visible line) for plane 0.
    /// </summary>
    public int VisiblePitch => GetPlane(0).VisiblePitch;

    /// <summary>
    /// Gets the number of visible lines for plane 0.
    /// </summary>
    public int VisibleLines => GetPlane(0).VisibleLines;

    /// <summary>
    /// Gets the chroma (pixel format) as a FourCC value.
    /// </summary>
    public uint Chroma => GetPicture().Format.Chroma;

    /// <summary>
    /// Gets the frame width.
    /// </summary>
    public int Width => (int)GetPicture().Format.VisibleWidth;

    /// <summary>
    /// Gets the frame height.
    /// </summary>
    public int Height => (int)GetPicture().Format.VisibleHeight;

    /// <summary>
    /// Gets the number of planes in this frame.
    /// </summary>
    public int PlaneCount => GetPicture().PlaneCount;

    /// <summary>
    /// Gets the display timestamp (PTS) for this frame.
    /// </summary>
    public long Date => GetPicture().Date;

    /// <summary>
    /// Gets a span over the pixel data for a specific plane, with the padding
    /// that can follow each line (see <see cref="GetVisibleLine"/>).
    /// </summary>
    /// <param name="planeIndex">The plane index (0-4)</param>
    /// <returns>A span of bytes covering the plane's pixel data</returns>
    public unsafe Span<byte> GetPlaneSpan(int planeIndex)
    {
        var plane = GetPlane(planeIndex);
        if (plane.Pixels == 0) return Span<byte>.Empty;

        // Calculate total size: pitch * lines
        int size = plane.Pitch * plane.Lines;
        if (size <= 0) return Span<byte>.Empty;

        return new Span<byte>((void*)plane.Pixels, size);
    }

    /// <summary>
    /// Gets the visible bytes of one line of a plane, without the padding that
    /// can follow them in memory.
    /// </summary>
    /// <param name="planeIndex">The plane index (0-4)</param>
    /// <param name="line">The line, from 0 to the plane's <see cref="VLCPlane.VisibleLines"/> - 1</param>
    public unsafe Span<byte> GetVisibleLine(int planeIndex, int line)
    {
        var plane = GetPlane(planeIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(line, plane.VisibleLines);
        return new Span<byte>((byte*)plane.Pixels + (nint)line * plane.Pitch, plane.VisiblePitch);
    }

    /// <summary>
    /// Gets a span over the entire plane 0 pixel data.
    /// </summary>
    public Span<byte> PixelSpan => GetPlaneSpan(0);

    /// <summary>
    /// Gets the plane data for a specific plane index.
    /// </summary>
    /// <param name="planeIndex">The plane index (0-4)</param>
    /// <returns>The plane structure</returns>
    public VLCPlane GetPlane(int planeIndex)
    {
        return GetPicture().GetPlane(planeIndex);
    }

    /// <summary>
    /// Gets the borrowed D3D11 texture and array slice for a GPU-backed frame.
    /// The returned COM pointer is valid only while VLC owns this frame callback.
    /// </summary>
    public unsafe bool TryGetD3D11Surface(out VLCD3D11Surface surface)
    {
        surface = default;
        if (_picturePtr == 0)
        {
            return false;
        }

        VLCPicture* picture = (VLCPicture*)_picturePtr;
        if (!VLCFourCC.IsD3D11Opaque(picture->Format.Chroma) ||
            picture->Context == 0)
        {
            return false;
        }

        VLCD3D11PictureContext* pictureContext =
            (VLCD3D11PictureContext*)picture->Context;
        if (pictureContext->System.Texture0 == 0)
        {
            return false;
        }

        surface = new VLCD3D11Surface(
            pictureContext->System.Texture0,
            pictureContext->System.ArraySlice,
            pictureContext->System.VideoProcessorInputView);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe VLCPicture GetPicture()
    {
        return *(VLCPicture*)_picturePtr;
    }
}
