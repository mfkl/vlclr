// Edit and save while VLC plays: vlclr-live rebuilds this file, and VLC
// swaps the new code in on the next picture. See ../README.md.

static class Effect
{
    public static void Run(Frame frame, Arena arena)
    {
        frame.Tint(Color.Orange);
    }

    // Each block of the picture becomes its average. The sums live in the
    // arena: the host's memory, handed back after every picture.
    static void Mosaic(Frame frame, Arena arena, int size)
    {
        for (int p = 0; p < 3; p++)
        {
            Plane plane = frame.Plane(p);
            int bw = Math.Max(1, size * plane.Width / frame.Width);
            int bh = Math.Max(1, size * plane.Height / frame.Height);
            int cols = (plane.Width + bw - 1) / bw;
            int rows = (plane.Height + bh - 1) / bh;
            Span<int> sums = arena.AllocSpan<int>(cols * rows);
            Span<int> counts = arena.AllocSpan<int>(cols * rows);
            for (int y = 0; y < plane.Height; y++)
            {
                Span<byte> row = plane.Row(y);
                int block = y / bh * cols;
                for (int x = 0; x < row.Length; x++)
                {
                    sums[block + x / bw] += row[x];
                    counts[block + x / bw]++;
                }
            }
            for (int y = 0; y < plane.Height; y++)
            {
                Span<byte> row = plane.Row(y);
                int block = y / bh * cols;
                for (int x = 0; x < row.Length; x++)
                    row[x] = (byte)(sums[block + x / bw] / counts[block + x / bw]);
            }
        }
        frame.Label("MOSAIC", size);
    }
}
