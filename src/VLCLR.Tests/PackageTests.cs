using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace VLCLR.Tests;

/// <summary>What the NuGet package says and ships.</summary>
public class PackageTests
{
    private static readonly string Root = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..");

    /// <summary>A function missing from it makes a Windows plugin that calls it fail to link.</summary>
    [Fact]
    public void ImportLibrary_HasEveryExportedFunction()
    {
        string library = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(Root, "lib", "libvlccore.lib")));
        using var snapshot = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Root, "src", "VLCLR", "Native", "Interop", "abi", "windows.json")));
        var missing = snapshot.RootElement.GetProperty("functions").EnumerateArray()
            .Where(f => f.TryGetProperty("isExported", out JsonElement exported) && exported.GetBoolean())
            .Select(f => f.GetProperty("name").GetString()!)
            .Where(name => !library.Contains($"\0{name}\0libvlccore.dll\0", StringComparison.Ordinal))
            .ToList();

        Assert.True(missing.Count == 0, $"Run lib/update-libvlccore.py. Missing: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Readme_HasThePluginTestedInVlcAndTheVersion()
    {
        string readme = Read("src/VLCLR/README.md");
        string version = XDocument.Load(Path.Combine(Root, "src/VLCLR/VLCLR.csproj")).Descendants("Version").Single().Value;

        Assert.Contains(Read("tests/PackagePlugin/MyFilter.cs").Trim(), readme);
        Assert.Contains($"Include=\"VLCLR\" Version=\"{version}\"", readme);
    }

    [Theory]
    [InlineData("4.0.0-dev-35134-g129f3eec", true)]
    [InlineData("4.0.0-dev-35134-g129f3eec08af", true)]
    [InlineData("129f3eec08", true)]
    [InlineData("4.0.0-dev-35134-ga446f1d5", false)]
    [InlineData("4.0.0-dev", false)]
    [InlineData("", false)]
    public void Build_ComparesVlcChangesets(string changeset, bool same)
        => Assert.Equal(same, VLCBuild.IsSame(changeset, "129f3eec08af8f00b29e85e80bd5434ad1f4b431"));

    [Fact]
    public void Build_KnowsThePinnedCommit()
        => Assert.Contains($"\"commit\": \"{VLCBuild.Commit}\"", Read("tools/VLCLR.CImport/vlc.cimport.json"));

    private static string Read(string path) => File.ReadAllText(Path.Combine(Root, path)).ReplaceLineEndings("\n");

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
