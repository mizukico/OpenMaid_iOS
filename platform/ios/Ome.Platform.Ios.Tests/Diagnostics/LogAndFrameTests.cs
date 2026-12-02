using System.IO.Compression;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

public sealed class DiagnosticsLogTests
{
    [Fact]
    public void LinesCarryTimestampLevelAndChannel()
    {
        using var fixture = new DiagnosticsFixture();
        var log = new DiagnosticsLog(Path.Combine(fixture.Container.Home, "log"));
        log.Write(LogLevel.Info, "scene", "SC3050 entered");
        log.Write(LogLevel.Warning, "text", "no font family");
        log.Write(LogLevel.Error, "assets", "SYS4INI.BIN missing");
        log.Close();

        string text = File.ReadAllText(log.CurrentPath);
        Assert.Contains("INFO scene: SC3050 entered", text, StringComparison.Ordinal);
        Assert.Contains("WARN text: no font family", text, StringComparison.Ordinal);
        Assert.Contains("ERROR assets: SYS4INI.BIN missing", text, StringComparison.Ordinal);
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z "),
                       text);
    }

    [Fact]
    public void ExceptionsCarryTheirStackTrace()
    {
        using var fixture = new DiagnosticsFixture();
        var log = new DiagnosticsLog(Path.Combine(fixture.Container.Home, "log"));
        Exception error;
        try
        {
            throw new InvalidOperationException("the frame was refused");
        }
        catch (Exception caught)
        {
            error = caught;
        }
        log.WriteException(LogLevel.Error, "frame", error, "capture 3");
        log.Close();

        string text = File.ReadAllText(log.CurrentPath);
        Assert.Contains("capture 3: System.InvalidOperationException: the frame was refused", text, StringComparison.Ordinal);
        Assert.Contains("   at ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RotationStaysWithinTheGenerationCount()
    {
        using var fixture = new DiagnosticsFixture();
        string directory = Path.Combine(fixture.Container.Home, "log");
        var log = new DiagnosticsLog(directory, maxTotalBytes: 64 * 1024, generations: 3);
        string padding = new('x', 900);
        for (int index = 0; index < 400; index++) log.Write(LogLevel.Info, "loop", padding);
        log.Close();

        string[] files = Directory.GetFiles(directory, "log-*.txt");
        Assert.True(files.Length <= 3, $"kept {files.Length} generations");
        long total = files.Sum(file => new FileInfo(file).Length);
        Assert.True(total <= 64 * 1024 + 4096, $"kept {total} bytes");
    }

    [Fact]
    public void LinesBelowTheMinimumLevelAreDroppedBeforeTheDisk()
    {
        using var fixture = new DiagnosticsFixture();
        string directory = Path.Combine(fixture.Container.Home, "log");
        var log = new DiagnosticsLog(directory, minimumLevel: LogLevel.Warning);
        log.Info("quiet", "not written");
        log.Warning("loud", "written");
        log.Close();

        string text = File.ReadAllText(log.CurrentPath);
        Assert.DoesNotContain("not written", text, StringComparison.Ordinal);
        Assert.Contains("written", text, StringComparison.Ordinal);
    }
}

public sealed class CrashRecorderTests
{
    [Fact]
    public void OneRecordPerProcessCarriesBuildDataAndScene()
    {
        using var fixture = new DiagnosticsFixture();
        var scene = new SceneSnapshot("SC3050", "adv", "3", "$3$SC3050.BIN");
        var recorder = new CrashRecorder(Path.Combine(fixture.Container.Home, "crash"), fixture.Stamp, () => scene);

        Assert.True(recorder.Record("unhandled-exception", new InvalidOperationException("boom"), "startup"));
        Assert.False(recorder.Record("unhandled-exception", new InvalidOperationException("second")));

        string text = File.ReadAllText(recorder.FilePath);
        Assert.Contains("crash kind=unhandled-exception", text, StringComparison.Ordinal);
        Assert.Contains("build=20261205-1a2b3c4+ci@2026-12-05T04:10:22Z", text, StringComparison.Ordinal);
        Assert.Contains("data=SYS4438/v2.00/APPEND01-03", text, StringComparison.Ordinal);
        Assert.Contains("last-scene=", text, StringComparison.Ordinal);
        Assert.Contains("script=$3$SC3050.BIN", text, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", text, StringComparison.Ordinal);
        // The limits of what iOS lets us record are stated where the reader looks for a missing record.
        Assert.Contains("SIGKILL", text, StringComparison.Ordinal);
    }
}

public sealed class FrameIndexTests
{
    private static FrameCaptureInfo Capture(int seq, IReadOnlyList<string> layers,
                                            IReadOnlyList<string>? missing = null)
        => new()
        {
            Seq = seq,
            Trigger = CaptureTrigger.Manual,
            Scene = new SceneSnapshot("SC3050", "adv", "3", "$3$SC3050.BIN"),
            LayerOrder = ["bg", "chara", "fx", "ui", "text"],
            LayersWritten = layers,
            LayersMissing = missing ?? [],
            ViewportWidth = 1280,
            ViewportHeight = 720,
            Scale = 2,
            DrawCallCount = 12,
            CapturedAtUtc = new DateTimeOffset(2026, 12, 5, 4, 12, 3, TimeSpan.Zero),
        };

    private static void WriteFrame(string root, int seq, IReadOnlyList<string> layers, bool withShot = true)
    {
        string directory = Path.Combine(root, "frames", seq.ToString("0000"));
        Directory.CreateDirectory(directory);
        if (withShot) File.WriteAllText(Path.Combine(directory, "shot.png"), "png");
        foreach (string layer in layers) File.WriteAllText(Path.Combine(directory, $"pass-{layer}.png"), "png");
        File.WriteAllText(Path.Combine(directory, "drawtrace.jsonl"), "{\"i\":1}\n");
    }

    [Fact]
    public void ManifestHoldsTheContractsFields()
    {
        using var fixture = new DiagnosticsFixture();
        string root = Path.Combine(fixture.Container.Home, "diag");
        Directory.CreateDirectory(root);
        WriteFrame(root, 1, ["bg", "chara"]);

        FrameIndex.WriteManifest(root, Capture(1, ["bg", "chara"], ["fx"]), fixture.Stamp);
        string manifest = File.ReadAllText(Path.Combine(root, "frames", "0001", "manifest.json"));

        Assert.Contains("\"seq\": 1", manifest, StringComparison.Ordinal);
        Assert.Contains("\"trigger\": \"manual\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"build\": \"20261205-1a2b3c4+ci@2026-12-05T04:10:22Z\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"script\": \"$3$SC3050.BIN\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"file\": \"pass-bg.png\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"layers_missing\": [", manifest, StringComparison.Ordinal);
        Assert.Contains("\"fx\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"shot\": \"shot.png\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"draw_calls\"", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void AFrameMissingAFileIsReportedIncomplete()
    {
        using var fixture = new DiagnosticsFixture();
        string root = Path.Combine(fixture.Container.Home, "diag");
        Directory.CreateDirectory(root);
        // The frontend wrote the manifest's layers but not the composited shot: the frame must not read as whole.
        WriteFrame(root, 1, ["bg"], withShot: false);
        FrameIndex.WriteManifest(root, Capture(1, ["bg"]), fixture.Stamp);

        IReadOnlyList<FrameValidation> frames = FrameIndex.Scan(root);

        Assert.Single(frames);
        Assert.False(frames[0].Complete);
        Assert.Contains("shot.png", frames[0].Missing);
    }

    [Fact]
    public void PruneKeepsTheNewestFrames()
    {
        using var fixture = new DiagnosticsFixture();
        string root = Path.Combine(fixture.Container.Home, "diag");
        Directory.CreateDirectory(root);
        for (int seq = 1; seq <= 5; seq++)
        {
            WriteFrame(root, seq, ["bg"]);
            FrameIndex.WriteManifest(root, Capture(seq, ["bg"]), fixture.Stamp);
        }

        IReadOnlyList<int> pruned = FrameIndex.Prune(root, maxFrames: 2);

        Assert.Equal([1, 2, 3], pruned);
        Assert.Equal([4, 5], FrameIndex.Scan(root).Select(frame => frame.Seq));
    }

    [Fact]
    public void IndexListsEveryFrameAndCountsCompleteness()
    {
        using var fixture = new DiagnosticsFixture();
        string root = Path.Combine(fixture.Container.Home, "diag");
        Directory.CreateDirectory(root);
        WriteFrame(root, 1, ["bg"]);
        FrameIndex.WriteManifest(root, Capture(1, ["bg"]), fixture.Stamp);
        WriteFrame(root, 2, ["bg"], withShot: false);
        FrameIndex.WriteManifest(root, Capture(2, ["bg"]), fixture.Stamp);

        string path = FrameIndex.WriteIndex(root, fixture.Stamp,
                                            [new SaveFingerprint("SAVE0001.BIN", 12, "abc123")]);
        string index = File.ReadAllText(path);

        Assert.Contains("\"schema\": \"v1\"", index, StringComparison.Ordinal);
        Assert.Contains("\"frames\": 2", index, StringComparison.Ordinal);
        Assert.Contains("\"complete\": 1", index, StringComparison.Ordinal);
        Assert.Contains("\"incomplete\": 1", index, StringComparison.Ordinal);
        Assert.Contains("\"sha256\": \"abc123\"", index, StringComparison.Ordinal);
        Assert.DoesNotContain("SAVE0001.BIN\":", index.Replace("\"name\": \"SAVE0001.BIN\"", ""),
                              StringComparison.Ordinal);
    }
}
