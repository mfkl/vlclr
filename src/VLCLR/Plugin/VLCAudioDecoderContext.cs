// VLC audio decoder context
// Safe access to a decoder's input and output formats
// VLC Version: 4.0.6

using VLCLR.Native;
using Interop = VLCLR.Native.Interop;

namespace VLCLR.Plugin;

/// <summary>
/// An audio decoder's <c>decoder_t</c>: the format of the packets it gets, and
/// the format of the samples it gives, which it sets while it opens.
/// </summary>
public readonly unsafe struct VLCAudioDecoderContext
{
    private readonly Interop.Decoder* _decoder;

    /// <summary>Creates a context over a native <c>decoder_t</c>.</summary>
    public VLCAudioDecoderContext(nint decoderPtr) => _decoder = (Interop.Decoder*)decoderPtr;

    /// <summary>A logger bound to this decoder's VLC object.</summary>
    public VLCLogger Logger => new((nint)_decoder);

    /// <summary>The native decoder pointer, for configuration and variables.</summary>
    public nint NativePtr => (nint)_decoder;

    /// <summary>The codec of the packets, a <see cref="VLCFourCC"/> or <c>VlcFourcc.Codec*</c> value.</summary>
    public uint Codec => _decoder->FmtIn->Codec;

    /// <summary>What the container says of the audio: rate, channels, block size. Any of it may be 0.</summary>
    public VLCAudioFormat InputFormat => *(VLCAudioFormat*)&_decoder->FmtIn->Audio;

    /// <summary>The codec's setup data from the container, often empty.</summary>
    public ReadOnlySpan<byte> ExtraData => new(_decoder->FmtIn->Extra, checked((int)_decoder->FmtIn->ExtraSize));

    /// <summary>The format of the decoded samples.</summary>
    public VLCAudioFormat OutputFormat => *(VLCAudioFormat*)&_decoder->FmtOut.Audio;

    /// <summary>
    /// Sets the format of the decoded samples, interleaved in the order of
    /// <see cref="VLCAudioChannels.Order"/>. Call it in <c>OnOpen</c>.
    /// </summary>
    /// <param name="sampleFormat">The samples: <see cref="VLCFourCC.S16L"/>, <see cref="VLCFourCC.FL32"/>, ...</param>
    /// <param name="rate">Sample rate</param>
    /// <param name="channels">Channels (<see cref="VLCAudioChannels"/> bits)</param>
    public void SetOutputFormat(uint sampleFormat, int rate, ushort channels)
    {
        if (rate <= 0)
            throw new ArgumentOutOfRangeException(nameof(rate));
        if (VLCAudioChannels.Count(channels) == 0)
            throw new ArgumentException("An output needs at least one channel.", nameof(channels));

        _decoder->FmtOut.Codec = sampleFormat;
        Interop.AudioFormat* audio = &_decoder->FmtOut.Audio;
        audio->Format = sampleFormat;
        audio->Rate = (uint)rate;
        audio->PhysicalChannels = channels;
        audio->ChannelType = Interop.AudioChannelType.Bitmap;
        Interop.Aout.FormatPrepare(audio);
    }
}
