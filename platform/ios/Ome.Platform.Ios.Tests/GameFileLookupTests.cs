using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The read-side case fallback (#W207): an exact name is opened as-is, a name the disk wrote in another case is opened
/// under its **real** name, two case variants are an ambiguity (never a choice), and a prefixed script name works too.
/// </summary>
/// <remarks>
/// The fake file system below is deliberately **case-sensitive**, like iOS: on this Windows host a case-insensitive
/// <see cref="File.Exists(string)"/> would make the fallback look unnecessary and the test would pass for the wrong reason.
/// </remarks>
public sealed class GameFileLookupTests
{
    private sealed class CaseSensitiveFiles(params string[] names) : IGameFileSystem
    {
        public bool FileExists(string path) =>
            names.Contains(Path.GetFileName(path), StringComparer.Ordinal);

        public IReadOnlyList<string> EnumerateFiles(string other) => names;
    }

    [Fact]
    public void AnExactNameIsOpenedWithoutAnyFallback()
    {
        var files = new CaseSensitiveFiles("DATA1.ALF");
        var lookup = new GameFileLookup("/game", files);

        GameFileMatch match = lookup.Find("DATA1.ALF");

        Assert.True(match.Found);
        Assert.True(match.Exact);
        Assert.False(match.UsedFallback);
        Assert.Null(match.Note);
        Assert.Equal("DATA1.ALF", match.Name);
    }

    [Theory]
    [InlineData("data1.alf")]
    [InlineData("Data1.Alf")]
    public void AFileInAnotherCaseIsOpenedUnderItsRealName(string diskName)
    {
        var files = new CaseSensitiveFiles(diskName);
        var lookup = new GameFileLookup("/game", files);

        GameFileMatch match = lookup.Find("DATA1.ALF");

        Assert.True(match.Found);
        Assert.False(match.Exact);
        Assert.True(match.UsedFallback);
        // The path carries the name the disk reported, never the name we were asked for.
        Assert.Equal(diskName, Path.GetFileName(match.Path));
        Assert.Equal(diskName, match.Name);
        Assert.Equal($"case-insensitive match used: {diskName}", match.Note);
    }

    [Fact]
    public void TheConstructedNameWouldFailOnACaseSensitiveSystem()
    {
        var files = new CaseSensitiveFiles("data1.alf");
        var lookup = new GameFileLookup("/game", files);

        // The name the format writes does not exist on an iOS-like file system…
        Assert.False(files.FileExists(Path.Combine("/game", "DATA1.ALF")));
        // …which is why the lookup opens the real one instead.
        GameFileMatch match = lookup.Find("DATA1.ALF");
        Assert.True(files.FileExists(match.Path!));
    }

    [Fact]
    public void TwoCaseVariantsAreAnAmbiguityAndNeitherIsChosen()
    {
        var files = new CaseSensitiveFiles("DATA1.ALF", "data1.alf");
        var lookup = new GameFileLookup("/game", files);

        GameFileMatch match = lookup.Find("DATA1.ALF");

        // The exact name exists here, so it wins — the ambiguity only appears when the exact probe misses.
        Assert.True(match.Exact);
        Assert.Equal("DATA1.ALF", match.Name);

        // A lookup that must fall back (the requested name matches neither variant exactly) sees both: no choice.
        var fallback = new GameFileLookup("/game", new CaseSensitiveFiles("DATA1.ALF", "data1.alf"));
        GameFileMatch ambiguous = fallback.Find("Data1.Alf");
        Assert.False(ambiguous.Found);
        Assert.True(ambiguous.IsAmbiguous);
        Assert.Contains("DATA1.ALF", ambiguous.Note);
        Assert.Contains("data1.alf", ambiguous.Note);
        Assert.Contains("ambiguous", ambiguous.Note);
    }

    [Fact]
    public void APrefixedScriptNameAlsoFallsBack()
    {
        var files = new CaseSensitiveFiles("$1$sc0000.bin");
        var lookup = new GameFileLookup("/game", files);

        GameFileMatch match = lookup.Find("$1$SC0000.BIN");

        Assert.True(match.Found);
        Assert.Equal("$1$sc0000.bin", match.Name);
        Assert.Equal("$1$sc0000.bin", Path.GetFileName(match.Path));
    }

    [Fact]
    public void AMissingNameIsAMiss()
    {
        var lookup = new GameFileLookup("/game", new CaseSensitiveFiles("DATA1.ALF"));

        GameFileMatch match = lookup.Find("DATA2.ALF");

        Assert.False(match.Found);
        Assert.False(match.IsAmbiguous);
        Assert.Null(match.Path);
    }
}
