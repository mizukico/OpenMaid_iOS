using System.IO.Compression;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

public sealed class DiagnosticsBundleTests
{
    private static void WriteFrame(string root, int seq, int payloadBytes, bool incompressible = false)
    {
        string directory = Path.Combine(root, "frames", seq.ToString("0000"));
        Directory.CreateDirectory(directory);
        byte[] payload = new byte[payloadBytes];
        if (incompressible) Random.Shared.NextBytes(payload);
        File.WriteAllBytes(Path.Combine(directory, "shot.png"), payload);
        File.WriteAllText(Path.Combine(directory, "manifest.json"),
                          $"{{\"seq\":{seq},\"shot\":\"shot.png\",\"layer_order\":[\"bg\"]}}");
    }

    [Fact]
    public void BundleHoldsThePackagesFilesUnderItsOwnFolder()
    {
        using var fixture = new DiagnosticsFixture();
        string root = Path.Combine(fixture.Container.Home, "diag");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "build.txt"), fixture.Stamp.ToFileText());
        WriteFrame(root, 1, 4096);

        BundleResult result = DiagnosticsBundle.Create(root, Path.Combine(fixture.Container.Home, "exports"),
                                                       fixture.Stamp);

        Assert.True(File.Exists(result.Path));
        using ZipArchive zip = ZipFile.OpenRead(result.Path);
        string[] names = zip.Entries.Select(entry => entry.FullName).ToArray();
        Assert.Contains("Diagnostics/build.txt", names);
        Assert.Contains("Diagnostics/frames/0001/shot.png", names);
        Assert.Contains("Diagnostics/index.json", names);
        // Nothing outside the package folder: no game data, no exports.
        Assert.All(names, name => Assert.StartsWith("Diagnostics/", name, StringComparison.Ordinal));
    }

    [Fact]
    public void TheZipStaysUnderTheCeilingByDroppingOldestFramesFirst()
    {
        using var fixture = new DiagnosticsFixture();
        string root = Path.Combine(fixture.Container.Home, "diag");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "build.txt"), fixture.Stamp.ToFileText());
        // Random bytes: a PNG of zeros compresses away and would never exercise the ceiling.
        for (int seq = 1; seq <= 4; seq++) WriteFrame(root, seq, 400 * 1024, incompressible: true);

        BundleResult result = DiagnosticsBundle.Create(root, Path.Combine(fixture.Container.Home, "exports"),
                                                       fixture.Stamp, maxBytes: 1024 * 1024);

        Assert.True(new FileInfo(result.Path).Length <= 1024 * 1024);
        Assert.NotEmpty(result.Summary.DroppedFrames);
        // The newest frame is never the one dropped.
        using ZipArchive zip = ZipFile.OpenRead(result.Path);
        string[] names = zip.Entries.Select(entry => entry.FullName).ToArray();
        Assert.Contains("Diagnostics/frames/0004/shot.png", names);
        Assert.DoesNotContain("Diagnostics/frames/0001/shot.png", names);
        // And the omission is stated, not silent.
        using Stream indexStream = zip.GetEntry("Diagnostics/index.json")!.Open();
        using var reader = new StreamReader(indexStream);
        string index = reader.ReadToEnd();
        Assert.Contains("\"bundle\"", index, StringComparison.Ordinal);
        Assert.Contains("\"dropped_frames\"", index, StringComparison.Ordinal);
    }

    [Fact]
    public void ASavesContentNeverEntersTheBundle()
    {
        using var fixture = new DiagnosticsFixture();
        string root = Path.Combine(fixture.Container.Home, "diag");
        string saves = Path.Combine(fixture.Container.Home, "saves");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(saves);
        // The user's progress, in bytes nobody outside their device should receive.
        byte[] secret = "SAVE-DATA-THAT-MUST-NOT-LEAVE-THE-DEVICE"u8.ToArray();
        File.WriteAllBytes(Path.Combine(saves, "SAVE0001.BIN"), secret);
        File.WriteAllText(Path.Combine(root, "build.txt"), fixture.Stamp.ToFileText());

        IReadOnlyList<SaveFingerprint> fingerprints = SaveFingerprint.Collect([saves]);
        BundleResult result = DiagnosticsBundle.Create(root, Path.Combine(fixture.Container.Home, "exports"),
                                                       fixture.Stamp, fingerprints);

        Assert.Single(fingerprints);
        Assert.Equal(secret.Length, fingerprints[0].Bytes);
        Assert.Equal(64, fingerprints[0].Sha256.Length);
        using ZipArchive zip = ZipFile.OpenRead(result.Path);
        Assert.DoesNotContain(zip.Entries, entry => entry.FullName.EndsWith("SAVE0001.BIN", StringComparison.Ordinal));
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using Stream stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            Assert.DoesNotContain("MUST-NOT-LEAVE", System.Text.Encoding.UTF8.GetString(memory.ToArray()),
                                  StringComparison.Ordinal);
        }
    }
}

public sealed class DiagnosticsSessionTests
{
    [Fact]
    public void StartCreatesTheVisiblePackageUnderDocuments()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();

        // The Files app can only show Documents, so that is where the package must be.
        Assert.True(SandboxPathPolicy.IsWithin(session.Root, fixture.Layout.DocumentsRoot));
        Assert.True(Directory.Exists(session.Root));
        Assert.True(Directory.Exists(session.ExportDirectory));

        string build = File.ReadAllText(Path.Combine(session.Root, "build.txt"));
        Assert.StartsWith("build=", build, StringComparison.Ordinal);
        Assert.Contains("\ndata=SYS4438/v2.00/APPEND01-03", build, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePackageAndItsLogSitAtTheFilesAppVisiblePath()
    {
        using var fixture = new DiagnosticsFixture();
        string[] logs;
        string root;
        using (DiagnosticsSession session = fixture.Session())
        {
            // The path is fixed rather than configurable per build, because a support request tells the user to drag
            // exactly "Documents/OpenMaidLogs" out of the Files app: a rename would make that instruction false while
            // every other assertion still passed.
            string folder = Path.Combine(fixture.Layout.DocumentsRoot, "OpenMaidLogs");
            Assert.Equal(Path.Combine(folder, "Diagnostics"), session.Root);
            Assert.Equal(Path.Combine(folder, "exports"), session.ExportDirectory);

            // The log a user is told to hand over is the one inside that folder, not the app-private copy under Library.
            session.Log.Write(LogLevel.Info, "test", "visible-log-line");
            root = session.Root;
            logs = Directory.GetFiles(root, "log-*.txt");
            Assert.Single(logs);
        }

        // The writer holds the file open (Windows refuses a second reader), so the content is checked after the session
        // closed it; closing writes nothing away, which is the point.
        Assert.Contains("visible-log-line", File.ReadAllText(logs[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void AttachingAGameRewritesTheDataLine()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();
        Assert.True(session.Enabled);

        session.AttachGame("SYS4443/v1.00");

        string build = File.ReadAllText(Path.Combine(session.Root, "build.txt"));
        Assert.Contains("data=SYS4443/v1.00", build, StringComparison.Ordinal);
        Assert.DoesNotContain("SYS4438", build, StringComparison.Ordinal);
    }

    [Fact]
    public void ScenesAreJournaledAndTheSamplerAsksForAFrameEveryNth()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();

        for (int index = 1; index <= 4; index++)
        {
            session.RecordScene(SceneSnapshot.FromScript($"$3$SC{index:0000}.BIN", "adv", "3"));
            Assert.False(session.TryTakeCaptureRequest(out _), "a capture was requested too early");
        }
        session.RecordScene(SceneSnapshot.FromScript("$3$SC0005.BIN", "adv", "3"));

        Assert.True(session.TryTakeCaptureRequest(out CaptureRequest request));
        Assert.Equal(CaptureTrigger.SceneChange, request.Trigger);
        Assert.Equal(1, request.Seq);
        Assert.True(Directory.Exists(Path.Combine(session.Root, "frames", "0001")));

        string scene = File.ReadAllText(Path.Combine(session.Root, "scene.txt"));
        Assert.Contains("script=$3$SC0005.BIN", scene, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAssertionOutranksAPendingSamplerCapture()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();
        session.RequestCapture(CaptureTrigger.SceneChange, "sampler");
        session.RecordAssertion("text layout produced no glyphs");

        Assert.True(session.TryTakeCaptureRequest(out CaptureRequest request));
        Assert.Equal(CaptureTrigger.Assert, request.Trigger);
        Assert.Contains("no glyphs", request.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void EndFrameValidatesTheFrontendManifestAndUpdatesTheIndex()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();
        // The frontend decides to capture and asks the runtime for the directory (IDiagnosticsHost.NextFrameDirectory
        // is the same path through BeginFrame).
        Assert.True(session.BeginFrame(out CaptureRequest request, CaptureTrigger.Manual, "user asked"));

        string folder = Path.Combine(session.Root, "frames", request.FolderName);
        File.WriteAllText(Path.Combine(folder, "shot.png"), "png");
        File.WriteAllText(Path.Combine(folder, "pass-bg.png"), "png");
        File.WriteAllText(Path.Combine(folder, "drawtrace.jsonl"), "{\"i\":1}\n");
        // The manifest is the frontend's to write; the runtime only reads it back.
        FrontendManifest.Write(session.Root, request.Seq, ["bg"], layerOrder: ["bg"],
                               layersMissing: ["chara", "fx", "ui", "text"], stamp: fixture.Stamp);

        session.EndFrame(new FrameCaptureInfo
        {
            Seq = request.Seq,
            Trigger = request.Trigger,
            Scene = SceneSnapshot.FromScript("$3$SC3050.BIN", "adv", "3"),
            LayerOrder = ["bg", "chara", "fx", "ui", "text"],
            LayersWritten = ["bg"],
            LayersMissing = ["chara", "fx", "ui", "text"],
            ViewportWidth = 1280,
            ViewportHeight = 720,
            DrawCallCount = 1,
            Reason = request.Reason,
        });

        Assert.True(File.Exists(Path.Combine(folder, "manifest.json")));
        FrameValidation validation = FrameIndex.ValidateFrame(session.Root, request.Seq);
        Assert.True(validation.Complete, string.Join("; ", validation.Errors));
        string index = File.ReadAllText(Path.Combine(session.Root, "index.json"));
        Assert.Contains("\"seq\": 1", index, StringComparison.Ordinal);
        Assert.Contains("\"complete\": true", index, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInvalidFrontendManifestIsRecordedAsIncompleteNotThrown()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();
        Assert.True(session.BeginFrame(out CaptureRequest request));

        string folder = Path.Combine(session.Root, "frames", request.FolderName);
        File.WriteAllText(Path.Combine(folder, "shot.png"), "png");
        File.WriteAllText(Path.Combine(folder, "drawtrace.jsonl"), "{\"i\":1}\n");
        // A manifest missing the contract's build field: the frame stays, marked, and the game carries on.
        FrontendManifest.Write(session.Root, request.Seq, [], stamp: fixture.Stamp, omitField: "build");

        session.EndFrame(new FrameCaptureInfo
        {
            Seq = request.Seq,
            Trigger = CaptureTrigger.Manual,
            Scene = SceneSnapshot.FromScript("$3$SC3050.BIN", "adv", "3"),
            LayerOrder = ["bg"],
            LayersWritten = [],
            LayersMissing = ["bg"],
            ViewportWidth = 1280,
            ViewportHeight = 720,
            DrawCallCount = 1,
        });

        string index = File.ReadAllText(Path.Combine(session.Root, "index.json"));
        Assert.Contains("\"complete\": false", index, StringComparison.Ordinal);
        Assert.Contains("\"errors\"", index, StringComparison.Ordinal);
        Assert.Contains("'build'", index, StringComparison.Ordinal);
    }

    [Fact]
    public void RetentionKeepsTheFrameCountTheOptionsSet()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();
        for (int index = 1; index <= 5; index++)
        {
            session.RequestCapture(CaptureTrigger.Manual, $"frame {index}");
            Assert.True(session.TryTakeCaptureRequest(out CaptureRequest request));
            string folder = Path.Combine(session.Root, "frames", request.FolderName);
            File.WriteAllText(Path.Combine(folder, "shot.png"), "png");
            session.EndFrame(new FrameCaptureInfo
            {
                Seq = request.Seq,
                Trigger = request.Trigger,
                Scene = SceneSnapshot.FromScript("$3$SC3050.BIN", "adv", "3"),
                LayerOrder = ["bg"],
                LayersWritten = [],
                LayersMissing = ["bg"],
                ViewportWidth = 640,
                ViewportHeight = 480,
                DrawCallCount = 0,
            });
        }

        // MaxFrames is 3 in the fixture, so the two oldest folders are gone and the newest remain.
        Assert.Equal([3, 4, 5], FrameIndex.Scan(session.Root).Select(frame => frame.Seq));
    }

    [Fact]
    public void ExportProducesAZipBesideThePackage()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = fixture.Session();
        session.RecordScene(SceneSnapshot.FromScript("$3$SC3050.BIN", "adv", "3"));

        BundleResult result = session.Export();

        Assert.True(File.Exists(result.Path));
        Assert.StartsWith(fixture.Layout.DocumentsRoot, result.Path, StringComparison.Ordinal);
        using ZipArchive zip = ZipFile.OpenRead(result.Path);
        Assert.Contains(zip.Entries, entry => entry.FullName == "Diagnostics/scene.txt");
        Assert.Contains(zip.Entries, entry => entry.FullName == "Diagnostics/index.json");
    }

    [Fact]
    public void ADisabledPackageCostsNothingAndExportsNothing()
    {
        using var fixture = new DiagnosticsFixture();
        using DiagnosticsSession session = DiagnosticsSession.Create(
            fixture.Layout, fixture.Options with { Enabled = false }, fixture.Stamp);
        session.Start();
        session.RecordScene(SceneSnapshot.FromScript("$3$SC3050.BIN", "adv", "3"));

        Assert.False(session.Enabled);
        Assert.False(Directory.Exists(session.Root));
        Assert.Throws<InvalidOperationException>(() => session.Export());
    }
}
