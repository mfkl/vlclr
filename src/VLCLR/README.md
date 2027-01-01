# VLCLR

Write VLC 4 plugins in C#. They are compiled with Native AOT into native
libraries that VLC loads directly: no C code, no .NET to install.

> **Preview.** VLC 4 is in development and its structures change between
> builds. Each VLCLR version is made from the headers of one VLC commit, named
> in the package description; with a VLC build from another time, a plugin can
> crash. A plugin logs both versions when it opens (`vlc -vv`).

## A video filter

`MyFilter.csproj`. VLC only loads libraries named `lib*_plugin`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <PublishAot>true</PublishAot>
    <AssemblyName>libmy_filter_plugin</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="VLCLR" Version="0.1.0-preview.1" />
  </ItemGroup>
</Project>
```

`MyFilter.cs`:

```csharp
using VLCLR.Plugin;

namespace MyPlugin;

[VLCModule("my_filter")]
[VLCCapability("video filter", Score = 0)]
[VLCDescription("Inverts the colors")]
public partial class MyFilter : VLCVideoFilterBase
{
    protected override void ProcessFrame(VLCFrame frame)
    {
        for (int plane = 0; plane < frame.PlaneCount; plane++)
            for (int line = 0; line < frame.GetPlane(plane).VisibleLines; line++)
                foreach (ref byte value in frame.GetVisibleLine(plane, line))
                    value = (byte)~value;
    }
}
```

Build it, for the system you are on:

```
dotnet publish -c Release --use-current-runtime
```

Copy the library from `bin/Release/net10.0/<system>/publish` to VLC's
`plugins/video_filter` folder, refresh VLC's list of plugins
(`vlc-cache-gen plugins`), and play something:

```
vlc --video-filter=my_filter video.mp4
```

## What you need

- .NET 10 SDK (the library also supports .NET 8)
- A C++ toolchain for Native AOT: Visual Studio's on Windows (publish from
  its Developer PowerShell if it isn't found), clang on Linux, Xcode's command line tools on macOS
- A [VLC 4 nightly build](https://artifacts.videolan.org/vlc/)

Tested in VLC on Windows x64, Linux x64, and macOS x64 and arm64.

## Base classes

| Plugin | Base class |
|---|---|
| Video filter | `VLCVideoFilterBase` |
| Audio filter | `VLCAudioFilterBase` |
| Text renderer | `VLCTextRendererBase` |
| Audio decoder | `VLCAudioDecoderBase` |
| Demuxer | `VLCDemuxBase` |
| Interface | `VLCInterfaceBase` |

For anything else, `ModuleBuilder` registers a plugin of any kind, and
`VLCLR.Native.Interop` binds the libvlccore C API.
[Samples and documentation](https://github.com/mfkl/vlclr#samples).

## License

VLCLR is dual-licensed: the **GNU GPL v2.0 or later**, which then also applies
to the plugins you distribute, or a **commercial license** for proprietary
ones: contact [@mfkl](https://github.com/mfkl).
