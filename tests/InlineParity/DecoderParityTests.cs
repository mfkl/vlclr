using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using InlineParity.Native;
using VLCLR.Native.Interop;

namespace InlineParity;

/// <summary>Decoder.UpdateAudioFormat and QueueAudio against the inlines of vlc_codec.h.</summary>
public unsafe class DecoderParityTests
{
    private static int s_formatResult;
    private static readonly List<(string Call, nint Decoder, nint Block)> s_calls = [];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int FormatUpdate(Decoder* decoder)
    {
        s_calls.Add(("format_update", (nint)decoder, 0));
        return s_formatResult;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Queue(Decoder* decoder, Frame* block)
        => s_calls.Add(("queue", (nint)decoder, (nint)block));

    [SkippableTheory]
    [InlineData(true, 0)]
    [InlineData(true, -1)]
    [InlineData(false, 0)]
    public void UpdateAudioFormat_matches(bool hasCallback, int result)
    {
        ParityLibrary.Require();
        s_formatResult = result;
        EsFormat input = new() { Cat = EsFormatCategory.AudioEs };
        DecoderOwnerCallbacks callbacks = default;
        callbacks.Audio.FormatUpdate = hasCallback ? &FormatUpdate : null;
        Decoder decoder = new() { FmtIn = &input, Cbs = &callbacks };

        s_calls.Clear();
        int c = ParityNative.parity_decoder_UpdateAudioFormat((nint)(&decoder));
        var cCalls = s_calls.ToArray();
        s_calls.Clear();
        int managed = Decoder.UpdateAudioFormat(&decoder);

        Assert.Equal(c, managed);
        Assert.Equal(cCalls, s_calls);
        Assert.Equal(hasCallback ? 1 : 0, cCalls.Length);
    }

    [SkippableFact]
    public void QueueAudio_matches()
    {
        ParityLibrary.Require();
        EsFormat input = new() { Cat = EsFormatCategory.AudioEs };
        DecoderOwnerCallbacks callbacks = default;
        callbacks.Audio.Queue = &Queue;
        Decoder decoder = new() { FmtIn = &input, Cbs = &callbacks };
        Frame block = default;

        s_calls.Clear();
        ParityNative.parity_decoder_QueueAudio((nint)(&decoder), (nint)(&block));
        Decoder.QueueAudio(&decoder, &block);

        Assert.Equal(2, s_calls.Count);
        Assert.Equal(("queue", (nint)(&decoder), (nint)(&block)), s_calls[0]);
        Assert.Equal(s_calls[0], s_calls[1]);
    }
}
