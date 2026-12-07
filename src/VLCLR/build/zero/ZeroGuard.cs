// What VLCVideoFilterBase and VLCAudioFilterBase do with an exception, for
// zero-mode plugins. A zero plugin's callback runs inside Zero C#'s
// Catch.Run: a throw in it (an index out of range, a failed cast, an arena
// out of memory) is logged and handled as the Native AOT base classes handle
// it, instead of ending VLC.
//
// Catch.Run isn't try/catch: a throw jumps straight back to it, so nothing
// between the throw and here runs, no catch, no finally, no using. What a
// callback allocated before it threw stays allocated: release the input
// picture and free buffers after the last call that can throw. A null
// dereference, and an integer division by zero on x64, still crash.

using System.Runtime.CompilerServices;
using VLCLR.Native.Interop;

namespace VLCLR.Module;

/// <summary>
/// Runs a zero plugin's callbacks inside Catch.Run. Each method takes the
/// plugin's own function and the module name to log under, for instance
/// <c>ZeroGuard.FilterVideo(filter, input, &amp;Blur, "zero_gaussianblur"u8)</c>
/// from the [UnmanagedCallersOnly] callback VLC calls. About 13 ns a call.
/// </summary>
public static unsafe class ZeroGuard
{
    private struct OpenCall
    {
        public delegate*<Filter*, int> Body;
        public Filter* Filter;
        public int Result;
    }

    private struct VideoCall
    {
        public delegate*<Filter*, Picture*, Picture*> Body;
        public Filter* Filter;
        public Picture* Input;
        public Picture* Output;
    }

    private struct AudioCall
    {
        public delegate*<Filter*, Frame*, Frame*> Body;
        public Filter* Filter;
        public Frame* Input;
        public Frame* Output;
    }

    private struct FilterCall
    {
        public delegate*<Filter*, void> Body;
        public Filter* Filter;
    }

    /// <summary>
    /// The filter's Open: a throw is logged and refuses the filter (-1).
    /// </summary>
    public static int Open(Filter* filter, delegate*<Filter*, int> open, ReadOnlySpan<byte> module)
    {
        var call = new OpenCall { Body = open, Filter = filter, Result = -1 };
        Exception? error = Catch.Run(ref call, static (ref OpenCall c) => c.Result = c.Body(c.Filter));
        if (error == null)
            return call.Result;
        new VlcLog(&filter->Obj, module).Err($"Exception in filter Open: {error.Message}");
        return -1;
    }

    /// <summary>
    /// filter_video: a throw is logged and the input picture goes on
    /// unchanged, as VLCVideoFilterBase does. <paramref name="body"/> owns
    /// the input until it returns, so it releases it after its last call
    /// that can throw.
    /// </summary>
    public static Picture* FilterVideo(Filter* filter, Picture* input,
        delegate*<Filter*, Picture*, Picture*> body, ReadOnlySpan<byte> module)
    {
        var call = new VideoCall { Body = body, Filter = filter, Input = input };
        Exception? error = Catch.Run(ref call, static (ref VideoCall c) => c.Output = c.Body(c.Filter, c.Input));
        if (error == null)
            return call.Output;
        new VlcLog(&filter->Obj, module).Err($"Exception in FilterVideo: {error.Message}");
        return input;
    }

    /// <summary>
    /// filter_audio: a throw is logged and the block goes on unchanged, as
    /// VLCAudioFilterBase does.
    /// </summary>
    public static Frame* FilterAudio(Filter* filter, Frame* input,
        delegate*<Filter*, Frame*, Frame*> body, ReadOnlySpan<byte> module)
    {
        var call = new AudioCall { Body = body, Filter = filter, Input = input };
        Exception? error = Catch.Run(ref call, static (ref AudioCall c) => c.Output = c.Body(c.Filter, c.Input));
        if (error == null)
            return call.Output;
        new VlcLog(&filter->Obj, module).Err($"Exception in FilterAudio: {error.Message}");
        return input;
    }

    /// <summary>close: a throw is logged; whatever it hadn't freed yet stays.</summary>
    public static void Close(Filter* filter, delegate*<Filter*, void> close, ReadOnlySpan<byte> module)
        => Run(filter, close, module, "Exception in filter Close: ");

    /// <summary>flush: a throw is logged.</summary>
    public static void Flush(Filter* filter, delegate*<Filter*, void> flush, ReadOnlySpan<byte> module)
        => Run(filter, flush, module, "Exception in filter Flush: ");

    private static void Run(Filter* filter, delegate*<Filter*, void> body, ReadOnlySpan<byte> module, string what)
    {
        var call = new FilterCall { Body = body, Filter = filter };
        Exception? error = Catch.Run(ref call, static (ref FilterCall c) => c.Body(c.Filter));
        if (error != null)
            new VlcLog(&filter->Obj, module).Err($"{what}{error.Message}");
    }
}
