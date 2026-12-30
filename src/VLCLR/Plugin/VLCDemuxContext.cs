// VLC demuxer context
// Safe access to a demuxer's input
// VLC Version: 4.0.6

using System.Runtime.InteropServices;
using Interop = VLCLR.Native.Interop;

namespace VLCLR.Plugin;

/// <summary>A demuxer's <c>demux_t</c>: where its bytes come from.</summary>
public readonly unsafe struct VLCDemuxContext
{
    private readonly Interop.Stream* _demux;

    /// <summary>Creates a context over a native <c>demux_t</c>.</summary>
    public VLCDemuxContext(nint demuxPtr) => _demux = (Interop.Stream*)demuxPtr;

    /// <summary>A logger bound to this demuxer's VLC object.</summary>
    public VLCLogger Logger => new((nint)_demux);

    /// <summary>The native demuxer pointer, for configuration and variables.</summary>
    public nint NativePtr => (nint)_demux;

    /// <summary>The bytes to demux.</summary>
    public VLCStream Input => new((nint)_demux->S);

    /// <summary>The address of the input, such as <c>file:///C:/clip.y4m</c>.</summary>
    public string? Url => Marshal.PtrToStringUTF8((nint)_demux->Url);
}

/// <summary>An audio, video or subtitle track that a demuxer gives VLC.</summary>
public readonly record struct VLCTrack
{
    internal nint Id { get; init; }
}
