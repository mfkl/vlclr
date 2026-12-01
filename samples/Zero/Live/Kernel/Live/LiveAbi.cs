// What zero_live (the VLC filter, ../../Host) and a kernel library agree on.
// Both compile this file. A kernel exports:
//
//   int  live_abi()                     LiveAbi.Version
//   void live_build(LiveBuildInfo* info) the build's number and save time
//   void live_run(LiveFrame* frame)      edits the picture in place

namespace VLCLR.Live;

public static class LiveAbi
{
    public const int Version = 1;
}

// One plane of the picture: Width bytes in each of Height lines, Pitch apart.
public unsafe struct LivePlane
{
    public byte* Pixels;
    public int Pitch;
    public int Width;
    public int Height;
}

public unsafe struct LiveFrame
{
    // The picture (8-bit Y, U, V), a copy of VLC's input that the kernel
    // changes in place.
    public LivePlane Y, U, V;

    // Pictures since the filter opened.
    public long Number;

    // The host's memory for the kernel's arena, the same for every frame:
    // whatever the kernel puts there is gone when live_run returns.
    public byte* Scratch;
    public nint ScratchSize;

    // Set by the kernel: what its arena handed out, and what it allocated on
    // its own heap (which nothing frees), during this frame.
    public nint ArenaBytes;
    public long HeapBytes;

    // Set by the kernel: what it did, in ASCII, shown in the HUD.
    public const int LabelSize = 48;
    public fixed byte Label[LabelSize];
    public int LabelLength;
}

public struct LiveBuildInfo
{
    // The N of kernel-N.dll.
    public int Number;

    // When the source was saved: UTC, in 100 ns units since 1601 (a Windows
    // FILETIME).
    public long SavedAt;
}
