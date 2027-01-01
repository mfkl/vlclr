using VLCLR.Native;
using VLCLR.Plugin;
using Xunit;

namespace VLCLR.Tests;

public unsafe class VLCFrameTests
{
    private const int Pitch = 8, VisiblePitch = 5, Lines = 4, VisibleLines = 3;

    [Fact]
    public void GetVisibleLine_ReachesEveryVisibleByteAndNoPadding()
    {
        byte* pixels = stackalloc byte[Pitch * Lines];
        new Span<byte>(pixels, Pitch * Lines).Clear();
        VLCPicture picture = CreatePicture(pixels);
        var frame = new VLCFrame((nint)(&picture), default);

        for (int line = 0; line < frame.GetPlane(0).VisibleLines; line++)
            frame.GetVisibleLine(0, line).Fill((byte)(line + 1));

        for (int line = 0; line < Lines; line++)
            for (int x = 0; x < Pitch; x++)
                Assert.Equal(line < VisibleLines && x < VisiblePitch ? line + 1 : 0, pixels[line * Pitch + x]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(VisibleLines)]
    public void GetVisibleLine_OutsideThePicture_Throws(int line)
    {
        byte* pixels = stackalloc byte[Pitch * Lines];
        VLCPicture picture = CreatePicture(pixels);
        nint pointer = (nint)(&picture);

        Assert.Throws<ArgumentOutOfRangeException>(() => { new VLCFrame(pointer, default).GetVisibleLine(0, line); });
    }

    private static VLCPicture CreatePicture(byte* pixels)
    {
        VLCPicture picture = default;
        picture.PlaneCount = 1;
        picture.Plane0 = new VLCPlane
        {
            Pixels = (nint)pixels, Pitch = Pitch, VisiblePitch = VisiblePitch,
            Lines = Lines, VisibleLines = VisibleLines, PixelPitch = 1,
        };
        return picture;
    }
}
