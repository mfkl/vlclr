// Types the generated interop uses that zerocore doesn't have.
//
// CLong and CULong are .NET's C `long`: 32 bits on Windows, pointer-sized on
// Linux and macOS, with .NET's constructors and Value (nint and nuint, cut to
// 32 bits on Windows). OperatingSystem and RuntimeInformation answer for the
// target the program is built for, as constants: zero mode builds one program
// per system.

namespace System.Runtime.InteropServices
{
    public readonly struct CLong
    {
#if VLCLR_ZERO_WINDOWS
        private readonly int _value;
        public CLong(int value) => _value = value;
        public CLong(nint value) => _value = (int)value;
#else
        private readonly nint _value;
        public CLong(nint value) => _value = value;
#endif
        public nint Value => _value;
    }

    public readonly struct CULong
    {
#if VLCLR_ZERO_WINDOWS
        private readonly uint _value;
        public CULong(uint value) => _value = value;
        public CULong(nuint value) => _value = (uint)value;
#else
        private readonly nuint _value;
        public CULong(nuint value) => _value = value;
#endif
        public nuint Value => _value;
    }

    public enum Architecture
    {
        X86 = 0,
        X64 = 1,
        Arm = 2,
        Arm64 = 3,
    }

    public static class RuntimeInformation
    {
#if VLCLR_ZERO_ARM64
        public static Architecture ProcessArchitecture => Architecture.Arm64;
#else
        public static Architecture ProcessArchitecture => Architecture.X64;
#endif
    }
}

namespace System
{
    public static class OperatingSystem
    {
#if VLCLR_ZERO_WINDOWS
        public static bool IsWindows() => true;
#else
        public static bool IsWindows() => false;
#endif
#if VLCLR_ZERO_MACOS
        public static bool IsMacOS() => true;
#else
        public static bool IsMacOS() => false;
#endif
#if VLCLR_ZERO_LINUX
        public static bool IsLinux() => true;
#else
        public static bool IsLinux() => false;
#endif
        public static bool IsIOS() => false;
        public static bool IsTvOS() => false;
        public static bool IsAndroid() => false;
    }
}
