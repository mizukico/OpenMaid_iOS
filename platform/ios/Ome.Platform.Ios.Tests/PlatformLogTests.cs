namespace Ome.Platform.Ios.Tests;

public sealed class PlatformLogTests
{
    [Fact]
    public void Write_RecordsLevelChannelAndText()
    {
        using var container = new TestContainer();
        string directory = Path.Combine(container.Home, "logs");
        var log = new PlatformLog(directory);

        log.Info("startup", "engine ready");
        log.Warning("text", "no font family");
        log.Error("assets", "SYS4INI.BIN missing");
        log.Close();

        string text = File.ReadAllText(log.FilePath);
        Assert.Contains("[INFO] startup: engine ready", text, StringComparison.Ordinal);
        Assert.Contains("[WARNING] text: no font family", text, StringComparison.Ordinal);
        Assert.Contains("[ERROR] assets: SYS4INI.BIN missing", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_MirrorsEveryLineToTheHost()
    {
        using var container = new TestContainer();
        var mirrored = new List<string>();
        var log = new PlatformLog(Path.Combine(container.Home, "logs"), mirror: (_, line) => mirrored.Add(line));

        log.Info("startup", "hello");

        Assert.Single(mirrored);
        Assert.Contains("hello", mirrored[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Write_RotatesToASingleOlderFilePastTheCap()
    {
        using var container = new TestContainer();
        var log = new PlatformLog(Path.Combine(container.Home, "logs"), maxBytes: 1024);
        string padding = new('x', 160);
        for (int index = 0; index < 40; index++) log.Info("loop", padding);
        log.Close();

        Assert.True(File.Exists(log.FilePath));
        Assert.True(File.Exists(log.FilePath + ".1"));
        // The folder holds at most two generations, so a long session cannot fill the container.
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(log.FilePath)!).Length);
    }

    [Fact]
    public void Write_RefusesANameThatIsAPath()
    {
        using var container = new TestContainer();
        Assert.ThrowsAny<ArgumentException>(
            () => new PlatformLog(Path.Combine(container.Home, "logs"), fileName: "nested/ome.log"));
    }
}

public sealed class AtomicFileWriterTests
{
    [Fact]
    public void WriteAllText_ReplacesTheWholeFileAndLeavesNoStagingFile()
    {
        using var container = new TestContainer();
        string path = Path.Combine(container.Home, "Saves", "profile.toml");
        AtomicFileWriter.WriteAllText(path, "first = 1\n");
        Assert.Equal("first = 1\n", File.ReadAllText(path));

        AtomicFileWriter.WriteAllText(path, "second = 2\n");
        Assert.Equal("second = 2\n", File.ReadAllText(path));

        string[] entries = Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!);
        Assert.Equal([path], entries);
    }

    [Fact]
    public void WriteAllBytes_KeepsTheBytesExactly()
    {
        using var container = new TestContainer();
        string path = Path.Combine(container.Home, "Saves", "SAVE.BIN");
        byte[] bytes = [0x00, 0x41, 0xFF, 0x0A, 0x0D];

        AtomicFileWriter.WriteAllBytes(path, bytes);

        Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}
