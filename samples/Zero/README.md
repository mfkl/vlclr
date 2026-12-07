# Zero-mode samples: VLC plugins with no .NET runtime

[Gain](../Gain/README.md), [GaussianBlur](../GaussianBlur/README.md) and
[Yadif](../Yadif/README.md) again, built with
[Zero C#](https://github.com/OnurGumus/zero-csharp) (`ZeroCSharp.Sdk` 0.20.0)
instead of Native AOT. The plugin is C# compiled to a native library with no
garbage collector and no runtime in it. VLC loads it like any other plugin, and
it gives the same output as VLC's own filter.

| Folder | Plugin | Module, option |
|---|---|---|
| [`Gain/`](Gain) | `libzero_gain_plugin` | `zero_gain`, `--zero-gain-value` |
| [`GaussianBlur/`](GaussianBlur) | `libzero_gaussianblur_plugin` | `zero_gaussianblur`, `--zero-gaussianblur-sigma` |
| [`Yadif/`](Yadif) | `libzero_yadif_plugin` | `zero_yadif` |

[`Live/`](Live/README.md) goes further: a video filter whose C# you edit while
VLC plays. Each save is a new zero library that VLC swaps in on the next
picture, and unloads the old one, which only a library with no runtime allows.

Windows x64, measured against the Native AOT samples (.NET 10) with
[`LoadBench`](../../tests/ZeroSpike/LoadBench), median of 41 cold processes
each loading the plugin and calling `vlc_entry`:

| | Size, zero | Size, Native AOT | Private memory added by loading it, zero | Native AOT |
|---|---|---|---|---|
| Gain | 38.5 KB | 916.5 KB | +48 KB | +1,316 KB |
| GaussianBlur | 48.0 KB | 1,020.5 KB | +44 KB | +1,320 KB |
| Yadif | 62.0 KB | 1,032.5 KB | +48 KB | +1,320 KB |

LoadLibrary and `vlc_entry` take 312 µs for zero Gain against 1,167 µs with
Native AOT, 336 µs against 1,126 µs for the blur and 321 µs against 1,099 µs
for yadif (0.20.0). About 15 KB of each zero plugin is `ZeroGuard`'s
`Catch.Run` and `VlcLog`. On Linux x64 the Gain and blur plugins were
20.7 KB and 32.5 KB, on macOS arm64 49.3 KB and 65.7 KB, before those
(0.17.0). The blur's AVX2 kernel runs at the same speed in both builds.

## What changes

A zero plugin compiles VLCLR's generated interop
(`src/VLCLR/Native/Interop`), the inline ports on it
(`src/VLCLR/Native/InteropInline.cs`), VLC's log
([`VlcLog`](../../src/VLCLR/Native/VlcLog.cs)), `ModuleBuilder` and
[`ZeroGuard`](../../src/VLCLR/build/zero/ZeroGuard.cs) into itself, as
source. [`VLCLR.Zero.targets`](../../src/VLCLR/build/zero/VLCLR.Zero.targets)
does that, and links libvlccore (and kernel32 on Windows). Everything else in
VLCLR needs the .NET runtime, so a zero plugin does without:

- **No filter base classes.** `VLCVideoFilterBase` and `VLCAudioFilterBase`
  keep the plugin object behind a `GCHandle`. A zero plugin registers with
  `ModuleBuilder`, exports `vlc_entry` itself, sets `filter->ops` from a static
  struct, and keeps its state in `p_sys`: the gain value itself, or a native
  struct for the blur and yadif.
- **No garbage collector.** Nothing allocated with `new` is ever freed. The
  blur copies its one array out to native memory when it opens, then works in
  `NativeMemory` buffers it frees on close.
- **Exceptions are caught, not unwound.** The callbacks VLC calls go through
  `ZeroGuard`, which runs the plugin's code inside Zero C#'s `Catch.Run`: a
  throw (an index out of range, a failed cast) is logged, and Open refuses the
  filter or the picture or block passes through, as the Native AOT base
  classes do. Nothing between the throw and `Catch.Run` runs, no `finally` and
  no `using`, so a callback releases its input after its last call that can
  throw. A null dereference still crashes VLC. VLCLR.Filters' `Yadif` class
  throws on pictures of different layouts; zero Yadif checks them first and
  passes the picture through, as the Native AOT plugin does when it catches
  the exception.
- **No CPU detection at run time.** `Avx2.IsSupported` is decided when the
  plugin is built: GaussianBlur builds for x86-64-v3 (AVX2), and VLC crashes on
  a CPU without AVX2. Native AOT at its default x86-64-v2 doesn't detect AVX2
  either; it compiles `Avx2.IsSupported` to false.
- **No `Vector<T>`.** VLCLR.Filters' `Gain.Amplify` uses it, so zero Gain
  has its own AVX loop ([`GainKernel.cs`](Gain/GainKernel.cs)). VLCLR.Filters'
  blur kernels (`GaussianBlurReference`, `GaussianBlurSimd`,
  `GaussianBlurSimdMax`) compile unchanged.
- **No `Vector128<T>` arithmetic.** zerocore has the vector types and a list of
  x86 and Arm intrinsics, but not their operators or `Vector128.Max`, `Abs`
  and the rest, which yadif's vector kernels are written with. Zero Yadif runs
  `YadifScalar`, and `XDeinterlace` for the first picture, both compiled
  unchanged.
- **`VlcLog` instead of `VLCLogger`.** `VLCLogger` builds strings, on the
  runtime side. `VlcLog` is VLC's `msg_Err`, `msg_Dbg` and the others, with the
  message built on the stack: `log.Dbg($"gaussian distribution is {2 * dim +
  1} pixels wide")` allocates nothing. The samples log what their Native AOT
  versions log.

The diffs below are each Native AOT sample next to its zero version.
`git diff --no-index samples/Gain/GainPlugin.cs samples/Zero/Gain/GainPlugin.cs`
gives them again after a change.

### Gain project

```diff
--- a/samples/Gain/Gain.csproj
+++ b/samples/Zero/Gain/ZeroGain.csproj
@@ -1,42 +1,11 @@
-<Project Sdk="Microsoft.NET.Sdk">
-
+<!-- samples/Gain as a zero-mode plugin: no .NET runtime in the library.
+     See ../README.md. Build: dotnet build -c Release; the plugin is
+     bin/Release/zero03/native/libzero_gain_plugin.dll (.so, .dylib). -->
+<Project Sdk="ZeroCSharp.Sdk/0.20.0">
   <PropertyGroup>
-    <TargetFramework>net10.0</TargetFramework>
-    <Nullable>enable</Nullable>
-    <ImplicitUsings>enable</ImplicitUsings>
-    <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">$(NETCoreSdkRuntimeIdentifier)</RuntimeIdentifier>
-    <PublishAot>true</PublishAot>
-    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
-    <AssemblyName>libdotnet_gain_plugin</AssemblyName>
-    <!-- A per-sample filter: optimize for speed, not size. -->
-    <OptimizationPreference>Speed</OptimizationPreference>
-    <IlcOptimizationPreference>Speed</IlcOptimizationPreference>
-    <InvariantGlobalization>true</InvariantGlobalization>
-    <StackTraceSupport>false</StackTraceSupport>
-    <PublishTrimmed>true</PublishTrimmed>
-    <TrimMode>link</TrimMode>
-    <DebuggerSupport>false</DebuggerSupport>
-    <StripSymbols>true</StripSymbols>
-    <EventSourceSupport>false</EventSourceSupport>
-    <MetadataUpdaterSupport>false</MetadataUpdaterSupport>
-    <UseSystemResourceKeys>true</UseSystemResourceKeys>
+    <OutputType>Library</OutputType>
+    <NativeLib>Shared</NativeLib>
+    <AssemblyName>libzero_gain_plugin</AssemblyName>
   </PropertyGroup>
-
-  <ItemGroup>
-    <ProjectReference Include="..\..\src\VLCLR\VLCLR.csproj" />
-    <ProjectReference Include="..\..\src\VLCLR.Filters\VLCLR.Filters.csproj" />
-    <!-- Source generator for VLC entry points -->
-    <ProjectReference Include="..\..\src\VLCLR.Generators\VLCLR.Generators.csproj"
-                      OutputItemType="Analyzer"
-                      ReferenceOutputAssembly="false" />
-  </ItemGroup>
-
-  <ItemGroup>
-    <DirectPInvoke Include="libvlccore" />
-    <NativeLibrary Include="..\..\lib\libvlccore.lib" Condition="$(RuntimeIdentifier.StartsWith('win'))" />
-    <LinkerArg Include="-Wl,-undefined,dynamic_lookup" Condition="$(RuntimeIdentifier.StartsWith('osx'))" />
-  </ItemGroup>
-
-  <Import Project="..\..\src\VLCLR\build\VLCLR.targets" />
-
+  <Import Project="..\..\..\src\VLCLR\build\zero\VLCLR.Zero.targets" />
 </Project>
```

### Gain plugin

```diff
--- a/samples/Gain/GainPlugin.cs
+++ b/samples/Zero/Gain/GainPlugin.cs
@@ -1,34 +1,105 @@
-using VLCLR.Filters.Audio;
-using VLCLR.Plugin;
-
-namespace GainSample;
-
-/// <summary>
-/// VLC's gain filter as a C# audio filter: same output as VLC's gain filter,
-/// every sample times --dotnet-gain-value. The smallest audio filter there is,
-/// to show <see cref="VLCAudioFilterBase"/>: blocks come in as 32-bit float
-/// and are processed in place.
-/// </summary>
-[VLCModule("dotnet_gain")]
-[VLCCapability("audio filter", Score = 0)]
-[VLCDescription("Gain control filter (C#)")]
-[VLCConfig(GainOption, VLCConfigType.Float, Default = DefaultGain,
-    Description = "Gain multiplier",
-    LongDescription = "Increase or decrease the gain (default 1.0)")]
-public partial class GainPlugin : VLCAudioFilterBase
+// VLC's gain filter as a zero-mode C# plugin: no .NET runtime, no GC.
+//
+// The same filter as samples/Gain (every 32-bit float sample times
+// --zero-gain-value), registered with VLCLR's ModuleBuilder and written
+// against VLCLR's generated interop: VLCAudioFilterBase needs the full
+// runtime (GCHandle, exceptions). The gain is kept in filter->p_sys itself,
+// so the filter allocates nothing.
+
+using System;
+using System.Numerics;
+using System.Runtime.CompilerServices;
+using System.Runtime.InteropServices;
+using VLCLR.Module;
+using VLCLR.Native.Interop;
+
+namespace ZeroGain;
+
+public static unsafe class GainPlugin
 {
-    private const string GainOption = "dotnet-gain-value";
-    private const float DefaultGain = 1.0f;
+    private static FilterOperations s_ops;
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_api_version")]
+    public static byte* ApiVersion() => CString.FromLiteral("4.0.6"u8);
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_copyright")]
+    public static byte* Copyright() => CString.FromLiteral("VLCLR"u8);
 
-    private float _gain;
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry")]
+    public static int Entry(nint vlcSet, nint opaque)
+        => ModuleBuilder.Create(vlcSet, opaque)
+            .WithName("zero_gain")
+            .WithCapability("audio filter")
+            .WithScore(0)
+            .WithNoUnload()
+            .WithDescription("Gain control filter (zero-mode C#)")
+            .WithSubcategory(VLCConfigSubcategory.SUBCAT_AUDIO_AFILTER)
+            .AddFloatConfig("zero-gain-value", 1.0, "Gain multiplier", "Increase or decrease the gain (default 1.0)")
+            .WithOpenCallback(&Open)
+            .Register();
 
-    protected override bool OnOpen(VLCAudioFilterContext context)
+    // VLC's callbacks run the filter's code inside Catch.Run: a throw is
+    // logged and refuses the filter, or passes the block through.
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static int Open(nint filterPtr) => ZeroGuard.Open((Filter*)filterPtr, &OpenFilter, "zero_gain"u8);
+
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static Frame* FilterAudio(Filter* filter, Frame* block)
+        => ZeroGuard.FilterAudio(filter, block, &Amplify, "zero_gain"u8);
+
+    private static int OpenFilter(Filter* filter)
     {
-        _gain = new VLCConfiguration(context.NativePtr).GetFloat(GainOption, DefaultGain);
-        context.Logger.Debug($"gain multiplier sets to {_gain:0.00}x");
-        return true;
+        ref AudioFormat input = ref filter->FmtIn.Audio;
+        if (input.ChannelType != AudioChannelType.Bitmap || input.PhysicalChannels == 0)
+            return -1;
+
+        float gain = 1f;
+        Value value;
+        if (Var.Inherit(&filter->Obj, CString.FromLiteral("zero-gain-value"u8), VlcVariables.VarFloat, &value) == 0)
+            gain = value.Float;
+
+        // 32-bit float in and out, at the input's rate and channels: VLC
+        // converts what comes before and after the filter.
+        input.Format = VlcFourcc.CodecFl32;
+        Aout.FormatPrepare((AudioFormat*)&filter->FmtIn.Audio);
+        filter->FmtIn.Codec = VlcFourcc.CodecFl32;
+        filter->FmtOut.Audio = filter->FmtIn.Audio;
+        filter->FmtOut.Codec = VlcFourcc.CodecFl32;
+
+        // The gain itself in p_sys: nothing to allocate or free.
+        void* sys = null;
+        *(float*)&sys = gain;
+        filter->Sys = sys;
+
+        s_ops.FilterAudio = &FilterAudio;
+        s_ops.Close = &Close;
+        fixed (FilterOperations* ops = &s_ops)
+            filter->Ops = ops;
+        new VlcLog(&filter->Obj, "zero_gain"u8).Dbg($"gain multiplier sets to {gain:0.00}x");
+        return 0;
     }
 
-    protected override void ProcessAudio(in VLCAudioBlock block)
-        => Gain.Amplify(block.Output, _gain);
+    private static Frame* Amplify(Filter* filter, Frame* block)
+    {
+        if (block == null)
+            return null;
+
+        void* sys = filter->Sys;
+        float gain = *(float*)&sys;
+        if (gain == 1f)
+            return block;
+
+        int channels = BitOperations.PopCount(filter->FmtIn.Audio.PhysicalChannels);
+        ulong count = (ulong)block->NbSamples * (ulong)channels;
+        if (count * sizeof(float) > block->BufferSize)
+            return block;
+
+        GainKernel.Amplify((float*)block->Buffer, (int)count, gain);
+        return block;
+    }
+
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static void Close(Filter* filter)
+    {
+    }
 }
```

### GaussianBlur plugin

```diff
--- a/samples/GaussianBlur/GaussianBlurPlugin.cs
+++ b/samples/Zero/GaussianBlur/GaussianBlurPlugin.cs
@@ -1,72 +1,213 @@
+// VLC's gaussianblur as a zero-mode C# plugin: no .NET runtime, no GC.
+//
+// The same filter as samples/GaussianBlur, around VLCLR.Filters' kernels
+// compiled unchanged, registered with VLCLR's ModuleBuilder and written
+// against VLCLR's generated interop: VLCVideoFilterBase and the GaussianBlur
+// class need the full runtime (GCHandle, exceptions, arrays that are freed).
+// The state is a native struct in filter->p_sys, freed on close.
+
+using System;
+using System.Runtime.CompilerServices;
+using System.Runtime.InteropServices;
 using VLCLR.Filters.Video;
-using VLCLR.Plugin;
-
-namespace GaussianBlurSample;
-
-/// <summary>
-/// VLC's Gaussian blur as a C# plugin: same output as VLC's gaussianblur
-/// filter, using the fastest implementation the build supports. The blur
-/// itself is <see cref="GaussianBlur"/> from VLCLR.Filters; this class is the
-/// VLC video filter around it.
-/// </summary>
-[VLCModule("dotnet_gaussianblur")]
-[VLCCapability("video filter", Score = 0)]
-[VLCDescription("Gaussian blur video filter (C#)")]
-[VLCConfig(SigmaOption, VLCConfigType.Float, Default = DefaultSigma, Min = 0.01f, Max = 4096.0f,
-    Description = "Gaussian's std deviation",
-    LongDescription = "Gaussian's standard deviation. The blurring will take into account pixels up to 3*sigma away in any direction.")]
-public partial class GaussianBlurPlugin : VLCVideoFilterBase
+using VLCLR.Module;
+using VLCLR.Native.Interop;
+
+namespace ZeroBlur;
+
+public static unsafe class BlurPlugin
 {
-    private const string SigmaOption = "dotnet-gaussianblur-sigma";
-    private const float DefaultSigma = 2.0f;
+    private const int MaxPlanes = 5; // PICTURE_PLANE_MAX
+
+    private struct State
+    {
+        public int* Distribution;
+        public int Dim;
+        public int Simd;
+        public int Lines, VisiblePitch, Pitch;
+        public int* Scale;
+        public int* Buffer;
+        public ushort* Buffer16;
+        public fixed long Divisors[MaxPlanes];
+        public fixed long Reciprocals[MaxPlanes];
+    }
+
+    private static FilterOperations s_ops;
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_api_version")]
+    public static byte* ApiVersion() => CString.FromLiteral("4.0.6"u8);
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_copyright")]
+    public static byte* Copyright() => CString.FromLiteral("VLCLR"u8);
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry")]
+    public static int Entry(nint vlcSet, nint opaque)
+        => ModuleBuilder.Create(vlcSet, opaque)
+            .WithName("zero_gaussianblur")
+            .WithCapability("video filter")
+            .WithScore(0)
+            .WithNoUnload()
+            .WithDescription("Gaussian blur video filter (zero-mode C#)")
+            .WithSubcategory(VLCConfigSubcategory.SUBCAT_VIDEO_VFILTER)
+            .AddFloatConfig("zero-gaussianblur-sigma", 2.0, "Gaussian's std deviation",
+                "Gaussian's standard deviation. The blurring will take into account pixels up to 3*sigma away in any direction.")
+            .WithOpenCallback(&Open)
+            .Register();
+
+    private static bool IsSupportedChroma(uint chroma)
+        => chroma == VlcFourcc.CodecI420 || chroma == VlcFourcc.CodecYv12 || chroma == VlcFourcc.CodecI422;
+
+    // VLC's callbacks run the filter's code inside Catch.Run: a throw is
+    // logged and refuses the filter, or passes the picture through.
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static int Open(nint filterPtr) => ZeroGuard.Open((Filter*)filterPtr, &OpenFilter, "zero_gaussianblur"u8);
+
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static Picture* FilterVideo(Filter* filter, Picture* input)
+        => ZeroGuard.FilterVideo(filter, input, &Blur, "zero_gaussianblur"u8);
 
-    private GaussianBlur? _blur;
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static void Close(Filter* filter) => ZeroGuard.Close(filter, &CloseFilter, "zero_gaussianblur"u8);
 
-    protected override bool OnOpen(VLCFilterContext context)
+    private static int OpenFilter(Filter* filter)
     {
-        // Same checks as VLC's filter: planar YUV in, the same chroma out.
-        uint chroma = context.InputFormat.Chroma;
-        if (!GaussianBlur.IsSupportedChroma(chroma))
+        var log = new VlcLog(&filter->Obj, "zero_gaussianblur"u8);
+        uint chroma = filter->FmtIn.Video.Chroma;
+        if (!IsSupportedChroma(chroma))
         {
-            context.Logger.Error($"Unsupported input chroma ({context.ChromaString})");
-            return false;
+            log.Err($"Unsupported input chroma ({new ReadOnlySpan<byte>(&chroma, 4)})");
+            return -1;
         }
-        if (context.OutputFormat.Chroma != chroma)
+        if (filter->FmtOut.Video.Chroma != chroma)
         {
-            context.Logger.Error("Input and output chromas don't match");
-            return false;
+            log.Err("Input and output chromas don't match"u8);
+            return -1;
         }
 
-        float sigma = new VLCConfiguration(context.NativePtr).GetFloat(SigmaOption, DefaultSigma);
+        float sigma = 2f;
+        Value value;
+        if (Var.Inherit(&filter->Obj, CString.FromLiteral("zero-gaussianblur-sigma"u8), VlcVariables.VarFloat, &value) == 0)
+            sigma = value.Float;
         if (!(sigma > 0))
         {
-            context.Logger.Error("sigma must be greater than zero");
-            return false;
+            log.Err("sigma must be greater than zero"u8);
+            return -1;
         }
 
-        // Auto picks the fastest implementation the build and the CPU support.
-        _blur = new GaussianBlur(sigma);
-        context.Logger.Debug($"gaussian distribution is {_blur.WindowSize} pixels wide ({_blur.Implementation})");
-        return true;
+        State* s = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
+        if (s == null)
+            return -1;
+        // Zero-mode arrays are never freed: copy it out once.
+        int[] distribution = GaussianBlurReference.Distribution(sigma, out int dim);
+        s->Dim = dim;
+        s->Distribution = (int*)NativeMemory.Alloc((nuint)distribution.Length * sizeof(int));
+        for (int i = 0; i < distribution.Length; i++)
+            s->Distribution[i] = distribution[i];
+        s->Simd = GaussianBlurSimd.IsSupported && GaussianBlurSimd.Fits(distribution) ? 1 : 0;
+        s->Lines = s->VisiblePitch = s->Pitch = -1;
+        filter->Sys = s;
+
+        s_ops.FilterVideo = &FilterVideo;
+        s_ops.Close = &Close;
+        fixed (FilterOperations* ops = &s_ops)
+            filter->Ops = ops;
+        log.Dbg($"gaussian distribution is {2 * dim + 1} pixels wide ({(s->Simd != 0 ? "SimdMax" : "Reference")})");
+        return 0;
+    }
+
+    private static Picture* Blur(Filter* filter, Picture* input)
+    {
+        if (input == null)
+            return null;
+        Picture* output = Filter.NewPicture(filter);
+        if (output == null)
+        {
+            Picture.Release(input);
+            return null;
+        }
+
+        State* s = (State*)filter->Sys;
+        Plane* inPlanes = (Plane*)&input->P;
+        Plane* outPlanes = (Plane*)&output->P;
+        int count = Math.Min(Math.Min(input->Planes, output->Planes), MaxPlanes);
+        Plane* luma = inPlanes;
+        if (count > 0 && luma->VisibleLines > 0 && luma->VisiblePitch > 0)
+        {
+            Prepare(s, luma);
+            for (int i = 0; i < count; i++)
+            {
+                Plane* inPlane = inPlanes + i;
+                Plane* outPlane = outPlanes + i;
+                if (inPlane->VisibleLines <= 0 || inPlane->VisiblePitch <= 0)
+                    continue;
+                int xFactor = luma->VisiblePitch / inPlane->VisiblePitch - 1;
+                int yFactor = luma->VisibleLines / inPlane->VisibleLines - 1;
+                if (s->Simd != 0)
+                {
+                    if (s->Divisors[i] == 0)
+                    {
+                        nuint cells = (nuint)inPlane->VisibleLines * (nuint)inPlane->VisiblePitch;
+                        s->Divisors[i] = (long)NativeMemory.Alloc(cells * sizeof(int));
+                        s->Reciprocals[i] = (long)NativeMemory.Alloc(cells * sizeof(float));
+                        GaussianBlurSimd.ScaleTables(s->Scale, inPlane->Pitch, inPlane->VisibleLines, inPlane->VisiblePitch,
+                            xFactor, yFactor, (int*)s->Divisors[i], (float*)s->Reciprocals[i]);
+                    }
+                    GaussianBlurSimdMax.Plane(inPlane->Pixels, inPlane->Pitch, inPlane->VisibleLines, inPlane->VisiblePitch,
+                        outPlane->Pixels, outPlane->Pitch, xFactor, yFactor, s->Buffer16, s->Distribution, s->Dim,
+                        (int*)s->Divisors[i], (float*)s->Reciprocals[i]);
+                }
+                else
+                {
+                    GaussianBlurReference.Plane(inPlane->Pixels, inPlane->Pitch, inPlane->VisibleLines, inPlane->VisiblePitch,
+                        outPlane->Pixels, outPlane->Pitch, xFactor, yFactor, s->Buffer, s->Scale, s->Distribution, s->Dim);
+                }
+            }
+        }
+
+        Picture.CopyProperties(output, input);
+        Picture.Release(input);
+        return output;
+    }
+
+    private static void Prepare(State* s, Plane* luma)
+    {
+        if (luma->VisibleLines == s->Lines && luma->VisiblePitch == s->VisiblePitch && luma->Pitch == s->Pitch)
+            return;
+        FreeBuffers(s);
+        s->Lines = luma->VisibleLines;
+        s->VisiblePitch = luma->VisiblePitch;
+        s->Pitch = luma->Pitch;
+        nuint cells = (nuint)luma->VisibleLines * (nuint)luma->Pitch;
+        s->Scale = (int*)NativeMemory.Alloc(cells * sizeof(int));
+        GaussianBlurReference.Scale(s->Scale, s->Distribution, s->Dim, luma->VisibleLines, luma->VisiblePitch, luma->Pitch);
+        if (s->Simd != 0)
+            s->Buffer16 = (ushort*)NativeMemory.Alloc(cells * sizeof(ushort));
+        else
+            s->Buffer = (int*)NativeMemory.Alloc(cells * sizeof(int));
     }
 
-    // The blur can't work in place: it writes into a new picture from VLC's
-    // output pool. The base class copies the input's properties (date, ...)
-    // onto it and releases the input.
-    protected override nint ProcessFrameToOutput(VLCFrame frame)
+    private static void FreeBuffers(State* s)
     {
-        nint outputPicture = Context.NewPicture();
-        if (outputPicture == 0)
+        NativeMemory.Free(s->Scale);
+        NativeMemory.Free(s->Buffer);
+        NativeMemory.Free(s->Buffer16);
+        s->Scale = null;
+        s->Buffer = null;
+        s->Buffer16 = null;
+        for (int i = 0; i < MaxPlanes; i++)
         {
-            return 0;
+            NativeMemory.Free((void*)s->Divisors[i]);
+            NativeMemory.Free((void*)s->Reciprocals[i]);
+            s->Divisors[i] = 0;
+            s->Reciprocals[i] = 0;
         }
-        _blur!.Apply(frame, new VLCFrame(outputPicture, Context));
-        return outputPicture;
     }
 
-    protected override void OnClose()
+    private static void CloseFilter(Filter* filter)
     {
-        _blur?.Dispose();
-        _blur = null;
+        State* s = (State*)filter->Sys;
+        FreeBuffers(s);
+        NativeMemory.Free(s->Distribution);
+        NativeMemory.Free(s);
     }
 }
```

### Yadif plugin

```diff
--- a/samples/Yadif/YadifPlugin.cs
+++ b/samples/Zero/Yadif/YadifPlugin.cs
@@ -1,164 +1,282 @@
+// VLC's yadif deinterlacer as a zero-mode C# plugin: no .NET runtime, no GC.
+//
+// The same filter as samples/Yadif, around VLCLR.Filters' YadifScalar and
+// XDeinterlace compiled unchanged, registered with VLCLR's ModuleBuilder and
+// written against VLCLR's generated interop: VLCVideoFilterBase and the Yadif
+// class need the full runtime (GCHandle, exceptions, arrays that are freed).
+// The state is a native struct in filter->p_sys, freed on close.
+
+using System;
+using System.Runtime.CompilerServices;
+using System.Runtime.InteropServices;
 using VLCLR.Filters.Video;
+using VLCLR.Module;
 using VLCLR.Native;
 using VLCLR.Native.Interop;
-using VLCLR.Plugin;
-
-namespace YadifSample;
-
-/// <summary>
-/// VLC's yadif deinterlacer as a C# plugin: same output as VLC's deinterlace
-/// filter in yadif mode, picture for picture, using the fastest
-/// implementation the build supports. The kernels are <see cref="Yadif"/> and
-/// <see cref="XDeinterlace"/> from VLCLR.Filters; this class is the VLC video
-/// filter around them, with the picture history and timestamps of VLC's
-/// DoDeinterlacing (modules/video_filter/deinterlace/common.c).
-/// </summary>
-[VLCModule("dotnet_yadif")]
-[VLCCapability("video filter", Score = 0)]
-[VLCDescription("Yadif deinterlacer (C#)")]
-public unsafe partial class YadifPlugin : VLCVideoFilterBase
+
+namespace ZeroYadif;
+
+public static unsafe class YadifPlugin
 {
     private const int MaxPlanes = 5; // PICTURE_PLANE_MAX
 
-    private Yadif? _yadif;
+    private struct State
+    {
+        // 1 or 2 bytes per sample.
+        public int PixelSize;
+
+        // The last three input pictures, oldest first, held (pp_history), and
+        // their dates (meta).
+        public Picture* History0, History1, History2;
+        public fixed long Dates[3];
+
+        // How many pictures the output is behind the input: 0 until yadif has
+        // its three pictures, then 1 (i_frame_offset).
+        public int FrameOffset;
+    }
+
+    private static FilterOperations s_ops;
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_api_version")]
+    public static byte* ApiVersion() => CString.FromLiteral("4.0.6"u8);
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry_copyright")]
+    public static byte* Copyright() => CString.FromLiteral("VLCLR"u8);
+
+    [UnmanagedCallersOnly(EntryPoint = "vlc_entry")]
+    public static int Entry(nint vlcSet, nint opaque)
+        => ModuleBuilder.Create(vlcSet, opaque)
+            .WithName("zero_yadif")
+            .WithCapability("video filter")
+            .WithScore(0)
+            .WithNoUnload()
+            .WithDescription("Yadif deinterlacer (zero-mode C#)")
+            .WithSubcategory(VLCConfigSubcategory.SUBCAT_VIDEO_VFILTER)
+            .WithOpenCallback(&Open)
+            .Register();
 
-    // The last three input pictures, oldest first, held (pp_history), and
-    // their dates (meta).
-    private readonly nint[] _history = new nint[3];
-    private readonly long[] _dates = new long[3];
+    // VLC's callbacks run the filter's code inside Catch.Run: a throw is
+    // logged and refuses the filter, or passes the picture through.
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static int Open(nint filterPtr) => ZeroGuard.Open((Filter*)filterPtr, &OpenFilter, "zero_yadif"u8);
 
-    // How many pictures the output is behind the input: 0 until yadif has
-    // its three pictures, then 1 (i_frame_offset).
-    private int _frameOffset;
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static Picture* FilterVideo(Filter* filter, Picture* input)
+        => ZeroGuard.FilterVideo(filter, input, &Deinterlace, "zero_yadif"u8);
 
-    // The date of the picture being returned, for SetOutputProperties.
-    private long _outputDate;
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static void Flush(Filter* filter) => ZeroGuard.Flush(filter, &FlushFilter, "zero_yadif"u8);
 
-    protected override bool OnOpen(VLCFilterContext context)
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static void Close(Filter* filter) => ZeroGuard.Close(filter, &CloseFilter, "zero_yadif"u8);
+
+    private static int OpenFilter(Filter* filter)
     {
+        var log = new VlcLog(&filter->Obj, "zero_yadif"u8);
+
         // Same checks as VLC's deinterlace filter in yadif mode: planar, one
         // or two bytes per sample, the same chroma out. Where VLC falls back
         // to its blend mode (packed chromas), this filter refuses.
-        uint chroma = context.InputFormat.Chroma;
-        nint description = VLCCore.FourccGetChromaDescription(chroma);
-        if (description == 0 || ((VLCChromaDescription*)description)->PixelSize > 2)
+        uint chroma = filter->FmtIn.Video.Chroma;
+        ChromaDescription* description = VlcFourcc.GetChromaDescription(chroma);
+        if (description == null || description->PixelSize > 2)
         {
-            context.Logger.Debug($"unsupported chroma {context.ChromaString}");
-            return false;
+            log.Dbg($"unsupported chroma {new ReadOnlySpan<byte>(&chroma, 4)}");
+            return -1;
         }
-        if (((VLCChromaDescription*)description)->PlaneCount != 3)
+        if (description->PlaneCount != 3)
         {
-            context.Logger.Error($"yadif needs a planar chroma ({context.ChromaString})");
-            return false;
+            log.Err($"yadif needs a planar chroma ({new ReadOnlySpan<byte>(&chroma, 4)})");
+            return -1;
         }
-        if (context.OutputFormat.Chroma != chroma)
+        if (filter->FmtOut.Video.Chroma != chroma)
         {
-            context.Logger.Error("Input and output chromas don't match");
-            return false;
+            log.Err("Input and output chromas don't match"u8);
+            return -1;
         }
 
-        // Auto picks the fastest implementation the build and the CPU support
-        // for the bit depth.
-        uint pixelBits = ((VLCChromaDescription*)description)->PixelBits;
-        int bitDepth = ((VLCChromaDescription*)description)->PixelSize == 1 ? 8
-            : pixelBits is > 8 and <= 16 ? (int)pixelBits : 16;
-        _yadif = new Yadif(YadifImplementation.Auto, bitDepth);
-        ResetHistory();
-        context.Logger.Debug($"deinterlacing with yadif ({_yadif.Implementation})");
-        return true;
+        State* s = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
+        if (s == null)
+            return -1;
+        s->PixelSize = (int)description->PixelSize;
+        ResetHistory(s);
+        filter->Sys = s;
+
+        s_ops.FilterVideo = &FilterVideo;
+        s_ops.Flush = &Flush;
+        s_ops.Close = &Close;
+        fixed (FilterOperations* ops = &s_ops)
+            filter->Ops = ops;
+        log.Dbg("deinterlacing with yadif (Scalar)"u8);
+        return 0;
     }
 
-    protected override nint ProcessFrameToOutput(VLCFrame frame)
+    private static Picture* Deinterlace(Filter* filter, Picture* input)
     {
-        nint output = Context.NewPicture();
-        if (output == 0)
+        if (input == null)
+            return null;
+        Picture* output = Filter.NewPicture(filter);
+        if (output == null)
         {
-            return 0;
+            Picture.Release(input);
+            return null;
         }
 
         // Slide the history and the dates.
-        VLCCore.PictureRelease(_history[0]);
-        _history[0] = _history[1];
-        _history[1] = _history[2];
-        _history[2] = VLCCore.PictureHold(frame.NativePtr);
-        _dates[0] = _dates[1];
-        _dates[1] = _dates[2];
-        _dates[2] = frame.Date;
+        State* s = (State*)filter->Sys;
+        Picture.Release(s->History0);
+        s->History0 = s->History1;
+        s->History1 = s->History2;
+        s->History2 = Picture.Hold(input);
+        s->Dates[0] = s->Dates[1];
+        s->Dates[1] = s->Dates[2];
+        s->Dates[2] = input->Date;
 
         // The output takes the date of the picture it is made from.
-        _outputDate = _dates[2 - _frameOffset];
+        long outputDate = s->Dates[2 - s->FrameOffset];
 
-        nint previous = _history[0], current = _history[1], next = _history[2];
-        Span<VLCPlane> outputPlanes = Planes(output, stackalloc VLCPlane[MaxPlanes]);
-        Span<VLCPlane> nextPlanes = Planes(next, stackalloc VLCPlane[MaxPlanes]);
-        if (previous != 0 && current != 0)
+        Picture* previous = s->History0, current = s->History1, next = s->History2;
+        if (previous != null && current != null)
         {
             // RenderYadifSingle: the first field is kept, the second rebuilt
             // between the previous and the current picture.
-            try
+            if (!Fits(previous, current, next, output, s->PixelSize))
             {
-                _yadif!.Render(Planes(previous, stackalloc VLCPlane[MaxPlanes]), Planes(current, stackalloc VLCPlane[MaxPlanes]),
-                    nextPlanes, outputPlanes, field: 0, parity: 1);
+                // Pictures of different layouts: passed through, as the Native
+                // AOT plugin does when Yadif.Render throws.
+                new VlcLog(&filter->Obj, "zero_yadif"u8).Err("pictures of different layouts, passed through"u8);
+                Picture.Release(output);
+                return input;
             }
-            catch
-            {
-                // Pictures of different layouts: the base logs it and passes
-                // the input through.
-                VLCCore.PictureRelease(output);
-                throw;
-            }
-            _frameOffset = 1;
-            return output;
+            Render(previous, current, next, output, s->PixelSize, field: 0, parity: 1);
+            s->FrameOffset = 1;
+            return Done(output, input, outputDate);
         }
-        if (current == 0 && previous == 0)
+        if (current == null && previous == null)
         {
             // The first picture, with no history yet: X on its own.
-            XDeinterlace.Render(nextPlanes, outputPlanes);
-            return output;
+            XDeinterlace.Render(Planes(next), Planes(output));
+            return Done(output, input, outputDate);
         }
 
         // The second picture: yadif has two of the three it needs, and VLC
         // drops it. (VLC's builds with NDEBUG return the input instead,
         // interlaced and with the date the next output gets.)
-        _frameOffset = 1;
-        VLCCore.PictureRelease(output);
-        return 0;
+        s->FrameOffset = 1;
+        Picture.Release(output);
+        Picture.Release(input);
+        return null;
     }
 
-    protected override void SetOutputProperties(nint output, nint input)
+    private static Picture* Done(Picture* output, Picture* input, long date)
     {
-        base.SetOutputProperties(output, input);
-        ref VLCPicture picture = ref *(VLCPicture*)output;
-        picture.Date = _outputDate;
-        picture.Progressive = 1;
-        picture.FieldCount = 2;
+        Picture.CopyProperties(output, input);
+        Picture.Release(input);
+        output->Date = date;
+        output->Progressive = 1;
+        output->NbFields = 2;
+        return output;
     }
 
-    // FlushDeinterlacing: the next picture is a first one again.
-    protected override void OnFlush() => ResetHistory();
+    // The planes of a picture, as VLCLR.Filters takes them.
+    private static ReadOnlySpan<VLCPlane> Planes(Picture* picture)
+        => new((VLCPlane*)&picture->P, Math.Min(picture->Planes, MaxPlanes));
 
-    protected override void OnClose() => ResetHistory();
+    // Yadif.Render's checks: the three pictures and the output have the same
+    // layout.
+    private static bool Fits(Picture* previous, Picture* current, Picture* next, Picture* output, int pixelSize)
+    {
+        int planes = Math.Min(output->Planes, MaxPlanes);
+        if (previous->Planes < planes || current->Planes < planes || next->Planes < planes)
+            return false;
+        for (int n = 0; n < planes; n++)
+        {
+            Plane* cur = (Plane*)&current->P + n;
+            Plane* dst = (Plane*)&output->P + n;
+            if (((Plane*)&previous->P + n)->Pitch != cur->Pitch || ((Plane*)&next->P + n)->Pitch != cur->Pitch)
+                return false;
+            if (dst->VisiblePitch > cur->VisiblePitch || dst->VisibleLines > cur->VisibleLines
+                || dst->VisiblePitch > dst->Pitch || dst->VisiblePitch % pixelSize != 0 || cur->Pitch % pixelSize != 0)
+                return false;
+        }
+        return true;
+    }
 
-    private void ResetHistory()
+    // Yadif.Render with the scalar kernel: every plane.
+    private static void Render(Picture* previous, Picture* current, Picture* next, Picture* output, int pixelSize,
+        int field, int parity)
     {
-        for (int i = 0; i < _history.Length; i++)
+        int planes = Math.Min(output->Planes, MaxPlanes);
+        for (int n = 0; n < planes; n++)
         {
-            VLCCore.PictureRelease(_history[i]);
-            _history[i] = 0;
-            _dates[i] = VlcConfig.TickInvalid;
+            Plane* prev = (Plane*)&previous->P + n, cur = (Plane*)&current->P + n;
+            Plane* nxt = (Plane*)&next->P + n, dst = (Plane*)&output->P + n;
+            if (pixelSize == 2)
+                Plane<ushort>(prev, cur, nxt, dst, field, parity);
+            else
+                Plane<byte>(prev, cur, nxt, dst, field, parity);
         }
-        _frameOffset = 0;
     }
 
-    // The planes of a picture, in a buffer of MaxPlanes.
-    private Span<VLCPlane> Planes(nint picture, Span<VLCPlane> buffer)
+    // The per-plane loop of RenderYadif: copy the kept lines, filter the
+    // others, duplicate the first and last lines.
+    private static void Plane<T>(Plane* previous, Plane* current, Plane* next, Plane* output, int field, int parity)
+        where T : unmanaged
     {
-        var frame = new VLCFrame(picture, Context);
-        int count = Math.Min(frame.PlaneCount, MaxPlanes);
-        for (int i = 0; i < count; i++)
+        byte* dstPixels = output->Pixels;
+        byte* prevPixels = previous->Pixels;
+        byte* curPixels = current->Pixels;
+        byte* nextPixels = next->Pixels;
+        int pitch = current->Pitch;
+        int dstPitch = output->Pitch;
+        int lines = output->VisibleLines;
+        int visiblePitch = output->VisiblePitch;
+        int width = visiblePitch / sizeof(T);
+        int stride = pitch / sizeof(T);
+
+        for (int y = 1; y < lines - 1; y++)
         {
-            buffer[i] = frame.GetPlane(i);
+            byte* dstLine = dstPixels + (nint)y * dstPitch;
+            if (y % 2 == field || parity == 2)
+            {
+                NativeMemory.Copy(curPixels + (nint)y * pitch, dstLine, (nuint)visiblePitch);
+            }
+            else
+            {
+                // Spatial checks only when enough data
+                int mode = y >= 2 && y < lines - 2 ? 0 : 2;
+                int prefs = y < lines - 2 ? stride : -stride;
+                int mrefs = y - 1 != 0 ? -stride : stride;
+                YadifScalar.Line((T*)dstLine, (T*)(prevPixels + (nint)y * pitch), (T*)(curPixels + (nint)y * pitch),
+                    (T*)(nextPixels + (nint)y * pitch), width, prefs, mrefs, parity, mode);
+            }
+
+            // We duplicate the first and last lines
+            if (y == 1)
+                NativeMemory.Copy(dstLine, dstLine - dstPitch, (nuint)dstPitch);
+            else if (y == lines - 2)
+                NativeMemory.Copy(dstLine, dstLine + dstPitch, (nuint)dstPitch);
         }
-        return buffer[..count];
+    }
+
+    // FlushDeinterlacing: the next picture is a first one again.
+    private static void FlushFilter(Filter* filter) => ResetHistory((State*)filter->Sys);
+
+    private static void CloseFilter(Filter* filter)
+    {
+        State* s = (State*)filter->Sys;
+        ResetHistory(s);
+        NativeMemory.Free(s);
+    }
+
+    private static void ResetHistory(State* s)
+    {
+        Picture.Release(s->History0);
+        Picture.Release(s->History1);
+        Picture.Release(s->History2);
+        s->History0 = s->History1 = s->History2 = null;
+        for (int i = 0; i < 3; i++)
+            s->Dates[i] = VlcConfig.TickInvalid;
+        s->FrameOffset = 0;
     }
 }
```

## Building

Any .NET 10 SDK: the zero SDK comes from NuGet. On Windows the plugin links
with `lib/libvlccore.lib` from this repository. On Linux and macOS, give it a
VLC 4 libvlccore:

```bash
dotnet build samples/Zero/Gain -c Release                    # Windows x64
dotnet build samples/Zero/Gain -c Release -p:VlcCoreLibrary=/path/to/libvlccore.so
```

The plugin is `bin/Release/zero03/native/libzero_gain_plugin.dll` (`.so`,
`.dylib`). Copy it into VLC's plugins folder and refresh the plugin cache, as
for the Native AOT samples. Zero C# builds libraries for Windows x64, Linux x64
and arm64, and macOS arm64 (no macOS x64).

`tests/VlcEndToEnd/run.sh` builds the three and checks them against VLC's
`gaussianblur`, `deinterlace` in yadif mode and `gain` in a VLC 4 nightly, in
CI.

## Usage

```
vlc --audio-filter=zero_gain --zero-gain-value=0.5 audio.wav
vlc --video-filter=zero_gaussianblur --zero-gaussianblur-sigma=4 video.mp4
vlc --video-filter=zero_yadif interlaced.mp4
```
