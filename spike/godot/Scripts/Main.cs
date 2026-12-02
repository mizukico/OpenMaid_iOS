using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Godot;
using SpikeCore;

namespace Spike;

/// <summary>
/// The device side of the Phase 1 spike. It shows the engine and .NET versions on screen, runs
/// every probe, writes the report into the sandbox and prints it to the Xcode console, and counts
/// the pause/resume notifications so the lifecycle check has evidence instead of a claim.
/// </summary>
public partial class Main : Control
{
    private const string ReportFileName = "spike_report.json";

    private RichTextLabel _log = null!;
    private Label _status = null!;
    private Label _facts = null!;
    private Label _hint = null!;

    private string _sandboxRoot = "";
    private string _reportPath = "";
    private string _appDirectory = "";
    private string _executablePath = "";
    private string _godotVersion = "";
    private int _paused;
    private int _resumed;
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
        _appDirectory = ProjectSettings.GlobalizePath("res://");
        _executablePath = OS.GetExecutablePath();
        Directory.CreateDirectory(_sandboxRoot);

        _facts.Text = $"Godot {_godotVersion}   .NET {System.Environment.Version}   " +
                      $"{OS.GetModelName()} / {OS.GetVersion()}";

        AppendLine($"godot        {_godotVersion}");
        AppendLine($"user dir     {OS.GetUserDataDir()}");
        AppendLine($"sandbox      {_sandboxRoot}");
        AppendLine($"report       {_reportPath}");
        AppendLine($"app dir      {_appDirectory}");
        AppendLine($"executable   {_executablePath}");
        AppendLine($"model        {OS.GetModelName()}");
        AppendLine($"os version   {OS.GetVersion()}");

        PrintFacts();
        UpdateLifecycleHint();
        _ = RunAllAsync("startup");
    }

    public override void _Notification(int what)
    {
        switch (what)
        {
            case (int)NotificationApplicationPaused:
                _paused++;
                AppendLine($"notification  paused x{_paused}");
                UpdateLifecycleHint();
                break;
            case (int)NotificationApplicationResumed:
                _resumed++;
                AppendLine($"notification  resumed x{_resumed}");
                UpdateLifecycleHint();
                // A resume re-runs the probes: the risk the lifecycle check looks for is sandbox or
                // audio state that does not survive going to the background, and now it is measured.
                _ = RunAllAsync("resume");
                break;
            case (int)NotificationApplicationFocusIn:
                AppendLine("notification  focus in");
                break;
            case (int)NotificationApplicationFocusOut:
                AppendLine("notification  focus out");
                break;
        }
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
            var engineProbes = BundleProbe.Run(_appDirectory);
            var report = await ProbeRunner
                .RunAllAsync(
                    _sandboxRoot,
                    _reportPath,
                    _godotVersion,
                    reason,
                    _executablePath,
                    _appDirectory,
                    engineProbes,
                    _paused,
                    _resumed)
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
        AppendLine($"paused={_paused} resumed={_resumed} layout={report.Layout}");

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
    /// Tells the tester what to do next, which is the difference between "the lifecycle probe failed"
    /// and "nobody backgrounded the app, so it was never measured".
    /// </summary>
    private void UpdateLifecycleHint()
    {
        if (_hint is null)
        {
            return;
        }

        if (_paused == 0 && _resumed == 0)
        {
            _hint.Text = "Lifecycle not measured yet: send the app to the background " +
                         "(App Switcher or lock screen), bring it back, then tap \"Run probes again\".";
            return;
        }

        _hint.Text = $"Lifecycle: paused x{_paused}, resumed x{_resumed}" +
                     (_paused >= 1 && _resumed >= 1
                         ? " - background round trip recorded."
                         : " - one direction only so far, come back to the foreground to complete it.");
    }

    private void ShowPaths()
    {
        AppendLine($"report file  {_reportPath}");
        AppendLine($"sandbox      {_sandboxRoot}");
        AppendLine($"app dir      {_appDirectory}");
        AppendLine($"executable   {_executablePath}");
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
        GD.Print($"appdir={_appDirectory}");
        GD.Print($"executable={_executablePath}");
    }

    private void AppendLine(string line)
    {
        _log.AddText(line + "\n");
        GD.Print(line);
    }
}
