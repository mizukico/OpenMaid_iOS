namespace Ome.Platform.Ios.Tests;

public sealed class AppActivationTests
{
    [Fact]
    public void NewAppRunsAndMayWrite()
    {
        var activation = new AppActivation();
        Assert.Equal(AppActivationState.Created, activation.State);
        Assert.True(activation.CanAdvanceFrames);
        Assert.True(activation.CanWriteFiles);
    }

    [Fact]
    public void SuspendingRunsOnTheFirstBackgroundEntryOnly()
    {
        var activation = new AppActivation();
        int suspends = 0;
        activation.Suspending += () => suspends++;
        activation.Activate();

        activation.EnterBackground();
        activation.EnterBackground();

        Assert.Equal(1, suspends);
        Assert.Equal(AppActivationState.Background, activation.State);
    }

    [Fact]
    public void FramesStopInTheBackgroundAndWritesDoNot()
    {
        var activation = new AppActivation();
        activation.Activate();
        activation.EnterBackground();

        Assert.False(activation.CanAdvanceFrames);
        // iOS may still let a suspended app finish a write, and a save begun before suspension is worth keeping.
        Assert.True(activation.CanWriteFiles);
    }

    [Fact]
    public void ResumedRunsOnlyAfterASuspension()
    {
        var activation = new AppActivation();
        int resumes = 0;
        activation.Resumed += () => resumes++;

        activation.Activate();
        Assert.Equal(0, resumes);

        activation.EnterBackground();
        activation.Activate();
        Assert.Equal(1, resumes);
        Assert.Equal(AppActivationState.Foreground, activation.State);
    }

    [Fact]
    public void InactiveIsStillOnScreen()
    {
        var activation = new AppActivation();
        activation.Activate();
        activation.Deactivate();

        Assert.Equal(AppActivationState.Inactive, activation.State);
        Assert.True(activation.CanAdvanceFrames);
        Assert.True(activation.CanWriteFiles);
    }

    [Fact]
    public void ResumedAlsoRunsWhenAnInterruptionEnds()
    {
        // iOS stops the audio driver and the renderer on focus out and starts them again on focus in, so coming back
        // from an interruption asks the host for the same work as coming back from the background.
        var activation = new AppActivation();
        int resumes = 0;
        activation.Resumed += () => resumes++;
        activation.Activate();
        activation.Deactivate();

        activation.Activate();

        Assert.Equal(1, resumes);
        Assert.Equal(AppActivationState.Foreground, activation.State);
    }

    [Fact]
    public void ATerminatedAppTakesNoFurtherStateChanges()
    {
        var activation = new AppActivation();
        int suspends = 0, resumes = 0;
        activation.Suspending += () => suspends++;
        activation.Resumed += () => resumes++;
        activation.Activate();
        activation.Terminate();

        activation.EnterBackground();
        activation.Activate();

        Assert.Equal(AppActivationState.Terminated, activation.State);
        Assert.False(activation.CanWriteFiles);
        Assert.Equal(0, suspends);
        Assert.Equal(0, resumes);
    }

    [Fact]
    public void OneFailingSuspendingHandlerDoesNotStopTheOthers()
    {
        var activation = new AppActivation();
        bool second = false;
        activation.Suspending += () => throw new InvalidOperationException("save failed");
        activation.Suspending += () => second = true;
        activation.Activate();

        activation.EnterBackground();

        // The flush that has to happen on suspension is not the failing handler's hostage.
        Assert.True(second);
    }
}
