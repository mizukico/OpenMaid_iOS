using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests.GameLibrary;

/// <summary>
/// The launcher the shell's four states hang off: every engine answer becomes one of the three fixed sentences, the same
/// result is logged for the device criterion, an exception never reaches the screen, and the bridge slot is taken and
/// released without clobbering a newer registration.
/// </summary>
public sealed class EngineLauncherTests : IDisposable
{
    private readonly IEngineLauncher? _previous = EngineLaunchBridge.Current;

    public void Dispose() => EngineLaunchBridge.Current = _previous;

    private static EngineLauncher Over(Func<string, EngineStartReport> start, List<string>? log = null) =>
        new(start, log is null ? null : log.Add);

    [Fact]
    public void AStartedEngineShowsTheFixedSentenceWithItsIdentifier()
    {
        var launcher = Over(_ => EngineStartReport.Started("aot=True,engine=.NET 10.0.0 (Arm64)"));

        EngineLaunchResult result = launcher.Launch("/games/arterial");

        Assert.Equal(EngineLaunchStatus.Started, result.Status);
        Assert.Equal("引擎已启动：aot=True,engine=.NET 10.0.0 (Arm64)", result.Message);
        Assert.Null(result.Detail);
    }

    [Fact]
    public void AFailedEngineCarriesTheSentenceAndTheTechnicalDetail()
    {
        var launcher = Over(_ => EngineStartReport.Failed("游戏目录不存在：/games/arterial", "DirectoryNotFound"));

        EngineLaunchResult result = launcher.Launch("/games/arterial");

        Assert.Equal(EngineLaunchStatus.Failed, result.Status);
        Assert.Equal("引擎启动失败：游戏目录不存在：/games/arterial", result.Message);
        Assert.Equal("DirectoryNotFound", result.Detail);
    }

    [Fact]
    public void ABuildWithoutAnEngineImageIsTheYellowStateNotAFailure()
    {
        var launcher = Over(_ => EngineStartReport.NotAvailable("aot=False runtime=.NET 10.0.0 entry=managed"));

        EngineLaunchResult result = launcher.Launch("/games/arterial");

        Assert.Equal(EngineLaunchStatus.NotAvailable, result.Status);
        // The shell shows this line verbatim, in yellow; the wording is the shell's, not a second one.
        Assert.Equal(EngineLauncher.NotAvailableMessage, result.Message);
        Assert.StartsWith("引擎未接入：", result.Message);
    }

    [Fact]
    public void AnEntryThatThrowsBecomesAFailureInsteadOfEscaping()
    {
        var launcher = Over(_ => throw new InvalidOperationException("ome_movie_last_error: cannot open"));

        EngineLaunchResult result = launcher.Launch("/games/arterial");

        Assert.Equal(EngineLaunchStatus.Failed, result.Status);
        Assert.Contains("cannot open", result.Message);
        Assert.Equal("InvalidOperationException", result.Detail);
    }

    [Fact]
    public void AnEmptyGameRootIsAFailureRatherThanACrash()
    {
        bool called = false;
        var launcher = Over(_ =>
        {
            called = true;
            return EngineStartReport.Started("unreachable");
        });

        EngineLaunchResult result = launcher.Launch("   ");

        Assert.False(called, "an empty root must not reach the engine");
        Assert.Equal(EngineLaunchStatus.Failed, result.Status);
        Assert.Contains("没有给出游戏目录", result.Message);
    }

    [Fact]
    public void TheLoggedLineIsBuiltFromTheResultTheScreenShows()
    {
        var log = new List<string>();
        var launcher = Over(_ => EngineStartReport.Started("aot=True"), log);

        EngineLaunchResult result = launcher.Launch("/games/arterial");

        string line = Assert.Single(log);
        // One source: the line is built from the very result the screen shows, by the text type.
        Assert.Equal(EngineLaunchText.LogLine(result, "/games/arterial", EngineLaunchSession.Id, 1), line);
        Assert.Contains("launch=started", line);
        Assert.Contains("attempt=1", line);
        Assert.Contains(result.Message, line);
    }

    [Fact]
    public void TheFailedLineCarriesTheDetailForTheDeviceCriterion()
    {
        var log = new List<string>();
        var launcher = Over(_ => throw new System.IO.IOException("dylib missing"), log);

        launcher.Launch("/games/arterial");

        string line = Assert.Single(log);
        Assert.Contains("launch=failed", line);
        Assert.Contains("IOException", line);
    }

    [Fact]
    public void InstallReplacesTheSlotAndDisposeRestoresIt()
    {
        var first = Over(_ => EngineStartReport.Started("first"));
        var second = Over(_ => EngineStartReport.Started("second"));

        using (EngineLaunchRegistration.Install(first))
        {
            Assert.Same(first, EngineLaunchBridge.Current);

            var secondRegistration = EngineLaunchRegistration.Install(second);
            Assert.Same(second, EngineLaunchBridge.Current);

            // Disposing the newer registration puts the earlier launcher back, not an empty slot.
            secondRegistration.Dispose();
            Assert.Same(first, EngineLaunchBridge.Current);
        }

        Assert.Null(EngineLaunchBridge.Current);
    }

    [Fact]
    public void DisposingATwiceIsIdempotentAndRestoresThePreviousLauncher()
    {
        IEngineLauncher? previous = EngineLaunchBridge.Current;
        var launcher = Over(_ => EngineStartReport.Started("only"));

        var registration = EngineLaunchRegistration.Install(launcher);
        registration.Dispose();
        registration.Dispose();

        Assert.Same(previous, EngineLaunchBridge.Current);
    }

    [Fact]
    public void InstallingTwiceKeepsTheLastLauncherUntilItIsRemoved()
    {
        var launcher = Over(_ => EngineStartReport.Started("again"));

        using var one = EngineLaunchRegistration.Install(launcher);
        using var two = EngineLaunchRegistration.Install(launcher);

        Assert.Same(launcher, EngineLaunchBridge.Current);

        two.Dispose();                                        // the no-op registration owns nothing
        Assert.Same(launcher, EngineLaunchBridge.Current);

        one.Dispose();                                        // the owner restores the slot
        Assert.Null(EngineLaunchBridge.Current);
    }
}
