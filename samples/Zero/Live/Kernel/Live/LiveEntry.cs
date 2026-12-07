// The kernel library's exports (LiveAbi.cs): each frame runs Effect.Run with
// an arena in the host's scratch memory, and reports what it used and what
// it threw.

using System;
using System.Runtime.InteropServices;

namespace VLCLR.Live;

public static unsafe class LiveEntry
{
    private struct RunCall
    {
        public LiveFrame* Frame;
        public Arena Arena;
    }

    [UnmanagedCallersOnly(EntryPoint = "live_abi")]
    public static int Abi() => LiveAbi.Version;

    [UnmanagedCallersOnly(EntryPoint = "live_build")]
    public static void Build(LiveBuildInfo* info)
    {
        info->Number = LiveBuild.Number;
        info->SavedAt = LiveBuild.SavedAt;
    }

    [UnmanagedCallersOnly(EntryPoint = "live_run")]
    public static void Run(LiveFrame* frame)
    {
        long heap = GC.GetTotalAllocatedBytes();
        // A zero-csharp arena in the host's memory: nothing to free, and
        // nothing left behind when the host unloads this library.
        Arena arena = Arena.FromBuffer(frame->Scratch, (nuint)frame->ScratchSize, "live", throwOnOutOfMemory: true);
        ((LiveKept*)frame->Kept)->Full = 0;
        // A throw in the effect (an index out of range, a failed cast, the
        // arena running out) comes back here instead of ending VLC, and the
        // host shows it. Catch.Run isn't try/catch: nothing between the throw
        // and here runs. A null dereference still crashes.
        var call = new RunCall { Frame = frame, Arena = arena };
        var error = Catch.Run(ref call, static (ref RunCall c) => Effect.Run(new Frame(c.Frame, c.Arena), c.Arena));
        frame->ErrorLength = error == null ? 0 : Ascii(error.Message, frame->Error, LiveFrame.ErrorSize);
        frame->ArenaBytes = (nint)arena.Used;
        frame->HeapBytes = GC.GetTotalAllocatedBytes() - heap;
    }

    // As much of the text as fits, '?' for what isn't ASCII.
    private static int Ascii(string text, byte* to, int size)
    {
        if (text == null || text.Length == 0)
            text = "an exception";
        int n = Math.Min(text.Length, size);
        for (int i = 0; i < n; i++)
            to[i] = text[i] is >= ' ' and < (char)127 ? (byte)text[i] : (byte)'?';
        return n;
    }
}
