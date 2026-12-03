// What zero_live asks Windows: loading and unloading the kernels, and the
// clock.

using System.Runtime.InteropServices;

namespace ZeroLive;

internal static unsafe class Os
{
    public const int MaxPath = 1024;

    // The UTF-8 path as UTF-16, for the W functions; its length, or 0.
    public static int FromUtf8(byte* utf8, char* path, int capacity)
        => Math.Max(0, MultiByteToWideChar(65001, 0, utf8, -1, path, capacity) - 1);

    public static bool Exists(char* path) => GetFileAttributesW(path) != 0xFFFFFFFF;

    public static nint Load(char* path) => LoadLibraryW(path);

    public static void Unload(nint module) => FreeLibrary(module);

    public static void* Export(nint module, byte* name) => GetProcAddress(module, name);

    // Whether a library from this path is still in the process.
    public static bool IsLoaded(char* path) => GetModuleHandleW(path) != 0;
    // Now, UTC, in 100 ns units since 1601.
    public static long Now()
    {
        long now;
        GetSystemTimePreciseAsFileTime(&now);
        return now;
    }

    [DllImport("kernel32")]
    private static extern int MultiByteToWideChar(uint codePage, uint flags, byte* text, int length, char* wide, int wideLength);

    [DllImport("kernel32")]
    private static extern uint GetFileAttributesW(char* path);

    [DllImport("kernel32")]
    private static extern nint LoadLibraryW(char* path);

    [DllImport("kernel32")]
    private static extern int FreeLibrary(nint module);

    [DllImport("kernel32")]
    private static extern void* GetProcAddress(nint module, byte* name);

    [DllImport("kernel32")]
    private static extern nint GetModuleHandleW(char* path);

    [DllImport("kernel32")]
    private static extern void GetSystemTimePreciseAsFileTime(long* time);
}
