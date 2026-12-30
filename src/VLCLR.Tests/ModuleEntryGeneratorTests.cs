using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using VLCLR.Generators;
using VLCLR.Plugin;
using Xunit;

namespace VLCLR.Tests;

public class ModuleEntryGeneratorTests
{
    [Theory]
    [InlineData("VLCVideoFilterBase", "protected override void ProcessFrame(VLCLR.VLCFrame frame) { }")]
    [InlineData("VLCTextRendererBase", "protected override nint RenderText(VLCLR.VLCTextRequest request) => 0;")]
    public void GeneratedCallbacks_ContainExceptionSafeLifecycle(string baseType, string implementation)
    {
        var generated = Generate(baseType, implementation);

        Assert.Contains(".WithNoUnload()", generated);
        Assert.Contains("private static readonly nint s_vlcApiVersion = Marshal.StringToCoTaskMemUTF8(\"4.0.6\");", generated);
        Assert.Contains("return (byte*)s_vlcApiVersion;", generated);
        Assert.Contains("EntryPoint = \"vlc_entry\", CallConvs", generated);
        Assert.Contains("var opened = false;", generated);
        Assert.Contains("if (!opened)", generated);
        Assert.Contains("try { context.SetSys(0); context.SetOperations(0); } catch { }", generated);
        Assert.Contains("try { instance?.Dispose(); } catch { }", generated);
        Assert.Contains("try { if (handle.IsAllocated) handle.Free(); } catch { }", generated);
        Assert.Contains("catch { }\n        finally", generated);
    }

    [Fact]
    public void GeneratedVideoCallback_ReturnsInputPictureWhenDispatchFails()
    {
        var generated = Generate(
            "VLCVideoFilterBase",
            "protected override void ProcessFrame(VLCLR.VLCFrame frame) { }");

        Assert.Contains("catch { return picturePtr; }", generated);
        Assert.Contains("try { GetInstance(filterPtr)?.InternalFlush(filterPtr); } catch { }", generated);
    }

    [Fact]
    public void GeneratedTextCallback_ReturnsNullRegionWhenDispatchFails()
    {
        var generated = Generate(
            "VLCTextRendererBase",
            "protected override nint RenderText(VLCLR.VLCTextRequest request) => 0;");

        Assert.Contains("catch { return 0; }", generated);
    }

    [Fact]
    public void GeneratedInterface_RegistersOpenAndCloseWithExceptionSafeLifecycle()
    {
        var generated = Generate("VLCInterfaceBase", "protected override bool OnOpen() => true;");

        Assert.Contains(".WithCapability(\"interface\")", generated);
        Assert.Contains(".WithSubcategory(VLCConfigSubcategory.SUBCAT_INTERFACE_CONTROL)", generated);
        Assert.Contains(".WithDescription(\"FixturePlugin interface\")", generated);
        Assert.Contains(".WithOpenCallback(&InterfaceOpen)\n            .WithCloseCallback(&InterfaceClose);", generated);
        Assert.Contains("var result = instance.InternalOpen(intfPtr);", generated);
        Assert.Contains("instance?.InternalClose(intfPtr);", generated);
        Assert.Contains("if (!opened)", generated);
        Assert.Contains("try { context.SetSys(0); } catch { }", generated);
        Assert.Contains("try { if (handle.IsAllocated) handle.Free(); } catch { }", generated);
        Assert.DoesNotContain("SetOperations", generated);
    }

    [Fact]
    public void GeneratedAudioFilter_RegistersAudioFilterWithBlockCallback()
    {
        var generated = Generate(
            "VLCAudioFilterBase",
            "protected override void ProcessAudio(in VLCAudioBlock block) { }");

        Assert.Contains(".WithCapability(\"audio filter\")", generated);
        Assert.Contains(".WithSubcategory(VLCConfigSubcategory.SUBCAT_AUDIO_AFILTER)", generated);
        Assert.Contains(".WithOpenCallback(&FilterOpen);", generated);
        Assert.Contains("instance.InternalOpen(filterPtr, &FilterAudioCallback, &FilterCloseCallback, &FilterFlushCallback);", generated);
        Assert.Contains("return instance.InternalFilterAudio(filterPtr, blockPtr);", generated);
        Assert.Contains("catch { return blockPtr; }", generated);
        Assert.Contains("try { context.SetSys(0); context.SetOperations(0); } catch { }", generated);
    }

    [Fact]
    public void GeneratedAudioDecoder_RegistersOpenAndCloseWithDecodeCallbacks()
    {
        var generated = Generate(
            "VLCAudioDecoderBase",
            "protected override bool OnOpen(VLCAudioDecoderContext context) => true; protected override void Decode(System.ReadOnlySpan<byte> packet) { }");

        Assert.Contains(".WithCapability(\"audio decoder\")", generated);
        Assert.Contains(".WithDescription(\"FixturePlugin decoder\")", generated);
        Assert.Contains(".WithSubcategory(VLCConfigSubcategory.SUBCAT_INPUT_ACODEC)", generated);
        Assert.Contains(".WithOpenCallback(&DecoderOpen)\n            .WithCloseCallback(&DecoderClose);", generated);
        Assert.Contains("instance.InternalOpen(decoderPtr, &DecodeCallback, &DecoderFlushCallback) == 0;", generated);
        Assert.Contains("GetInstance(decoderPtr).InternalDecode(framePtr);", generated);
        Assert.Contains("if (!opened)", generated);
    }

    [Fact]
    public void GeneratedDemuxer_RegistersOpenAndClose()
    {
        var generated = Generate(
            "VLCDemuxBase",
            "protected override bool OnOpen(VLCDemuxContext context) => true; protected override bool Demux() => false;");

        Assert.Contains(".WithCapability(\"demux\")", generated);
        Assert.Contains(".WithDescription(\"FixturePlugin demuxer\")", generated);
        Assert.Contains(".WithSubcategory(VLCConfigSubcategory.SUBCAT_INPUT_DEMUX)", generated);
        Assert.Contains(".WithOpenCallback(&DemuxOpen)\n            .WithCloseCallback(&DemuxClose);", generated);
        Assert.Contains("return new FixturePlugin().InternalOpen(demuxPtr);", generated);
        Assert.Contains("VLCDemuxBase.InternalClose(demuxPtr);", generated);
    }

    [Fact]
    public void GeneratedConfiguration_ExposesTypedPrefixTrimmedProperties()
    {
        var generated = Generate(
            "VLCVideoFilterBase",
            "protected override void ProcessFrame(VLCLR.VLCFrame frame) { }",
            """
            [VLCConfig("fixture-enabled", VLCConfigType.Bool, Default = true)]
            [VLCConfig("fixture-count", VLCConfigType.Integer, Default = 42)]
            [VLCConfig("fixture-opacity", VLCConfigType.Float, Default = 0.75f)]
            [VLCConfig("fixture-name", VLCConfigType.String, Default = "demo")]
            """);

        Assert.Contains("protected PluginConfiguration Config => new(Context.NativePtr);", generated);
        Assert.Contains("public bool Enabled => _values.GetBool(\"fixture-enabled\", true);", generated);
        Assert.Contains("public long Count => _values.GetInteger(\"fixture-count\", 42L);", generated);
        Assert.Contains("public float Opacity => _values.GetFloat(\"fixture-opacity\", 0.75f);", generated);
        Assert.Contains("public string? Name => _values.GetString(\"fixture-name\", \"demo\");", generated);
    }

    private static string Generate(string baseType, string implementation, string attributes = "")
    {
        var source = $$"""
            using VLCLR.Plugin;

            namespace GeneratorFixture;

            [VLCModule("fixture")]
            {{attributes}}
            public partial class FixturePlugin : {{baseType}}
            {
                {{implementation}}
            }
            """;

        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(VLCModuleAttribute).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "GeneratorFixture",
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ModuleEntryGenerator().AsSourceGenerator());
        driver = driver.RunGenerators(compilation);

        var result = driver.GetRunResult();
        return result.Results.Single().GeneratedSources.Single().SourceText.ToString().Replace("\r\n", "\n");
    }
}
