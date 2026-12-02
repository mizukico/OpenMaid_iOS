using System.Diagnostics;

namespace SpikeCore;

/// <summary>
/// Threads: a background task, the async continuation, and a parallel loop. On iOS these must all
/// stay off the main thread and come back without deadlocking, because the engine's resource and
/// VM work will run here.
/// </summary>
public static class ThreadProbe
{
    public static async Task<IReadOnlyList<ProbeResult>> RunAsync()
    {
        var results = new List<ProbeResult>();
        var callerThread = Environment.CurrentManagedThreadId;

        var watch = Stopwatch.StartNew();
        try
        {
            var (sum, workerThread, answer) = await Task.Run(() =>
            {
                var total = 0L;
                for (var i = 2; i < 200_000; i++)
                {
                    if (IsPrime(i)) total += i;
                }
                return (total, Environment.CurrentManagedThreadId, total);
            }).ConfigureAwait(true);
            watch.Stop();

            var sameThread = workerThread == callerThread;
            results.Add(new ProbeResult
            {
                Name = "thread.background-task",
                Ok = answer > 0,
                Detail = $"sum={sum}; callerThread={callerThread}; workerThread={workerThread}; " +
                         $"same={sameThread}; continuedOnThread={Environment.CurrentManagedThreadId}",
                ElapsedMs = watch.ElapsedMilliseconds,
            });
        }
        catch (Exception ex)
        {
            watch.Stop();
            results.Add(new ProbeResult
            {
                Name = "thread.background-task",
                Ok = false,
                Detail = $"EXCEPTION {ex.GetType().Name}: {ex.Message}",
                ElapsedMs = watch.ElapsedMilliseconds,
            });
        }

        results.Add(Probes.Timed("thread.async-delay", () =>
        {
            var before = Environment.CurrentManagedThreadId;
            var task = Task.Delay(120);
            task.GetAwaiter().GetResult();
            return $"delay 120ms completed; thread {before} -> {Environment.CurrentManagedThreadId}";
        }));

        results.Add(Probes.Timed("thread.parallel-for", () =>
        {
            var total = 0L;
            Parallel.For(0, 50_000, i => Interlocked.Add(ref total, i));
            var expected = 50_000L * (50_000 - 1) / 2;
            if (total != expected) throw new InvalidOperationException($"sum {total} != {expected}");
            return $"parallel sum ok; threads={ThreadPool.ThreadCount}";
        }));

        return results;
    }

    private static bool IsPrime(int value)
    {
        if (value % 2 == 0) return value == 2;
        for (var divisor = 3; (long)divisor * divisor <= value; divisor += 2)
        {
            if (value % divisor == 0) return false;
        }
        return true;
    }
}
