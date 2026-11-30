// The gain plugin's per-block work: VLCLR.Filters' Gain.Amplify uses
// Vector<T>, which zerocore doesn't have.

using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ZeroGain;

public static unsafe class GainKernel
{
    // VLC's FilterFL32: one float multiplication per sample, so 8 at a time
    // gives the same bits. zerocore has no Vector<T>, no Vector128 operators
    // and, on x64, no SSE class: only AVX, which zero mode uses when the build
    // names it (ZeroInstructionSet x86-64-v3) since nothing is detected at run
    // time. Without it the loop is scalar.
    public static void Amplify(float* samples, int count, float gain)
    {
        int i = 0;
        if (Avx.IsSupported)
        {
            var factor = Vector256.Create(gain);
            for (; i <= count - 8; i += 8)
                Avx.Store(samples + i, Avx.Multiply(Avx.LoadVector256(samples + i), factor));
        }
        for (; i < count; i++)
            samples[i] *= gain;
    }
}
