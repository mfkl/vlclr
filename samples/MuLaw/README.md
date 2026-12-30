# MuLaw Sample

A G.711 mu-law audio decoder in C#, built with VLCLR and Native AOT. Mu-law is
the codec of phone calls: one byte per sample, 16 bits once decoded. It
produces exactly the same samples as VLC's own `g711` decoder.

It is the smallest decoder there is, to show `VLCAudioDecoderBase`.
[`MuLawDecoder.cs`](MuLawDecoder.cs) does two things:

- **Open**: take mu-law and refuse any other codec, then set the output to
  16-bit samples at the input's rate and channels.
- **Each packet**: get a buffer from VLC with `NewOutput`, and fill it from a
  table of the 256 codes.

```csharp
protected override void Decode(ReadOnlySpan<byte> packet)
{
    int frames = packet.Length / _channels;
    if (frames == 0)
        return;

    Span<short> output = NewOutput<short>(frames);
    for (int i = 0; i < output.Length; i++)
        output[i] = Table[packet[i]];
}
```

The base class sets the timestamps, handles seeks and gaps, and keeps
exceptions from reaching VLC.

## Building

```powershell
dotnet publish samples/MuLaw -c Release -r win-x64
```

Copy `bin/Release/net10.0/win-x64/native/libdotnet_mulaw_plugin.dll` into
VLC's `plugins/codec/` folder, then refresh the plugin cache
(`vlc-cache-gen.exe plugins`).

## Usage

The decoder has score 0, so VLC uses it only when asked to:

```
vlc --codec=dotnet_mulaw call.wav
```

FFmpeg makes a file to try: `ffmpeg -i in.wav -c:a pcm_mulaw call.wav`.

`tests/VlcEndToEnd/run.sh` compares it with VLC's decoder on every code.
