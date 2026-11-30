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
