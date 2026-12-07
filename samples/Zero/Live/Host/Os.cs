// What zero_live asks Windows: finding, loading and unloading the kernels,
// and the clock.

using System.Runtime.InteropServices;

namespace ZeroLive;

internal static unsafe class Os
{
    public const int MaxPath = 1024;

    // The UTF-8 path as UTF-16, for the W functions; its length, or 0.
    public static int FromUtf8(byte* utf8, char* path, int capacity)
        => Math.Max(0, MultiByteToWideChar(65001, 0, utf8, -1, path, capacity) - 1);

    // WIN32_FIND_DATAW: its size, and where cFileName starts.
    private const int FindDataSize = 592;
    private const int FileNameOffset = 44;

    // The highest N of DIR\kernel-N.dll, and of DIR\kernel-N.failed; 0 for
    // none.
    public static void NewestKernels(char* dir, int dirLength, out int dll, out int failed)
    {
        dll = 0;
        failed = 0;
        char* pattern = stackalloc char[MaxPath];
        int n = 0;
        for (; n < dirLength; n++)
            pattern[n] = dir[n];
        foreach (char c in "\\kernel-*")
            pattern[n++] = c;
        pattern[n] = '\0';

        byte* data = stackalloc byte[FindDataSize];
        nint find = FindFirstFileW(pattern, data);
        if (find == -1)
            return;
        do
        {
            char* name = (char*)(data + FileNameOffset);
            int i = "kernel-".Length;
            int number = 0;
            while (name[i] >= '0' && name[i] <= '9')
                number = number * 10 + (name[i++] - '0');
            if (number == 0)
                continue;
            if (Is(name + i, ".dll"))
                dll = Math.Max(dll, number);
            else if (Is(name + i, ".failed"))
                failed = Math.Max(failed, number);
        } while (FindNextFileW(find, data) != 0);
        FindClose(find);
    }

    // Whether the zero-terminated text is the expected one.
    private static bool Is(char* text, string expected)
    {
        int i = 0;
        for (; i < expected.Length; i++)
        {
            if (text[i] != expected[i])
                return false;
        }
        return text[i] == '\0';
    }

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
    private static extern nint FindFirstFileW(char* pattern, byte* data);

    [DllImport("kernel32")]
    private static extern int FindNextFileW(nint find, byte* data);

    [DllImport("kernel32")]
    private static extern int FindClose(nint find);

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
