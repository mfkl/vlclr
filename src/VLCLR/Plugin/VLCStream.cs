// VLC byte stream wrapper
// Reading, peeking and seeking a demuxer's input
// VLC Version: 4.0.6

using System.Runtime.InteropServices;
using VLCLR.Native;
using Interop = VLCLR.Native.Interop;

namespace VLCLR.Plugin;

/// <summary>The bytes a demuxer reads: a file, a network stream, the inside of an archive.</summary>
public readonly unsafe struct VLCStream
{
    private readonly Interop.Stream* _stream;

    /// <summary>Wraps a native <c>stream_t</c>.</summary>
    public VLCStream(nint streamPtr) => _stream = (Interop.Stream*)streamPtr;

    /// <summary>The native stream pointer.</summary>
    public nint NativePtr => (nint)_stream;

    /// <summary>The offset of the next byte to read.</summary>
    public long Position => (long)Interop.VlcStream.Tell(_stream);

    /// <summary>The size in bytes, or -1 when it is not known.</summary>
    public long Size
    {
        get
        {
            ulong size;
            var args = new VaList();
            args.Add(&size);
            return Control(Interop.StreamQuery.GetSize, ref args) == 0 ? (long)size : -1;
        }
    }

    /// <summary>Whether <see cref="Seek"/> can work.</summary>
    public bool CanSeek => Ask(Interop.StreamQuery.CanSeek);

    /// <summary>
    /// The next bytes, without moving past them. Fewer than
    /// <paramref name="count"/> at the end of the stream. Valid until the next
    /// call on this stream.
    /// </summary>
    public ReadOnlySpan<byte> Peek(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        byte* bytes;
        nint length = Interop.VlcStream.Peek(_stream, &bytes, (nuint)count);
        return length > 0 ? new ReadOnlySpan<byte>(bytes, (int)length) : default;
    }

    /// <summary>Reads into <paramref name="buffer"/>. Waits until it is full or the stream ends.</summary>
    /// <returns>The number of bytes read.</returns>
    public int Read(Span<byte> buffer)
    {
        fixed (byte* p = buffer)
            return Math.Max((int)Interop.VlcStream.Read(_stream, p, (nuint)buffer.Length), 0);
    }

    /// <summary>Reads a line of text, without its end. Null at the end of the stream.</summary>
    public string? ReadLine()
    {
        byte* line = Interop.VlcStream.ReadLine(_stream);
        if (line == null)
            return null;
        string text = Marshal.PtrToStringUTF8((nint)line)!;
        Interop.VlcMemory.Free(line);
        return text;
    }

    /// <summary>Moves to <paramref name="position"/>, in bytes from the start.</summary>
    /// <returns>False when the stream can't.</returns>
    public bool Seek(long position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        return Interop.VlcStream.Seek(_stream, (ulong)position) == 0;
    }

    /// <summary>vlc_stream_Control for a query that answers with one <c>bool</c>.</summary>
    internal bool Ask(Interop.StreamQuery query)
    {
        byte answer = 0;
        var args = new VaList();
        args.Add(&answer);
        return Control(query, ref args) == 0 && answer != 0;
    }

    internal int Control(Interop.StreamQuery query, ref VaList args)
        => Interop.VlcStream.VaControl(_stream, (int)query, args.Pointer);
}
