// vlclr-live: rebuilds a zero_live kernel on every save.
//
//   vlclr-live [watch] [PROJECT] [--out DIR]
//       Builds PROJECT (a kernel's .csproj or its folder; the current folder
//       by default) into DIR/kernel-N.dll, then again on every save of its
//       .cs files. DIR defaults to PROJECT's bin/live. Point VLC at it:
//       vlc --video-filter=zero_live --zero-live-dir=DIR video.mp4
//
//   vlclr-live stress [PROJECT] [--out DIR] [--count 200] [--per-second 10]
//       Builds a few tints once, then puts them in DIR as new kernels at
//       that rate: a reload test, its memory graph on VLC's HUD.

using VLCLR.Live.Tool;

try
{
    return Run(args);
}
catch (ToolException e)
{
    Say(ConsoleColor.Red, e.Message);
    return 1;
}

static int Run(string[] args)
{
    var list = args.ToList();
    string command = list.Count > 0 && list[0] is "watch" or "stress" ? Take(list, 0) : "watch";
    if (list.Contains("-h") || list.Contains("--help"))
    {
        Console.WriteLine("vlclr-live [watch] [PROJECT] [--out DIR]");
        Console.WriteLine("vlclr-live stress [PROJECT] [--out DIR] [--count 200] [--per-second 10]");
        return 0;
    }
    string? outDir = Option(list, "--out");
    int count = int.Parse(Option(list, "--count") ?? "200");
    double perSecond = double.Parse(Option(list, "--per-second") ?? "10", System.Globalization.CultureInfo.InvariantCulture);
    string project = FindProject(list.Count > 0 ? list[0] : ".");
    outDir = Path.GetFullPath(outDir ?? Path.Combine(Path.GetDirectoryName(project)!, "bin", "live"));

    Say(ConsoleColor.Gray, $"Preparing {Path.GetFileName(project)} (one dotnet build)...");
    var builder = KernelBuilder.Prepare(project, outDir);
    Console.WriteLine();
    Say(ConsoleColor.Cyan, "VLC:");
    Console.WriteLine($"  vlc --video-filter=zero_live --zero-live-dir=\"{outDir}\" VIDEO");
    Console.WriteLine();
    return command == "stress" ? Stress(builder, count, perSecond) : Watch(builder);
}

static int Watch(KernelBuilder builder)
{
    string kernelDir = builder.ProjectDir;
    var sources = new Dictionary<string, string>();
    BuildNow(builder, sources, null);

    using var watcher = new FileSystemWatcher(kernelDir, "*.cs") { IncludeSubdirectories = true, EnableRaisingEvents = true };
    var changed = new HashSet<string>();
    var last = DateTime.UtcNow;
    void OnChange(object _, FileSystemEventArgs e)
    {
        string relative = Path.GetRelativePath(kernelDir, e.FullPath);
        if (relative.StartsWith("obj", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("bin", StringComparison.OrdinalIgnoreCase))
            return;
        lock (changed)
        {
            changed.Add(e.FullPath);
            last = DateTime.UtcNow;
        }
    }
    watcher.Changed += OnChange;
    watcher.Created += OnChange;
    watcher.Renamed += OnChange;
    Say(ConsoleColor.Gray, $"Watching {kernelDir} for saves. Ctrl+C to stop.");

    while (true)
    {
        Thread.Sleep(15);
        string[] files;
        lock (changed)
        {
            // Editors write a file in a few steps: wait for them to settle.
            if (changed.Count == 0 || DateTime.UtcNow - last < TimeSpan.FromMilliseconds(40))
                continue;
            files = changed.ToArray();
            changed.Clear();
        }
        BuildNow(builder, sources, files);
    }
}

// Builds when a source's text changed (saving unchanged text doesn't count).
static void BuildNow(KernelBuilder builder, Dictionary<string, string> sources, string[]? saved)
{
    DateTime savedAt = default;
    string? name = null;
    bool different = saved == null;
    foreach (string file in Directory.EnumerateFiles(builder.ProjectDir, "*.cs", SearchOption.AllDirectories))
    {
        string relative = Path.GetRelativePath(builder.ProjectDir, file);
        if (relative.StartsWith("obj", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("bin", StringComparison.OrdinalIgnoreCase))
            continue;
        string text;
        try { text = File.ReadAllText(file); }
        catch (IOException) { continue; }
        if (!sources.TryGetValue(file, out string? before) || before != text)
        {
            different = true;
            DateTime written = File.GetLastWriteTimeUtc(file);
            if (written > savedAt)
            {
                savedAt = written;
                name = relative;
            }
        }
        sources[file] = text;
    }
    if (!different)
        return;
    if (saved != null)
        Say(ConsoleColor.White, $"{Local(savedAt)}  saved {name}");
    int number = builder.NextNumber();
    var result = builder.Build(number, saved != null ? savedAt : default);
    if (result.Ok)
    {
        Say(ConsoleColor.Green, $"{Local(DateTime.UtcNow)}  kernel-{number} ready, built in {result.Milliseconds} ms");
        builder.CleanUp(number);
    }
    else
    {
        Say(ConsoleColor.Red, $"{Local(DateTime.UtcNow)}  kernel-{number} failed ({result.Milliseconds} ms), VLC keeps the last one:");
        Say(ConsoleColor.Red, Indent(result.Problem));
    }
}

static int Stress(KernelBuilder builder, int count, double perSecond)
{
    string[] colors = ["Orange", "Teal", "Pink", "Lime", "Purple", "Gold", "Cyan", "Red"];
    string work = Path.Combine(builder.ProjectDir, "obj", "live", "stress");
    Directory.CreateDirectory(work);
    var kernels = new List<string>();
    foreach (string color in colors)
    {
        string source = Path.Combine(work, $"Stress{color}.cs");
        File.WriteAllText(source,
            $$"""
            static class Effect
            {
                public static void Run(Frame frame, Arena arena) => frame.Tint(Color.{{color}});
            }
            """);
        string dll = Path.Combine(work, $"stress-{color}.dll");
        var result = builder.Build(0, default, source, dll);
        if (!result.Ok)
            throw new ToolException(result.Problem);
        kernels.Add(dll);
    }
    Say(ConsoleColor.Gray, $"Built {kernels.Count} tints. Putting in {count} kernels, {perSecond} a second.");
    var watch = System.Diagnostics.Stopwatch.StartNew();
    int first = builder.NextNumber();
    for (int i = 0; i < count; i++)
    {
        int number = first + i;
        string temp = Path.Combine(builder.OutDir, $".building-{number}.dll");
        File.Copy(kernels[i % kernels.Count], temp, overwrite: true);
        File.Move(temp, Path.Combine(builder.OutDir, $"kernel-{number}.dll"));
        builder.CleanUp(number);
        Console.Write($"\rkernel-{number} ({i + 1}/{count})");
        var due = TimeSpan.FromSeconds((i + 1) / perSecond);
        if (due > watch.Elapsed)
            Thread.Sleep(due - watch.Elapsed);
    }
    Console.WriteLine();
    Say(ConsoleColor.Green, $"{count} kernels in {watch.Elapsed.TotalSeconds:F1} s.");
    return 0;
}

static string FindProject(string path)
{
    if (File.Exists(path))
        return Path.GetFullPath(path);
    if (!Directory.Exists(path))
        throw new ToolException($"No project at {path}.");
    string[] projects = Directory.GetFiles(path, "*.csproj");
    return projects.Length == 1 ? Path.GetFullPath(projects[0]) : throw new ToolException($"Expected one .csproj in {path}, found {projects.Length}.");
}

static string Take(List<string> list, int index)
{
    string value = list[index];
    list.RemoveAt(index);
    return value;
}

static string? Option(List<string> list, string name)
{
    int i = list.IndexOf(name);
    if (i < 0 || i + 1 >= list.Count)
        return null;
    string value = list[i + 1];
    list.RemoveRange(i, 2);
    return value;
}

static string Local(DateTime utc) => utc.ToLocalTime().ToString("HH:mm:ss.fff");

static string Indent(string text) => "  " + text.Replace("\n", "\n  ");

static void Say(ConsoleColor color, string text)
{
    Console.ForegroundColor = color;
    Console.WriteLine(text);
    Console.ResetColor();
}
