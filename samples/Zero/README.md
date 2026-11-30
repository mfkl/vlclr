# Zero-mode samples: VLC plugins with no .NET runtime

[Gain](../Gain/README.md) and [GaussianBlur](../GaussianBlur/README.md) again,
built with [Zero C#](https://github.com/OnurGumus/zero-csharp)
(`ZeroCSharp.Sdk` 0.17.0) instead of Native AOT. The plugin is C# compiled to a
native library with no garbage collector and no runtime in it. VLC loads it
like any other plugin, and it gives the same output as VLC's own filter.

| Folder | Plugin | Module, option |
|---|---|---|
| [`Gain/`](Gain) | `libzero_gain_plugin` | `zero_gain`, `--zero-gain-value` |
| [`GaussianBlur/`](GaussianBlur) | `libzero_gaussianblur_plugin` | `zero_gaussianblur`, `--zero-gaussianblur-sigma` |

Windows x64, measured against the Native AOT samples:

| | Gain, zero | Gain, Native AOT | Blur, zero | Blur, Native AOT |
|---|---|---|---|---|
| Plugin size | 21.5 KB | 911.5 KB | 31.5 KB | 1,018.5 KB |
| LoadLibrary + `vlc_entry`, median of 41 cold processes | 264 µs | 1,285 µs | 308 µs | 1,202 µs |
| Private memory added by loading it | +40 KB | +1,568 KB | +36 KB | +1,572 KB |

On Linux x64 the plugins are 20.7 KB and 32.5 KB, on macOS arm64 49.3 KB and
65.7 KB. The blur's AVX2 kernel runs at the same speed in both builds.

## What changes

A zero plugin compiles VLCLR's generated interop
(`src/VLCLR/Native/Interop`), the inline ports on it
(`src/VLCLR/Native/InteropInline.cs`) and `ModuleBuilder` into itself, as
source. [`VLCLR.Zero.targets`](../../src/VLCLR/build/zero/VLCLR.Zero.targets)
does that, and links libvlccore. Everything else in VLCLR needs the .NET
runtime, so a zero plugin does without:

- **No filter base classes.** `VLCVideoFilterBase` and `VLCAudioFilterBase`
  keep the plugin object behind a `GCHandle`. A zero plugin registers with
  `ModuleBuilder`, exports `vlc_entry` itself, sets `filter->ops` from a static
  struct, and keeps its state in `p_sys`: the gain value itself, or a native
  struct for the blur.
- **No garbage collector.** Nothing allocated with `new` is ever freed. The
  blur copies its one array out to native memory when it opens, then works in
  `NativeMemory` buffers it frees on close.
- **No exceptions.** A failed check aborts VLC.
- **No CPU detection at run time.** `Avx2.IsSupported` is decided when the
  plugin is built: GaussianBlur builds for x86-64-v3 (AVX2), and VLC crashes on
  a CPU without AVX2. Native AOT at its default x86-64-v2 doesn't detect AVX2
  either; it compiles `Avx2.IsSupported` to false.
- **No `Vector<T>`.** VLCLR.Filters' `Gain.Amplify` uses it, so zero Gain
  has its own AVX loop ([`GainKernel.cs`](Gain/GainKernel.cs)). VLCLR.Filters'
  blur kernels (`GaussianBlurReference`, `GaussianBlurSimd`,
  `GaussianBlurSimdMax`) compile unchanged.
- **No `VLCLogger`.** It is on the runtime side of VLCLR, so these samples
  log nothing: VLC's own `using video filter module "zero_gaussianblur"` line
  shows that one opened.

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
+<Project Sdk="ZeroCSharp.Sdk/0.17.0">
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
@@ -1,34 +1,98 @@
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
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static int Open(nint filterPtr)
     {
-        _gain = new VLCConfiguration(context.NativePtr).GetFloat(GainOption, DefaultGain);
-        context.Logger.Debug($"gain multiplier sets to {_gain:0.00}x");
-        return true;
+        Filter* filter = (Filter*)filterPtr;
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
+        return 0;
     }
 
-    protected override void ProcessAudio(in VLCAudioBlock block)
-        => Gain.Amplify(block.Output, _gain);
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static Frame* FilterAudio(Filter* filter, Frame* block)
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
@@ -1,72 +1,192 @@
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
 
-    private GaussianBlur? _blur;
+    private static FilterOperations s_ops;
 
-    protected override bool OnOpen(VLCFilterContext context)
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
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static int Open(nint filterPtr)
     {
-        // Same checks as VLC's filter: planar YUV in, the same chroma out.
-        uint chroma = context.InputFormat.Chroma;
-        if (!GaussianBlur.IsSupportedChroma(chroma))
-        {
-            context.Logger.Error($"Unsupported input chroma ({context.ChromaString})");
-            return false;
-        }
-        if (context.OutputFormat.Chroma != chroma)
+        Filter* filter = (Filter*)filterPtr;
+        uint chroma = filter->FmtIn.Video.Chroma;
+        if (!IsSupportedChroma(chroma) || filter->FmtOut.Video.Chroma != chroma)
+            return -1;
+
+        float sigma = 2f;
+        Value value;
+        if (Var.Inherit(&filter->Obj, CString.FromLiteral("zero-gaussianblur-sigma"u8), VlcVariables.VarFloat, &value) == 0)
+            sigma = value.Float;
+        if (!(sigma > 0))
+            return -1;
+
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
+        return 0;
+    }
+
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static Picture* FilterVideo(Filter* filter, Picture* input)
+    {
+        if (input == null)
+            return null;
+        Picture* output = Filter.NewPicture(filter);
+        if (output == null)
         {
-            context.Logger.Error("Input and output chromas don't match");
-            return false;
+            Picture.Release(input);
+            return null;
         }
 
-        float sigma = new VLCConfiguration(context.NativePtr).GetFloat(SigmaOption, DefaultSigma);
-        if (!(sigma > 0))
+        State* s = (State*)filter->Sys;
+        Plane* inPlanes = (Plane*)&input->P;
+        Plane* outPlanes = (Plane*)&output->P;
+        int count = Math.Min(Math.Min(input->Planes, output->Planes), MaxPlanes);
+        Plane* luma = inPlanes;
+        if (count > 0 && luma->VisibleLines > 0 && luma->VisiblePitch > 0)
         {
-            context.Logger.Error("sigma must be greater than zero");
-            return false;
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
         }
 
-        // Auto picks the fastest implementation the build and the CPU support.
-        _blur = new GaussianBlur(sigma);
-        context.Logger.Debug($"gaussian distribution is {_blur.WindowSize} pixels wide ({_blur.Implementation})");
-        return true;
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
+    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
+    private static void Close(Filter* filter)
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

`tests/VlcEndToEnd/run.sh` builds both and checks them against VLC's
`gaussianblur` and `gain` in a VLC 4 nightly, in CI.

## Usage

```
vlc --audio-filter=zero_gain --zero-gain-value=0.5 audio.wav
vlc --video-filter=zero_gaussianblur --zero-gaussianblur-sigma=4 video.mp4
```
