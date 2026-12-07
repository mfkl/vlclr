// The kernel library's exports (LiveAbi.cs): each frame runs Effect.Run with
// an arena in the host's scratch memory, and reports what it used.

using System;
using System.Runtime.InteropServices;

namespace VLCLR.Live;

public static unsafe class LiveEntry
{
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
        Effect.Run(new Frame(frame, arena), arena);
        frame->ArenaBytes = (nint)arena.Used;
        frame->HeapBytes = GC.GetTotalAllocatedBytes() - heap;
    }
}
