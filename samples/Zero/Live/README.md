# Live: live-code VLC's video pipeline in C#

VLC's Lua scripts drive its interfaces, playlists and extensions, but none of
them touches a picture. `zero_live` does: it is a VLC video filter whose
effect is C# you edit while the video plays. Save
[`Kernel/Kernel.cs`](Kernel/Kernel.cs) and the next picture runs the new code,
compiled to native code, about a quarter of a second after the save. VLC
keeps playing, state you keep goes on through the save, and the picture says
what happened, and when:

```
Kernel 4   205 ms after save   frame 185
Loaded in 0.5 ms, kernel 3 unloaded
Arena  84.3 KB this picture, reused
Heap   0 B
Kept   675.0 KB, survives saves
> mosaic 16 + tint teal
```

It works because a [zero-mode](../README.md) library has no runtime: no
garbage collector, no threads, nothing that outlives `FreeLibrary`. VLC can
unload the old code and load the new one as often as you save. A Native AOT
library can't be unloaded at all.

Windows x64 for now: the filter loads kernels with `LoadLibrary`.

## The three parts

| Part | What it is |
|---|---|
| [`Host/`](Host) | `libzero_live_plugin.dll`, the VLC filter `zero_live` (zero mode, 49 KB). Before each picture it looks for a newer kernel, swaps it in, runs it on a copy of the picture and draws the HUD. |
| [`Kernel/`](Kernel) | The code you edit: `Effect.Run(Frame frame, Arena arena)` in `Kernel.cs`, built as a 27 KB zero-mode library. `Live/` has what it runs on: `Frame`, `Plane`, `Color` and the exports the filter calls. |
| [`tools/VLCLR.Live`](../../../tools/VLCLR.Live) | `vlclr-live`, a .NET tool that rebuilds the kernel on every save into `kernel-N.dll`, usually in 150 to 450 ms. |

## Running it

Build the filter and copy it into VLC's plugins folder, then refresh the
plugin cache, as for the other samples:

```
dotnet build samples/Zero/Live/Host -c Release
copy samples\Zero\Live\Host\bin\Release\zero03\native\libzero_live_plugin.dll "C:\Program Files\VideoLAN\VLC\plugins\video_filter\"
```

Start the watcher, then VLC with the folder it prints:

```
dotnet run --project tools/VLCLR.Live -c Release -- samples/Zero/Live/Kernel
vlc --dec-dev=none --video-filter=zero_live --zero-live-dir="samples\Zero\Live\Kernel\bin\live" video.mp4
```

`--dec-dev=none` decodes in software. With hardware decoding, VLC 4 nightlies
convert each Direct3D 11 picture for a CPU video filter like this one, and
that conversion leaks about two pictures a frame and leaves garbage on the
bottom rows. VLC's own CPU filters do the same (`--video-filter=invert`).

`vlclr-live` builds the kernel once with `dotnet build` (a few seconds), takes
the zero SDK's compiler command line from that build, then runs only the
compiler on each save. Saving the same text again builds nothing. Its window
shows each save and build:

```
14:45:12.837  saved Kernel.cs
14:45:13.034  kernel-4 ready, built in 147 ms
```

To install it as a tool instead:

```
dotnet pack tools/VLCLR.Live -c Release
dotnet tool install -g VLCLR.Live --add-source tools/VLCLR.Live/bin/Release
vlclr-live samples/Zero/Live/Kernel
```

## What the HUD shows

The HUD is drawn into the picture, top left, at a size that follows the
video's height.

- **Kernel n**: the kernel running, how long after the save it started, and
  the picture number. The title bar and a border flash green for 25 pictures
  after a swap.
- **Loaded in**: how long `LoadLibrary` and the checks took, and whether the
  kernel before is gone from the process (`GetModuleHandle` after
  `FreeLibrary`): red if it is still loaded.
- **Arena**: what the kernel took from its arena this picture. The arena is
  16 MB the filter owns: each picture starts it empty, so arena memory is
  never leaked, however often the code changes.
- **Heap**: what the kernel allocated with `new` this picture. Zero mode has
  no garbage collector, so that's never freed: the line turns red.
- **Kept**: the memory kernels asked to keep with `frame.Keep`, which stays
  from picture to picture and from one save to the next. Red if the 32 MB the
  filter keeps for it ran out.
- **Build n failed, still running kernel m** (red): the save didn't compile.
  The errors are in the watcher's window; the video keeps the last kernel.
- **> label** (yellow): what the effect says it does, from `frame.Label`.

## Writing a kernel

```csharp
static class Effect
{
    public static void Run(Frame frame, Arena arena)
    {
        frame.Tint(Color.Orange);
    }
}
```

`frame` is the picture, planar YUV (I420, YV12 or I422): `frame.Y`, `U` and
`V`, each a `Plane` with `Width`, `Height` and `Row(y)`, a `Span<byte>`.
Ready-made effects: `Tint(Color)`, `Gray()`, `Invert()`, `Thermal(arena)`,
`Edges(arena)` and `Comic(arena)`; `Kernel.cs` has `Mosaic(frame, arena,
size)`, written out. Colors are `Color.Red`, `Orange`, `Gold`, `Lime`,
`Green`, `Teal`, `Cyan`, `Blue`, `Purple`, `Magenta` and `Pink`, or
`new Color(r, g, b, "name")`.

Take working memory from `arena`: `arena.AllocSpan<int>(count)`, zeroed like
`new int[count]`. It is zero-csharp's `Arena` over the filter's buffer
(`Arena.FromBuffer`), empty again at the next picture.

For what must last from one picture to the next, and through a save, use
`frame.Keep<T>(name, count)`: memory the filter owns until the video
closes. The next kernel asking for the same name and count gets the same
memory back, with what was in it; a new name or count starts at zero
(`out bool isNew` tells). A counter that survives saves:

```csharp
ref int pictures = ref frame.Keep<int>("pictures", 1)[0];
pictures++;
```

`Echo` in `Kernel.cs` keeps its trails this way, so they go on through a
save.

Zero mode's rules apply, and a mistake shows on the video:

- **Exceptions are caught, not unwound.** A throw in the effect (an index
  out of range, a failed cast, the arena running out) leaves the picture as
  it came, and the HUD shows `Threw IndexOutOfRangeException` in red until
  the next save; VLC's log says it once. The kernel runs `Effect.Run` inside
  Zero C#'s `Catch.Run`, so nothing between the throw and there runs: no
  `finally`, no `using`. A null dereference still stops VLC, as a crash
  would.
- **No garbage collector.** `new` is never freed (the red Heap line). Strings
  and arrays in `static readonly` fields are allocated once per kernel.
- **Statics start over** with every save: each kernel is a new library. Keep
  what must last with `frame.Keep`.

## A demo to record

Big Buck Bunny (CC BY 3.0, © Blender Foundation, www.bigbuckbunny.org) has
the motion and colors for it. Lay out the editor on the left, VLC on the right at 1280x720 or more, and the
watcher's window under the editor. The HUD takes the top left of the video;
the bottom right is free for a webcam.

1. **A color, by name.** Change `Color.Orange` to `Color.Teal` and save. The
   video turns teal, the border flashes green, and the HUD shows the save
   time, `250 ms after save` and `kernel 1 unloaded`.
2. **Arena memory.** Add `Mosaic(frame, arena, 16);` before the tint. The
   picture turns to 16-pixel blocks and Arena shows the sums it used (84 KB at
   720p). Change 16 to 48: fewer blocks, less arena. Heap stays at 0 B.
3. **A broken save.** Delete a semicolon and save. The HUD says
   `Build 3 failed, still running kernel 2` in red, the watcher shows the
   compiler error, and the video plays on. Put it back: the green flash.
4. **Another effect.** Replace the body with `frame.Edges(arena);`, then
   `frame.Thermal(arena);` or `frame.Comic(arena);`.
5. **Heap against arena.** Count the brightness of the middle line with an
   array from `new`:

   ```csharp
   int[] histogram = new int[256];
   foreach (byte b in frame.Y.Row(frame.Height / 2))
       histogram[b]++;
   frame.Label("peak", histogram[128]);
   ```

   Heap turns red: `1.0 KB this picture, never freed`. Change the first line to
   `Span<int> histogram = arena.AllocSpan<int>(256);` and save: Arena shows the
   1.0 KB and Heap is back to 0 B. (An array that is never read may be left
   out by the compiler, and then shows nothing.)
6. **State through a save.** Make `Run`:

   ```csharp
   ref int kept = ref frame.Keep<int>("PICTURES", 1)[0];
   kept++;
   s_pictures++;
   frame.Label("kept", kept);
   frame.Label("static", s_pictures);
   Echo(frame, 8);
   ```

   with `static int s_pictures;` above it. Moving things leave trails, and the
   label counts pictures twice. Change 8 to 16 and add `frame.Tint(Color.Teal);`:
   the trails grow longer without a break, `kept` goes on counting, and
   `static` starts over from 1, as every static does in a new kernel.
7. **A throw.** Black out every other line, one line too far:

   ```csharp
   for (int y = 0; y <= frame.Y.Height; y += 2)
       frame.Y.Row(y).Clear();
   ```

   The HUD says `Threw Plane.Row: no such line` in red and the video plays
   on as it came in. Change `<=` to `<` and save: the green flash, and the
   picture turns to scanlines.
8. **Stress.** In a second terminal:
   `dotnet run --project tools/VLCLR.Live -c Release -- stress samples/Zero/Live/Kernel`
   swaps in 200 kernels in 20 seconds, eight colors in turn, and VLC plays on.
   On Windows, VLC's private memory went from 86.5 MB to 86.8 MB over 200
   reloads, with the same handle count and one kernel loaded at the end.

## How a swap works

`vlclr-live` writes each build as `.building-N.dll`, then renames it to
`kernel-N.dll`, so the filter never sees half a library. A save that doesn't
build becomes `kernel-N.failed`, with the errors in it. The watcher deletes
kernels older than the last two.

Before each picture the filter checks whether `kernel-(N+1).dll` or
`.failed` exists (it skips to the newest if several came in). For a new
library it calls `LoadLibrary`, checks the `live_abi` version and the
`live_build` and `live_run` exports, runs the new one from this picture on,
then calls `FreeLibrary` on the old one.

The kernel's `live_run` gets the picture's planes, the arena buffer and the
kept memory. The kept memory starts with a table of the blocks kernels asked
for, by name, so a new kernel finds the old one's blocks. It
counts the heap bytes allocated during the call (`GC.GetTotalAllocatedBytes`)
and the arena bytes used, and the filter draws them.
