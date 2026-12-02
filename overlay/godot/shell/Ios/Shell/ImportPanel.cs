using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The in-app import: a folder is picked with the platform's document picker when the build carries the native bridge,
/// validated with the library's own 38 checks, then copied in the background into <c>Documents/Games/&lt;key&gt;</c> with a
/// visible progress bar. It never overwrites an existing install (the platform layer refuses) and never lets a partial
/// copy look installed (the copy is staged and renamed only after it re-validates).
/// </summary>
/// <remarks>
/// <para>
/// <b>How a folder gets chosen.</b> Godot has no document picker API, so this asks for a native singleton named
/// <c>OpenMaidDocuments</c> (the iOS bridge in <c>platform/ios/native/DocumentPicker</c>, added by the build). When the
/// singleton is absent — a desktop run, or a package built without the bridge — the panel falls back to entering a path
/// in a text field, and offers the Files app as a hint. No platform is hard-coded: the check is <c>Engine.HasSingleton</c>.
/// </para>
/// <para>
/// <b>Why the copy runs on a worker.</b> Several gigabytes must not run on the render thread; the copy reports per-chunk
/// progress through <see cref="IProgress{T}"/>, which posts to the main thread, and the UI only writes labels.
/// </para>
/// </remarks>
public partial class ImportPanel : VBoxContainer
{
    /// <summary>The native bridge's singleton name; see <c>platform/ios/native/DocumentPicker</c>.</summary>
    public const string NativeSingleton = "OpenMaidDocuments";

    private readonly Action? _onImported;

    private Label _status = null!;
    private Label _detail = null!;
    private ProgressBar _bar = null!;
    private LineEdit _path = null!;
    private Button _pick = null!;
    private Button _files = null!;
    private Button _retry = null!;
    private Button _cancel = null!;

    private GameImportPlan? _plan;
    private CancellationTokenSource? _cancellation;
    private bool _waitingForPicker;
    private bool _running;

    /// <summary>Builds a panel; <paramref name="onImported"/> runs after a successful import (to rescan the library).</summary>
    /// <param name="onImported">Optional callback after the staging folder was renamed into place.</param>
    public ImportPanel(Action? onImported = null)
    {
        _onImported = onImported;
        Name = "ImportPanel";
    }

    public override void _Ready()
    {
        ShellUi.Guard(this, "ImportPanel._Ready", Build);
    }

    public override void _Process(double delta)
    {
        if (!_waitingForPicker)
        {
            return;
        }

        string picked = LastPickedFolder();
        if (picked.Length > 0)
        {
            _waitingForPicker = false;
            GD.Print($"[import] picked folder={picked}");
            StartImport(picked);
        }
    }

    private void Build()
    {
        AddThemeConstantOverride("separation", 6);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        AddChild(row);

        _pick = ShellUi.Button("[Import]", "导入游戏数据", OnPickPressed);
        row.AddChild(_pick);

        _files = ShellUi.Button("[Files]", "打开文件 App", OpenFilesApp);
        row.AddChild(_files);

        _retry = ShellUi.Button("[Retry]", "重试", OnRetryPressed);
        _retry.Disabled = true;
        row.AddChild(_retry);

        _cancel = ShellUi.Button("[Cancel]", "取消", OnCancelPressed);
        _cancel.Disabled = true;
        row.AddChild(_cancel);

        _status = ShellUi.Label("", ShellUi.Muted);
        AddChild(_status);

        _bar = new ProgressBar { MinValue = 0, MaxValue = 100, Value = 0, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 10) };
        _bar.Visible = false;
        AddChild(_bar);

        _detail = ShellUi.Label("", ShellUi.Muted, 13);
        _detail.Visible = false;
        AddChild(_detail);

        var pathRow = new HBoxContainer();
        pathRow.AddThemeConstantOverride("separation", 8);
        AddChild(pathRow);
        _path = new LineEdit { PlaceholderText = "文件夹完整路径（没有原生选择器时用）", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        pathRow.AddChild(_path);
        pathRow.AddChild(ShellUi.Button("[Use path]", "用这个路径", () =>
        {
            string path = _path.Text.Trim();
            if (path.Length > 0)
            {
                StartImport(path);
            }
        }));

        _status.Text = HasNativePicker()
            ? "点 [Import] 选一个装着游戏数据的文件夹（平铺，不要多套一层）。"
            : "这个包没有原生文件夹选择器：把文件夹路径填在下面点 [Use path]；或在文件 App 里把数据放进本 App 的 Documents/Games/arterial/。";
    }

    private static bool HasNativePicker() => Engine.HasSingleton(NativeSingleton);

    private static string LastPickedFolder()
    {
        if (!Engine.HasSingleton(NativeSingleton))
        {
            return "";
        }

        try
        {
            return Engine.GetSingleton(NativeSingleton).Call("last_picked_folder").AsString().Trim();
        }
        catch (Exception error)
        {
            GD.PushWarning($"[import] native picker read failed: {error.GetType().Name}: {error.Message}");
            return "";
        }
    }

    private void OnPickPressed()
    {
        if (!Engine.HasSingleton(NativeSingleton))
        {
            Show("先在这个包的设置里允许原生选择器，或把路径填在下面。", ShellUi.Warn);
            return;
        }

        try
        {
            Engine.GetSingleton(NativeSingleton).Call("pick_folder", "");
            _waitingForPicker = true;
            Show("已打开选择器：请选一个装着游戏数据的文件夹。", ShellUi.Muted);
        }
        catch (Exception error)
        {
            Show($"选择器打不开：{error.GetType().Name}", ShellUi.Warn);
        }
    }

    private void OpenFilesApp()
    {
        try
        {
            // Shows the app's Documents folder to the user when iOS can open it (the LiveContainer note in docs).
            OS.ShellOpen("shareddocuments://");
            Show("已请求打开「文件」App。", ShellUi.Muted);
        }
        catch (Exception error)
        {
            Show($"打不开「文件」App：{error.GetType().Name}", ShellUi.Warn);
        }
    }

    private void OnRetryPressed()
    {
        if (_plan is null)
        {
            return;
        }

        Run(_plan);
    }

    private void OnCancelPressed()
    {
        _cancellation?.Cancel();
        Show("正在停止…已复制的文件会保留，之后可以重试。", ShellUi.Warn);
    }

    /// <summary>Validates the folder and, when it is usable, starts the background copy.</summary>
    /// <param name="source">The folder the user picked.</param>
    private void StartImport(string source)
    {
        if (_running)
        {
            return;
        }

        Show($"正在检查：{source}", ShellUi.Muted);
        GameImportResult planned = GameImportPlanner.Plan(source, ShellPaths.GamesRoot(), new PhysicalGameImportFileSystem());
        if (planned.Outcome != GameImportOutcome.Ready || planned.Plan is null)
        {
            Show(planned.Message, ShellUi.Warn);
            _detail.Text = planned.Detail is { Length: > 0 } ? $"判定项：{planned.Detail}" : "";
            _detail.Visible = _detail.Text.Length > 0;
            GD.Print($"[import] rejected detail={planned.Detail} message={planned.Message}");
            return;
        }

        _plan = planned.Plan;
        _detail.Text = $"来源：{planned.Plan.Source}\n目标：{planned.Plan.Target}\n共 {planned.Plan.Files.Count} 个文件，"
                       + $"{GameImportPlanner.FormatGiB(planned.Plan.TotalBytes)}；设备剩余 {GameImportPlanner.FormatGiB(planned.Plan.FreeBytes)}。";
        _detail.Visible = true;
        Run(planned.Plan);
    }

    private void Run(GameImportPlan plan)
    {
        if (_running)
        {
            return;
        }

        _running = true;
        _pick.Disabled = true;
        _files.Disabled = true;
        _retry.Disabled = true;
        _cancel.Disabled = false;
        _bar.Visible = true;
        _bar.Value = 0;
        _cancellation = new CancellationTokenSource();
        var progress = new Progress<GameImportProgress>(OnProgress);
        CancellationToken token = _cancellation.Token;
        var fileSystem = new PhysicalGameImportFileSystem();

        Show("开始导入…", ShellUi.Muted);
        Task.Run(() => GameImporter.Run(plan, fileSystem, progress, token), token)
            .ContinueWith(task => Callable.From(() => OnFinished(task)).CallDeferred(), TaskScheduler.Default);
    }

    private void OnProgress(GameImportProgress progress)
    {
        _bar.Value = Math.Round(progress.Fraction * 100.0, 1);
        _status.Text = $"正在复制：{progress.FileName}（{progress.FilesCopied}/{progress.FilesTotal} 个文件，"
                       + $"{GameImportPlanner.FormatGiB(progress.BytesCopied)} / {GameImportPlanner.FormatGiB(progress.BytesTotal)}）";
    }

    private void OnFinished(Task<GameImportResult> task)
    {
        _running = false;
        _pick.Disabled = false;
        _files.Disabled = false;
        _cancel.Disabled = true;
        _cancellation?.Dispose();
        _cancellation = null;

        GameImportResult result = task.IsFaulted
            ? GameImportResult.Interrupted($"导入失败：{task.Exception?.GetBaseException().GetType().Name}", _plan)
            : task.Result;

        _retry.Disabled = !result.CanRetry;
        _bar.Visible = result.Outcome == GameImportOutcome.Interrupted;

        switch (result.Outcome)
        {
            case GameImportOutcome.Completed:
                _bar.Value = 100;
                _bar.Visible = true;
                Show(result.Message, ShellUi.Ok);
                GD.Print($"[import] completed target={result.Plan?.Target} files={result.Plan?.Files.Count}");
                _onImported?.Invoke();
                break;
            case GameImportOutcome.Interrupted:
                Show(result.Message, ShellUi.Warn);
                GD.Print($"[import] interrupted detail={result.Detail}");
                break;
            default:
                Show(result.Message, ShellUi.Warn);
                break;
        }
    }

    private void Show(string message, Color colour)
    {
        _status.Text = message;
        _status.AddThemeColorOverride("font_color", colour);
        GD.Print($"[import] {message}");
    }
}
