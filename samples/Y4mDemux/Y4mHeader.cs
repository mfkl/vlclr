using System.Globalization;
using VLCLR.Native;
using VLCLR.Native.Interop;

namespace Y4mDemuxSample;

/// <summary>The first line of a YUV4MPEG2 file, such as <c>YUV4MPEG2 W320 H240 F25:1 Ip A1:1 C420jpeg</c>.</summary>
internal sealed record Y4mHeader(uint Chroma, int Width, int Height, int FrameSize,
    int FrameRate, int FrameRateBase, int SarNum, int SarDen)
{
    public static ReadOnlySpan<byte> Magic => "YUV4MPEG2 "u8;

    /// <summary>Null when a field is missing or wrong, or the chroma is not supported.</summary>
    public static Y4mHeader? Parse(string line)
    {
        int width = 0, height = 0;
        (int Num, int Den) rate = default, sar = (1, 1);
        string chroma = "420";
        foreach (string field in line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..])
        {
            string value = field[1..];
            switch (field[0])
            {
                case 'W': width = Number(value); break;
                case 'H': height = Number(value); break;
                case 'F': rate = Ratio(value); break;
                case 'A': sar = Ratio(value); break;
                case 'C': chroma = value; break;
            }
        }
        if (width <= 0 || height <= 0 || rate.Num <= 0 || rate.Den <= 0)
            return null;
        if (sar.Num <= 0 || sar.Den <= 0)
            sar = (1, 1); // 0:0 is unknown

        // The two chroma planes' size, relative to the picture.
        (uint Codec, int DivX, int DivY) format = chroma switch
        {
            "420" or "420jpeg" or "420mpeg2" or "420paldv" => (VlcFourcc.CodecI420, 2, 2),
            "422" => (VlcFourcc.CodecI422, 2, 1),
            "444" => (VlcFourcc.CodecI444, 1, 1),
            "mono" => (VlcFourcc.CodecGrey, 0, 0),
            _ => default,
        };
        if (format.Codec == 0)
            return null;

        long size = (long)width * height;
        if (format.DivX != 0)
            size += 2L * ((width + format.DivX - 1) / format.DivX) * ((height + format.DivY - 1) / format.DivY);
        return size > int.MaxValue
            ? null
            : new Y4mHeader(format.Codec, width, height, (int)size, rate.Num, rate.Den, sar.Num, sar.Den);
    }

    /// <summary>When a frame starts.</summary>
    public long TimeOf(long frame)
        => (long)((Int128)frame * FrameRateBase * VLCTick.Second / FrameRate);

    /// <summary>The frame shown at a time.</summary>
    public long FrameAt(long time)
    {
        var frame = (long)((Int128)time * FrameRate / ((Int128)FrameRateBase * VLCTick.Second));
        // TimeOf rounds down, so a frame's own time can be just before its start.
        return TimeOf(frame + 1) <= time ? frame + 1 : frame;
    }

    private static int Number(string text)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;

    private static (int, int) Ratio(string text)
        => text.Split(':') is [var num, var den] ? (Number(num), Number(den)) : default;
}
