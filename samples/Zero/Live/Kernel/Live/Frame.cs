// The picture a kernel edits: three 8-bit planes (Y, then U and V at the
// chroma's resolution), changed in place, a label for the HUD, and memory
// that stays across pictures and saves (Keep).

namespace VLCLR.Live;

public readonly unsafe struct Frame
{
    private readonly LiveFrame* _frame;
    private readonly Arena _arena;

    internal Frame(LiveFrame* frame, Arena arena)
    {
        _frame = frame;
        _arena = arena;
    }

    public Plane Y => new(_frame->Y);
    public Plane U => new(_frame->U);
    public Plane V => new(_frame->V);

    // 0 is Y, 1 is U, 2 is V.
    public Plane Plane(int index) => index == 0 ? Y : index == 1 ? U : V;

    public int Width => _frame->Y.Width;
    public int Height => _frame->Y.Height;

    // Pictures since VLC opened the filter.
    public long Number => _frame->Number;

    // Memory that stays from picture to picture, and from one save to the
    // next: the host keeps it until VLC closes the filter. A kernel asking for
    // the same name and count gets the same memory back, with what was left
    // in it. New memory is zeroed (isNew). If the host's room is used up, it
    // is arena memory for this picture only, and the HUD says KEPT FULL.
    public Span<T> Keep<T>(string name, int count) where T : unmanaged => Keep<T>(name, count, out _);

    public Span<T> Keep<T>(string name, int count, out bool isNew) where T : unmanaged
    {
        LiveKept* kept = (LiveKept*)_frame->Kept;
        byte* data = _frame->Kept + LiveKept.DataOffset;
        long size = (long)count * sizeof(T);
        ulong key = Hash(name);
        int slot = 0;
        while (slot < kept->Count && kept->Keys[slot] != key)
            slot++;
        if (slot < kept->Count && kept->Sizes[slot] == size)
        {
            isNew = false;
            return new Span<T>(data + kept->Offsets[slot], count);
        }

        // New, or another size: a new block. The old one's room isn't reused.
        isNew = true;
        long offset = (kept->Used + 63) & ~63L;
        if (count < 0 || slot == LiveKept.MaxBlocks || offset + size > _frame->KeptSize - LiveKept.DataOffset)
        {
            kept->Full = 1;
            return _arena.AllocSpan<T>(count);
        }
        if (slot == kept->Count)
        {
            kept->Keys[slot] = key;
            kept->Count++;
        }
        kept->Offsets[slot] = offset;
        kept->Sizes[slot] = size;
        kept->Used = offset + size;
        var block = new Span<T>(data + offset, count);
        block.Clear();
        return block;
    }

    // FNV-1a.
    private static ulong Hash(string name)
    {
        ulong hash = 14695981039346656037;
        foreach (char c in name)
        {
            hash ^= c;
            hash *= 1099511628211;
        }
        return hash;
    }

    // Adds to what the HUD shows this kernel doing: "tint teal + mosaic 16".
    public void Label(string text)
    {
        if (_frame->LabelLength > 0)
            Append(" + ");
        Append(text);
    }

    public void Label(string text, string detail)
    {
        Label(text);
        Append(" ");
        Append(detail);
    }

    public void Label(string text, int value)
    {
        Label(text);
        Append(" ");
        Span<byte> digits = stackalloc byte[11];
        int n = 0;
        uint v = (uint)Math.Abs(value);
        do { digits[n++] = (byte)('0' + v % 10); v /= 10; } while (v > 0);
        if (value < 0)
            AppendByte((byte)'-');
        while (n > 0)
            AppendByte(digits[--n]);
    }

    private void Append(string text)
    {
        foreach (char c in text)
            AppendByte(c < 128 ? (byte)c : (byte)'?');
    }

    private void AppendByte(byte c)
    {
        if (_frame->LabelLength < LiveFrame.LabelSize)
            _frame->Label[_frame->LabelLength++] = c;
    }

    // ---- Effects ----

    // Pulls the colours three quarters of the way to the color's; the
    // brightness stays.
    public void Tint(Color color)
    {
        Color.ToChroma(color, out byte u, out byte v);
        TintPlane(U, u);
        TintPlane(V, v);
        Label("tint", color.Name);
    }

    private static void TintPlane(Plane plane, byte target)
    {
        for (int y = 0; y < plane.Height; y++)
        {
            Span<byte> row = plane.Row(y);
            for (int x = 0; x < row.Length; x++)
                row[x] = (byte)(row[x] + (target - row[x]) * 3 / 4);
        }
    }

    public void Gray()
    {
        Fill(U, 128);
        Fill(V, 128);
        Label("gray");
    }

    public void Invert()
    {
        for (int p = 0; p < 3; p++)
        {
            Plane plane = Plane(p);
            for (int y = 0; y < plane.Height; y++)
            {
                Span<byte> row = plane.Row(y);
                for (int x = 0; x < row.Length; x++)
                    row[x] = (byte)(255 - row[x]);
            }
        }
        Label("invert");
    }

    // Brightness as a thermal camera's colours, from a 256-entry table in
    // the arena.
    public void Thermal(Arena arena)
    {
        Span<byte> lutY = arena.AllocSpan<byte>(256);
        Span<byte> lutU = arena.AllocSpan<byte>(256);
        Span<byte> lutV = arena.AllocSpan<byte>(256);
        ReadOnlySpan<int> stops = [0, 0, 0, 0, 60, 40, 0, 140, 120, 220, 20, 40, 170, 255, 140, 0, 215, 255, 230, 0, 255, 255, 255, 255];
        for (int i = 0; i < 256; i++)
        {
            int s = 0;
            while (stops[(s + 1) * 4] < i)
                s++;
            int from = stops[s * 4], to = stops[(s + 1) * 4];
            int t = (i - from) * 256 / Math.Max(1, to - from);
            var c = new Color(
                (byte)(stops[s * 4 + 1] + (stops[s * 4 + 5] - stops[s * 4 + 1]) * t / 256),
                (byte)(stops[s * 4 + 2] + (stops[s * 4 + 6] - stops[s * 4 + 2]) * t / 256),
                (byte)(stops[s * 4 + 3] + (stops[s * 4 + 7] - stops[s * 4 + 3]) * t / 256), "");
            lutY[i] = Color.ToLuma(c);
            Color.ToChroma(c, out lutU[i], out lutV[i]);
        }
        // Chroma first: it reads the brightness before it changes.
        Plane luma = Y, u = U, v = V;
        for (int y = 0; y < u.Height; y++)
        {
            Span<byte> source = luma.Row(y * luma.Height / u.Height);
            Span<byte> rowU = u.Row(y), rowV = v.Row(y);
            int step = luma.Width / u.Width;
            for (int x = 0; x < rowU.Length; x++)
            {
                byte b = source[x * step];
                rowU[x] = lutU[b];
                rowV[x] = lutV[b];
            }
        }
        for (int y = 0; y < luma.Height; y++)
        {
            Span<byte> row = luma.Row(y);
            for (int x = 0; x < row.Length; x++)
                row[x] = lutY[row[x]];
        }
        Label("thermal");
    }

    // White outlines on black: a Sobel filter over a copy of the brightness
    // in the arena.
    public void Edges(Arena arena)
    {
        Span<byte> copy = CopyLuma(arena);
        Plane luma = Y;
        int w = luma.Width;
        for (int y = 0; y < luma.Height; y++)
        {
            Span<byte> row = luma.Row(y);
            for (int x = 0; x < w; x++)
                row[x] = (byte)Math.Min(255, Sobel(copy, w, luma.Height, x, y) * 2);
        }
        Fill(U, 128);
        Fill(V, 128);
        Label("edges");
    }

    // Four shades, black outlines and stronger colours.
    public void Comic(Arena arena)
    {
        Span<byte> copy = CopyLuma(arena);
        Plane luma = Y;
        int w = luma.Width;
        for (int y = 0; y < luma.Height; y++)
        {
            Span<byte> row = luma.Row(y);
            for (int x = 0; x < w; x++)
                row[x] = Sobel(copy, w, luma.Height, x, y) > 70 ? (byte)16 : (byte)(copy[y * w + x] / 64 * 72 + 24);
        }
        Saturate(U);
        Saturate(V);
        Label("comic");
    }

    private static void Saturate(Plane plane)
    {
        for (int y = 0; y < plane.Height; y++)
        {
            Span<byte> row = plane.Row(y);
            for (int x = 0; x < row.Length; x++)
                row[x] = (byte)Math.Clamp(128 + (row[x] - 128) * 2, 0, 255);
        }
    }

    private Span<byte> CopyLuma(Arena arena)
    {
        Plane luma = Y;
        Span<byte> copy = arena.AllocSpan<byte>(luma.Width * luma.Height);
        for (int y = 0; y < luma.Height; y++)
            luma.Row(y).CopyTo(copy.Slice(y * luma.Width, luma.Width));
        return copy;
    }

    // The gradient's size at (x, y), 0 on the picture's edge.
    private static int Sobel(Span<byte> p, int w, int h, int x, int y)
    {
        if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
            return 0;
        int i = y * w + x;
        int gx = p[i - w + 1] + 2 * p[i + 1] + p[i + w + 1] - p[i - w - 1] - 2 * p[i - 1] - p[i + w - 1];
        int gy = p[i + w - 1] + 2 * p[i + w] + p[i + w + 1] - p[i - w - 1] - 2 * p[i - w] - p[i - w + 1];
        return (Math.Abs(gx) + Math.Abs(gy)) / 4;
    }

    private static void Fill(Plane plane, byte value)
    {
        for (int y = 0; y < plane.Height; y++)
            plane.Row(y).Fill(value);
    }
}

public readonly unsafe struct Plane
{
    private readonly LivePlane _plane;

    internal Plane(LivePlane plane) => _plane = plane;

    public int Width => _plane.Width;
    public int Height => _plane.Height;

    // Line y's pixels. A line past the plane throws, which the HUD shows
    // (LiveEntry runs the effect inside Catch.Run).
    public Span<byte> Row(int y)
    {
        if ((uint)y >= (uint)_plane.Height)
            throw new IndexOutOfRangeException("Plane.Row: no such line");
        return new Span<byte>(_plane.Pixels + (nint)y * _plane.Pitch, _plane.Width);
    }
}
