namespace Ome.Platform.Ios.Tests.Imports;

/// <summary>
/// The import decisions (#W162): a bad folder is refused before anything is copied, a disk without room is refused with
/// numbers, an interrupted copy keeps its staging folder and resumes, a finished one is renamed into place, and an
/// existing install is never overwritten.
/// </summary>
public sealed class GameImportTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ome-import-tests");

    private static string Source => Path.Combine(Root, "source");

    private static string Games => Path.Combine(Root, "Games");

    private static GameDataValidationResult Valid(string directory) =>
        new(directory, true, [], [], GameDataFingerprint.Empty, GameTitles.Arterial);

    private static GameDataValidationResult Invalid(string directory) =>
        new(directory, false, [new GameDataCheck("index.sys4ini.present", false, "SYS4INI.BIN missing")], [],
            GameDataFingerprint.Empty);

    private static FakeGameImportFileSystem Store(params (string Name, long Length)[] files)
    {
        var store = new FakeGameImportFileSystem().AddDirectory(Source);
        foreach ((string name, long length) in files)
        {
            store.AddFile(Path.Combine(Source, name), length);
        }

        return store;
    }

    [Fact]
    public void BadDataIsRejectedBeforeAnythingIsCopied()
    {
        FakeGameImportFileSystem store = Store(("SYSTEM4.BIN", 14_400));

        GameImportResult result = GameImportPlanner.Plan(Source, Games, store, _ => Invalid(Source));

        Assert.Equal(GameImportOutcome.Rejected, result.Outcome);
        Assert.Equal("index.sys4ini.present", result.Detail);
        Assert.Contains("SYS4INI", result.Message);
        Assert.Empty(store.Copied);
        Assert.False(store.DirectoryExists(Path.Combine(Games, GameTitles.Arterial)));
        Assert.False(store.DirectoryExists(Path.Combine(Games, ".importing-" + GameTitles.Arterial)));
    }

    [Fact]
    public void NotEnoughSpaceIsRefusedWithNumbers()
    {
        FakeGameImportFileSystem store = Store(("DATA1.ALF", 5L * 1024 * 1024 * 1024));
        store.FreeBytes = 100L * 1024 * 1024;

        GameImportResult result = GameImportPlanner.Plan(Source, Games, store, _ => Valid(Source));

        Assert.Equal(GameImportOutcome.Rejected, result.Outcome);
        Assert.Contains("空间不够", result.Message);
        Assert.Contains("GiB", result.Message);
        Assert.StartsWith("space.free=", result.Detail);
        Assert.Empty(store.Copied);
    }

    [Fact]
    public void AnInterruptedCopyKeepsItsStagingFolderAndResumes()
    {
        FakeGameImportFileSystem store = Store(("A.BIN", 4L * 1024 * 1024), ("B.BIN", 8L * 1024 * 1024));
        GameImportResult planned = GameImportPlanner.Plan(Source, Games, store, _ => Valid(Source));
        Assert.Equal(GameImportOutcome.Ready, planned.Outcome);
        GameImportPlan plan = planned.Plan!;

        // The first copy dies after one chunk: A.BIN is complete, B.BIN is not.
        store.FailAfterBytes = 4L * 1024 * 1024;
        GameImportResult interrupted = GameImporter.Run(plan, store, verify: _ => Valid(plan.Staging));

        Assert.Equal(GameImportOutcome.Interrupted, interrupted.Outcome);
        Assert.True(interrupted.CanRetry);
        Assert.True(store.DirectoryExists(plan.Staging));
        Assert.False(store.DirectoryExists(plan.Target));
        Assert.Contains("重试", interrupted.Message);

        // Retry with the fault gone: the finished file is reused, only B.BIN is copied again.
        store.FailAfterBytes = null;
        store.Copied.Clear();
        GameImportResult completed = GameImporter.Run(plan, store, verify: _ => Valid(plan.Staging));

        Assert.Equal(GameImportOutcome.Completed, completed.Outcome);
        Assert.Single(store.Copied);
        Assert.EndsWith("B.BIN", store.Copied[0]);
        Assert.True(store.DirectoryExists(plan.Target));
        Assert.False(store.DirectoryExists(plan.Staging));
        Assert.True(store.FilesUnder(plan.Target).Count == 2, $"expected 2 files, got {store.FilesUnder(plan.Target).Count}");
    }

    [Fact]
    public void ASuccessfulCopyIsRenamedIntoPlaceAndLeavesNoStaging()
    {
        FakeGameImportFileSystem store = Store(("SYSTEM4.BIN", 14_400), ("SYS4INI.BIN", 447_630), ("DATA1.ALF", 1_000));
        GameImportPlan plan = GameImportPlanner.Plan(Source, Games, store, _ => Valid(Source)).Plan!;

        GameImportResult result = GameImporter.Run(plan, store, verify: _ => Valid(plan.Staging));

        Assert.Equal(GameImportOutcome.Completed, result.Outcome);
        Assert.True(store.DirectoryExists(plan.Target));
        Assert.False(store.DirectoryExists(plan.Staging));
        Assert.True(store.FilesUnder(plan.Target).Count == 3, $"expected 3 files, got {store.FilesUnder(plan.Target).Count}");
        Assert.Equal(3, store.Copied.Count);
    }

    [Fact]
    public void AnExistingInstallIsRejectedAndLeftUntouched()
    {
        FakeGameImportFileSystem store = Store(("SYSTEM4.BIN", 14_400), ("SYS4INI.BIN", 447_630));
        string target = Path.Combine(Games, GameTitles.Arterial);
        store.AddDirectory(target).AddFile(Path.Combine(target, "SYSTEM4.BIN"), 14_400);

        GameImportResult result = GameImportPlanner.Plan(Source, Games, store, _ => Valid(Source));

        Assert.Equal(GameImportOutcome.Rejected, result.Outcome);
        Assert.Equal("target.exists", result.Detail);
        Assert.Contains("已经导入过", result.Message);
        Assert.Contains("不会覆盖", result.Message);
        Assert.Empty(store.Copied);
        Assert.True(store.FilesUnder(target).Count == 1, $"expected 1 file, got {store.FilesUnder(target).Count}");
    }

    [Fact]
    public void ANestedSourceFolderIsRejected()
    {
        FakeGameImportFileSystem store = Store(("SYSTEM4.BIN", 14_400));
        store.AddDirectory(Path.Combine(Source, "inner"));

        GameImportResult result = GameImportPlanner.Plan(Source, Games, store, _ => Valid(Source));

        Assert.Equal(GameImportOutcome.Rejected, result.Outcome);
        Assert.Equal("source.nested", result.Detail);
        Assert.Contains("子目录", result.Message);
        Assert.Empty(store.Copied);
    }

    [Fact]
    public void ACopyThatFailsItsOwnVerificationIsNotRenamedIntoPlace()
    {
        FakeGameImportFileSystem store = Store(("SYSTEM4.BIN", 14_400), ("SYS4INI.BIN", 447_630));
        GameImportPlan plan = GameImportPlanner.Plan(Source, Games, store, _ => Valid(Source)).Plan!;

        // The copy validated as the source, but the staged copy is truncated: the 38 checks reject it.
        GameImportResult result = GameImporter.Run(plan, store, verify: staging => staging == plan.Staging ? Invalid(staging) : Valid(staging));

        Assert.Equal(GameImportOutcome.Interrupted, result.Outcome);
        Assert.False(store.DirectoryExists(plan.Target));
        Assert.True(store.DirectoryExists(plan.Staging));
    }

    [Fact]
    public void ThePlanNamesTheWorkAndSizesTheCopy()
    {
        FakeGameImportFileSystem store = Store(("SYSTEM4.BIN", 14_400), ("SYS4INI.BIN", 447_630));

        GameImportPlan plan = GameImportPlanner.Plan(Source, Games, store, _ => Valid(Source)).Plan!;

        Assert.Equal(GameTitles.Arterial, plan.TitleKey);
        Assert.Equal("创刻的脉动（SYS4438）", plan.DisplayName);
        Assert.Equal(462_030, plan.TotalBytes);
        Assert.Equal(462_030 + GameImportPlanner.SpaceMarginBytes, plan.RequiredBytes);
        Assert.Equal(Path.Combine(Games, GameTitles.Arterial), plan.Target);
        Assert.StartsWith(Path.Combine(Games, ".importing-"), plan.Staging);
    }
}
