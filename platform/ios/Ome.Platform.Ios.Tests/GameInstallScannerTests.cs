using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// Finding the game the user imported: by <c>SYSTEM4.BIN</c>'s magic rather than the folder's name, two levels deep with the
/// shallowest winning, and every lookup case-tolerant the way AGE is — with the case-sensitive semantics of an iOS container
/// simulated, so a Windows host's case-blind file system cannot make the test pass for the wrong reason.
/// </summary>
public sealed class GameInstallScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scan-" + Guid.NewGuid().ToString("N"));

    public GameInstallScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory must not fail a green run.
        }
    }

    private static byte[] Magic(string header) => System.Text.Encoding.ASCII.GetBytes(header).Concat(new byte[] { 0x0b })
        .Concat(new byte[32]).ToArray();

    /// <summary>An install folder with the two files an install needs; names are written exactly as given.</summary>
    private string Install(string relative, string system4Name = "SYSTEM4.BIN", string catalogName = "SYS4INI.BIN",
                           string magic = "SYS4438 ")
    {
        string folder = Path.Combine(_root, relative);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, system4Name), Magic(magic));
        File.WriteAllBytes(Path.Combine(folder, catalogName), new byte[16]);
        return folder;
    }

    /// <summary>
    /// A resolver that behaves like iOS: a name only exists if it is spelled exactly as on disk. This is what keeps the test
    /// honest on Windows, whose file system would match any case.
    /// </summary>
    private static AnyCaseNameResolver Exact(AnyCaseNameResolver? inner = null)
    {
        var resolver = inner ?? new AnyCaseNameResolver(namesMatchExactly: true);
        resolver.ExistsProbe = path =>
        {
            string directory = Path.GetDirectoryName(path)!;
            string name = Path.GetFileName(path);
            if (!Directory.Exists(directory)) return false;
            return Directory.EnumerateFileSystemEntries(directory)
                .Select(Path.GetFileName)
                .Any(entry => string.Equals(entry, name, StringComparison.Ordinal));
        };
        return resolver;
    }

    [Fact]
    public void TheUsersOwnLayoutIsFoundAtDepthOne()
    {
        // The layout measured on the user's phone: Documents/Games/arterial/ with SYSTEM4.BIN and SYS4INI.BIN.
        string folder = Install("arterial");

        GameScanResult scan = GameInstallScanner.Scan(_root, Exact());

        Assert.True(scan.FolderExists);
        GameInstall install = Assert.Single(scan.Installs);
        Assert.Equal(GameWork.Arterial, install.Work);
        Assert.Equal("arterial", install.GameId);
        Assert.Equal(folder, install.Root);
        Assert.Equal(1, install.Depth);
        Assert.EndsWith("SYSTEM4.BIN", install.System4Path, StringComparison.Ordinal);
        Assert.EndsWith("SYS4INI.BIN", install.CatalogPath, StringComparison.Ordinal);
        Assert.Empty(scan.Problems);
    }

    [Fact]
    public void AnyFolderNameIsAcceptedBecauseTheMagicDecides()
    {
        Install("創刻の脈動");

        GameScanResult scan = GameInstallScanner.Scan(_root, Exact());

        GameInstall install = Assert.Single(scan.Installs);
        Assert.Equal(GameWork.Arterial, install.Work);
        Assert.Equal("創刻の脈動", install.GameId);
    }

    [Fact]
    public void MadouIsRecognisedByItsOwnMagic()
    {
        Install("whatever", magic: "SYS4443 ");

        GameInstall install = Assert.Single(GameInstallScanner.Scan(_root, Exact()).Installs);

        Assert.Equal(GameWork.Madou, install.Work);
    }

    [Fact]
    public void OneLevelDeeperIsFoundWhenTheShallowLevelHasNone()
    {
        Install("downloaded/game");

        GameInstall install = Assert.Single(GameInstallScanner.Scan(_root, Exact()).Installs);

        Assert.Equal(2, install.Depth);
        Assert.Equal("game", install.GameId);
    }

    [Fact]
    public void TheShallowestInstallWinsAndTheDeeperOneIsNotLookedAt()
    {
        Install("arterial");
        Install("nested/older");

        GameInstall install = Assert.Single(GameInstallScanner.Scan(_root, Exact()).Installs);

        Assert.Equal(1, install.Depth);
        Assert.Equal("arterial", install.GameId);
    }

    [Fact]
    public void ALowercaseOnDiskNameIsFoundAndTheDiskNameIsWhatGetsOpened()
    {
        // iOS would refuse 'SYSTEM4.BIN' when the file is 'system4.bin'; the lookup must return the disk's spelling.
        Install("arterial", system4Name: "system4.bin", catalogName: "sys4ini.bin");

        GameInstall install = Assert.Single(GameInstallScanner.Scan(_root, Exact()).Installs);

        Assert.EndsWith("system4.bin", install.System4Path, StringComparison.Ordinal);
        Assert.EndsWith("sys4ini.bin", install.CatalogPath, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoNamesDifferingOnlyInCaseAreAProblemNotAChoice()
    {
        // No file spelled exactly 'SYSTEM4.BIN'. Windows cannot hold two names that differ only in case, so the listing is
        // injected the way the device's directory would read: the fallback then finds two and refuses to pick.
        string folder = Path.Combine(_root, "arterial");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "system4.bin"), Magic("SYS4438 "));
        File.WriteAllBytes(Path.Combine(folder, "SYS4INI.BIN"), new byte[16]);
        AnyCaseNameResolver resolver = Exact();
        resolver.ListProbe = directory => string.Equals(directory, folder, StringComparison.OrdinalIgnoreCase)
            ? ["system4.bin", "System4.BIN", "SYS4INI.BIN"]
            : Directory.EnumerateFileSystemEntries(directory);

        GameScanResult scan = GameInstallScanner.Scan(_root, resolver);

        Assert.Empty(scan.Installs);
        Assert.Contains(scan.Problems, problem => problem.Contains("differ only in case"));
    }

    [Fact]
    public void AFolderWithAMagicButNoCatalogIsAProblemNamingTheCatalog()
    {
        string folder = Path.Combine(_root, "half");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "SYSTEM4.BIN"), Magic("SYS4438 "));

        GameScanResult scan = GameInstallScanner.Scan(_root, Exact());

        Assert.Empty(scan.Installs);
        Assert.Contains(scan.Problems, problem => problem.Contains("SYS4INI.BIN is missing"));
    }

    [Fact]
    public void AnUnknownMagicIsAProblemAndNotAnInstall()
    {
        Install("future", magic: "SYS9999 ");

        GameScanResult scan = GameInstallScanner.Scan(_root, Exact());

        Assert.Empty(scan.Installs);
        Assert.Contains(scan.Problems, problem => problem.Contains("not a shipped work"));
    }

    [Fact]
    public void AMissingGamesFolderIsReportedWithoutThrowing()
    {
        GameScanResult scan = GameInstallScanner.Scan(Path.Combine(_root, "absent"), Exact());

        Assert.False(scan.FolderExists);
        Assert.Empty(scan.Installs);
    }

    [Fact]
    public void TheMagicTableIsTheTwoShippedWorks()
    {
        Assert.Equal(GameWork.Arterial, GameInstallScanner.WorkFromMagic(Magic("SYS4438 ")));
        Assert.Equal(GameWork.Madou, GameInstallScanner.WorkFromMagic(Magic("SYS4443 ")));
        Assert.Equal(GameWork.Unknown, GameInstallScanner.WorkFromMagic(Magic("SYS4444 ")));
        Assert.Equal(GameWork.Unknown, GameInstallScanner.WorkFromMagic(new byte[8]));
    }

    [Fact]
    public void TheInstallLineNamesWorkIdAndDepth()
    {
        Install("arterial");

        GameInstall install = GameInstallScanner.Scan(_root, Exact()).Installs[0];

        Assert.Equal($"work=arterial game=arterial depth=1 root={install.Root}", install.Describe());
    }
}
