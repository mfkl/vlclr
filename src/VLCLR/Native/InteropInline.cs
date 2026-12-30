// VLC's static inline functions, which libvlccore doesn't export, so the
// generated interop has no binding for them: ported on the generated structs.
// Plain pointer code with no managed allocation, so it also compiles in zero
// mode (no garbage collector, no exceptions; see samples/Zero).

using System;
using System.Threading;

namespace VLCLR.Native.Interop;

public unsafe partial struct Picture
{
    /// <summary>
    /// picture_Hold: takes a reference to <paramref name="picture"/>.
    /// Release it with <see cref="Release(Picture*)"/>.
    /// </summary>
    /// <returns>The picture, or null for a null picture.</returns>
    public static Picture* Hold(Picture* picture)
    {
        if (picture == null)
            return null;

        // vlc_atomic_rc_inc: increment all of the atomic_uintptr_t.
        nuint* references = &picture->Refs.Refs;
        if (sizeof(nuint) == 8)
            Interlocked.Increment(ref *(long*)references);
        else
            Interlocked.Increment(ref *(int*)references);
        return picture;
    }

    /// <summary>
    /// picture_Release: drops a reference to <paramref name="picture"/>, and
    /// destroys it with the last one.
    /// </summary>
    public static void Release(Picture* picture)
    {
        if (picture == null)
            return;

        // vlc_atomic_rc_dec: decrement all of the atomic_uintptr_t, so a
        // borrow reaches the high half.
        nuint* references = &picture->Refs.Refs;
        bool last = sizeof(nuint) == 8
            ? Interlocked.Decrement(ref *(long*)references) == 0
            : Interlocked.Decrement(ref *(int*)references) == 0;
        if (last)
            Destroy(picture);
    }
}

public unsafe partial struct Filter
{
    /// <summary>
    /// filter_NewPicture: a picture for the filter's output, from the owner's
    /// buffer_new if it has one, otherwise a new picture of fmt_out.
    /// The filter returns it from its filter_video callback, or releases it.
    /// </summary>
    /// <returns>The picture, or null if none could be allocated.</returns>
    public static Picture* NewPicture(Filter* filter)
    {
        Picture* picture = null;
        FilterVideoCallbacks* video = filter->Owner.Video;
        if (video != null && video->BufferNew != null)
            picture = video->BufferNew(filter);
        // Owners that set no buffer_new (VLC's own fallback).
        if (picture == null)
            picture = Picture.NewFromFormat(&filter->FmtOut.Video);
        return picture;
    }
}

public unsafe partial struct Decoder
{
    /// <summary>
    /// decoder_UpdateAudioFormat: tells VLC that fmt_out is set or changed.
    /// Call it before <see cref="NewAudioBuffer"/>.
    /// </summary>
    /// <returns>0 on success.</returns>
    public static int UpdateAudioFormat(Decoder* decoder)
        => decoder->FmtIn->Cat == EsFormatCategory.AudioEs && decoder->Cbs->Audio.FormatUpdate != null
            ? decoder->Cbs->Audio.FormatUpdate(decoder)
            : -1;

    /// <summary>decoder_QueueAudio: gives VLC a decoded block, which it then owns.</summary>
    public static void QueueAudio(Decoder* decoder, Frame* block)
        => decoder->Cbs->Audio.Queue(decoder, block);
}

public unsafe partial struct EsOut
{
    /// <summary>es_out_Add: adds an elementary stream, whose format is copied.</summary>
    /// <returns>Its id, or null on failure.</returns>
    public static EsOutId* Add(EsOut* output, EsFormat* format)
        => output->Cbs->Add(output, null, format);

    /// <summary>es_out_Del: removes an elementary stream.</summary>
    public static void Del(EsOut* output, EsOutId* id)
        => output->Cbs->Del(output, id);

    /// <summary>es_out_Send: gives VLC a block of an elementary stream, which VLC then owns.</summary>
    /// <returns>0 on success.</returns>
    public static int Send(EsOut* output, EsOutId* id, Frame* block)
        => output->Cbs->Send(output, id, block);

#if !VLCLR_ZERO
    /// <summary>es_out_SetPCR: sets the clock of the default program.</summary>
    /// <returns>0 on success.</returns>
    public static int SetPcr(EsOut* output, long pcr)
    {
        var args = new VaList();
        args.Add(pcr);
        return output->Cbs->Control(output, null, (int)EsOutQuery.SetPcr, args.Pointer);
    }
#endif
}

public static unsafe partial class Var
{
    /// <summary>
    /// var_InheritString: the string value of <paramref name="name"/> for
    /// <paramref name="obj"/>, from the object, its parents or the options.
    /// Free it with <see cref="VlcMemory.Free"/>.
    /// </summary>
    /// <returns>The UTF-8 string, or null if it is unset or empty.</returns>
    public static byte* InheritString(ObjectHeader* obj, byte* name)
    {
        Value value;
        if (Inherit(obj, name, VlcVariables.VarString, &value) != 0)
            return null;
        if (value.String != null && *value.String == 0)
        {
            VlcMemory.Free(value.String);
            return null;
        }
        return value.String;
    }
}

/// <summary>Memory that VLC allocated and hands over to the caller.</summary>
public static unsafe partial class VlcMemory
{
    /// <summary>
    /// free with VLC's C runtime (libvlc_free), for strings and buffers VLC
    /// allocated, such as <see cref="Var.InheritString"/>'s. On Windows VLC's
    /// C runtime may not be the plugin's (msvcrt or the UCRT), and freeing
    /// with the wrong one corrupts the heap.
    /// </summary>
    public static void Free(void* pointer)
    {
        if (pointer == null)
            return;
#if VLCLR_ZERO_WINDOWS
        // libvlc.dll is in every VLC process; without it the memory is left.
        nint libvlc;
        fixed (char* name = "libvlc.dll")
            libvlc = GetModuleHandleW(name);
        var free = libvlc != 0
            ? (delegate* unmanaged[Cdecl]<void*, void>)GetProcAddress(libvlc, CString.FromLiteral("libvlc_free"u8))
            : null;
        if (free != null)
            free(pointer);
#elif VLCLR_ZERO
        // Linux and macOS: one C library for VLC and the plugin.
        System.Runtime.InteropServices.NativeMemory.Free(pointer);
#else
        VLCCore.Free((nint)pointer);
#endif
    }

#if VLCLR_ZERO_WINDOWS
    [System.Runtime.InteropServices.DllImport("kernel32")]
    private static extern nint GetModuleHandleW(char* name);

    [System.Runtime.InteropServices.DllImport("kernel32")]
    private static extern void* GetProcAddress(nint module, byte* name);
#endif
}

/// <summary>C strings from UTF-8 literals, without copying them.</summary>
public static unsafe class CString
{
    /// <summary>
    /// A <c>const char*</c> for a <c>"..."u8</c> literal. The compiler puts a
    /// NUL after the literal's last byte (outside the span) in the program's
    /// read-only data, so the pointer stays valid for as long as the program
    /// is loaded. Only for u8 literals: other spans have no NUL after them.
    /// </summary>
    public static byte* FromLiteral(ReadOnlySpan<byte> literal)
    {
        fixed (byte* p = literal)
            return p;
    }
}
