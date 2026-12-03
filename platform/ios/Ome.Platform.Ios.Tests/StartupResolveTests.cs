using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The two roots must be one: the engine reads the same <c>&lt;Documents&gt;/Games</c> the shell imports into, finds an install by
/// its content rather than its folder name, and uses the root the launching shell passed when there is one (W223: on the
/// device the engine looked under <c>Application Support</c> while the shell listed the game under <c>Documents</c>).
/// </summary>
public sealed class StartupResolveTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "resolve-" + Guid.NewGuid().ToString("N"));
    private readonly IosSandboxLayout _layout;

    public StartupResolveTests()
    {
        Directory.CreateDirectory(_home);
        var environment = new PlatformEnvironment(_home, Path.GetTempPath(), _home);
        _layout = new IosSandboxLayout(environment);
        Directory.CreateDirectory(_layout.Folder(SandboxFolder.Games));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_home, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static byte[] Magic(string header) =>
        System.Text.Encoding.ASCII.GetBytes(header).Concat(new byte[] { 0x0b }).Concat(new byte[32]).ToArray();

    private string Install(string relative, string system4 = "SYSTEM4.BIN", string magic = "SYS4438 ")
    {
        string folder = Path.Combine(_layout.Folder(SandboxFolder.Games), relative);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, system4), Magic(magic));
        File.WriteAllBytes(Path.Combine(folder, "SYS4INI.BIN"), new byte[16]);
        return folder;
    }

    private static AnyCaseNameResolver Exact()
    {
        var resolver = new AnyCaseNameResolver(namesMatchExactly: true);
        resolver.ExistsProbe = path =>
        {
            string directory = Path.GetDirectoryName(path)!;
            string name = Path.GetFileName(path);
            return Directory.Exists(directory)
                   && Directory.EnumerateFileSystemEntries(directory)
                       .Select(Path.GetFileName)
                       .Any(entry => string.Equals(entry, name, StringComparison.Ordinal));
        };
        return resolver;
    }

    private StartupDecision Resolve(string? shellRoot = null, string? requested = null) =>
        StartupResolver.Resolve(_layout.Folder(SandboxFolder.Games), shellRoot, requested, _layout.ProfilePath, Exact());

    [Fact]
    public void TheGamesFolderIsTheShellsDocumentsFolder()
    {
        Assert.Equal(Path.Combine(_layout.DocumentsRoot, "Games"), _layout.Folder(SandboxFolder.Games));
        Assert.EndsWith(Path.Combine("Documents", "Games"), _layout.Folder(SandboxFolder.Games), StringComparison.Ordinal);
        // The engine's own state stays app-private: only the imported data moved to Documents.
        Assert.Contains("Application Support", _layout.ProfilePath("arterial"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheUsersArterialFolderIsFoundByScanUnderDocuments()
    {
        string folder = Install("arterial");

        StartupDecision decision = Resolve();

        Assert.Equal(StartupOutcome.Start, decision.Outcome);
        Assert.Equal("scan", decision.Source);
        Assert.Equal(folder, decision.Root);
        Assert.Contains("--game-root", decision.Arguments);
        Assert.Contains(folder, decision.Arguments);
        Assert.Contains("work=arterial", decision.LogLine);
    }

    [Fact]
    public void AnotherFolderNameIsJustAsGood()
    {
        string folder = Install("我的游戏");

        StartupDecision decision = Resolve();

        Assert.True(decision.CanStart);
        Assert.Equal(folder, decision.Root);
    }

    [Fact]
    public void AnInstallOneLevelDeeperIsFound()
    {
        string folder = Install(Path.Combine("downloads", "ome"));

        StartupDecision decision = Resolve();

        Assert.True(decision.CanStart);
        Assert.Equal(folder, decision.Root);
    }

    [Fact]
    public void ALowercaseSystemFileIsFoundAndTheDiskNameIsUsed()
    {
        string folder = Install("arterial", system4: "system4.bin");

        StartupDecision decision = Resolve();

        Assert.True(decision.CanStart);
        Assert.Equal(folder, decision.Root);
    }

    [Fact]
    public void TheShellsGameRootIsAdoptedAsGiven()
    {
        // The shell knows the root it showed the player; the engine must not look anywhere else.
        string elsewhere = Path.Combine(_home, "Documents", "Games2", "arterial");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllBytes(Path.Combine(elsewhere, "SYSTEM4.BIN"), Magic("SYS4438 "));
        File.WriteAllBytes(Path.Combine(elsewhere, "SYS4INI.BIN"), new byte[16]);

        StartupDecision decision = Resolve(shellRoot: elsewhere);

        Assert.True(decision.CanStart);
        Assert.Equal("shell-arg", decision.Source);
        Assert.Equal(elsewhere, decision.Root);
        Assert.Contains(elsewhere, decision.Arguments);
    }

    [Fact]
    public void AnIncompleteShellRootStaysOnTheGuidanceScreen()
    {
        string half = Path.Combine(_home, "Documents", "Games2", "half");
        Directory.CreateDirectory(half);

        StartupDecision decision = Resolve(shellRoot: half);

        Assert.Equal(StartupOutcome.NoGame, decision.Outcome);
        Assert.Equal("shell-arg-incomplete", decision.Detail);
        Assert.Equal("shell-arg", decision.Source);
        Assert.Contains("SYS4INI.BIN", decision.LogLine);
    }

    [Fact]
    public void NoDataAnywhereIsAGuidanceScreenRatherThanAFailure()
    {
        StartupDecision decision = Resolve();

        Assert.Equal(StartupOutcome.NoGame, decision.Outcome);
        Assert.Equal("games-missing", decision.Detail);
        Assert.Equal("none", decision.Source);
        Assert.Contains("还没有导入游戏数据", decision.Message);
    }

    [Fact]
    public void TheLaunchLineSaysWhichRootAndWhereItCameFrom()
    {
        Install("arterial");

        StartupDecision scan = Resolve();
        Assert.Equal(1, scan.GamesCount);
        Assert.Equal("scan", scan.Source);

        StartupDecision shell = Resolve(shellRoot: scan.Root);
        Assert.Equal("shell-arg", shell.Source);
        Assert.Equal(1, shell.GamesCount);
    }
}
