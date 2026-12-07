// VLC's msg_Info, msg_Err, msg_Warn and msg_Dbg: macros over the variadic
// vlc_object_Log, which the generated interop skips. No managed allocation,
// so it also compiles in zero mode (see samples/Zero), where VLCLogger, which
// builds strings, isn't available.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VLCLR.Native.Interop;

/// <summary>
/// Writes to VLC's log as an object, under a module's name, as msg_Err and
/// the others do in a C plugin. A struct of two pointers: make one where it
/// is needed, for instance <c>new VlcLog(&amp;filter->Obj, "zero_gain"u8)</c>.
/// </summary>
/// <remarks>
/// A message is a <c>"..."u8</c> literal or an interpolated string,
/// <c>log.Dbg($"window of {dim} pixels")</c>, which is written into a buffer
/// on the stack (<see cref="VlcLogText"/>) and never allocates: safe to call
/// for every picture, in zero mode too.
/// </remarks>
public readonly unsafe struct VlcLog
{
    private readonly ObjectHeader* _obj;
    private readonly byte* _module;

    /// <param name="obj">The VLC object the messages come from, such as <c>&amp;filter->Obj</c>.</param>
    /// <param name="module">The module's name, as a <c>"..."u8</c> literal (msg_* pass the plugin's MODULE_STRING).</param>
    public VlcLog(ObjectHeader* obj, ReadOnlySpan<byte> module)
    {
        _obj = obj;
        _module = CString.FromLiteral(module);
    }

    /// <summary>msg_Info</summary>
    public void Info(ReadOnlySpan<byte> message) => Write(LogType.Info, message);

    /// <summary>msg_Info</summary>
    public void Info(ref VlcLogText message) => Write(LogType.Info, ref message);

    /// <summary>msg_Err</summary>
    public void Err(ReadOnlySpan<byte> message) => Write(LogType.Err, message);

    /// <summary>msg_Err</summary>
    public void Err(ref VlcLogText message) => Write(LogType.Err, ref message);

    /// <summary>msg_Warn</summary>
    public void Warn(ReadOnlySpan<byte> message) => Write(LogType.Warn, message);

    /// <summary>msg_Warn</summary>
    public void Warn(ref VlcLogText message) => Write(LogType.Warn, ref message);

    /// <summary>msg_Dbg</summary>
    public void Dbg(ReadOnlySpan<byte> message) => Write(LogType.Dbg, message);

    /// <summary>msg_Dbg</summary>
    public void Dbg(ref VlcLogText message) => Write(LogType.Dbg, ref message);

    private void Write(LogType type, ReadOnlySpan<byte> message)
    {
        var text = new VlcLogText(message.Length, 0);
        text.AppendFormatted(message);
        Write(type, ref text);
    }

    private void Write(LogType type, ref VlcLogText message)
    {
        if (_obj == null)
            return;
        // No variable arguments, which every ABI passes the same way: the
        // message is the format, with '%' doubled (VlcLogText does that).
        fixed (byte* format = message.Terminated())
            VlcLogImport.ObjectLog(_obj, (int)type, _module, Empty, 0, Empty, format);
    }

    private static byte* Empty => CString.FromLiteral(""u8);
}

/// <summary>
/// A log message built on the stack from an interpolated string, as UTF-8
/// with '%' doubled, ready to be vlc_object_Log's format. Takes text,
/// integers, floating-point numbers (<c>{x:0.00}</c> or <c>{x:F2}</c> for a
/// number of decimals), booleans, characters and UTF-8 bytes; a longer
/// message is cut at <see cref="Capacity"/> bytes.
/// </summary>
[InterpolatedStringHandler]
public unsafe ref struct VlcLogText
{
    /// <summary>The most bytes a message keeps, before its NUL.</summary>
    public const int Capacity = 511;

    private fixed byte _bytes[Capacity + 1];
    private int _length;
    private bool _full;

    public VlcLogText(int literalLength, int formattedCount)
    {
        _length = 0;
        _full = false;
    }

    /// <summary>The message so far, without its NUL.</summary>
    internal readonly ReadOnlySpan<byte> Written
    {
        get
        {
            fixed (byte* bytes = _bytes)
                return new ReadOnlySpan<byte>(bytes, _length);
        }
    }

    /// <summary>The message followed by a NUL.</summary>
    internal ReadOnlySpan<byte> Terminated()
    {
        _bytes[_length] = 0;
        fixed (byte* bytes = _bytes)
            return new ReadOnlySpan<byte>(bytes, _length + 1);
    }

    public void AppendLiteral(string value) => AppendFormatted(value.AsSpan());

    public void AppendFormatted(string? value) => AppendFormatted(value.AsSpan());

    public void AppendFormatted(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            uint c = value[i];
            if (c >= 0xD800 && c <= 0xDBFF && i + 1 < value.Length && value[i + 1] >= 0xDC00 && value[i + 1] <= 0xDFFF)
                c = 0x10000 + ((c - 0xD800) << 10) + (value[++i] - 0xDC00u);
            else if (c >= 0xD800 && c <= 0xDFFF)
                c = '?'; // a lone surrogate
            AppendCodePoint(c);
        }
    }

    /// <summary>UTF-8 text, such as a C string's bytes or a fourcc's four.</summary>
    public void AppendFormatted(ReadOnlySpan<byte> utf8)
    {
        foreach (byte b in utf8)
            Put(b);
    }

    public void AppendFormatted(char value) => AppendCodePoint(value is >= (char)0xD800 and <= (char)0xDFFF ? '?' : value);

    public void AppendFormatted(bool value) => AppendFormatted(value ? "True" : "False");

    public void AppendFormatted(int value) => AppendFormatted((long)value);

    public void AppendFormatted(uint value) => AppendFormatted((ulong)value);

    public void AppendFormatted(long value)
    {
        if (value < 0)
        {
            Put((byte)'-');
            AppendFormatted((ulong)(-(value + 1)) + 1);
        }
        else
        {
            AppendFormatted((ulong)value);
        }
    }

    public void AppendFormatted(ulong value)
    {
        byte* digits = stackalloc byte[20];
        int n = 0;
        do
        {
            digits[n++] = (byte)('0' + value % 10);
            value /= 10;
        } while (value != 0);
        while (n > 0)
            Put(digits[--n]);
    }

    public void AppendFormatted(float value, string? format = null) => AppendFormatted((double)value, format);

    /// <summary>
    /// A number with a fixed count of decimals: as many as <c>0.00</c> or
    /// <c>F2</c> say, or up to 6 with no format, trailing zeros dropped.
    /// </summary>
    public void AppendFormatted(double value, string? format = null)
    {
        if (double.IsNaN(value))
        {
            AppendFormatted("NaN");
            return;
        }
        if (double.IsInfinity(value))
        {
            AppendFormatted(value > 0 ? "Infinity" : "-Infinity");
            return;
        }

        int decimals = Decimals(format, out bool trim);
        double scale = 1;
        for (int i = 0; i < decimals; i++)
            scale *= 10;
        bool negative = value < 0;
        // Halves away from zero, as .NET's {x:0.00} does.
        double rounded = Math.Round(Math.Abs(value) * scale, MidpointRounding.AwayFromZero);
        if (rounded >= 1e18)
        {
            // Too large for the integer path: no decimals.
            if (negative)
                Put((byte)'-');
            AppendFormatted((ulong)Math.Min(Math.Abs(value), (double)ulong.MaxValue));
            return;
        }

        ulong scaled = (ulong)rounded;
        ulong whole = scaled;
        for (int i = 0; i < decimals; i++)
            whole /= 10;
        ulong fraction = scaled - whole * (ulong)scale;
        if (negative && scaled != 0)
            Put((byte)'-');
        AppendFormatted(whole);
        if (decimals == 0)
            return;

        byte* digits = stackalloc byte[decimals];
        for (int i = decimals - 1; i >= 0; i--)
        {
            digits[i] = (byte)('0' + fraction % 10);
            fraction /= 10;
        }
        int count = decimals;
        if (trim)
        {
            while (count > 0 && digits[count - 1] == '0')
                count--;
        }
        if (count == 0)
            return;
        Put((byte)'.');
        for (int i = 0; i < count; i++)
            Put(digits[i]);
    }

    // "0.00" or "F2": that many decimals, kept. No format: up to 6, trimmed.
    private static int Decimals(string? format, out bool trim)
    {
        trim = false;
        if (format is { Length: > 1 } && (format[0] == 'F' || format[0] == 'f'))
        {
            int n = 0;
            for (int i = 1; i < format.Length && format[i] >= '0' && format[i] <= '9'; i++)
                n = n * 10 + (format[i] - '0');
            return Math.Min(n, 15);
        }
        if (format != null)
        {
            int dot = format.IndexOf('.');
            return dot < 0 ? 0 : Math.Min(format.Length - dot - 1, 15);
        }
        trim = true;
        return 6;
    }

    private void AppendCodePoint(uint c)
    {
        if (c < 0x80)
        {
            Put((byte)c);
        }
        else if (c < 0x800)
        {
            if (!Fits(2))
                return;
            Put((byte)(0xC0 | (c >> 6)));
            Put((byte)(0x80 | (c & 0x3F)));
        }
        else if (c < 0x10000)
        {
            if (!Fits(3))
                return;
            Put((byte)(0xE0 | (c >> 12)));
            Put((byte)(0x80 | ((c >> 6) & 0x3F)));
            Put((byte)(0x80 | (c & 0x3F)));
        }
        else
        {
            if (!Fits(4))
                return;
            Put((byte)(0xF0 | (c >> 18)));
            Put((byte)(0x80 | ((c >> 12) & 0x3F)));
            Put((byte)(0x80 | ((c >> 6) & 0x3F)));
            Put((byte)(0x80 | (c & 0x3F)));
        }
    }

    // Whether count more bytes fit. Once one part doesn't, the message stops
    // there: nothing after it goes in, so it is cut rather than missing a
    // piece in the middle.
    private bool Fits(int count)
    {
        if (!_full && Capacity - _length < count)
            _full = true;
        return !_full;
    }

    // One byte of the message; '%' goes in twice, so the format has no
    // conversions, or not at all if both don't fit.
    private void Put(byte b)
    {
        if (b == (byte)'%')
        {
            if (!Fits(2))
                return;
            _bytes[_length++] = b;
        }
        else if (!Fits(1))
        {
            return;
        }
        _bytes[_length++] = b;
    }
}

internal static unsafe partial class VlcLogImport
{
    /// <summary>vlc_object_Log, called with no variable arguments.</summary>
    [LibraryImport("libvlccore", EntryPoint = "vlc_object_Log")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ObjectLog(ObjectHeader* obj, int type, byte* module, byte* file, uint line, byte* func, byte* format);
}
