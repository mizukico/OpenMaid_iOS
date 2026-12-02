using System;
using System.Collections.Generic;

namespace Ome.Ios.Diagnostics;

/// <summary>
/// The one contract the front end fills: the team's <c>DIAGNOSTICS-SCHEMA.md</c> (v1; kept with the team's internal
/// documents, not in this repository).
/// Fields, names and limits here must match that file; when it changes, this file changes with it.
/// The runtime owns directories, retention, packing and export; this code only produces the files of one frame.
/// </summary>
public static class DiagnosticsSchema
{
    /// <summary>Contract §5: at most this many draw lines per frame, then the trace is truncated.</summary>
    public const int MaxDrawCallsPerFrame = 5000;

    /// <summary>
    /// The layers every frame is expected to have. The engine composites into one CanvasItem shown inside <c>Main</c>
    /// (a TextureRect plus the shell's HUD labels); the menu bar, exit dim, frozen frame and dialogs are separate
    /// <c>CanvasLayer</c>s that exist only while open. So the one required layer is <c>canvas</c>; conditional
    /// overlays are captured as extra passes when present and are never "missing" on a frame that does not show them.
    /// </summary>
    public static readonly string[] ExpectedLayerNames = Ome.Platform.Ios.Diagnostics.DiagnosticsLayerNames.Expected;

    public const string ShotFile = "shot.png";
    public const string DrawTraceFile = "drawtrace.jsonl";
    public const string ManifestFile = "manifest.json";

    /// <summary>Pass images are named <c>pass-&lt;layer&gt;.png</c> with the layer name made file-safe.</summary>
    public static string PassFileName(string layer) => $"pass-{FileSafe(layer)}.png";

    /// <summary>Contract §1: a layer name becomes part of a file name, so only ASCII letters, digits, '-' and '_'
    /// survive; anything else becomes '_'.</summary>
    public static string FileSafe(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var text = new System.Text.StringBuilder(name.Length);
        foreach (char c in name)
            text.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        return text.ToString();
    }
}

/// <summary>Contract §4: <c>trigger</c> is exactly one of these three strings.</summary>
public enum DiagnosticsTrigger
{
    Manual,
    Assert,
    SceneChange,
}

public static class DiagnosticsTriggerText
{
    public static string ToContract(this DiagnosticsTrigger trigger) => trigger switch
    {
        DiagnosticsTrigger.Manual => "manual",
        DiagnosticsTrigger.Assert => "assert",
        DiagnosticsTrigger.SceneChange => "scene_change",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };
}

/// <summary>Contract §4 <c>scene</c>. Values come from the running game; unknown ones stay empty rather than invented.</summary>
public sealed record DiagnosticsScene(string Id, string Mode, string Chapter, string Script)
{
    public static DiagnosticsScene Unknown { get; } = new("", "", "", "");
}

/// <summary>
/// What the runtime supplies and what this code must not own: where the frame goes, and the build/version stamp the
/// manifest carries (contract §2/§4). The runtime sets an implementation once; without one, captures are refused
/// rather than written to a guessed directory.
/// </summary>
public interface IDiagnosticsHost
{
    /// <summary>The build stamp of contract §2, first line's value (<c>build=…</c>).</summary>
    string BuildStamp { get; }

    /// <summary>
    /// The directory the next frame's files go in (<c>…/frames/NNNN</c>), created if missing, and that frame's seq.
    /// The runtime owns the numbering and the retention, so it decides both; returning null refuses the capture, which
    /// is reported as "diagnostics unavailable" rather than a half-written frame.
    /// </summary>
    string? NextFrameDirectory(out int seq);
}

/// <summary>Output of one capture, for the log line and for tests: what was written and what it cost.</summary>
public sealed record DiagnosticsCaptureResult(
    int Seq,
    string Directory,
    IReadOnlyList<string> Files,
    int DrawCalls,
    bool DrawCallsTruncated,
    IReadOnlyList<string> LayersMissing,
    double TotalMilliseconds,
    long ManagedBytesBefore,
    long ManagedBytesAfter);

/// <summary>
/// The three entry points of contract §6, wired by the runtime. None of them may run every frame: the contract
/// forbids always-on capture (it drops frames and fills the disk).
/// </summary>
public sealed class DiagnosticsTriggers
{
    private readonly Func<IDiagnosticsHost?> _host;
    private readonly Action<string> _log;

    public DiagnosticsTriggers(Func<IDiagnosticsHost?> host, Action<string> log)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Contract §6 default: one sampled capture every this many scene changes.</summary>
    public int SceneChangeSampleEvery { get; set; } = 50;

    private int _sceneChanges;
    private bool _busy;

    /// <summary>User asked for a frame.</summary>
    public bool RequestManual() => Capture(DiagnosticsTrigger.Manual);

    /// <summary>An assertion or an unhandled exception: capture, then the runtime decides whether to abort.</summary>
    public bool RequestAssert() => Capture(DiagnosticsTrigger.Assert);

    /// <summary>Called on every scene change; captures every <see cref="SceneChangeSampleEvery"/>th one.</summary>
    public bool NotifySceneChanged()
    {
        _sceneChanges++;
        if (SceneChangeSampleEvery <= 0 || _sceneChanges % SceneChangeSampleEvery != 0) return false;
        return Capture(DiagnosticsTrigger.SceneChange);
    }

    /// <summary>One capture. Re-entered captures are dropped: a capture inside a capture would hide layers twice.</summary>
    private bool Capture(DiagnosticsTrigger trigger)
    {
        if (_busy)
        {
            _log("[diag] capture skipped: one is already running");
            return false;
        }
        IDiagnosticsHost? host = _host();
        if (host == null)
        {
            _log("[diag] capture refused: no diagnostics host (the runtime owns the directory)");
            return false;
        }
        _busy = true;
        try
        {
            DiagnosticsCaptureResult? result = IosFrameCapture.Run(host, trigger, _log);
            if (result == null) return false;
            _log($"[diag] frame {result.Seq:0000} {trigger.ToContract()} wrote {result.Files.Count} file(s), "
                 + $"draws={result.DrawCalls}{(result.DrawCallsTruncated ? " (truncated)" : "")}, "
                 + $"missing={result.LayersMissing.Count}, "
                 + $"{result.TotalMilliseconds:0.0} ms, managed {result.ManagedBytesBefore / 1024}->"
                 + $"{result.ManagedBytesAfter / 1024} KiB");
            return true;
        }
        catch (Exception error)
        {
            _log($"[diag] capture failed: {error.GetType().Name}: {error.Message}");
            return false;
        }
        finally
        {
            _busy = false;
        }
    }
}
