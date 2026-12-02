namespace SpikeCore.Tests;

/// <summary>
/// The bundle probes' platform-independent half: the pack scan, the write-per-layout probe and the loose-file record.
/// The two device FAILs of 2026-12-02 were both caused by an unknown app directory — one threw
/// <c>ArgumentException</c> out of the report, one wrote to the working directory and reported success — so the rule
/// pinned here is: an unknown directory is a readable failure, and every write names the absolute path it used.
/// </summary>
public sealed class BundleProbesTests
{
    /// <summary>A throwaway directory with an executable path inside it, shaped like a real app bundle.</summary>
    private sealed class TempApp : IDisposable
    {
        public TempApp(string? name = null)
        {
            Root = Path.Combine(Path.GetTempPath(), name ?? "openmaid-ios-spike-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Executable = Path.Combine(Root, "OpenMaidSpike");
        }

        public string Root { get; }

        public string Executable { get; }

        public AppLocation Location => AppLocation.Resolve(Executable, engineReportedResDirectory: "");

        public void AddPack(string fileName, int bytes)
        {
            string path = Path.Combine(Root, fileName);
            File.WriteAllBytes(path, new byte[bytes]);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory must not turn a green run red.
            }
        }
    }

    [Fact]
    public void AnUnknownAppDirectoryFailsThePackProbeWithTheReason()
    {
        var result = BundleProbes.PackPresent(AppLocation.Unresolved("the executable named no directory"));

        Assert.False(result.Ok);
        Assert.Equal("bundle.pack-present", result.Name);
        Assert.Contains("app directory is unknown", result.Detail);
        Assert.Contains("the executable named no directory", result.Detail);
    }

    [Fact]
    public void AnUnknownAppDirectoryFailsTheWriteProbeInsteadOfWritingSomewhere()
    {
        var result = BundleProbes.WritePerLayout(AppLocation.Unresolved("no executable path"));

        Assert.False(result.Ok);
        Assert.Contains("app directory is unknown", result.Detail);
        // The old code wrote probe-write.txt into the process's working directory; nothing may appear here now.
        Assert.False(File.Exists(Path.Combine(Directory.GetCurrentDirectory(), BundleProbes.WriteProbeFileName)));
    }

    [Fact]
    public void AnEmptyAppDirectoryIsAFailureThatNamesTheDirectory()
    {
        using var app = new TempApp();

        var result = BundleProbes.PackPresent(app.Location);

        Assert.False(result.Ok);
        Assert.Contains(app.Root.Replace('\\', '/'), result.Detail.Replace('\\', '/'));
        Assert.Contains("no .pck", result.Detail);
    }

    [Fact]
    public void APackIsReportedWithItsNameAndSize()
    {
        using var app = new TempApp();
        app.AddPack("data.pck", 3);

        var result = BundleProbes.PackPresent(app.Location);

        Assert.True(result.Ok, result.Detail);
        Assert.Contains("1 pack(s)", result.Detail);
        Assert.Contains("data.pck 3 bytes", result.Detail);
    }

    [Fact]
    public void EveryPackIsListedWhenThereAreSeveral()
    {
        using var app = new TempApp();
        app.AddPack("b.pck", 5);
        app.AddPack("a.pck", 7);

        var result = BundleProbes.PackPresent(app.Location);

        Assert.True(result.Ok, result.Detail);
        Assert.Contains("2 pack(s)", result.Detail);
        // Sorted, so two runs of the same device produce the same line.
        Assert.True(result.Detail.IndexOf("a.pck 7 bytes", StringComparison.Ordinal)
                    < result.Detail.IndexOf("b.pck 5 bytes", StringComparison.Ordinal), result.Detail);
    }

    [Fact]
    public void TheWriteProbeWritesIntoTheAppDirectoryAndRemovesTheFile()
    {
        using var app = new TempApp();

        var result = BundleProbes.WritePerLayout(app.Location);

        Assert.True(result.Ok, result.Detail);
        string expected = Path.Combine(app.Root, BundleProbes.WriteProbeFileName);
        // The audit reads this line by "target=": it must name the absolute path that was written. The app directory
        // keeps POSIX separators (it comes from the device's path shape), so the comparison normalises both sides.
        string normalizedDetail = result.Detail.Replace('\\', '/');
        Assert.Contains($"target={expected.Replace('\\', '/')}", normalizedDetail);
        Assert.Contains(expected.Replace('\\', '/'), result.Detail.Replace('\\', '/'));
        // The layout the probe judged against is the same one the detector reports for this path.
        AppLayout expectedLayout = LayoutDetector.Detect(app.Executable, app.Root);
        Assert.Contains($"layout={expectedLayout}", result.Detail);
        Assert.False(File.Exists(expected), "the probe must remove its own file");
    }

    [Fact]
    public void AReadOnlySystemBundleIsNotAFailureWhenItRefusesTheWrite()
    {
        // A system install's bundle is read-only, and that is the expected answer, not a defect. The probe cannot make a
        // directory read-only on every host, so this pins the expectation itself.
        Assert.False(LayoutDetector.ExpectsWritableBundle(AppLayout.SystemBundle));
        Assert.True(LayoutDetector.ExpectsWritableBundle(AppLayout.LiveContainer));
        Assert.True(LayoutDetector.ExpectsWritableBundle(AppLayout.Desktop));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyDirectoryIsRefusedByTheScan(string directory)
        => Assert.ThrowsAny<ArgumentException>(() => BundleProbes.PacksIn(directory));

    [Fact]
    public void ARelativeDirectoryIsRefusedByTheScan()
        => Assert.Throws<ArgumentException>(() => BundleProbes.PacksIn("relative/dir"));

    [Fact]
    public void AMissingDirectoryIsRefusedByTheScan()
        => Assert.Throws<DirectoryNotFoundException>(() => BundleProbes.PacksIn(
            Path.Combine(Path.GetTempPath(), "openmaid-missing-" + Guid.NewGuid().ToString("N"))));

    [Fact]
    public void TheLooseFileRecordSaysWhyItCouldNotLook()
    {
        string detail = BundleProbes.LooseFileDetail(AppLocation.Unresolved("no executable path"), "Main.tscn");

        Assert.Contains("app directory is unknown", detail);
        Assert.Contains("no executable path", detail);
    }

    [Fact]
    public void TheLooseFileRecordNamesThePathItLookedAt()
    {
        using var app = new TempApp();

        string detail = BundleProbes.LooseFileDetail(app.Location, "Main.tscn");

        Assert.Contains("no loose Main.tscn", detail);
        Assert.Contains("inside the .pck", detail);
        Assert.Contains(app.Root.Replace('\\', '/'), detail.Replace('\\', '/'));
    }

    [Fact]
    public void TheLooseFileRecordNoticesARemapStub()
    {
        using var app = new TempApp();
        File.WriteAllText(Path.Combine(app.Root, "Main.tscn.remap"), "");

        string detail = BundleProbes.LooseFileDetail(app.Location, "Main.tscn");

        Assert.Contains("Main.tscn.remap", detail);
        Assert.Contains("how an exported project stores it", detail);
    }

    [Fact]
    public void NeedsDirectoryAlwaysFailsWithTheReason()
    {
        var result = BundleProbes.NeedsDirectory("bundle.read-vfs", AppLocation.Unresolved("no path"));

        Assert.False(result.Ok);
        Assert.Equal("bundle.read-vfs", result.Name);
        Assert.Contains("no path", result.Detail);
    }
}
