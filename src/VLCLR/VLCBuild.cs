using System.Runtime.InteropServices;

namespace VLCLR;

/// <summary>
/// The VLC that VLCLR was made for, and the one it runs in. VLC 4 is in
/// development: its structures can change from one build to the next without a
/// new plugin API version, and a plugin made for other ones can crash VLC.
/// </summary>
public static unsafe partial class VLCBuild
{
    private static int s_logged;

    /// <summary>
    /// The running VLC's own version of its source, such as
    /// <c>4.0.0-dev-35134-ga446f1d5</c>, or null when it is not known.
    /// </summary>
    public static string? Running { get; } = GetRunning();

    /// <summary>
    /// Whether a changeset (<see cref="Running"/>) ends with the abbreviated
    /// <paramref name="commit"/>.
    /// </summary>
    internal static bool IsSame(string changeset, string commit)
    {
        int mark = changeset.LastIndexOf("-g", StringComparison.Ordinal);
        string hash = mark >= 0 ? changeset[(mark + 2)..] : changeset;
        return hash.Length >= 7 && commit.StartsWith(hash, StringComparison.Ordinal);
    }

    /// <summary>Logs both once per plugin library, for bug reports.</summary>
    internal static void Log(VLCLogger logger)
    {
        if (Interlocked.Exchange(ref s_logged, 1) != 0)
            return;
        string running = Running ?? "an unknown build";
        string advice = Running != null && IsSame(Running, Commit)
            ? ""
            : ". If the plugin crashes, use the VLCLR version made for this VLC";
        logger.Info($"[VLCLR] Made for VLC {Commit[..8]}, running in {running}{advice}");
    }

    private static string? GetRunning()
    {
        // As VLCCore.Free finds libvlc_free: a global symbol on Linux and macOS,
        // and on Windows in the libvlc.dll already loaded.
        if (!NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "libvlc_get_changeset", out nint export)
            && !(OperatingSystem.IsWindows()
                 && NativeLibrary.TryLoad("libvlc.dll", out nint libvlc)
                 && NativeLibrary.TryGetExport(libvlc, "libvlc_get_changeset", out export)))
            return null;
        return Marshal.PtrToStringUTF8((nint)((delegate* unmanaged[Cdecl]<byte*>)export)());
    }
}
