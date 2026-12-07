// VLC's gaussianblur as a zero-mode C# plugin: no .NET runtime, no GC.
//
// The same filter as samples/GaussianBlur, around VLCLR.Filters' kernels
// compiled unchanged, registered with VLCLR's ModuleBuilder and written
// against VLCLR's generated interop: VLCVideoFilterBase and the GaussianBlur
// class need the full runtime (GCHandle, exceptions, arrays that are freed).
// The state is a native struct in filter->p_sys, freed on close.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VLCLR.Filters.Video;
using VLCLR.Module;
using VLCLR.Native.Interop;

namespace ZeroBlur;

public static unsafe class BlurPlugin
{
    private const int MaxPlanes = 5; // PICTURE_PLANE_MAX

    private struct State
    {
        public int* Distribution;
        public int Dim;
        public int Simd;
        public int Lines, VisiblePitch, Pitch;
        public int* Scale;
        public int* Buffer;
        public ushort* Buffer16;
        public fixed long Divisors[MaxPlanes];
        public fixed long Reciprocals[MaxPlanes];
    }

    private static FilterOperations s_ops;

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_api_version")]
    public static byte* ApiVersion() => CString.FromLiteral("4.0.6"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_copyright")]
    public static byte* Copyright() => CString.FromLiteral("VLCLR"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry")]
    public static int Entry(nint vlcSet, nint opaque)
        => ModuleBuilder.Create(vlcSet, opaque)
            .WithName("zero_gaussianblur")
            .WithCapability("video filter")
            .WithScore(0)
            .WithNoUnload()
            .WithDescription("Gaussian blur video filter (zero-mode C#)")
            .WithSubcategory(VLCConfigSubcategory.SUBCAT_VIDEO_VFILTER)
            .AddFloatConfig("zero-gaussianblur-sigma", 2.0, "Gaussian's std deviation",
                "Gaussian's standard deviation. The blurring will take into account pixels up to 3*sigma away in any direction.")
            .WithOpenCallback(&Open)
            .Register();

    private static bool IsSupportedChroma(uint chroma)
        => chroma == VlcFourcc.CodecI420 || chroma == VlcFourcc.CodecYv12 || chroma == VlcFourcc.CodecI422;

    // VLC's callbacks run the filter's code inside Catch.Run: a throw is
    // logged and refuses the filter, or passes the picture through.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Open(nint filterPtr) => ZeroGuard.Open((Filter*)filterPtr, &OpenFilter, "zero_gaussianblur"u8);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static Picture* FilterVideo(Filter* filter, Picture* input)
        => ZeroGuard.FilterVideo(filter, input, &Blur, "zero_gaussianblur"u8);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Close(Filter* filter) => ZeroGuard.Close(filter, &CloseFilter, "zero_gaussianblur"u8);

    private static int OpenFilter(Filter* filter)
    {
        var log = new VlcLog(&filter->Obj, "zero_gaussianblur"u8);
        uint chroma = filter->FmtIn.Video.Chroma;
        if (!IsSupportedChroma(chroma))
        {
            log.Err($"Unsupported input chroma ({new ReadOnlySpan<byte>(&chroma, 4)})");
            return -1;
        }
        if (filter->FmtOut.Video.Chroma != chroma)
        {
            log.Err("Input and output chromas don't match"u8);
            return -1;
        }

        float sigma = 2f;
        Value value;
        if (Var.Inherit(&filter->Obj, CString.FromLiteral("zero-gaussianblur-sigma"u8), VlcVariables.VarFloat, &value) == 0)
            sigma = value.Float;
        if (!(sigma > 0))
        {
            log.Err("sigma must be greater than zero"u8);
            return -1;
        }

        State* s = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
        if (s == null)
            return -1;
        // Zero-mode arrays are never freed: copy it out once.
        int[] distribution = GaussianBlurReference.Distribution(sigma, out int dim);
        s->Dim = dim;
        s->Distribution = (int*)NativeMemory.Alloc((nuint)distribution.Length * sizeof(int));
        for (int i = 0; i < distribution.Length; i++)
            s->Distribution[i] = distribution[i];
        s->Simd = GaussianBlurSimd.IsSupported && GaussianBlurSimd.Fits(distribution) ? 1 : 0;
        s->Lines = s->VisiblePitch = s->Pitch = -1;
        filter->Sys = s;

        s_ops.FilterVideo = &FilterVideo;
        s_ops.Close = &Close;
        fixed (FilterOperations* ops = &s_ops)
            filter->Ops = ops;
        log.Dbg($"gaussian distribution is {2 * dim + 1} pixels wide ({(s->Simd != 0 ? "SimdMax" : "Reference")})");
        return 0;
    }

    private static Picture* Blur(Filter* filter, Picture* input)
    {
        if (input == null)
            return null;
        Picture* output = Filter.NewPicture(filter);
        if (output == null)
        {
            Picture.Release(input);
            return null;
        }

        State* s = (State*)filter->Sys;
        Plane* inPlanes = (Plane*)&input->P;
        Plane* outPlanes = (Plane*)&output->P;
        int count = Math.Min(Math.Min(input->Planes, output->Planes), MaxPlanes);
        Plane* luma = inPlanes;
        if (count > 0 && luma->VisibleLines > 0 && luma->VisiblePitch > 0)
        {
            Prepare(s, luma);
            for (int i = 0; i < count; i++)
            {
                Plane* inPlane = inPlanes + i;
                Plane* outPlane = outPlanes + i;
                if (inPlane->VisibleLines <= 0 || inPlane->VisiblePitch <= 0)
                    continue;
                int xFactor = luma->VisiblePitch / inPlane->VisiblePitch - 1;
                int yFactor = luma->VisibleLines / inPlane->VisibleLines - 1;
                if (s->Simd != 0)
                {
                    if (s->Divisors[i] == 0)
                    {
                        nuint cells = (nuint)inPlane->VisibleLines * (nuint)inPlane->VisiblePitch;
                        s->Divisors[i] = (long)NativeMemory.Alloc(cells * sizeof(int));
                        s->Reciprocals[i] = (long)NativeMemory.Alloc(cells * sizeof(float));
                        GaussianBlurSimd.ScaleTables(s->Scale, inPlane->Pitch, inPlane->VisibleLines, inPlane->VisiblePitch,
                            xFactor, yFactor, (int*)s->Divisors[i], (float*)s->Reciprocals[i]);
                    }
                    GaussianBlurSimdMax.Plane(inPlane->Pixels, inPlane->Pitch, inPlane->VisibleLines, inPlane->VisiblePitch,
                        outPlane->Pixels, outPlane->Pitch, xFactor, yFactor, s->Buffer16, s->Distribution, s->Dim,
                        (int*)s->Divisors[i], (float*)s->Reciprocals[i]);
                }
                else
                {
                    GaussianBlurReference.Plane(inPlane->Pixels, inPlane->Pitch, inPlane->VisibleLines, inPlane->VisiblePitch,
                        outPlane->Pixels, outPlane->Pitch, xFactor, yFactor, s->Buffer, s->Scale, s->Distribution, s->Dim);
                }
            }
        }

        Picture.CopyProperties(output, input);
        Picture.Release(input);
        return output;
    }

    private static void Prepare(State* s, Plane* luma)
    {
        if (luma->VisibleLines == s->Lines && luma->VisiblePitch == s->VisiblePitch && luma->Pitch == s->Pitch)
            return;
        FreeBuffers(s);
        s->Lines = luma->VisibleLines;
        s->VisiblePitch = luma->VisiblePitch;
        s->Pitch = luma->Pitch;
        nuint cells = (nuint)luma->VisibleLines * (nuint)luma->Pitch;
        s->Scale = (int*)NativeMemory.Alloc(cells * sizeof(int));
        GaussianBlurReference.Scale(s->Scale, s->Distribution, s->Dim, luma->VisibleLines, luma->VisiblePitch, luma->Pitch);
        if (s->Simd != 0)
            s->Buffer16 = (ushort*)NativeMemory.Alloc(cells * sizeof(ushort));
        else
            s->Buffer = (int*)NativeMemory.Alloc(cells * sizeof(int));
    }

    private static void FreeBuffers(State* s)
    {
        NativeMemory.Free(s->Scale);
        NativeMemory.Free(s->Buffer);
        NativeMemory.Free(s->Buffer16);
        s->Scale = null;
        s->Buffer = null;
        s->Buffer16 = null;
        for (int i = 0; i < MaxPlanes; i++)
        {
            NativeMemory.Free((void*)s->Divisors[i]);
            NativeMemory.Free((void*)s->Reciprocals[i]);
            s->Divisors[i] = 0;
            s->Reciprocals[i] = 0;
        }
    }

    private static void CloseFilter(Filter* filter)
    {
        State* s = (State*)filter->Sys;
        FreeBuffers(s);
        NativeMemory.Free(s->Distribution);
        NativeMemory.Free(s);
    }
}
