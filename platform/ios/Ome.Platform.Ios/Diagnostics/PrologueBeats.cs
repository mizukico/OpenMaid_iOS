using System;
using System.Collections.Generic;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// Collects the prologue beats the front end can judge and writes the one fixed-order round a report reads, with a beat
/// that never reported marked as a failure instead of being silently absent.
/// </summary>
/// <remarks>
/// <para>
/// The six beats are the contract of <c>#W116</c> (<see cref="PrologueTrace"/>). The engine-side ones arrive as they
/// happen (the graphics op trace reports <c>texture-load</c> and <c>draw</c>); the front end's own ones are measured from
/// the data (<c>text-decode</c>, <c>font-resolve</c>) and from the first step it sees in the prologue script
/// (<c>script-load</c>). <c>audio-start</c> has no observation point in the shell, so it stays unreported and therefore
/// reads <c>fail detail=not reported</c> — "the chain never showed me an audio start" is a fact, not a guess.
/// </para>
/// <para>
/// <b>Threads.</b> The op trace is written from the VM worker thread and the data probes run on the main thread, so
/// recording is locked; <see cref="WriteRound"/> copies the results before calling the trace, which keeps the log
/// writes out of the lock.
/// </para>
/// </remarks>
public sealed class PrologueBeats
{
    private readonly object _gate = new();
    private readonly Dictionary<PrologueCheckpoint, (bool Ok, string? Detail)> _results = [];

    /// <summary>Records one beat; a repeated beat keeps the last result (the newest observation wins).</summary>
    /// <param name="checkpoint">Which beat.</param>
    /// <param name="ok">Whether the front end's own check passed.</param>
    /// <param name="detail">What was seen; never a bare "ok".</param>
    public void Report(PrologueCheckpoint checkpoint, bool ok, string? detail)
    {
        lock (_gate)
        {
            _results[checkpoint] = (ok, detail);
        }
    }

    /// <summary>Whether the front end has recorded this beat.</summary>
    /// <param name="checkpoint">Which beat.</param>
    /// <returns><c>true</c> once <see cref="Report"/> has seen it.</returns>
    public bool Reported(PrologueCheckpoint checkpoint)
    {
        lock (_gate)
        {
            return _results.ContainsKey(checkpoint);
        }
    }

    /// <summary>How many beats the front end recorded.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _results.Count;
            }
        }
    }

    /// <summary>The recorded beats in the fixed order of <see cref="PrologueCheckpoint"/>, for the round.</summary>
    public IReadOnlyList<(PrologueCheckpoint Checkpoint, bool Ok, string? Detail)> Results
    {
        get
        {
            lock (_gate)
            {
                var ordered = new List<(PrologueCheckpoint, bool, string?)>(_results.Count);
                foreach (PrologueCheckpoint checkpoint in Enum.GetValues<PrologueCheckpoint>())
                {
                    if (_results.TryGetValue(checkpoint, out (bool Ok, string? Detail) result))
                    {
                        ordered.Add((checkpoint, result.Ok, result.Detail));
                    }
                }
                return ordered;
            }
        }
    }

    /// <summary>The beats no one reported; each of them will read <c>fail detail=not reported</c>.</summary>
    public IReadOnlyList<PrologueCheckpoint> Missing
    {
        get
        {
            lock (_gate)
            {
                var missing = new List<PrologueCheckpoint>(Enum.GetValues<PrologueCheckpoint>().Length);
                foreach (PrologueCheckpoint checkpoint in Enum.GetValues<PrologueCheckpoint>())
                {
                    if (!_results.ContainsKey(checkpoint))
                    {
                        missing.Add(checkpoint);
                    }
                }
                return missing;
            }
        }
    }

    /// <summary>
    /// Writes the round through <paramref name="trace"/>: six lines in the fixed order, the recorded beats as they
    /// passed or failed, the rest as <c>fail detail=not reported</c>.
    /// </summary>
    /// <param name="trace">The trace to write through; null writes nothing and returns an empty list.</param>
    /// <returns>The lines written, in order.</returns>
    public IReadOnlyList<string> WriteRound(PrologueTrace? trace)
    {
        if (trace is null)
        {
            return Array.Empty<string>();
        }

        return trace.Round(Results);
    }
}
