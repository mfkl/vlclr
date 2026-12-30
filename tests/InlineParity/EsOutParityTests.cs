using System.Runtime.InteropServices;
using InlineParity.Native;
using VLCLR.Native.Interop;

namespace InlineParity;

/// <summary>One call that the C library's fake output received (parity_es_out_call).</summary>
[StructLayout(LayoutKind.Sequential)]
public record struct EsOutCall
{
    public int Call;
    public int Query;
    public nint Out, In, Id, Data;
    public long Pcr;
}

/// <summary>EsOut.Add, Send, Del and SetPcr against the inlines of vlc_es_out.h.</summary>
public unsafe class EsOutParityTests
{
    private const nint Id = 0x1234, Data = 0x5678;

    private static (T Result, EsOutCall Call) Record<T>(Func<T> call)
    {
        *ParityNative.parity_es_out_call_ptr() = default;
        T result = call();
        return (result, *ParityNative.parity_es_out_call_ptr());
    }

    private static void Check<T>(int expectedCall, Func<nint, T> native, Func<nint, T> managed)
    {
        ParityLibrary.Require();
        nint output = ParityNative.parity_fake_es_out();
        var c = Record(() => native(output));
        Assert.Equal(expectedCall, c.Call.Call);
        Assert.Equal(output, c.Call.Out);
        Assert.Equal(c, Record(() => managed(output)));
    }

    [SkippableFact]
    public void Add_matches() => Check(1,
        o => ParityNative.parity_es_out_Add(o, Data),
        o => (nint)EsOut.Add((EsOut*)o, (EsFormat*)Data));

    [SkippableFact]
    public void Send_matches() => Check(2,
        o => ParityNative.parity_es_out_Send(o, Id, Data),
        o => EsOut.Send((EsOut*)o, (EsOutId*)Id, (Frame*)Data));

    [SkippableFact]
    public void Del_matches() => Check(3,
        o => { ParityNative.parity_es_out_Del(o, Id); return 0; },
        o => { EsOut.Del((EsOut*)o, (EsOutId*)Id); return 0; });

    [SkippableTheory]
    [InlineData(1)]
    [InlineData(90_000_000_001)]
    [InlineData(long.MinValue)]
    public void SetPcr_matches(long pcr) => Check(4,
        o => ParityNative.parity_es_out_SetPCR(o, pcr),
        o => EsOut.SetPcr((EsOut*)o, pcr));
}
