// VLC's gain filter as a zero-mode C# plugin: no .NET runtime, no GC.
//
// The same filter as samples/Gain (every 32-bit float sample times
// --zero-gain-value), registered with VLCLR's ModuleBuilder and written
// against VLCLR's generated interop: VLCAudioFilterBase needs the full
// runtime (GCHandle, exceptions). The gain is kept in filter->p_sys itself,
// so the filter allocates nothing.

using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VLCLR.Module;
using VLCLR.Native.Interop;

namespace ZeroGain;

public static unsafe class GainPlugin
{
    private static FilterOperations s_ops;

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_api_version")]
    public static byte* ApiVersion() => CString.FromLiteral("4.0.6"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_copyright")]
    public static byte* Copyright() => CString.FromLiteral("VLCLR"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry")]
    public static int Entry(nint vlcSet, nint opaque)
        => ModuleBuilder.Create(vlcSet, opaque)
            .WithName("zero_gain")
            .WithCapability("audio filter")
            .WithScore(0)
            .WithNoUnload()
            .WithDescription("Gain control filter (zero-mode C#)")
            .WithSubcategory(VLCConfigSubcategory.SUBCAT_AUDIO_AFILTER)
            .AddFloatConfig("zero-gain-value", 1.0, "Gain multiplier", "Increase or decrease the gain (default 1.0)")
            .WithOpenCallback(&Open)
            .Register();

    // VLC's callbacks run the filter's code inside Catch.Run: a throw is
    // logged and refuses the filter, or passes the block through.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Open(nint filterPtr) => ZeroGuard.Open((Filter*)filterPtr, &OpenFilter, "zero_gain"u8);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static Frame* FilterAudio(Filter* filter, Frame* block)
        => ZeroGuard.FilterAudio(filter, block, &Amplify, "zero_gain"u8);

    private static int OpenFilter(Filter* filter)
    {
        ref AudioFormat input = ref filter->FmtIn.Audio;
        if (input.ChannelType != AudioChannelType.Bitmap || input.PhysicalChannels == 0)
            return -1;

        float gain = 1f;
        Value value;
        if (Var.Inherit(&filter->Obj, CString.FromLiteral("zero-gain-value"u8), VlcVariables.VarFloat, &value) == 0)
            gain = value.Float;

        // 32-bit float in and out, at the input's rate and channels: VLC
        // converts what comes before and after the filter.
        input.Format = VlcFourcc.CodecFl32;
        Aout.FormatPrepare((AudioFormat*)&filter->FmtIn.Audio);
        filter->FmtIn.Codec = VlcFourcc.CodecFl32;
        filter->FmtOut.Audio = filter->FmtIn.Audio;
        filter->FmtOut.Codec = VlcFourcc.CodecFl32;

        // The gain itself in p_sys: nothing to allocate or free.
        void* sys = null;
        *(float*)&sys = gain;
        filter->Sys = sys;

        s_ops.FilterAudio = &FilterAudio;
        s_ops.Close = &Close;
        fixed (FilterOperations* ops = &s_ops)
            filter->Ops = ops;
        new VlcLog(&filter->Obj, "zero_gain"u8).Dbg($"gain multiplier sets to {gain:0.00}x");
        return 0;
    }

    private static Frame* Amplify(Filter* filter, Frame* block)
    {
        if (block == null)
            return null;

        void* sys = filter->Sys;
        float gain = *(float*)&sys;
        if (gain == 1f)
            return block;

        int channels = BitOperations.PopCount(filter->FmtIn.Audio.PhysicalChannels);
        ulong count = (ulong)block->NbSamples * (ulong)channels;
        if (count * sizeof(float) > block->BufferSize)
            return block;

        GainKernel.Amplify((float*)block->Buffer, (int)count, gain);
        return block;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Close(Filter* filter)
    {
    }
}
