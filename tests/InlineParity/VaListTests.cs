using InlineParity.Native;
using VLCLR.Native;

namespace InlineParity;

/// <summary>A C function reads back, with va_arg, what VaList was given.</summary>
public unsafe class VaListTests
{
    [SkippableTheory]
    [InlineData("i")]
    [InlineData("d")]
    [InlineData("iqpd")]
    [InlineData("ddddddddddd")]      // more than the 8 vector registers
    [InlineData("qiqiqiqiqiq")]      // more than the 6 or 8 integer registers
    [InlineData("idqpdiqdpdqididp")] // VaList.Capacity
    public void C_reads_what_was_added(string types)
    {
        ParityLibrary.Require();

        Random random = Cases.NewRandom(types.Length);
        var args = new VaList();
        var expected = new long[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            long value = Cases.Full(random);
            switch (types[i])
            {
                case 'i':
                    expected[i] = (int)value;
                    args.Add((int)value);
                    break;
                case 'd':
                    double number = random.NextDouble() * 1e6 - 5e5;
                    expected[i] = BitConverter.DoubleToInt64Bits(number);
                    args.Add(number);
                    break;
                case 'p':
                    expected[i] = value;
                    args.Add((void*)value);
                    break;
                default:
                    expected[i] = value;
                    args.Add(value);
                    break;
            }
        }

        // Twice: Pointer starts over from the first argument.
        for (int call = 0; call < 2; call++)
        {
            var actual = new long[types.Length];
            fixed (long* values = actual)
                ParityNative.parity_read_va_list(types, values, args.Pointer);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void Add_past_the_capacity_throws()
        => Assert.Throws<InvalidOperationException>(() =>
        {
            var args = new VaList();
            for (int i = 0; i <= VaList.Capacity; i++)
                args.Add(i);
        });
}
