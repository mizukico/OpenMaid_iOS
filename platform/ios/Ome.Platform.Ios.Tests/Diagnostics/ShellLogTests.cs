namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The run log (#W188): one file under <c>Documents/OpenMaidLogs</c> with the stamp name, lines appended as they happen,
/// a bounded in-memory tail for the status page, and a failed write that never escapes.
/// </summary>
public sealed class ShellLogTests
{
    private static string NewDocuments()
    {
        string documents = Path.Combine(Path.GetTempPath(), "ome-shelllog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(documents);
        return documents;
    }

    [Fact]
    public void TheLogLivesInOpenMaidLogsWithTheStampName()
    {
        string documents = NewDocuments();
        try
        {
            DateTimeOffset now = new(2026, 12, 3, 9, 15, 0, TimeSpan.Zero);
            ShellLog log = ShellLog.Create(documents, now);

            Assert.Equal(Path.Combine(documents, ShellLog.FolderName, "shell-20261203-091500.log"), log.Path);
            Assert.True(File.Exists(log.Path));
            Assert.Matches(@"^shell-\d{8}-\d{6}\.log$", Path.GetFileName(log.Path));
            Assert.Contains("openmaid shell log started", File.ReadAllText(log.Path));
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void AppendedLinesReachTheFileAndTheTail()
    {
        string documents = NewDocuments();
        try
        {
            ShellLog log = ShellLog.Create(documents, DateTimeOffset.UnixEpoch);
            log.Append("first");
            log.Append("second");
            log.Append("third");

            Assert.Equal(["second", "third"], log.Tail(2));
            string text = File.ReadAllText(log.Path);
            Assert.Contains("first", text);
            Assert.Contains("third", text);
            Assert.True(log.SizeBytes > 0);
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void TheTailStaysBoundedAndKeepsTheNewest()
    {
        string documents = NewDocuments();
        try
        {
            ShellLog log = ShellLog.Create(documents, DateTimeOffset.UnixEpoch);
            for (int index = 0; index < ShellLog.RingLimit + 25; index++)
            {
                log.Append($"line {index}");
            }

            IReadOnlyList<string> tail = log.Tail(40);

            Assert.Equal(40, tail.Count);
            Assert.Equal($"line {ShellLog.RingLimit + 24}", tail[^1]);
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void AnUnwritableFileKeepsTheLineInTheTailAndReportsZeroBytes()
    {
        string documents = NewDocuments();
        try
        {
            ShellLog log = ShellLog.Create(documents, DateTimeOffset.UnixEpoch);
            Directory.Delete(Path.Combine(documents, ShellLog.FolderName), recursive: true);

            log.Append("after the folder vanished");

            Assert.Contains("after the folder vanished", log.Tail(1));
            Assert.Equal(0, log.SizeBytes);
        }
        finally
        {
            if (Directory.Exists(documents))
            {
                Directory.Delete(documents, recursive: true);
            }
        }
    }
}
