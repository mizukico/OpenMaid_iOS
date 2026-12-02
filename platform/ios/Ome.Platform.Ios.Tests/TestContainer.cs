using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// One temporary container per test, shaped like the one iOS gives an app: a folder with <c>Library</c> and a separate
/// temporary directory. Everything lives below the host's temporary directory, so no test writes into a real app
/// container, a user's profile, or a game's install.
/// </summary>
public sealed class TestContainer : IDisposable
{
    public TestContainer()
    {
        BaseDirectory = Path.Combine(Path.GetTempPath(), "ome-ios-platform-tests", Guid.NewGuid().ToString("N"));
        Home = Path.Combine(BaseDirectory, "container");
        Temporary = Path.Combine(BaseDirectory, "tmp");
        Bundle = Path.Combine(BaseDirectory, "bundle");
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Temporary);
        Directory.CreateDirectory(Bundle);
        Environment = new PlatformEnvironment(Home, Temporary, Bundle);
    }

    public string BaseDirectory { get; }
    public string Home { get; }
    public string Temporary { get; }
    public string Bundle { get; }
    public PlatformEnvironment Environment { get; }

    public IosSandboxLayout Layout => new(Environment);

    /// <summary>Writes a file, creating its folder, without going through the type under test.</summary>
    public string Write(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(BaseDirectory)) Directory.Delete(BaseDirectory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A failed cleanup must not fail the test whose result is already decided.
        }
    }
}
