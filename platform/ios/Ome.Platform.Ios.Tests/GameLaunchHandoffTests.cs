using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The shell → engine hand-off of the game root (#W225). The shell and the engine run in one process, so the shell's
/// choice cannot travel through the command line: these tests pin what the slot accepts, what it refuses and what it
/// says, because a root the engine cannot use must never be handed over.
/// </summary>
public sealed class GameLaunchHandoffTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ome-handoff-" + Guid.NewGuid().ToString("N"));

    public GameLaunchHandoffTests()
    {
        Directory.CreateDirectory(_root);
        GameLaunchHandoff.Clear();
    }

    public void Dispose()
    {
        GameLaunchHandoff.Clear();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not a test result.
        }
    }

    private string Install(params string[] files)
    {
        string folder = Path.Combine(_root, "Games", "真机几何");
        Directory.CreateDirectory(folder);
        foreach (string file in files)
        {
            File.WriteAllBytes(Path.Combine(folder, file), [0x53, 0x59, 0x53, 0x34, 0x34, 0x33, 0x38, 0x20]);
        }

        return folder;
    }

    [Fact]
    public void AnInstallWithTheCatalogIsHandedOverAsAnAbsolutePath()
    {
        string folder = Install("SYSTEM4.BIN", "SYS4INI.BIN");

        bool accepted = GameLaunchHandoff.HandOver(folder, GameLaunchSource.Library,
            out GameLaunchRequest request, out string problem);

        Assert.True(accepted, problem);
        Assert.Equal(string.Empty, problem);
        Assert.Equal(GameLaunchSource.Library, request.Source);
        Assert.Equal("library", request.SourceName);
        Assert.Equal(Path.GetFullPath(folder), request.GameRoot);
        Assert.Equal(request, GameLaunchHandoff.Pending);
        Assert.Equal(Path.GetFullPath(folder), GameLaunchHandoff.GameRoot);
    }

    [Fact]
    public void TheBootRouteIsNamedInTheLogToken()
    {
        string folder = Install("SYS4INI.BIN");
        Assert.True(GameLaunchHandoff.HandOver(folder, GameLaunchSource.Boot, out GameLaunchRequest request, out _));
        Assert.Equal("boot", request.SourceName);
    }

    [Fact]
    public void AnEmptyRootIsRefused()
    {
        Assert.False(GameLaunchHandoff.HandOver("   ", GameLaunchSource.Library, out _, out string problem));
        Assert.Contains("empty", problem, StringComparison.OrdinalIgnoreCase);
        Assert.Null(GameLaunchHandoff.Pending);
    }

    [Fact]
    public void ARelativeRootIsRefused()
    {
        Assert.False(GameLaunchHandoff.HandOver(@"Games\真机几何", GameLaunchSource.Library, out _, out string problem));
        Assert.Contains("absolute", problem, StringComparison.OrdinalIgnoreCase);
        Assert.Null(GameLaunchHandoff.GameRoot);
    }

    [Fact]
    public void AMissingRootIsRefused()
    {
        Assert.False(GameLaunchHandoff.HandOver(Path.Combine(_root, "nope"), GameLaunchSource.Library, out _, out string problem));
        Assert.Contains("does not exist", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AFolderWithoutTheCatalogIsRefused()
    {
        // The device's real mistake: a folder the player copied that is not an install (no SYSTEM4.BIN/SYS4INI.BIN).
        string folder = Install("foo.exe");
        Assert.False(GameLaunchHandoff.HandOver(folder, GameLaunchSource.Library, out _, out string problem));
        Assert.Contains("SYS4INI.BIN", problem, StringComparison.Ordinal);
        Assert.Null(GameLaunchHandoff.Pending);
    }

    [Fact]
    public void TheCatalogIsFoundThroughTheCaseInsensitiveFallback()
    {
        // Windows copied it as sys4ini.bin: iOS is case-sensitive, but the hand-off must accept the real name.
        string folder = Install("system4.bin", "sys4ini.bin");
        Assert.True(GameLaunchHandoff.HandOver(folder, GameLaunchSource.Library, out GameLaunchRequest request, out _));
        Assert.Equal(Path.GetFullPath(folder), request.GameRoot);
    }

    [Fact]
    public void NoSourceIsRefused()
    {
        string folder = Install("SYS4INI.BIN");
        Assert.False(GameLaunchHandoff.HandOver(folder, GameLaunchSource.None, out _, out string problem));
        Assert.Contains("source", problem, StringComparison.OrdinalIgnoreCase);
        Assert.Null(GameLaunchHandoff.GameRoot);
    }

    [Fact]
    public void ClearForgetsTheHandOff()
    {
        string folder = Install("SYS4INI.BIN");
        Assert.True(GameLaunchHandoff.HandOver(folder, GameLaunchSource.Library, out _, out _));
        GameLaunchHandoff.Clear();
        Assert.Null(GameLaunchHandoff.GameRoot);
        Assert.Null(GameLaunchHandoff.Pending);
    }
}
