using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Godot;
using SpikeCore;

namespace Spike;

/// <summary>
/// The device side of the Phase 1 spike. It shows the engine and .NET versions on screen, runs
/// every probe, writes the report into the sandbox and prints it to the Xcode console, and counts
/// each lifecycle notification separately so a missing resume can be pinned to a specific kind.
/// </summary>
public partial class Main : Control
{
    private const string ReportFileName = "spike_report.json";

    /// <summary>Do not auto-rerun more often than this; focus notifications can arrive in bursts.</summary>
    private static readonly TimeSpan AutoRunDebounce = TimeSpan.FromSeconds(2);

    private readonly LifecycleTrace _trace = new();

    private RichTextLabel _log = null!;
    private Label _status = null!;
    private Label _facts = null!;
    private Label _hint = null!;

    private string _sandboxRoot = "";
    private string _reportPath = "";
    private AppLocation _appLocation = AppLocation.Unresolved("not resolved yet");
    private string _godotVersion = "";
    private DateTime _lastAutoRunUtc = DateTime.MinValue;
    private bool _running;

    public override void _Ready()
    {
        _log = GetNode<RichTextLabel>("%Log");
        _status = GetNode<Label>("%Status");
        _facts = GetNode<Label>("%Facts");
        _hint = GetNode<Label>("%Hint");

        GetNode<Button>("%RunAgain").Pressed += () => _ = RunAllAsync("manual");
        GetNode<Button>("%ShowPath").Pressed += ShowPaths;

        _godotVersion = Engine.GetVersionInfo()["string"].AsString();
        _sandboxRoot = Path.Combine(ProjectSettings.GlobalizePath("user://"), "spike");
        _reportPath = Path.Combine(ProjectSettings.GlobalizePath("user://"), ReportFileName);
        // The app directory comes from the executable, not from res://: an exported iOS build answers '' for res://,
        // which used to make the bundle probes throw or write into the working directory (device run 2026-12-02).
        // The engine's own answer is kept beside it as evidence.
        _appLocation = AppLocation.Resolve(OS.GetExecutablePath(), ProjectSettings.GlobalizePath("res://"));
        Directory.CreateDirectory(_sandboxRoot);

        _facts.Text = $"Godot {_godotVersion}   .NET {System.Environment.Version}   " +
                      $"{OS.GetModelName()} / {OS.GetVersion()}";

        AppendLine($"godot        {_godotVersion}");
        AppendLine($"user dir     {OS.GetUserDataDir()}");
        AppendLine($"sandbox      {_sandboxRoot}");
        AppendLine($"report       {_reportPath}");
        AppendLine($"app dir      {_appLocation.Describe()}");
        AppendLine($"executable   {_appLocation.ExecutablePath}");
        AppendLine($"model        {OS.GetModelName()}");
        AppendLine($"os version   {OS.GetVersion()}");

        PrintFacts();
        UpdateLifecycleHint();
        _ = RunAllAsync("startup");
    }

    public override void _Notification(int what)
    {
        var utc = DateTime.UtcNow;
        switch (what)
        {
            case (int)NotificationApplicationPaused:
                Record("APPLICATION_PAUSED", utc);
                break;
            case (int)NotificationApplicationResumed:
                Record("APPLICATION_RESUMED", utc);
                break;
            case (int)NotificationApplicationFocusIn:
                Record("APPLICATION_FOCUS_IN", utc);
                break;
            case (int)NotificationApplicationFocusOut:
                Record("APPLICATION_FOCUS_OUT", utc);
                break;
            case (int)NotificationWMWindowFocusIn:
                Record("WM_WINDOW_FOCUS_IN", utc);
                break;
            case (int)NotificationWMWindowFocusOut:
                Record("WM_WINDOW_FOCUS_OUT", utc);
                break;
            case (int)NotificationOsMemoryWarning:
                Record("OS_MEMORY_WARNING", utc);
                break;
        }
    }

    /// <summary>
    /// Counts one notification and, when it is a "came back" event, re-runs the probes. The rerun is
    /// triggered by the focus notifications too: APPLICATION_RESUMED is the kind that goes missing on
    /// the device, and waiting only for it would leave the tester with a stale report.
    /// </summary>
    private void Record(string name, DateTime utc)
    {
        _trace.Touch(name, utc);
        AppendLine($"notification  {name} x{_trace.CountOf(name)} @{utc:HH:mm:ss.fff}");
        UpdateLifecycleHint();

        var cameBack = name is "APPLICATION_RESUMED" or "APPLICATION_FOCUS_IN" or "WM_WINDOW_FOCUS_IN";
        if (!cameBack || _running || utc - _lastAutoRunUtc < AutoRunDebounce)
        {
            return;
        }

        _lastAutoRunUtc = utc;
        _ = RunAllAsync("resume");
    }

    private async Task RunAllAsync(string reason)
    {
        if (_running)
        {
            AppendLine($"skip   already running ({reason})");
            return;
        }

        _running = true;
        _status.Text = $"running probes ({reason})...";
        try
        {
            var engineProbes = BundleProbe.Run(_appLocation);
            var report = await ProbeRunner
                .RunAllAsync(
                    _sandboxRoot,
                    _reportPath,
                    _godotVersion,
                    reason,
                    _appLocation,
                    engineProbes,
                    _trace)
                .ConfigureAwait(false);

            var json = SpikeReport.ToJson(report);
            WriteReport(json);
            CallDeferred(nameof(ShowReport), json, reason);
        }
        catch (Exception ex)
        {
            _running = false;
            CallDeferred(nameof(ShowFailure), $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
    }

    /// <summary>Called on the main thread through <c>CallDeferred</c> after the probes finish.</summary>
    public void ShowReport(string json, string reason)
    {
        var report = SpikeReport.FromJson(json);
        if (report is null)
        {
            ShowFailure("report did not deserialize");
            return;
        }

        _log.Clear();
        AppendLine($"layout  {report.Layout}");
        foreach (var result in report.Results)
        {
            var mark = result.Diagnostic ? "info" : result.Ok ? "PASS" : "FAIL";
            AppendLine($"[{mark}] {result.Name,-30} {result.ElapsedMs,5} ms  {result.Detail}");
        }
        AppendLine("");
        AppendLine($"pause side {_trace.PauseSideCount} / resume side {_trace.ResumeSideCount} layout={report.Layout}");

        _status.Text = report.Passed
            ? $"PASS  {report.Results.Count} probes, run={reason} ({report.GeneratedAtUtc})"
            : $"FAIL  {report.FailedCount} of {report.Results.Count} probes failed, run={reason}";

        UpdateLifecycleHint();
        GD.Print(_status.Text);
        GD.Print(json);
        _running = false;
    }

    public void ShowFailure(string message)
    {
        _status.Text = "FAIL  probe run threw";
        AppendLine($"[FAIL] run threw: {message}");
        GD.PrintErr($"spike run threw: {message}");
        _running = false;
    }

    /// <summary>
    /// Says what to do next and shows the per-type counts on screen, so a tester can see that, say,
    /// APPLICATION_RESUMED stayed at 0 while WM_WINDOW_FOCUS_IN moved.
    /// </summary>
    private void UpdateLifecycleHint()
    {
        if (_hint is null)
        {
            return;
        }

        var paused = _trace.CountOf("APPLICATION_PAUSED");
        var resumed = _trace.CountOf("APPLICATION_RESUMED");
        var focusIn = _trace.CountOf("WM_WINDOW_FOCUS_IN");
        var focusOut = _trace.CountOf("WM_WINDOW_FOCUS_OUT");

        if (paused == 0 && _trace.ResumeSideCount == 0)
        {
            _hint.Text = "Lifecycle not measured yet: send the app to the background " +
                         "(App Switcher or lock screen), bring it back, then tap \"Run probes again\".";
            return;
        }

        _hint.Text = $"Lifecycle: PAUSED x{paused}, RESUMED x{resumed}, " +
                     $"WM_FOCUS_OUT x{focusOut}, WM_FOCUS_IN x{focusIn}  " +
                     $"(pause side {_trace.PauseSideCount} / resume side {_trace.ResumeSideCount})" +
                     (_trace.PauseSideCount != _trace.ResumeSideCount
                         ? "  - asymmetric, see the report"
                         : "");
    }

    private void ShowPaths()
    {
        AppendLine($"report file  {_reportPath}");
        AppendLine($"sandbox      {_sandboxRoot}");
        AppendLine($"app dir      {_appLocation.Describe()}");
        AppendLine($"executable   {_appLocation.ExecutablePath}");
        GD.Print($"report file: {_reportPath}");
    }

    /// <summary>Writes the report next to the sandbox so it can be pulled off the device.</summary>
    private void WriteReport(string json)
    {
        try
        {
            File.WriteAllText(_reportPath, json, new UTF8Encoding(false));
            GD.Print($"report written: {_reportPath} ({json.Length} chars)");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"report write failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void PrintFacts()
    {
        GD.Print($"godot={_godotVersion}");
        GD.Print($".NET={System.Environment.Version}");
        GD.Print($"model={OS.GetModelName()}");
        GD.Print($"os={OS.GetVersion()}");
        GD.Print($"userdir={OS.GetUserDataDir()}");
        GD.Print($"appdir={(_appLocation.Resolved ? _appLocation.Directory : $"UNRESOLVED: {_appLocation.Problem}")}");
        GD.Print($"engine-res-dir={_appLocation.EngineReportedResDirectory}");
        GD.Print($"executable={_appLocation.ExecutablePath}");
    }

    private void AppendLine(string line)
    {
        _log.AddText(line + "\n");
        GD.Print(line);
    }
}
