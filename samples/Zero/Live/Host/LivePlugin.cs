// zero_live: a VLC video filter whose effect is a separate zero-mode library,
// swapped while the video plays. vlclr-live (tools/VLCLR.Live) builds each
// save of the kernel's source into DIR\kernel-N.dll, or writes
// DIR\kernel-N.failed when it doesn't build. Before each picture the filter
// looks for the next N: it loads the new kernel, runs it from that picture on
// and unloads the old one. A zero library has no runtime, no GC and no
// threads, so unloading it leaves nothing behind (Native AOT libraries can't
// be unloaded). The HUD drawn into the picture shows what happened, and when.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VLCLR.Live;
using VLCLR.Module;
using VLCLR.Native.Interop;

namespace ZeroLive;

public static unsafe class LivePlugin
{
    // The kernel's arena: enough for a copy of a 4K picture's brightness.
    private const int ScratchSize = 16 << 20;
    // Memory kept across pictures and kernels (frame.Keep): enough for a 4K
    // picture in 16 bits.
    private const int KeptSize = 32 << 20;
    private const int FlashFrames = 25;
    private const int MemorySamples = 40;
    private const int FramesPerMemorySample = 12;

    private struct State
    {
        public uint Chroma;

        // The kernel running, if any: kernel-Number.dll.
        public nint Module;
        public delegate* unmanaged<LiveFrame*, void> Run;
        public LiveBuildInfo Build;
        public int Number;

        // The highest N seen, loaded or not; the last one that failed.
        public int Seen;
        public int Failed;

        // The last swap: the kernel before, whether it left the process,
        // how long loading the new one took and when it first ran.
        public int Previous;
        public int PreviousGone;
        public long LoadTime;
        public long SwapTime;
        public long SwapFrame;
        public int Reloads;

        public long Frame;
        public LiveFrame Work;
        public byte* Scratch;
        public byte* Kept;

        public fixed long Memory[MemorySamples];
        public int MemoryCount;

        public fixed char Dir[Os.MaxPath];
        public int DirLength;
    }

    private static FilterOperations s_ops;

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_api_version")]
    public static byte* ApiVersion() => CString.FromLiteral("4.0.6"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_copyright")]
    public static byte* Copyright() => CString.FromLiteral("VLCLR"u8);

    [UnmanagedCallersOnly(EntryPoint = "vlc_entry")]
    public static int Entry(nint vlcSet, nint opaque)
        => ModuleBuilder.Create(vlcSet, opaque)
            .WithName("zero_live")
            .WithCapability("video filter")
            .WithScore(0)
            .WithNoUnload()
            .WithDescription("Live-reloaded C# video kernel (zero-mode C#)")
            .WithSubcategory(VLCConfigSubcategory.SUBCAT_VIDEO_VFILTER)
            .AddStringConfig("zero-live-dir", null, "Kernel folder",
                "The folder vlclr-live builds kernel-N.dll files into; the newest one runs.")
            .WithOpenCallback(&Open)
            .Register();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Open(nint filterPtr)
    {
        Filter* filter = (Filter*)filterPtr;
        uint chroma = filter->FmtIn.Video.Chroma;
        if ((chroma != VlcFourcc.CodecI420 && chroma != VlcFourcc.CodecYv12 && chroma != VlcFourcc.CodecI422)
            || filter->FmtOut.Video.Chroma != chroma)
            return -1;

        byte* dir = Var.InheritString(&filter->Obj, CString.FromLiteral("zero-live-dir"u8));
        if (dir == null)
            return -1;
        State* s = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
        if (s == null)
        {
            VlcMemory.Free(dir);
            return -1;
        }
        // Room left for \kernel-N.failed.
        s->DirLength = Os.FromUtf8(dir, s->Dir, Os.MaxPath - 32);
        VlcMemory.Free(dir);
        s->Scratch = (byte*)NativeMemory.Alloc(ScratchSize);
        s->Kept = (byte*)NativeMemory.AllocZeroed(KeptSize);
        if (s->DirLength == 0 || s->Scratch == null || s->Kept == null)
        {
            NativeMemory.Free(s->Scratch);
            NativeMemory.Free(s->Kept);
            NativeMemory.Free(s);
            return -1;
        }
        s->Chroma = chroma;
        filter->Sys = s;
        Update(s);

        s_ops.FilterVideo = &FilterVideo;
        s_ops.Close = &Close;
        fixed (FilterOperations* ops = &s_ops)
            filter->Ops = ops;
        return 0;
    }

    // DIR\kernel-N.dll or DIR\kernel-N.failed.
    private static void KernelPath(State* s, int number, bool failed, char* path)
    {
        int n = 0;
        for (; n < s->DirLength; n++)
            path[n] = s->Dir[n];
        foreach (char c in "\\kernel-")
            path[n++] = c;
        char* digits = stackalloc char[11];
        int d = 0;
        do { digits[d++] = (char)('0' + number % 10); number /= 10; } while (number > 0);
        while (d > 0)
            path[n++] = digits[--d];
        foreach (char c in failed ? ".failed" : ".dll")
            path[n++] = c;
        path[n] = '\0';
    }

    private static bool Exists(State* s, int number, bool failed)
    {
        char* path = stackalloc char[Os.MaxPath];
        KernelPath(s, number, failed, path);
        return Os.Exists(path);
    }

    // Moves to the newest build, if there's one past the last seen.
    private static void Update(State* s)
    {
        int next = s->Seen;
        while (Exists(s, next + 1, false) || Exists(s, next + 1, true))
            next++;
        if (next == s->Seen)
            return;
        s->Seen = next;
        if (!Exists(s, next, false) || !Load(s, next))
            s->Failed = next;
    }

    private static bool Load(State* s, int number)
    {
        char* path = stackalloc char[Os.MaxPath];
        KernelPath(s, number, false, path);
        long start = Os.Now();
        nint module = Os.Load(path);
        if (module == 0)
            return false;
        var abi = (delegate* unmanaged<int>)Os.Export(module, (byte*)CString.FromLiteral("live_abi"u8));
        var build = (delegate* unmanaged<LiveBuildInfo*, void>)Os.Export(module, (byte*)CString.FromLiteral("live_build"u8));
        var run = (delegate* unmanaged<LiveFrame*, void>)Os.Export(module, (byte*)CString.FromLiteral("live_run"u8));
        if (abi == null || build == null || run == null || abi() != LiveAbi.Version)
        {
            Os.Unload(module);
            return false;
        }
        LiveBuildInfo info;
        build(&info);
        long loaded = Os.Now();

        nint old = s->Module;
        int oldNumber = s->Number;
        s->Module = module;
        s->Run = run;
        s->Build = info;
        s->Number = number;
        s->LoadTime = loaded - start;
        s->SwapTime = loaded;
        s->SwapFrame = s->Frame;
        if (old != 0)
        {
            Os.Unload(old);
            KernelPath(s, oldNumber, false, path);
            s->Previous = oldNumber;
            s->PreviousGone = Os.IsLoaded(path) ? 0 : 1;
            s->Reloads++;
        }
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static Picture* FilterVideo(Filter* filter, Picture* input)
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
        Update(s);

        // The kernel edits a copy of the input, in the output picture.
        Picture.CopyPixels(output, input);

        Plane* outPlanes = (Plane*)&output->P;
        LiveFrame* f = &s->Work;
        bool yv12 = s->Chroma == VlcFourcc.CodecYv12; // its planes are Y, V, U
        f->Y = PlaneOf(outPlanes);
        f->U = PlaneOf(outPlanes + (yv12 ? 2 : 1));
        f->V = PlaneOf(outPlanes + (yv12 ? 1 : 2));
        f->Number = s->Frame;
        f->Scratch = s->Scratch;
        f->ScratchSize = ScratchSize;
        f->Kept = s->Kept;
        f->KeptSize = KeptSize;
        f->ArenaBytes = 0;
        f->HeapBytes = 0;
        f->LabelLength = 0;
        if (s->Run != null)
            s->Run(f);

        if (s->Frame % FramesPerMemorySample == 0)
        {
            int count = Math.Min(s->MemoryCount, MemorySamples - 1);
            for (int i = count; i > 0; i--)
                s->Memory[i] = s->Memory[i - 1];
            s->Memory[0] = Os.PrivateBytes();
            s->MemoryCount = count + 1;
        }
        DrawHud(s, f);
        s->Frame++;

        Picture.CopyProperties(output, input);
        Picture.Release(input);
        return output;
    }

    private static LivePlane PlaneOf(Plane* plane) => new LivePlane
    {
        Pixels = plane->Pixels,
        Pitch = plane->Pitch,
        Width = plane->VisiblePitch,
        Height = plane->VisibleLines,
    };

    private static void DrawHud(State* s, LiveFrame* f)
    {
        var canvas = new Canvas(f->Y, f->U, f->V);
        int scale = canvas.Scale;
        bool flash = s->Number > 0 && s->Frame - s->SwapFrame < FlashFrames;
        if (flash)
            canvas.Border(4 * scale, Yuv.Green);

        const int MaxLines = 10;
        TextLine* lines = stackalloc TextLine[MaxLines];
        Yuv* colors = stackalloc Yuv[MaxLines];
        int n = 0;
        for (int i = 0; i < MaxLines; i++)
        {
            lines[i].Clear();
            colors[i] = Yuv.White;
        }

        lines[n].Append("ZERO_LIVE  ");
        if (s->Number > 0)
        {
            lines[n].Append("KERNEL ");
            lines[n].Append(s->Number);
        }
        else
        {
            lines[n].Append("NO KERNEL YET");
        }
        lines[n].Append("  FRAME ");
        lines[n].Append(s->Frame);
        int title = n++;

        if (s->Number > 0)
        {
            if (s->Build.SavedAt != 0)
            {
                lines[n].Append("SAVED      ");
                lines[n].AppendClock(s->Build.SavedAt);
                n++;
            }
            lines[n].Append("RUNNING    ");
            lines[n].AppendClock(s->SwapTime);
            // From save to picture, for a kernel that came in while playing.
            if (s->Build.SavedAt != 0 && s->SwapFrame > 0)
            {
                lines[n].Append("  +");
                lines[n].Append((s->SwapTime - s->Build.SavedAt) / 10_000);
                lines[n].Append(" MS AFTER SAVE");
                colors[n] = Yuv.Yellow;
            }
            n++;

            lines[n].Append("LOADED IN  ");
            lines[n].AppendFixed(s->LoadTime / 1_000, 1);
            lines[n].Append(" MS");
            if (s->Previous > 0)
            {
                lines[n].Append(", KERNEL ");
                lines[n].Append(s->Previous);
                lines[n].Append(s->PreviousGone != 0 ? " UNLOADED: OK" : " STILL LOADED");
                if (s->PreviousGone == 0)
                    colors[n] = Yuv.Red;
            }
            n++;

            lines[n].Append("ARENA      ");
            lines[n].AppendBytes(f->ArenaBytes);
            lines[n].Append(" THIS FRAME, HOST MEMORY, REUSED");
            n++;

            lines[n].Append("HEAP       ");
            lines[n].AppendBytes(f->HeapBytes);
            if (f->HeapBytes > 0)
            {
                lines[n].Append(" THIS FRAME, NEVER FREED");
                colors[n] = Yuv.Red;
            }
            n++;

            LiveKept* kept = (LiveKept*)s->Kept;
            if (kept->Count > 0 || kept->Full != 0)
            {
                lines[n].Append("KEPT       ");
                lines[n].AppendBytes(kept->Used);
                if (kept->Full != 0)
                {
                    lines[n].Append(" FULL: STARTS OVER EACH PICTURE");
                    colors[n] = Yuv.Red;
                }
                else
                {
                    lines[n].Append(" IN ");
                    lines[n].Append(kept->Count);
                    lines[n].Append(kept->Count == 1 ? " BLOCK, ACROSS SAVES" : " BLOCKS, ACROSS SAVES");
                }
                n++;
            }
        }
        if (s->Failed > s->Number)
        {
            lines[n].Append("BUILD ");
            lines[n].Append(s->Failed);
            lines[n].Append(" FAILED: ");
            lines[n].Append(s->Number > 0 ? "KEEPING THE LAST ONE" : "NOTHING RUNNING");
            colors[n++] = Yuv.Red;
        }

        int memoryLine = n;
        lines[n].Append("RELOADS ");
        lines[n].Append(s->Reloads);
        lines[n].Append("  VLC MEMORY ");
        lines[n].AppendBytes(s->Memory[0]);
        lines[n].Append(" ");
        n++;

        if (f->LabelLength > 0)
        {
            lines[n].Append("> ");
            lines[n].Append(f->Label, f->LabelLength);
            colors[n++] = Yuv.Yellow;
        }

        int longest = 0;
        for (int i = 0; i < n; i++)
            longest = Math.Max(longest, lines[i].Length);
        int barsWidth = MemorySamples * 2 * scale;
        int pad = 4 * scale;
        int x = 6 * scale, y = 6 * scale;
        int width = Math.Max(longest * canvas.CharWidth, lines[memoryLine].Length * canvas.CharWidth + barsWidth) + 2 * pad;
        int height = n * canvas.LineHeight + 2 * pad - 2 * scale;
        canvas.Darken(x, y, width, height);
        if (flash)
            canvas.Fill(x, y, width, canvas.LineHeight + pad, Yuv.Green);
        for (int i = 0; i < n; i++)
            canvas.Text(x + pad, y + pad + i * canvas.LineHeight, ref lines[i], colors[i]);
        canvas.Bars(x + pad + lines[memoryLine].Length * canvas.CharWidth, y + pad + memoryLine * canvas.LineHeight,
            HudFont.Height * scale, s->Memory, s->MemoryCount, Yuv.Green);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Close(Filter* filter)
    {
        State* s = (State*)filter->Sys;
        if (s->Module != 0)
            Os.Unload(s->Module);
        NativeMemory.Free(s->Scratch);
        NativeMemory.Free(s->Kept);
        NativeMemory.Free(s);
    }
}
