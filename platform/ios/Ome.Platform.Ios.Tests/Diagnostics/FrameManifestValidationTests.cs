using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The runtime's half of the split: the frontend writes <c>manifest.json</c>, the runtime <b>checks</b> it. These tests
/// give it manifests the frontend would never write on purpose, and require the problem to be named.
/// </summary>
public sealed class FrameManifestValidationTests
{
    private static (string Root, int Seq) Prepare(DiagnosticsFixture fixture, int seq = 1)
    {
        string root = Path.Combine(fixture.Container.Home, "diag");
        Directory.CreateDirectory(Path.Combine(root, "frames", seq.ToString("0000")));
        string folder = Path.Combine(root, "frames", seq.ToString("0000"));
        File.WriteAllText(Path.Combine(folder, "shot.png"), "png");
        File.WriteAllText(Path.Combine(folder, "pass-bg.png"), "png");
        File.WriteAllText(Path.Combine(folder, "drawtrace.jsonl"), "{\"i\":1}\n");
        return (root, seq);
    }

    [Fact]
    public void AMissingManifestIsReportedNotThrown()
    {
        using var fixture = new DiagnosticsFixture();
        (string root, int seq) = Prepare(fixture);

        FrameValidation validation = FrameIndex.ValidateFrame(root, seq);

        Assert.False(validation.Complete);
        Assert.Contains("manifest.json", validation.Missing);
    }

    [Fact]
    public void AMissingContractFieldIsAnError()
    {
        using var fixture = new DiagnosticsFixture();
        (string root, int seq) = Prepare(fixture);
        FrontendManifest.Write(root, seq, ["bg"], stamp: fixture.Stamp, omitField: "build");

        FrameValidation validation = FrameIndex.ValidateFrame(root, seq);

        Assert.False(validation.Complete);
        Assert.Contains(validation.Errors, error => error.Contains("'build'", StringComparison.Ordinal));
        Assert.Empty(validation.Missing);
    }

    [Fact]
    public void ALayerBothDrawnAndMissingIsAContradiction()
    {
        using var fixture = new DiagnosticsFixture();
        (string root, int seq) = Prepare(fixture);
        // "bg" is in the engine's layer order and also claimed absent: the pass images could not be read as evidence.
        FrontendManifest.Write(root, seq, ["bg"], stamp: fixture.Stamp, layersMissing: ["bg"]);

        FrameValidation validation = FrameIndex.ValidateFrame(root, seq);

        Assert.False(validation.Complete);
        Assert.Contains(validation.Errors,
                        error => error.Contains("'bg'", StringComparison.Ordinal)
                                 && error.Contains("layers_missing", StringComparison.Ordinal));
    }

    [Fact]
    public void ASeqThatDoesNotMatchItsFolderIsAnError()
    {
        using var fixture = new DiagnosticsFixture();
        (string root, int seq) = Prepare(fixture);
        FrontendManifest.Write(root, seq, ["bg"], stamp: fixture.Stamp);

        // Rewrite the manifest's seq so it disagrees with frames/0001.
        string path = Path.Combine(root, "frames", "0001", "manifest.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"seq\": 1", "\"seq\": 7"));
        FrameValidation validation = FrameIndex.ValidateFrame(root, seq);

        Assert.False(validation.Complete);
        Assert.Contains(validation.Errors, error => error.Contains("does not match", StringComparison.Ordinal));
    }

    [Fact]
    public void AFileTheManifestNamesButTheFolderLacksIsMissing()
    {
        using var fixture = new DiagnosticsFixture();
        (string root, int seq) = Prepare(fixture);
        FrontendManifest.Write(root, seq, ["bg", "chara"], stamp: fixture.Stamp);
        // The frontend claimed a character layer but wrote no image for it.
        File.Delete(Path.Combine(root, "frames", "0001", "pass-chara.png"));

        FrameValidation validation = FrameIndex.ValidateFrame(root, seq);

        Assert.False(validation.Complete);
        Assert.Contains("pass-chara.png", validation.Missing);
    }
}
