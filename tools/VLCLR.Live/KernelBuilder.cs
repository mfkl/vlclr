using System.Diagnostics;
using System.Text;

namespace VLCLR.Live.Tool;

// Builds a kernel project into OUT/kernel-N.dll with bflat directly: the
// command line comes from one dotnet build of the project (the zero SDK's
// obj/.../zero-native.args), so a rebuild is one bflat run, under half a
// second, instead of a dotnet build.
internal sealed class KernelBuilder
{
    private readonly string _projectDir;
    private readonly string _bflat;
    private readonly List<string> _args;
    private readonly string _work;

    public string OutDir { get; }

    private KernelBuilder(string projectDir, string outDir, string bflat, List<string> args)
    {
        _projectDir = projectDir;
        OutDir = outDir;
        _bflat = bflat;
        _args = args;
        _work = Path.Combine(projectDir, "obj", "live");
        Directory.CreateDirectory(_work);
        Directory.CreateDirectory(outDir);
    }

    public string ProjectDir => _projectDir;

    // dotnet build once, then reads its bflat command line.
    public static KernelBuilder Prepare(string project, string outDir)
    {
        string projectDir = Path.GetDirectoryName(project)!;
        var build = Run("dotnet", ["build", project, "-c", "Release", "-nologo", "-v", "q"], projectDir);
        if (build.ExitCode != 0)
            throw new ToolException($"dotnet build {project} failed:\n{Errors(build.Output)}");
        string argsFile = Directory.GetFiles(Path.Combine(projectDir, "obj"), "zero-native.args", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            ?? throw new ToolException("No zero-native.args under obj/: is it a zero library project (ZeroCSharp.Sdk)?");

        var args = new List<string>();
        string? sdk = null;
        List<string> tokens = Tokenize(File.ReadAllText(argsFile));
        for (int i = 0; i < tokens.Count; i++)
        {
            // Output and map are per build.
            if ((tokens[i] == "-o" || tokens[i] == "--map") && i + 1 < tokens.Count)
            {
                i++;
                continue;
            }
            sdk ??= tokens[i].Contains("zerocsharp.sdk", StringComparison.OrdinalIgnoreCase) ? tokens[i] : null;
            args.Add(tokens[i]);
        }
        if (!args.Any(a => a.Trim('"').EndsWith("LiveBuild.Default.cs", StringComparison.Ordinal)))
            throw new ToolException("The project has no Live/LiveBuild.Default.cs: is it a zero_live kernel?");
        return new KernelBuilder(projectDir, outDir, FindBflat(sdk), args);
    }

    // The bflat of the SDK the project uses: zerocsharp.bflat.RID/VERSION
    // next to zerocsharp.sdk/VERSION in the NuGet packages folder.
    private static string FindBflat(string? sdkPath)
    {
        string path = sdkPath?.Trim('"').Replace('\\', '/') ?? "";
        int at = path.IndexOf("zerocsharp.sdk/", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            throw new ToolException("Can't tell which ZeroCSharp.Sdk the project uses.");
        string root = path[..at];
        string version = path[(at + "zerocsharp.sdk/".Length)..].Split('/')[0];
        string rid = OperatingSystem.IsWindows() ? "win-x64"
            : OperatingSystem.IsMacOS() ? "osx-arm64"
            : System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "linux-arm64" : "linux-x64";
        string bflat = Path.Combine(root, $"zerocsharp.bflat.{rid}", version, "tools", "bflat", OperatingSystem.IsWindows() ? "bflat.exe" : "bflat");
        return File.Exists(bflat) ? bflat : throw new ToolException($"No bflat at {bflat}.");
    }

    // The N after every kernel-N.dll or kernel-N.failed in OUT.
    public int NextNumber()
    {
        int max = 0;
        foreach (string file in Directory.EnumerateFiles(OutDir, "kernel-*"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (int.TryParse(name.AsSpan("kernel-".Length), out int n))
                max = Math.Max(max, n);
        }
        return max + 1;
    }

    // Builds the project as kernel-N; Effect may be replaced by another
    // source (stress). On failure writes kernel-N.failed, which VLC's filter
    // reports, and returns the errors.
    public BuildResult Build(int number, DateTime savedAtUtc, string? kernelSource = null, string? output = null)
    {
        var watch = Stopwatch.StartNew();
        string generated = Path.Combine(_work, "LiveBuild.g.cs");
        File.WriteAllText(generated,
            $$"""
            // vlclr-live: kernel {{number}}, saved {{savedAtUtc:O}}.
            namespace VLCLR.Live;

            internal static class LiveBuild
            {
                public const int Number = {{number}};
                public const long SavedAt = {{(savedAtUtc == default ? 0 : savedAtUtc.ToFileTimeUtc())}};
            }
            """);
        string temp = Path.Combine(OutDir, $".building-{number}.dll");
        string map = Path.Combine(_work, "kernel.map.xml");
        var args = new StringBuilder();
        foreach (string arg in _args)
        {
            string a = arg;
            if (a.Trim('"').EndsWith("LiveBuild.Default.cs", StringComparison.Ordinal))
                a = Quote(generated);
            else if (kernelSource != null && a.Trim('"').EndsWith(Path.DirectorySeparatorChar + "Kernel.cs", StringComparison.OrdinalIgnoreCase))
                a = Quote(kernelSource);
            args.Append(a).Append(' ');
        }
        args.Append("-o ").Append(Quote(temp)).Append(" --map ").Append(Quote(map));
        string argsFile = Path.Combine(_work, "kernel.args");
        File.WriteAllText(argsFile, args.ToString());

        var result = Run(_bflat, ["build", "@" + argsFile], _projectDir);
        string? problem = null;
        if (result.ExitCode != 0)
            problem = Errors(result.Output);
        else if (File.ReadAllText(map).Contains("BflatLib_Arena__SwapScratch", StringComparison.Ordinal))
            problem = "The kernel calls Arena.Scratch, which keeps a thread-local slot that unloading never gives back:\n"
                + "VLC would run out of them after about a thousand reloads. Allocate from the arena Effect.Run gets.";
        DeleteQuietly(Path.ChangeExtension(temp, ".lib"));

        string final = output ?? Path.Combine(OutDir, $"kernel-{number}.dll");
        if (problem != null)
        {
            DeleteQuietly(temp);
            if (output == null)
                File.WriteAllText(Path.Combine(OutDir, $"kernel-{number}.failed"), problem);
            return new BuildResult(false, watch.ElapsedMilliseconds, problem);
        }
        // One rename: VLC sees no file, then the whole library.
        File.Move(temp, final, overwrite: true);
        return new BuildResult(true, watch.ElapsedMilliseconds, "");
    }

    // Deletes the kernels before the last two (the one VLC runs can't be
    // deleted while it's loaded on Windows; that's fine, it goes next time).
    public void CleanUp(int newest)
    {
        foreach (string file in Directory.EnumerateFiles(OutDir, "kernel-*"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (int.TryParse(name.AsSpan("kernel-".Length), out int n) && n < newest - 1)
                DeleteQuietly(file);
        }
    }

    private static void DeleteQuietly(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Quote(string path) => "\"" + path + "\"";

    // The compiler's error lines, or the whole output if it has none.
    private static string Errors(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd())
            .Where(l => l.Contains(" error ", StringComparison.Ordinal) || l.Contains(": error", StringComparison.Ordinal))
            .Distinct().ToList();
        return lines.Count > 0 ? string.Join('\n', lines) : output.Trim();
    }

    // The args file's tokens: space-separated, "quoted" when they hold spaces.
    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"')
                quoted = !quoted;
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                    tokens.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    private static (int ExitCode, string Output) Run(string file, string[] args, string directory)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stderr = process.StandardError.ReadToEndAsync();
        string stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + stderr.Result);
    }
}

internal readonly record struct BuildResult(bool Ok, long Milliseconds, string Problem);

internal sealed class ToolException(string message) : Exception(message);
