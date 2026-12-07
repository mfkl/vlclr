// VLC's yadif deinterlacer as a zero-mode C# plugin: no .NET runtime, no GC.
//
// The same filter as samples/Yadif, around VLCLR.Filters' YadifScalar and
// XDeinterlace compiled unchanged, registered with VLCLR's ModuleBuilder and
// written against VLCLR's generated interop: VLCVideoFilterBase and the Yadif
// class need the full runtime (GCHandle, exceptions, arrays that are freed).
// The state is a native struct in filter->p_sys, freed on close.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VLCLR.Filters.Video;
using VLCLR.Module;
using VLCLR.Native;
using VLCLR.Native.Interop;

namespace ZeroYadif;

public static unsafe class YadifPlugin
{
    private const int MaxPlanes = 5; // PICTURE_PLANE_MAX

    private struct State
    {
        // 1 or 2 bytes per sample.
        public int PixelSize;

        // The last three input pictures, oldest first, held (pp_history), and
        // their dates (meta).
        public Picture* History0, History1, History2;
        public fixed long Dates[3];

        // How many pictures the output is behind the input: 0 until yadif has
        // its three pictures, then 1 (i_frame_offset).
        public int FrameOffset;
    }

    private static FilterOperations s_ops;

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_api_version")]
    public static byte* ApiVersion() => CString.FromLiteral("4.0.6"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_copyright")]
    public static byte* Copyright() => CString.FromLiteral("VLCLR"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry")]
    public static int Entry(nint vlcSet, nint opaque)
        => ModuleBuilder.Create(vlcSet, opaque)
            .WithName("zero_yadif")
            .WithCapability("video filter")
            .WithScore(0)
            .WithNoUnload()
            .WithDescription("Yadif deinterlacer (zero-mode C#)")
            .WithSubcategory(VLCConfigSubcategory.SUBCAT_VIDEO_VFILTER)
            .WithOpenCallback(&Open)
            .Register();

    // VLC's callbacks run the filter's code inside Catch.Run: a throw is
    // logged and refuses the filter, or passes the picture through.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Open(nint filterPtr) => ZeroGuard.Open((Filter*)filterPtr, &OpenFilter, "zero_yadif"u8);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static Picture* FilterVideo(Filter* filter, Picture* input)
        => ZeroGuard.FilterVideo(filter, input, &Deinterlace, "zero_yadif"u8);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Flush(Filter* filter) => ZeroGuard.Flush(filter, &FlushFilter, "zero_yadif"u8);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Close(Filter* filter) => ZeroGuard.Close(filter, &CloseFilter, "zero_yadif"u8);

    private static int OpenFilter(Filter* filter)
    {
        var log = new VlcLog(&filter->Obj, "zero_yadif"u8);

        // Same checks as VLC's deinterlace filter in yadif mode: planar, one
        // or two bytes per sample, the same chroma out. Where VLC falls back
        // to its blend mode (packed chromas), this filter refuses.
        uint chroma = filter->FmtIn.Video.Chroma;
        ChromaDescription* description = VlcFourcc.GetChromaDescription(chroma);
        if (description == null || description->PixelSize > 2)
        {
            log.Dbg($"unsupported chroma {new ReadOnlySpan<byte>(&chroma, 4)}");
            return -1;
        }
        if (description->PlaneCount != 3)
        {
            log.Err($"yadif needs a planar chroma ({new ReadOnlySpan<byte>(&chroma, 4)})");
            return -1;
        }
        if (filter->FmtOut.Video.Chroma != chroma)
        {
            log.Err("Input and output chromas don't match"u8);
            return -1;
        }

        State* s = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
        if (s == null)
            return -1;
        s->PixelSize = (int)description->PixelSize;
        ResetHistory(s);
        filter->Sys = s;

        s_ops.FilterVideo = &FilterVideo;
        s_ops.Flush = &Flush;
        s_ops.Close = &Close;
        fixed (FilterOperations* ops = &s_ops)
            filter->Ops = ops;
        log.Dbg("deinterlacing with yadif (Scalar)"u8);
        return 0;
    }

    private static Picture* Deinterlace(Filter* filter, Picture* input)
    {
        if (input == null)
            return null;
        Picture* output = Filter.NewPicture(filter);
        if (output == null)
        {
            Picture.Release(input);
            return null;
        }

        // Slide the history and the dates.
        State* s = (State*)filter->Sys;
        Picture.Release(s->History0);
        s->History0 = s->History1;
        s->History1 = s->History2;
        s->History2 = Picture.Hold(input);
        s->Dates[0] = s->Dates[1];
        s->Dates[1] = s->Dates[2];
        s->Dates[2] = input->Date;

        // The output takes the date of the picture it is made from.
        long outputDate = s->Dates[2 - s->FrameOffset];

        Picture* previous = s->History0, current = s->History1, next = s->History2;
        if (previous != null && current != null)
        {
            // RenderYadifSingle: the first field is kept, the second rebuilt
            // between the previous and the current picture.
            if (!Fits(previous, current, next, output, s->PixelSize))
            {
                // Pictures of different layouts: passed through, as the Native
                // AOT plugin does when Yadif.Render throws.
                new VlcLog(&filter->Obj, "zero_yadif"u8).Err("pictures of different layouts, passed through"u8);
                Picture.Release(output);
                return input;
            }
            Render(previous, current, next, output, s->PixelSize, field: 0, parity: 1);
            s->FrameOffset = 1;
            return Done(output, input, outputDate);
        }
        if (current == null && previous == null)
        {
            // The first picture, with no history yet: X on its own.
            XDeinterlace.Render(Planes(next), Planes(output));
            return Done(output, input, outputDate);
        }

        // The second picture: yadif has two of the three it needs, and VLC
        // drops it. (VLC's builds with NDEBUG return the input instead,
        // interlaced and with the date the next output gets.)
        s->FrameOffset = 1;
        Picture.Release(output);
        Picture.Release(input);
        return null;
    }

    private static Picture* Done(Picture* output, Picture* input, long date)
    {
        Picture.CopyProperties(output, input);
        Picture.Release(input);
        output->Date = date;
        output->Progressive = 1;
        output->NbFields = 2;
        return output;
    }

    // The planes of a picture, as VLCLR.Filters takes them.
    private static ReadOnlySpan<VLCPlane> Planes(Picture* picture)
        => new((VLCPlane*)&picture->P, Math.Min(picture->Planes, MaxPlanes));

    // Yadif.Render's checks: the three pictures and the output have the same
    // layout.
    private static bool Fits(Picture* previous, Picture* current, Picture* next, Picture* output, int pixelSize)
    {
        int planes = Math.Min(output->Planes, MaxPlanes);
        if (previous->Planes < planes || current->Planes < planes || next->Planes < planes)
            return false;
        for (int n = 0; n < planes; n++)
        {
            Plane* cur = (Plane*)&current->P + n;
            Plane* dst = (Plane*)&output->P + n;
            if (((Plane*)&previous->P + n)->Pitch != cur->Pitch || ((Plane*)&next->P + n)->Pitch != cur->Pitch)
                return false;
            if (dst->VisiblePitch > cur->VisiblePitch || dst->VisibleLines > cur->VisibleLines
                || dst->VisiblePitch > dst->Pitch || dst->VisiblePitch % pixelSize != 0 || cur->Pitch % pixelSize != 0)
                return false;
        }
        return true;
    }

    // Yadif.Render with the scalar kernel: every plane.
    private static void Render(Picture* previous, Picture* current, Picture* next, Picture* output, int pixelSize,
        int field, int parity)
    {
        int planes = Math.Min(output->Planes, MaxPlanes);
        for (int n = 0; n < planes; n++)
        {
            Plane* prev = (Plane*)&previous->P + n, cur = (Plane*)&current->P + n;
            Plane* nxt = (Plane*)&next->P + n, dst = (Plane*)&output->P + n;
            if (pixelSize == 2)
                Plane<ushort>(prev, cur, nxt, dst, field, parity);
            else
                Plane<byte>(prev, cur, nxt, dst, field, parity);
        }
    }

    // The per-plane loop of RenderYadif: copy the kept lines, filter the
    // others, duplicate the first and last lines.
    private static void Plane<T>(Plane* previous, Plane* current, Plane* next, Plane* output, int field, int parity)
        where T : unmanaged
    {
        byte* dstPixels = output->Pixels;
        byte* prevPixels = previous->Pixels;
        byte* curPixels = current->Pixels;
        byte* nextPixels = next->Pixels;
        int pitch = current->Pitch;
        int dstPitch = output->Pitch;
        int lines = output->VisibleLines;
        int visiblePitch = output->VisiblePitch;
        int width = visiblePitch / sizeof(T);
        int stride = pitch / sizeof(T);

        for (int y = 1; y < lines - 1; y++)
        {
            byte* dstLine = dstPixels + (nint)y * dstPitch;
            if (y % 2 == field || parity == 2)
            {
                NativeMemory.Copy(curPixels + (nint)y * pitch, dstLine, (nuint)visiblePitch);
            }
            else
            {
                // Spatial checks only when enough data
                int mode = y >= 2 && y < lines - 2 ? 0 : 2;
                int prefs = y < lines - 2 ? stride : -stride;
                int mrefs = y - 1 != 0 ? -stride : stride;
                YadifScalar.Line((T*)dstLine, (T*)(prevPixels + (nint)y * pitch), (T*)(curPixels + (nint)y * pitch),
                    (T*)(nextPixels + (nint)y * pitch), width, prefs, mrefs, parity, mode);
            }

            // We duplicate the first and last lines
            if (y == 1)
                NativeMemory.Copy(dstLine, dstLine - dstPitch, (nuint)dstPitch);
            else if (y == lines - 2)
                NativeMemory.Copy(dstLine, dstLine + dstPitch, (nuint)dstPitch);
        }
    }

    // FlushDeinterlacing: the next picture is a first one again.
    private static void FlushFilter(Filter* filter) => ResetHistory((State*)filter->Sys);

    private static void CloseFilter(Filter* filter)
    {
        State* s = (State*)filter->Sys;
        ResetHistory(s);
        NativeMemory.Free(s);
    }

    private static void ResetHistory(State* s)
    {
        Picture.Release(s->History0);
        Picture.Release(s->History1);
        Picture.Release(s->History2);
        s->History0 = s->History1 = s->History2 = null;
        for (int i = 0; i < 3; i++)
            s->Dates[i] = VlcConfig.TickInvalid;
        s->FrameOffset = 0;
    }
}
