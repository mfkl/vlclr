// VLC Audio Decoder Base Class
// Lifecycle, packets, output blocks and timestamps of an "audio decoder" module
// VLC Version: 4.0.6

using System.Runtime.InteropServices;
using VLCLR.Native;
using Interop = VLCLR.Native.Interop;

namespace VLCLR.Plugin;

/// <summary>
/// Base class for audio decoder plugins (capability "audio decoder"). VLC
/// tries decoders from the highest score down, or the ones named by
/// <c>--codec</c> first: <see cref="OnOpen"/> takes the codecs it knows, sets
/// the output format, and refuses the others. Then <see cref="Decode"/> turns
/// each packet into samples.
/// </summary>
/// <remarks>
/// The base class sets the timestamps: a packet's own when it has one, else
/// the end of the samples before it. VLC calls a decoder from one thread at a
/// time.
/// </remarks>
public abstract unsafe class VLCAudioDecoderBase : IDisposable
{
    private Interop.Decoder* _decoder;
    private Interop.Frame* _output;
    private Interop.Date _date;
    private long _packetCount;
    private bool _disposed;
    private readonly FrameAllocationMeter? _allocations =
        VLCLRFeatures.FrameAllocationCheck ? new() : null;

    /// <summary>The decoder's formats and logger.</summary>
    protected VLCAudioDecoderContext Context => new((nint)_decoder);

    /// <summary>
    /// Called when the decoder opens. Check <see cref="VLCAudioDecoderContext.Codec"/>
    /// and call <see cref="VLCAudioDecoderContext.SetOutputFormat"/>, or return
    /// false: VLC then tries the next decoder.
    /// </summary>
    protected abstract bool OnOpen(VLCAudioDecoderContext context);

    /// <summary>
    /// Decodes one packet: get a buffer from <see cref="NewOutput{T}"/> and fill
    /// it, as many times as the packet needs, or not at all when it holds no
    /// whole samples. Runs for every packet: don't allocate or block.
    /// </summary>
    protected abstract void Decode(ReadOnlySpan<byte> packet);

    /// <summary>Called on a seek or a gap in the stream: drop the state of past packets.</summary>
    protected virtual void OnFlush() { }

    /// <summary>
    /// Called at the end of the stream: give the samples the decoder still
    /// holds, with <see cref="NewOutput{T}"/>.
    /// </summary>
    protected virtual void OnDrain() { }

    /// <summary>Called when the decoder closes.</summary>
    protected virtual void OnClose() { }

    /// <summary>
    /// A buffer for <paramref name="frames"/> decoded frames (a sample of every
    /// channel each), which VLC gets when <see cref="Decode"/> returns or asks
    /// for another one. Fill all of it: it is not cleared.
    /// </summary>
    /// <returns>The interleaved samples, or an empty span when VLC has no buffer to give: skip the packet.</returns>
    protected Span<T> NewOutput<T>(int frames) where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        QueueOutput();

        if (Interop.Decoder.UpdateAudioFormat(_decoder) != 0)
            return default;
        _output = Interop.Decoder.NewAudioBuffer(_decoder, frames);
        return _output == null
            ? default
            : MemoryMarshal.Cast<byte, T>(new Span<byte>(_output->Buffer, checked((int)_output->BufferSize)));
    }

    private void QueueOutput()
    {
        if (_output == null)
            return;

        Interop.Frame* output = _output;
        _output = null;
        output->Pts = _date.DateValue;
        fixed (Interop.Date* date = &_date)
            output->Length = Interop.Date.Increment(date, output->NbSamples) - output->Pts;
        Interop.Decoder.QueueAudio(_decoder, output);
    }

    private void DropOutput()
    {
        if (_output != null)
            Interop.VlcFrame.Release(_output);
        _output = null;
    }

    /// <summary>Internal: called by the generated open callback.</summary>
    /// <returns>0 on success, -1 when the decoder refused the codec.</returns>
    public int InternalOpen(nint decoderPtr, delegate* unmanaged[Cdecl]<nint, nint, int> decode,
        delegate* unmanaged[Cdecl]<nint, void> flush)
    {
        _decoder = (Interop.Decoder*)decoderPtr;
        // The next decoder VLC tries starts from the format it proposed.
        uint codec = _decoder->FmtOut.Codec;
        Interop.AudioFormat audio = _decoder->FmtOut.Audio;
        try
        {
            VLCBuild.Log(Context.Logger);
            if (OnOpen(Context))
            {
                Interop.AudioFormat* output = &_decoder->FmtOut.Audio;
                if (output->BytesPerFrame == 0)
                    throw new InvalidOperationException("OnOpen did not call SetOutputFormat.");

                fixed (Interop.Date* date = &_date)
                    Interop.Date.Init(date, output->Rate, 1);
                _decoder->Decode = (delegate* unmanaged[Cdecl]<Interop.Decoder*, Interop.Frame*, int>)decode;
                _decoder->Flush = (delegate* unmanaged[Cdecl]<Interop.Decoder*, void>)flush;
                Context.Logger.Info($"[VLCLR] Decoder {GetType().Name} initialized successfully: " +
                                    $"{output->Rate} Hz, {output->Channels} channels");
                return 0;
            }
        }
        catch (Exception ex)
        {
            LogException("Open", ex);
        }

        _decoder->FmtOut.Codec = codec;
        _decoder->FmtOut.Audio = audio;
        return -1;
    }

    /// <summary>
    /// Internal: called by the generated pf_decode callback, with a packet or,
    /// at the end of the stream, null. Takes the packet, whatever happens.
    /// </summary>
    public void InternalDecode(nint framePtr)
    {
        var packet = (Interop.Frame*)framePtr;
        try
        {
            if (packet == null)
            {
                if (_date.DateValue != VLCTick.Invalid)
                    OnDrain();
            }
            else if (UpdateDate(packet))
            {
                _allocations?.BeginFrame();
                Decode(new ReadOnlySpan<byte>(packet->Buffer, checked((int)packet->BufferSize)));
                _allocations?.EndFrame();
                _packetCount++;
            }
            QueueOutput();
        }
        catch (Exception ex)
        {
            DropOutput();
            LogException("Decode", ex);
        }
        finally
        {
            if (packet != null)
                Interop.VlcFrame.Release(packet);
        }
    }

    /// <summary>
    /// Moves the date to the packet's. False for a packet to skip: a corrupted
    /// one, or one before the first timestamp.
    /// </summary>
    private bool UpdateDate(Interop.Frame* packet)
    {
        const uint gap = Interop.VlcFrame.FrameFlagDiscontinuity | Interop.VlcFrame.FrameFlagCorrupted;
        if ((packet->Flags & gap) != 0)
        {
            Reset();
            if ((packet->Flags & Interop.VlcFrame.FrameFlagCorrupted) != 0)
                return false;
        }

        if (packet->Pts != VLCTick.Invalid && packet->Pts != _date.DateValue)
        {
            _date.DateValue = packet->Pts;
            _date.Remainder = 0;
        }
        return _date.DateValue != VLCTick.Invalid;
    }

    private void Reset()
    {
        _date.DateValue = VLCTick.Invalid;
        _date.Remainder = 0;
        OnFlush();
    }

    /// <summary>Internal: called by the generated pf_flush callback.</summary>
    public void InternalFlush()
    {
        try
        {
            Reset();
            _allocations?.Restart();
        }
        catch (Exception ex)
        {
            LogException("Flush", ex);
        }
    }

    /// <summary>Internal: called by the generated close callback.</summary>
    public void InternalClose()
    {
        try
        {
            _allocations?.Stop();
            Context.Logger.Info($"[VLCLR] Closing decoder: {GetType().Name} (decoded {_packetCount} packets)");
            if (_allocations is { IsAllocationFree: true })
                Context.Logger.Info($"[VLCLR] {GetType().Name}: {_allocations.Summary()}");
            else if (_allocations is not null)
                Context.Logger.Warning($"[VLCLR] {GetType().Name}: {_allocations.Summary()}");
            OnClose();
        }
        catch (Exception ex)
        {
            LogException("Close", ex);
        }
    }

    private void LogException(string callback, Exception ex)
    {
        try
        {
            Context.Logger.Error($"[VLCLR] Exception in {GetType().Name} {callback}: {ex.Message}");
        }
        catch
        {
            // Ignore logging failures
        }
    }

    /// <summary>Disposes the decoder instance.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Disposes managed resources.</summary>
    protected virtual void Dispose(bool disposing) { }
}
