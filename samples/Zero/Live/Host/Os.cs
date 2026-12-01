// What zero_live asks Windows: loading and unloading the kernels, the clock
// and the process's memory.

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

    // A UTC time from Now as the local hours, minutes, seconds and milliseconds.
    public static void LocalClock(long utc, out int hours, out int minutes, out int seconds, out int milliseconds)
    {
        long local;
        SystemTime time;
        FileTimeToLocalFileTime(&utc, &local);
        FileTimeToSystemTime(&local, &time);
        hours = time.Hour;
        minutes = time.Minute;
        seconds = time.Second;
        milliseconds = time.Milliseconds;
    }

    // The process's private bytes: what it allocated for itself.
    public static long PrivateBytes()
    {
        MemoryCounters counters;
        counters.Size = (uint)sizeof(MemoryCounters);
        return K32GetProcessMemoryInfo(-1, &counters, counters.Size) != 0 ? (long)counters.PrivateUsage : 0;
    }

    private struct SystemTime
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    // PROCESS_MEMORY_COUNTERS_EX
    private struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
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

    [DllImport("kernel32")]
    private static extern int FileTimeToLocalFileTime(long* utc, long* local);

    [DllImport("kernel32")]
    private static extern int FileTimeToSystemTime(long* time, SystemTime* system);

    [DllImport("kernel32")]
    private static extern int K32GetProcessMemoryInfo(nint process, MemoryCounters* counters, uint size);
}
