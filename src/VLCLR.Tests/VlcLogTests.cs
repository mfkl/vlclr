using System.Text;
using VLCLR.Native.Interop;
using Xunit;

namespace VLCLR.Tests;

public class VlcLogTests
{
    private static string Text(ref VlcLogText text) => Encoding.UTF8.GetString(text.Written);

    [Fact]
    public void Literal_IsUtf8WithPercentDoubled()
    {
        VlcLogText text = $"100% done, déjà vu 🎬";
        Assert.Equal("100%% done, déjà vu 🎬", Text(ref text));
    }

    [Fact]
    public void Integers_AreWrittenInFull()
    {
        int dim = 37;
        long min = long.MinValue;
        ulong max = ulong.MaxValue;
        VlcLogText text = $"{dim} {-dim} {min} {max} {0u}";
        Assert.Equal("37 -37 -9223372036854775808 18446744073709551615 0", Text(ref text));
    }

    [Theory]
    [InlineData(2.0, "0.00", "2.00")]
    [InlineData(0.5, "F2", "0.50")]
    [InlineData(1.005, "F1", "1.0")]
    [InlineData(-3.25, "0.0", "-3.3")]
    [InlineData(-0.001, "0.00", "0.00")]
    [InlineData(12.0, null, "12")]
    [InlineData(0.125, null, "0.125")]
    [InlineData(double.NaN, null, "NaN")]
    [InlineData(double.NegativeInfinity, "F2", "-Infinity")]
    public void Doubles_KeepTheFormatsDecimals(double value, string? format, string expected)
    {
        var text = new VlcLogText(0, 1);
        text.AppendFormatted(value, format);
        Assert.Equal(expected, Text(ref text));
    }

    [Fact]
    public void Holes_TakeFormatsBooleansCharactersAndUtf8()
    {
        float gain = 0.5f;
        ReadOnlySpan<byte> fourcc = "I420"u8;
        VlcLogText text = $"gain {gain:0.00}x, {true}, {'%'}, chroma {fourcc}";
        Assert.Equal("gain 0.50x, True, %%, chroma I420", Text(ref text));
    }

    [Fact]
    public void LongMessage_IsCutWithoutALonePercent()
    {
        var text = new VlcLogText(0, 0);
        text.AppendFormatted(new string('a', VlcLogText.Capacity - 1));
        text.AppendLiteral("%");
        text.AppendLiteral("b");
        string written = Text(ref text);
        Assert.Equal(new string('a', VlcLogText.Capacity - 1), written);
    }

    [Fact]
    public void LongMessage_StopsAtThePartThatDoesNotFit()
    {
        var text = new VlcLogText(0, 0);
        text.AppendFormatted(new string('a', VlcLogText.Capacity - 2));
        text.AppendLiteral("é€"); // 2 bytes fit, then 3 don't
        text.AppendLiteral("z");   // nothing after the cut
        Assert.Equal(new string('a', VlcLogText.Capacity - 2) + "é", Text(ref text));
        Assert.Equal(VlcLogText.Capacity, text.Written.Length);
    }

    [Fact]
    public void Terminated_EndsWithNul()
    {
        VlcLogText text = $"ok";
        Assert.Equal("ok\0", Encoding.UTF8.GetString(text.Terminated()));
    }
}
