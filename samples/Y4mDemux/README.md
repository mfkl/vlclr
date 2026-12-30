# Y4mDemux Sample

A demuxer for YUV4MPEG2 (`.y4m`) files in C#, built with VLCLR and Native AOT.
Y4M is uncompressed video: a line of text with the format, then for each frame
a `FRAME` line and the pixels. FFmpeg and most encoders read and write it.

It is a small demuxer, to show `VLCDemuxBase`:

- **Open**: check the first bytes, read the header, and add a video track.
- **Each frame**: set the clock, then send the pixels to the track.
- **Length and seeking**: every frame has the same size, so a time gives a
  position in the file, exact to the frame.

```csharp
protected override bool Demux()
{
    long time = _header.TimeOf(_next);
    SetClock(time);
    if (!ReadFrameLine() || !SendFromInput(_video, _header.FrameSize, time))
        return false;
    _next++;
    return true;
}
```

The base class answers VLC's other questions (time, position, pause), and
keeps exceptions from reaching VLC. [`Y4mDemuxer.cs`](Y4mDemuxer.cs) is the
demuxer, [`Y4mHeader.cs`](Y4mHeader.cs) reads the first line.

## Building

```powershell
dotnet publish samples/Y4mDemux -c Release -r win-x64
```

Copy `bin/Release/net10.0/win-x64/native/libdotnet_y4m_plugin.dll` into VLC's
`plugins/demux/` folder, then refresh the plugin cache
(`vlc-cache-gen.exe plugins`).

## Usage

The demuxer has score 0, so VLC uses it only when asked to:

```
vlc --demux=dotnet_y4m clip.y4m
```

FFmpeg makes a file to try: `ffmpeg -i in.mp4 -pix_fmt yuv420p clip.y4m`.

## Limits

- 8-bit 4:2:0, 4:2:2, 4:4:4 and gray. Other formats are refused.
- Interlaced video plays as progressive.
- Seeking needs `FRAME` lines without parameters, as nearly every file has.

`tests/VlcEndToEnd/run.sh` compares it with VLC's `rawvid` demuxer on every
frame, from the start and after a seek.
