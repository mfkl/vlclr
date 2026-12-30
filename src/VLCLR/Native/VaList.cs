// A C va_list built from C#
// VLC Version: 4.0.6

using System.Runtime.InteropServices;

namespace VLCLR.Native;

/// <summary>
/// The variable arguments of a C call, for the functions and callbacks that
/// take a <c>va_list</c>: <c>vlc_stream_vaControl</c>, an ES output's
/// <c>control</c>. Add the arguments in order, then pass <see cref="Pointer"/>.
/// </summary>
/// <example>
/// <code>
/// var args = new VaList();
/// args.Add(&amp;size);
/// VlcStream.VaControl(stream, (int)StreamQuery.GetSize, args.Pointer);
/// </code>
/// </example>
/// <remarks>
/// Every ABI can take arguments from memory, one after the other in 8-byte
/// slots, and only the header in front of them differs. Those that also pass
/// arguments in registers get a header that says the registers are used up.
/// </remarks>
public unsafe ref struct VaList
{
    /// <summary>How many arguments fit.</summary>
    public const int Capacity = 16;

    private fixed long _arguments[Capacity];
    private fixed long _header[4];
    private int _count;

    /// <summary>Adds an integer of any size, a <c>bool</c> as 0 or 1, or an enum.</summary>
    public void Add(long value)
    {
        if (_count == Capacity)
            throw new InvalidOperationException("Too many arguments.");
        _arguments[_count++] = value;
    }

    /// <summary>Adds a pointer.</summary>
    public void Add(void* value) => Add((long)value);

    /// <summary>Adds a <c>double</c>, or a <c>float</c>, which C passes as one.</summary>
    public void Add(double value) => Add(BitConverter.DoubleToInt64Bits(value));

    /// <summary>
    /// The <c>va_list</c>, for one call: the callee reads through it, so get it
    /// again for the next call. Valid while this variable is in scope.
    /// </summary>
    public void* Pointer
    {
        get
        {
            // A ref struct is on the stack: its address does not change.
            fixed (long* arguments = _arguments)
            fixed (long* header = _header)
            {
                if (OperatingSystem.IsWindows())
                    return arguments; // char *

                if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
                {
                    // System V x64: { gp_offset, fp_offset, overflow_arg_area, reg_save_area }
                    ((uint*)header)[0] = 6 * 8;           // past the 6 integer registers
                    ((uint*)header)[1] = 6 * 8 + 8 * 16;  // past the 8 vector registers
                    ((void**)header)[1] = arguments;
                    ((void**)header)[2] = null;
                    return header;
                }

                if (OperatingSystem.IsLinux())
                {
                    // AAPCS64: { stack, gr_top, vr_top, gr_offs, vr_offs }, no registers left at 0
                    ((void**)header)[0] = arguments;
                    ((void**)header)[1] = null;
                    ((void**)header)[2] = null;
                    header[3] = 0;
                    return header;
                }

                return arguments; // Apple arm64: char *
            }
        }
    }
}
