using VLCLR.Native;
using VLCLR.Native.Interop;
using VLCLR.Plugin;

namespace Y4mDemuxSample;

/// <summary>
/// A demuxer for YUV4MPEG2 (.y4m), uncompressed video: a line of text with the
/// format, then for each frame a "FRAME" line and the pixels. A small demuxer
/// with a length and exact seeking, to show <see cref="VLCDemuxBase"/>.
/// </summary>
[VLCModule("dotnet_y4m")]
[VLCCapability("demux", Score = 0)]
[VLCDescription("YUV4MPEG2 demuxer (C#)")]
public partial class Y4mDemuxer : VLCDemuxBase
{
    private Y4mHeader _header = null!;
    private VLCTrack _video;
    private long _firstFrame; // position in the file
    private long _frameCount; // 0 when unknown
    private long _next;       // number of the next frame

    // Every frame is as long as the first when no FRAME line has parameters.
    private long FrameStride => "FRAME\n"u8.Length + _header.FrameSize;

    protected override bool OnOpen(VLCDemuxContext context)
    {
        if (!Input.Peek(Y4mHeader.Magic.Length).SequenceEqual(Y4mHeader.Magic))
            return false;

        string line = Input.ReadLine() ?? "";
        if (Y4mHeader.Parse(line) is not { } header)
        {
            context.Logger.Error($"Unsupported YUV4MPEG2 header: {line}");
            return false;
        }

        _header = header;
        _firstFrame = Input.Position;
        _frameCount = Math.Max(Input.Size - _firstFrame, 0) / FrameStride;
        _video = AddVideoTrack(header.Chroma, header.Width, header.Height,
            header.FrameRate, header.FrameRateBase, header.SarNum, header.SarDen);
        return true;
    }

    protected override bool Demux()
    {
        long time = _header.TimeOf(_next);
        SetClock(time);
        if (!ReadFrameLine() || !SendFromInput(_video, _header.FrameSize, time))
            return false;
        _next++;
        return true;
    }

    protected override long Length => _header.TimeOf(_frameCount);

    protected override bool CanSeek => _frameCount > 0 && Input.CanSeek;

    protected override bool SeekTo(long time, bool precise)
    {
        long frame = Math.Min(_header.FrameAt(time), _frameCount);
        if (!Input.Seek(_firstFrame + frame * FrameStride))
            return false;
        _next = frame;
        return true;
    }

    private bool ReadFrameLine()
    {
        Span<byte> line = stackalloc byte[6];
        if (Input.Read(line) < line.Length)
            return false;
        if (!line[..5].SequenceEqual("FRAME"u8))
        {
            Context.Logger.Error("No frame where one should be");
            return false;
        }

        // Skip the parameters.
        Span<byte> last = line[5..];
        while (last[0] != (byte)'\n')
            if (Input.Read(last) == 0)
                return false;
        return true;
    }
}
