namespace Ome.Platform.Ios.Tests;

/// <summary>
/// Finding a game's root inside an arbitrarily named folder (#W206): the folder itself, or one level down when the
/// player wrapped the package; the shallowest match wins and an unknown folder is reported as "no header", never skipped.
/// </summary>
public sealed class GameLibraryLayoutTests
{
    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "ome-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Touch(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0x53, 0x59, 0x53, 0x34]);
    }

    [Theory]
    [InlineData("创刻的脉动")]
    [InlineData("母爛漫")]
    [InlineData("My Game (2024)!")]
    public void AnyFolderNameIsFoundAtTheFirstLevel(string name)
    {
        string root = NewRoot();
        try
        {
            string folder = Path.Combine(root, name);
            Touch(Path.Combine(folder, "SYSTEM4.BIN"));

            GameRootLocation location = GameLibraryLayout.FindGameRoot(folder)!;

            Assert.Equal(folder, location.Directory);
            Assert.Equal(string.Empty, location.SubPath);
            Assert.Equal(1, location.Depth);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("pkg", "创刻")]
    [InlineData("我的包", "母爛漫")]
    [InlineData("My Package", "My Game (2024)!")]
    public void AWrapperFolderIsSearchedOneLevelDown(string wrapper, string game)
    {
        string root = NewRoot();
        try
        {
            string wrapperPath = Path.Combine(root, wrapper);
            Touch(Path.Combine(wrapperPath, game, "SYSTEM4.BIN"));

            GameRootLocation location = GameLibraryLayout.FindGameRoot(wrapperPath)!;

            Assert.Equal(Path.Combine(wrapperPath, game), location.Directory);
            Assert.Equal(game, location.SubPath);
            Assert.Equal(2, location.Depth);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TheShallowestMatchWins()
    {
        string root = NewRoot();
        try
        {
            string wrapper = Path.Combine(root, "pkg");
            Touch(Path.Combine(wrapper, "SYSTEM4.BIN"));
            Touch(Path.Combine(wrapper, "inner", "SYSTEM4.BIN"));

            GameRootLocation location = GameLibraryLayout.FindGameRoot(wrapper)!;

            Assert.Equal(wrapper, location.Directory);
            Assert.Equal(1, location.Depth);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TwoLevelsWithoutAHeaderIsNull()
    {
        string root = NewRoot();
        try
        {
            string wrapper = Path.Combine(root, "pkg");
            Touch(Path.Combine(wrapper, "data", "x.bin"));

            Assert.Null(GameLibraryLayout.FindGameRoot(wrapper));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AMissingDirectoryOrAFileIsNull()
    {
        string root = NewRoot();
        try
        {
            Assert.Null(GameLibraryLayout.FindGameRoot(Path.Combine(root, "nope")));
            string file = Path.Combine(root, "a-file");
            File.WriteAllText(file, "x");
            Assert.Null(GameLibraryLayout.FindGameRoot(file));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
