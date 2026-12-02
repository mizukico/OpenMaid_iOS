namespace Ome.Platform.Ios.Tests;

public sealed class ConsoleLogRedirectTests
{
    [Fact]
    public void ConsoleLinesLandInTheLogAndTheWritersAreRestored()
    {
        using var container = new TestContainer();
        var log = new PlatformLog(Path.Combine(container.Home, "logs"));
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;

        using (ConsoleLogRedirect.Install(log))
        {
            Console.Out.WriteLine("engine says hello");
            // The engine writes fragments and bare newlines through Console.Error, not only whole lines.
            Console.Error.Write("warn: ");
            Console.Error.Write("cursor decode failed");
            Console.Error.Write('\n');
        }

        Assert.Same(originalOut, Console.Out);
        Assert.Same(originalError, Console.Error);
        log.Close();

        string text = File.ReadAllText(log.FilePath);
        Assert.Contains("[INFO] [console] engine says hello", text, StringComparison.Ordinal);
        Assert.Contains("[WARNING] [console] warn: cursor decode failed", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        using var container = new TestContainer();
        var log = new PlatformLog(Path.Combine(container.Home, "logs"));
        var redirect = ConsoleLogRedirect.Install(log);

        redirect.Dispose();
        redirect.Dispose();

        log.Close();
    }
}
