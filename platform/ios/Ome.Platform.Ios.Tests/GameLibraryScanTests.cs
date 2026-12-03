namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The library scan over arbitrary folder names (#W206): the identity is the <c>SYSTEM4.BIN</c> header, extras are
/// ignored and never touched, a wrapped package resolves to its subfolder (shown as the entry's sub-path), an unknown
/// folder is kept and explained, and a missing <c>Games/</c> scans to nothing while being creatable.
/// </summary>
public sealed class GameLibraryScanTests
{
    private static readonly string RealData =
        Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static string NewDocuments()
    {
        string documents = Path.Combine(Path.GetTempPath(), "ome-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(documents);
        return documents;
    }

    private static string Games(string documents) => Path.Combine(documents, "Games");

    private static void Touch(string path, byte[]? bytes = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes ?? [0x53, 0x59, 0x53, 0x34]);
    }

    /// <summary>A validator that only looks for the two files it needs, like the real one, and reports the given work.</summary>
    private static GameDataValidationResult TwoFilesOnly(string directory, string titleKey) =>
        new(directory,
            File.Exists(Path.Combine(directory, "SYSTEM4.BIN")) && File.Exists(Path.Combine(directory, "SYS4INI.BIN")),
            [], [], GameDataFingerprint.Empty, titleKey);

    [Theory]
    [InlineData("创刻的脉动", GameTitles.Arterial)]
    [InlineData("母爛漫", GameTitles.Madou)]
    [InlineData("My Game (2024)!", GameTitles.Arterial)]
    public void AnyFolderNameIsRecognisedByTheHeader(string name, string titleKey)
    {
        string documents = NewDocuments();
        try
        {
            string folder = Path.Combine(Games(documents), name);
            Touch(Path.Combine(folder, "SYSTEM4.BIN"));
            Touch(Path.Combine(folder, "SYS4INI.BIN"));

            IReadOnlyList<GameLibraryEntry> entries = GameLibrary.ScanDocuments(
                documents, validate: path => TwoFilesOnly(path, titleKey));

            GameLibraryEntry entry = Assert.Single(entries);
            Assert.True(entry.Ok);
            Assert.Equal(titleKey, entry.TitleKey);
            Assert.Equal(titleKey, entry.Id);
            Assert.Equal(string.Empty, entry.SubPath);
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void AWrappedPackageIsResolvedAndItsSubPathIsKept()
    {
        string documents = NewDocuments();
        try
        {
            string wrapper = Path.Combine(Games(documents), "我的包");
            Touch(Path.Combine(wrapper, "创刻", "SYSTEM4.BIN"));
            Touch(Path.Combine(wrapper, "创刻", "SYS4INI.BIN"));

            GameLibraryEntry entry = Assert.Single(
                GameLibrary.ScanDocuments(documents, validate: path => TwoFilesOnly(path, GameTitles.Arterial)));

            Assert.True(entry.Ok);
            Assert.Equal(Path.Combine(wrapper, "创刻"), entry.Directory);
            Assert.Equal("创刻", entry.SubPath);
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void ExtraFilesAreIgnoredAndNeverTouched()
    {
        string documents = NewDocuments();
        try
        {
            string folder = Path.Combine(Games(documents), "整包");
            Touch(Path.Combine(folder, "SYSTEM4.BIN"));
            Touch(Path.Combine(folder, "SYS4INI.BIN"));
            Touch(Path.Combine(folder, "foo.exe"));
            Touch(Path.Combine(folder, "bar.dll"));
            Touch(Path.Combine(folder, "patch_backup", "x.bin"));
            Touch(Path.Combine(folder, "Manual", "a.txt"));

            GameLibraryEntry entry = Assert.Single(
                GameLibrary.ScanDocuments(documents, validate: path => TwoFilesOnly(path, GameTitles.Arterial)));

            Assert.True(entry.Ok);
            // The scanner reads named files only; the extras are still there, byte for byte.
            Assert.True(File.Exists(Path.Combine(folder, "foo.exe")));
            Assert.True(File.Exists(Path.Combine(folder, "patch_backup", "x.bin")));
            Assert.True(File.Exists(Path.Combine(folder, "Manual", "a.txt")));
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void AnUnknownFolderIsKeptAndExplained()
    {
        string documents = NewDocuments();
        try
        {
            string folder = Path.Combine(Games(documents), "随便起个名字");
            Directory.CreateDirectory(folder);

            GameLibraryEntry entry = Assert.Single(GameLibrary.ScanDocuments(documents));

            Assert.False(entry.Ok);
            Assert.Equal(string.Empty, entry.TitleKey);
            Assert.Equal("identity.system4.present", entry.FailedChecks[0]);
            Assert.Contains("没有 SYSTEM4.BIN", entry.UserMessage);
            Assert.Contains("SYS4438", entry.UserMessage);
            Assert.Contains("SYS4443", entry.UserMessage);
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void AMissingGamesFolderScansToNothingAndCanBeCreated()
    {
        string documents = NewDocuments();
        try
        {
            Assert.Empty(GameLibrary.ScanDocuments(documents));

            Assert.True(GameLibrary.EnsureGamesRoot(documents));
            Assert.True(Directory.Exists(Games(documents)));

            // Calling it again is harmless: the player's folders are untouched.
            Touch(Path.Combine(Games(documents), "mine", "SYSTEM4.BIN"));
            Assert.True(GameLibrary.EnsureGamesRoot(documents));
            Assert.True(File.Exists(Path.Combine(Games(documents), "mine", "SYSTEM4.BIN")));
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void TheRealInstallPassesWhileCarryingHundredsOfExtraFiles()
    {
        if (!Directory.Exists(RealData) || !File.Exists(Path.Combine(RealData, "SYSTEM4.BIN")))
        {
            return;
        }

        GameDataValidationResult result = GameDataValidator.Validate(RealData);

        Assert.True(result.Ok, string.Join("; ", result.Failed.Select(c => $"{c.Id}: {c.Detail}")));
        // The shipped folder is a whole package: hundreds of files the checks never read (exe, dll, manual, videos).
        Assert.True(Directory.GetFiles(RealData).Length > 400,
            $"expected a whole package, found {Directory.GetFiles(RealData).Length} files");
    }
}
