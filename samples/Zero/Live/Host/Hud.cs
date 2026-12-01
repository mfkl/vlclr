// Drawing the HUD into the picture: boxes, 5x7 text scaled up, and bars.
// Coordinates are the brightness plane's; the colour planes get the same
// places at their own resolution.

using VLCLR.Live;

namespace ZeroLive;

// A colour as 8-bit Y, U and V.
internal readonly struct Yuv(byte y, byte u, byte v)
{
    public readonly byte Y = y, U = u, V = v;

    public static Yuv White => new(235, 128, 128);
    public static Yuv Green => new(101, 79, 66);
    public static Yuv Red => new(87, 97, 220);
    public static Yuv Yellow => new(193, 27, 159);
}

internal unsafe struct Canvas
{
    private LivePlane _y, _u, _v;
    public int Scale;

    public Canvas(LivePlane y, LivePlane u, LivePlane v)
    {
        _y = y;
        _u = u;
        _v = v;
        Scale = Math.Max(1, y.Height / 360);
    }

    public int Width => _y.Width;
    public int Height => _y.Height;
    public int CharWidth => (HudFont.Width + 1) * Scale;
    public int LineHeight => (HudFont.Height + 3) * Scale;

    public void Fill(int x, int y, int w, int h, Yuv color)
    {
        FillPlane(_y, x, y, w, h, color.Y);
        FillPlane(_u, x, y, w, h, color.U);
        FillPlane(_v, x, y, w, h, color.V);
    }

    // Dims what's under the box, so the text reads on any picture.
    public void Darken(int x, int y, int w, int h)
    {
        Clip(_y, x, y, w, h, out int x0, out int y0, out int x1, out int y1);
        for (int row = y0; row < y1; row++)
        {
            byte* p = _y.Pixels + (nint)row * _y.Pitch;
            for (int col = x0; col < x1; col++)
                p[col] = (byte)(p[col] * 3 / 8);
        }
        DarkenChroma(_u, x, y, w, h);
        DarkenChroma(_v, x, y, w, h);
    }

    private void DarkenChroma(LivePlane plane, int x, int y, int w, int h)
    {
        Clip(plane, x, y, w, h, out int x0, out int y0, out int x1, out int y1);
        for (int row = y0; row < y1; row++)
        {
            byte* p = plane.Pixels + (nint)row * plane.Pitch;
            for (int col = x0; col < x1; col++)
                p[col] = (byte)(128 + (p[col] - 128) / 3);
        }
    }

    // A frame of the given thickness around the whole picture.
    public void Border(int thickness, Yuv color)
    {
        Fill(0, 0, Width, thickness, color);
        Fill(0, Height - thickness, Width, thickness, color);
        Fill(0, 0, thickness, Height, color);
        Fill(Width - thickness, 0, thickness, Height, color);
    }

    public void Text(int x, int y, ref TextLine line, Yuv color)
    {
        ReadOnlySpan<byte> font = HudFont.Rows;
        for (int i = 0; i < line.Length; i++)
        {
            int c = line.Chars[i];
            if (c >= 'a' && c <= 'z')
                c -= 32;
            if (c < HudFont.First || c > HudFont.Last)
                c = '?';
            int glyph = (c - HudFont.First) * HudFont.Height;
            for (int row = 0; row < HudFont.Height; row++)
            {
                byte bits = font[glyph + row];
                for (int col = 0; col < HudFont.Width; col++)
                {
                    if ((bits & (1 << (HudFont.Width - 1 - col))) != 0)
                        Fill(x + col * Scale, y + row * Scale, Scale, Scale, color);
                }
            }
            x += CharWidth;
        }
    }

    // One bar per value, scaled to the largest: steady values give a flat top.
    public void Bars(int x, int y, int h, long* values, int count, Yuv color)
    {
        long max = 1;
        for (int i = 0; i < count; i++)
            max = Math.Max(max, values[i]);
        for (int i = 0; i < count; i++)
        {
            int bar = (int)(values[i] * h / max);
            Fill(x + i * 2 * Scale, y + h - bar, Scale + Scale / 2, bar, color);
        }
    }

    private void FillPlane(LivePlane plane, int x, int y, int w, int h, byte value)
    {
        Clip(plane, x, y, w, h, out int x0, out int y0, out int x1, out int y1);
        for (int row = y0; row < y1; row++)
            new Span<byte>(plane.Pixels + (nint)row * plane.Pitch + x0, x1 - x0).Fill(value);
    }

    // The box in the plane's own resolution, cut to the plane.
    private void Clip(LivePlane plane, int x, int y, int w, int h, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = Math.Clamp(x * plane.Width / _y.Width, 0, plane.Width);
        y0 = Math.Clamp(y * plane.Height / _y.Height, 0, plane.Height);
        x1 = Math.Clamp(((x + w) * plane.Width + _y.Width - 1) / _y.Width, 0, plane.Width);
        y1 = Math.Clamp(((y + h) * plane.Height + _y.Height - 1) / _y.Height, 0, plane.Height);
    }
}

// One line of HUD text, built without allocating.
internal unsafe struct TextLine
{
    public const int Capacity = 72;
    public fixed byte Chars[Capacity];
    public int Length;

    public void Clear() => Length = 0;

    public void Append(string text)
    {
        foreach (char c in text)
            Append((byte)(c < 128 ? c : '?'));
    }

    public void Append(byte* text, int length)
    {
        for (int i = 0; i < length; i++)
            Append(text[i]);
    }

    public void Append(byte c)
    {
        if (Length < Capacity)
            Chars[Length++] = c;
    }

    public void Append(long value)
    {
        if (value < 0)
        {
            Append((byte)'-');
            value = -value;
        }
        byte* digits = stackalloc byte[20];
        int n = 0;
        do { digits[n++] = (byte)('0' + value % 10); value /= 10; } while (value > 0);
        while (n > 0)
            Append(digits[--n]);
    }

    // value / 10^decimals, with that many decimals.
    public void AppendFixed(long value, int decimals)
    {
        long unit = 1;
        for (int i = 0; i < decimals; i++)
            unit *= 10;
        Append(value / unit);
        Append((byte)'.');
        long rest = value % unit;
        for (long digit = unit / 10; digit > 0; digit /= 10)
            Append((byte)('0' + rest / digit % 10));
    }

    // 512 B, 38.4 KB, 182.3 MB.
    public void AppendBytes(long bytes)
    {
        if (bytes < 1024)
        {
            Append(bytes);
            Append(" B");
        }
        else if (bytes < 1024 * 1024)
        {
            AppendFixed(bytes * 10 / 1024, 1);
            Append(" KB");
        }
        else
        {
            AppendFixed(bytes * 10 / (1024 * 1024), 1);
            Append(" MB");
        }
    }

    // A UTC time from Os.Now as local 14:02:11.204.
    public void AppendClock(long utc)
    {
        Os.LocalClock(utc, out int h, out int m, out int s, out int ms);
        Append2(h);
        Append((byte)':');
        Append2(m);
        Append((byte)':');
        Append2(s);
        Append((byte)'.');
        Append((byte)('0' + ms / 100));
        Append2(ms % 100);
    }

    private void Append2(int value)
    {
        Append((byte)('0' + value / 10));
        Append((byte)('0' + value % 10));
    }
}
