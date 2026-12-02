using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests.GameLibrary;

/// <summary>
/// M5: one source for the sentences and the log line, and a log line that can be read strictly — every attempt carries the
/// session and a 1-based attempt number, because the app log appends across launches.
/// </summary>
public sealed class EngineLaunchTextTests
{
    private static EngineLaunchResult Started() => EngineLaunchResult.Started(EngineLaunchText.Started("aot=True root=arterial"));

    [Fact]
    public void TheGreenSentenceHasTheFixedShape()
        => Assert.Equal("引擎已启动：aot=True root=arterial",
                        EngineLaunchResult.Started(EngineLaunchText.Started("aot=True root=arterial")).Message);

    [Fact]
    public void TheRedSentenceHasTheFixedShape()
    {
        EngineLaunchResult result = EngineLaunchResult.Failed(EngineLaunchText.Failed("引擎镜像里没有入口符号"), "OME");

        Assert.Equal("引擎启动失败：引擎镜像里没有入口符号", result.Message);
        Assert.Equal("引擎启动失败：引擎镜像里没有入口符号（OME）", EngineLaunchText.Display(result));
    }

    [Fact]
    public void TheYellowSentenceIsOneConstantForTheShellAndTheLauncher()
    {
        Assert.StartsWith("引擎未接入：", EngineLaunchText.NotAvailable);
        Assert.Equal(EngineLaunchText.NotAvailable, EngineLauncher.NotAvailableMessage);
    }

    [Fact]
    public void DisplayWithoutADetailIsTheMessageAlone()
        => Assert.Equal(Started().Message, EngineLaunchText.Display(Started()));

    [Fact]
    public void TheLogLineCarriesSessionAndAttemptBeforeTheFreeText()
    {
        string line = EngineLaunchText.LogLine(Started(), "/games/arterial", "20261202T120000Z", 3);

        Assert.StartsWith("launch=started session=20261202T120000Z attempt=3 ", line);
        Assert.Contains("message=引擎已启动：", line);
        Assert.Contains("root=/games/arterial", line);
    }

    [Theory]
    [InlineData("Started", "launch=started")]
    [InlineData("Failed", "launch=failed")]
    [InlineData("NotAvailable", "launch=not-available")]
    public void EveryStatusHasItsToken(string status, string token)
    {
        EngineLaunchResult result = status switch
        {
            "Started" => Started(),
            "Failed" => EngineLaunchResult.Failed("x", "y"),
            _ => EngineLaunchResult.NotAvailable("z"),
        };

        Assert.StartsWith(token, EngineLaunchText.LogLine(result, "/g", "s", 1));
    }

    [Fact]
    public void AttemptsAreNumberedSoTheNewestOneCanBeTaken()
    {
        var log = new List<string>();
        var launcher = new EngineLauncher(_ => EngineStartReport.Started("aot=True"), log.Add, session: "S");

        launcher.Launch("/games/arterial");
        launcher.Launch("/games/arterial");

        Assert.Contains("attempt=1 ", log[0]);
        Assert.Contains("attempt=2 ", log[1]);
        Assert.Contains("session=S ", log[1]);
    }

    [Fact]
    public void TheBootMarksAreTheTwoMachineReadableStages()
    {
        Assert.Equal("stage=engine-entry-enter", EngineBootMarks.EntryEntered);
        Assert.Equal("stage=main-ready", EngineBootMarks.MainReady);
        Assert.Equal("[boot] stage=main-ready session=S", EngineBootMarks.Marker(EngineBootMarks.MainReady, "S"));
    }

    [Fact]
    public void TheSessionIdIsStableWithinAProcessAndOverridable()
    {
        string original = EngineLaunchSession.Id;
        try
        {
            Assert.Equal(original, EngineLaunchSession.Id);

            EngineLaunchSession.Use("FIXED");
            Assert.Equal("FIXED", EngineLaunchSession.Id);

            EngineLaunchSession.Use(null);
            Assert.NotEqual("FIXED", EngineLaunchSession.Id);
        }
        finally
        {
            EngineLaunchSession.Use(original);
        }
    }
}
