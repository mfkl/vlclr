// Named colours, and their Y, U and V (BT.601, as VLC's 8-bit video).

namespace VLCLR.Live;

public readonly struct Color(byte r, byte g, byte b, string name)
{
    public byte R { get; } = r;
    public byte G { get; } = g;
    public byte B { get; } = b;
    public string Name { get; } = name;

    public static Color Red => new(230, 20, 20, "red");
    public static Color Orange => new(255, 140, 0, "orange");
    public static Color Gold => new(255, 200, 0, "gold");
    public static Color Lime => new(150, 255, 0, "lime");
    public static Color Green => new(0, 170, 0, "green");
    public static Color Teal => new(0, 128, 128, "teal");
    public static Color Cyan => new(0, 220, 255, "cyan");
    public static Color Blue => new(0, 80, 255, "blue");
    public static Color Purple => new(140, 0, 200, "purple");
    public static Color Magenta => new(255, 0, 255, "magenta");
    public static Color Pink => new(255, 80, 160, "pink");

    public static byte ToLuma(Color c) => (byte)(((66 * c.R + 129 * c.G + 25 * c.B + 128) >> 8) + 16);

    public static void ToChroma(Color c, out byte u, out byte v)
    {
        u = (byte)(((-38 * c.R - 74 * c.G + 112 * c.B + 128) >> 8) + 128);
        v = (byte)(((112 * c.R - 94 * c.G - 18 * c.B + 128) >> 8) + 128);
    }
}
