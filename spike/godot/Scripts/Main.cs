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
/// the pause/resume notifications so the lifecycle check has evidence too.
/// </summary>
public partial class Main : Control
{
    private const string ReportFileName = "spike_report.json";

    private RichTextLabel _log = null!;
    private Label _status = null!;
    private Label _facts = null!;

    private string _sandboxRoot = "";
    private string _reportPath = "";
    private string _bundleFile = "";
    private string _godotVersion = "";
    private int _paused;
    private int _resumed;
    private bool _running;

    public override void _Ready()
    {
        _log = GetNode<RichTextLabel>("%Log");
        _status = GetNode<Label>("%Status");
        _facts = GetNode<Label>("%Facts");

        GetNode<Button>("%RunAgain").Pressed += () => _ = RunAllAsync("manual");
        GetNode<Button>("%ShowPath").Pressed += ShowPaths;

        _godotVersion = Engine.GetVersionInfo()["string"].AsString();
        _sandboxRoot = Path.Combine(ProjectSettings.GlobalizePath("user://"), "spike");
        _reportPath = Path.Combine(ProjectSettings.GlobalizePath("user://"), ReportFileName);
        _bundleFile = ProjectSettings.GlobalizePath("res://Main.tscn");
        Directory.CreateDirectory(_sandboxRoot);

        _facts.Text = $"Godot {_godotVersion}   .NET {System.Environment.Version}   " +
                      $"{OS.GetModelName()} / {OS.GetVersion()}";

        AppendLine($"godot        {_godotVersion}");
        AppendLine($"user dir     {OS.GetUserDataDir()}");
        AppendLine($"sandbox      {_sandboxRoot}");
        AppendLine($"report       {_reportPath}");
        AppendLine($"bundle file  {_bundleFile}");
        AppendLine($"model        {OS.GetModelName()}");
        AppendLine($"os version   {OS.GetVersion()}");

        PrintFacts();
        _ = RunAllAsync("startup");
    }

    public override void _Notification(int what)
    {
        switch (what)
        {
            case (int)NotificationApplicationPaused:
                _paused++;
                AppendLine($"notification  paused x{_paused}");
                break;
            case (int)NotificationApplicationResumed:
                _resumed++;
                AppendLine($"notification  resumed x{_resumed}");
                // A resume re-runs the file and thread probes: the risk the lifecycle check looks
                // for is a sandbox or audio state that does not survive going to the background.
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
            var report = await ProbeRunner
                .RunAllAsync(_sandboxRoot, _bundleFile, _reportPath, _godotVersion, reason)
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
        foreach (var result in report.Results)
        {
            var mark = result.Diagnostic ? "info" : result.Ok ? "PASS" : "FAIL";
            AppendLine($"[{mark}] {result.Name,-32} {result.ElapsedMs,5} ms  {result.Detail}");
        }
        AppendLine("");
        AppendLine($"paused={_paused} resumed={_resumed}");

        _status.Text = report.Passed
            ? $"PASS  {report.Results.Count} probes, run={reason} ({report.GeneratedAtUtc})"
            : $"FAIL  {report.FailedCount} of {report.Results.Count} probes failed, run={reason}";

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

    private void ShowPaths()
    {
        AppendLine($"report file  {_reportPath}");
        AppendLine($"sandbox      {_sandboxRoot}");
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
    }

    private void AppendLine(string line)
    {
        _log.AddText(line + "\n");
        GD.Print(line);
    }
}
