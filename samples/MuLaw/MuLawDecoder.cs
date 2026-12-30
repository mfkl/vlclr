using VLCLR.Native;
using VLCLR.Native.Interop;
using VLCLR.Plugin;

namespace MuLawSample;

/// <summary>
/// A G.711 mu-law decoder, the codec of phone calls: one byte per sample, 16
/// bits once decoded. Same output as VLC's own g711 decoder. The smallest
/// decoder there is, to show <see cref="VLCAudioDecoderBase"/>.
/// </summary>
[VLCModule("dotnet_mulaw")]
[VLCCapability("audio decoder", Score = 0)]
[VLCDescription("G.711 mu-law decoder (C#)")]
public partial class MuLawDecoder : VLCAudioDecoderBase
{
    private static readonly short[] Table = CreateTable();

    private int _channels;

    protected override bool OnOpen(VLCAudioDecoderContext context)
    {
        VLCAudioFormat input = context.InputFormat;
        if (context.Codec != VlcFourcc.CodecMulaw || input.Rate == 0)
            return false;

        // The container may give the number of channels, but not which.
        ushort channels = input.PhysicalChannels != 0 ? input.PhysicalChannels : VLCAudioChannels.Default(input.Channels);
        _channels = VLCAudioChannels.Count(channels);
        if (_channels == 0)
            return false;

        context.SetOutputFormat(VlcFourcc.CodecS16n, (int)input.Rate, channels);
        return true;
    }

    protected override void Decode(ReadOnlySpan<byte> packet)
    {
        int frames = packet.Length / _channels;
        if (frames == 0)
            return;

        Span<short> output = NewOutput<short>(frames);
        for (int i = 0; i < output.Length; i++)
            output[i] = Table[packet[i]];
    }

    // G.711: the bits are inverted; then a sign, a 3-bit exponent and a 4-bit
    // mantissa, on a scale shifted by 33 (132 in 16 bits).
    private static short[] CreateTable()
    {
        var table = new short[256];
        for (int code = 0; code < table.Length; code++)
        {
            int bits = ~code;
            int magnitude = ((((bits & 0x0F) << 3) + 132) << ((bits >> 4) & 7)) - 132;
            table[code] = (short)((bits & 0x80) != 0 ? -magnitude : magnitude);
        }
        return table;
    }
}
