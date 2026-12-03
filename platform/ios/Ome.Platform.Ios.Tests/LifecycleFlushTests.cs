using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

public sealed class SuspensionFlushTests
{
    [Fact]
    public void OneRequestRunsEveryStepInOrder()
    {
        var flush = new SuspensionFlush();
        var order = new List<string>();
        flush.Register("save", () => order.Add("save"), order: 100);
        flush.Register("cache", () => order.Add("cache"), order: 200);

        Assert.True(flush.Request("test"));
        Assert.Equal(["save", "cache"], order);
        Assert.Equal(1, flush.Requests);
        Assert.Equal(1, flush.Passes);
        Assert.Equal("test", flush.LastReason);
        Assert.False(flush.IsRunning);
    }

    [Fact]
    public void RegisteringTheSameNameReplacesTheStep()
    {
        var flush = new SuspensionFlush();
        int first = 0, second = 0;
        flush.Register("save", () => first++);
        flush.Register("save", () => second++);

        flush.Request("test");

        Assert.Equal(0, first);
        Assert.Equal(1, second);
    }

    [Fact]
    public void ARequestMadeDuringAPassIsFoldedIntoOneMorePass()
    {
        // The realistic shape: saving asks for a flush again (a log line, a nested state change). It must not recurse
        // without bound, and the second request must not be lost.
        var flush = new SuspensionFlush();
        int runs = 0;
        flush.Register("save", () =>
        {
            runs++;
            if (runs < 100) flush.Request("nested");
        });

        flush.Request("outer");

        // The pass loop is bounded at three, so a step that always re-requests cannot spin forever. Each of the three
        // passes asks once as well, which is where the request count comes from; the request made during the last pass
        // is reported rather than silently dropped.
        Assert.Equal(3, flush.Passes);
        Assert.Equal(3, runs);
        Assert.Equal(4, flush.Requests);
        Assert.Equal(3, flush.Coalesced);
    }

    [Fact]
    public void AFailingStepDoesNotStopTheOthers()
    {
        var flush = new SuspensionFlush();
        bool saved = false;
        flush.Register("broken", () => throw new IOException("disk full"), order: 10);
        flush.Register("save", () => saved = true, order: 20);

        flush.Request("test");

        Assert.True(saved);
        Assert.Equal(1, flush.FailedSteps);
        Assert.False(flush.IsRunning);
    }

    [Fact]
    public void ConcurrentRequestsNeverRunAStepTwiceAtOnce()
    {
        var flush = new SuspensionFlush();
        int inside = 0;
        int overlaps = 0;
        flush.Register("save", () =>
        {
            if (Interlocked.Increment(ref inside) > 1) Interlocked.Increment(ref overlaps);
            Thread.Sleep(5);
            Interlocked.Decrement(ref inside);
        });

        Parallel.For(0, 8, index => flush.Request($"thread-{index}"));

        // Several callers, one schedule: steps never overlap, and no request is dropped silently.
        Assert.Equal(0, overlaps);
        Assert.Equal(8, flush.Requests);
        Assert.True(flush.Passes >= 1);
        Assert.False(flush.IsRunning);
    }

    [Fact]
    public void AFlushReportsAStepFailureThroughItsLog()
    {
        var lines = new List<string>();
        var flush = new SuspensionFlush((level, line) => lines.Add($"{level}:{line}"));
        flush.Register("broken", () => throw new UnauthorizedAccessException("denied"));

        flush.Request("test");

        Assert.Contains(lines, line => line.Contains("flush step 'broken' failed", StringComparison.Ordinal));
    }

    [Fact]
    public void TwoSuspensionCallsInTheSameSecondNeverLeaveHalfAFile()
    {
        // The real device shape: Godot's paused notification, focus loss and iOS's own background notification can all
        // land inside one second. Whatever the count, the save must never be observable half-written, and two passes
        // must never write at the same time.
        using var container = new TestContainer();
        string directory = Path.Combine(container.BaseDirectory, "saves");
        string path = Path.Combine(directory, "SAVE0001.BIN");
        string content = new string('A', 256 * 1024);

        var flush = new SuspensionFlush();
        int inside = 0, overlaps = 0, writes = 0;
        var stepErrors = new List<string>();
        flush.Register("game-save", () =>
        {
            if (Interlocked.Increment(ref inside) > 1) Interlocked.Increment(ref overlaps);
            try
            {
                AtomicFileWriter.WriteAllText(path, content);
                Interlocked.Increment(ref writes);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The flush swallows these, so the test records them itself: a step that failed would otherwise look
                // like an overlap on the next pass (its counter would never be decremented).
                lock (stepErrors) stepErrors.Add(error.GetType().Name);
            }
            finally
            {
                Interlocked.Decrement(ref inside);
            }
        }, order: 100);

        // A reader that samples the save while the flushes run: a torn write would show as a short/long file.
        var torn = new List<int>();
        bool stop = false;
        var reader = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                try
                {
                    // Share everything, or the rename that replaces the save would be blocked on Windows (a POSIX host
                    // renames over an open file without complaint; the test must not depend on which it is).
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                                      FileShare.ReadWrite | FileShare.Delete);
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    int length = (int)memory.Length;
                    if (length != 0 && length != content.Length)
                        lock (torn) torn.Add(length);
                }
                catch (IOException)
                {
                    // Absent, or being replaced by the rename: the reader simply looks again.
                }
                // Sample, do not starve the writer: a burst of reads can keep the destination handle occupied long
                // enough to exhaust the rename's retries on Windows.
                Thread.Sleep(1);
                // Sampling is paced: a tight loop holds the destination open on Windows almost continuously, which makes
                // the writer exhaust its retries and fail with a sharing violation no POSIX host would report. The check
                // only needs to cover several passes, not every microsecond of one.
                Thread.Sleep(1);
            }
        }) { IsBackground = true };
        reader.Start();

        Parallel.For(0, 2, index => flush.Request($"same-second-{index}"));
        flush.Request("same-second-duplicate");

        Volatile.Write(ref stop, true);
        reader.Join();

        Assert.Equal(0, overlaps);
        Assert.Empty(stepErrors);
        Assert.True(writes >= 1);
        Assert.Empty(torn);
        Assert.Equal(content, File.ReadAllText(path));
        // The folder holds exactly the save: no .tmp left behind by an interrupted pass.
        Assert.Equal(["SAVE0001.BIN"],
                     Directory.GetFiles(directory).Select(file => Path.GetFileName(file)!).ToArray());
    }
}

public sealed class NativeLifecycleBridgeTests
{
    [Fact]
    public void NativeEventsDriveTheStateMachineAndTheFlush()
    {
        var flush = new SuspensionFlush();
        var activation = new AppActivation();
        int passes = 0;
        flush.Register("save", () => passes++);
        NativeLifecycleBridge.Install(activation, flush);

        // didEnterBackground (1): the measured window in which writes still land.
        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.DidEnterBackground);
        Assert.Equal(AppActivationState.Background, activation.State);
        Assert.Equal(1, passes);

        // willEnterForeground (2) then didBecomeActive (3): back to running.
        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.WillEnterForeground);
        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.DidBecomeActive);
        Assert.Equal(AppActivationState.Foreground, activation.State);

        // willResignActive (4) alone can end in a kill, so it flushes too — within the same suspension window as the
        // background entry above, so it joins that pass instead of writing the same state again.
        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.WillResignActive);
        Assert.Equal(AppActivationState.Inactive, activation.State);
        Assert.Equal(1, passes);

        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.WillTerminate);
        Assert.Equal(AppActivationState.Terminated, activation.State);
        Assert.Equal(1, passes);
        Assert.True(flush.FoldedRequests >= 2);
    }

    [Fact]
    public void RepeatedBackgroundEntriesFlushOncePerEntryButNeverThrow()
    {
        var flush = new SuspensionFlush();
        var activation = new AppActivation();
        int passes = 0;
        flush.Register("save", () => passes++);
        NativeLifecycleBridge.Install(activation, flush);

        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.DidEnterBackground);
        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.DidEnterBackground);
        NativeLifecycleBridge.Handle((int)NativeLifecycleEvent.DidEnterBackground);

        // iOS may report the same event more than once (Godot does too). The state is written once per suspension window:
        // the extra events join the pass instead of writing the same files three times, and are counted as folded.
        Assert.Equal(1, passes);
        Assert.Equal(3, flush.Requests);
        Assert.Equal(2, flush.FoldedRequests);
    }
}
