using System;
using System.IO;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The shell's one way of starting the engine (#W225): record the resolved game root for the engine's own startup
/// resolution, then instantiate <c>res://Main.tscn</c> inside the shell page.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the root travels through a slot.</b> Both routes run in the same process as the engine, and the engine's
/// startup reads <c>--game-root</c> from arguments fixed at process start. So the shell hands its resolved root over
/// (<see cref="GameLaunchHandoff"/>), the host passes it to the resolver where the argument would have gone, and the
/// engine's log says <c>source=shell-arg</c>. The shell's half of that proof is the line this class prints:
/// <c>[engine] launch root=&lt;abs&gt; source=library|boot</c>.
/// </para>
/// <para>
/// <b>Why one place.</b> The library's <c>[Enter]</c> and a boot that goes straight to the engine must not disagree about
/// what "start the engine" means: both validate the root the same way and both log the same sentence.
/// </para>
/// </remarks>
internal static class EngineHandover
{
    /// <summary>The engine's scene inside this package; absent in a shell-only build.</summary>
    public const string EngineScenePath = "res://Main.tscn";

    /// <summary>Whether this package carries the engine.</summary>
    public static bool EngineShipped => ResourceLoader.Exists(EngineScenePath);

    /// <summary>
    /// The launcher the library uses when the engine is inside this package (#W228): the tap on <c>[Enter]</c> hands the
    /// root over and instantiates <c>Main.tscn</c>, instead of waiting for a bridge that only an already-running engine
    /// would have registered.
    /// </summary>
    /// <param name="page">The page that hands over (the library).</param>
    /// <returns>A launcher that never throws; failures come back as a result.</returns>
    public static IEngineLauncher Launcher(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new InProcessLauncher(page);
    }

    private sealed class InProcessLauncher(Control page) : IEngineLauncher
    {
        public EngineLaunchResult Launch(string gameRoot)
        {
            if (!Plan(gameRoot, GameLaunchSource.Library, out string problem))
            {
                return EngineLaunchResult.Failed($"引擎没有启动：{problem}", problem);
            }

            return Attach(page, gameRoot)
                ? EngineLaunchResult.Started($"引擎已启动：{Path.GetFileName(gameRoot)}")
                : EngineLaunchResult.Failed("引擎场景没有载入，见错误页与日志。", "attach failed");
        }
    }

    /// <summary>Validates the root and records it for the engine, with the one line a device report greps.</summary>
    /// <param name="gameRoot">The resolved root: the layer that carries the catalog, not the folder the player copied.</param>
    /// <param name="source">Which route asked.</param>
    /// <param name="problem">Why the root was refused, when this returns false.</param>
    /// <returns>Whether the engine may be started on this root.</returns>
    public static bool Plan(string? gameRoot, GameLaunchSource source, out string problem)
    {
        if (!GameLaunchHandoff.HandOver(gameRoot, source, out GameLaunchRequest request, out problem))
        {
            GD.PushWarning($"[engine] launch refused root={gameRoot ?? "<none>"} "
                           + $"source={Name(source)} reason={problem}");
            ShellStatus.Note("engine", $"launch refused root={gameRoot ?? "<none>"} reason={problem}");
            return false;
        }

        GD.Print($"[engine] launch root={request.GameRoot} source={request.SourceName}");
        ShellStatus.Note("engine", $"launch root={request.GameRoot} source={request.SourceName}");
        return true;
    }

    /// <summary>Instantiates the engine scene inside the shell page and hides the shell's own chrome.</summary>
    /// <param name="page">The shell page that is handing over.</param>
    /// <param name="gameRoot">The root already accepted by <see cref="Plan"/>.</param>
    /// <returns>Whether the engine scene was attached.</returns>
    public static bool Attach(Control page, string gameRoot)
    {
        ArgumentNullException.ThrowIfNull(page);
        try
        {
            PackedScene? scene = GD.Load<PackedScene>(EngineScenePath);
            if (scene is null)
            {
                GD.PrintErr($"[engine] attach failed scene={EngineScenePath} reason=the scene could not be loaded");
                ShellUi.ShowFatal(page, "EngineHandover.Attach",
                    new InvalidOperationException($"{EngineScenePath} is present but could not be loaded"));
                return false;
            }

            Node engine = scene.Instantiate();
            page.AddChild(engine);
#if OME_IOS_PLATFORM
            if (engine is Main main)
            {
                Ome.Ios.Diagnostics.IosDiagnosticsBootstrap.TryEnable(main);

                // The picture budget follows the work's identity: 《创刻的脉动》 may decode up to 2048×1152 unchanged,
                // while 《魔导巧壳》 ships 2000×2000 pictures, so one constant cannot serve both.
                Ome.Platform.Ios.Media.ImageProfile profile = GameTitleProfile.ApplyRoot(gameRoot);
                GD.Print($"[prologue] picture-profile={profile.Name} max-pixels={profile.MaxPixels} max-edge={profile.MaxLongEdge}");

                // The prologue's six checkpoints: the shell measures the data-side beats and watches the VM's public
                // trace state for the script entry, the picture loads and the first draw.
                main.AddChild(new PrologueWatch(main, gameRoot));
            }
#endif
            if (page.GetNodeOrNull<Control>("Layout") is { } layout)
            {
                layout.Visible = false;
            }

            // A page that scrolls keeps its column inside "Scroll": hiding only the column would leave an empty scroll.
            if (page.GetNodeOrNull<Control>("Scroll") is { } scroll)
            {
                scroll.Visible = false;
            }

            if (page.GetNodeOrNull<ColorRect>("Background") is { } background)
            {
                background.Visible = false;
            }

            // The engine draws and handles input from here on; the shell must not eat either.
            page.MouseFilter = Control.MouseFilterEnum.Ignore;
            page.SetProcess(false);

            // The floating control bar sits above the engine (added after it) and is the only way a phone can press Esc,
            // Ctrl or the wheel (#W248/#W257). It holds no engine reference: it injects Godot input events, which the
            // engine's own Main._Input reads exactly like a device's.
            var bar = new ControlBar();
            page.AddChild(bar);
            GD.Print($"[pad] attached scene={EngineScenePath}");

            GD.Print($"[engine] attach scene={EngineScenePath} root={gameRoot}");
            ShellStatus.Note("engine", $"attach scene={EngineScenePath} root={gameRoot}");
            return true;
        }
        catch (Exception error)
        {
            GD.PrintErr($"[engine] attach failed scene={EngineScenePath} reason={error.GetType().Name}: {error.Message}");
            ShellUi.ShowFatal(page, "EngineHandover.Attach", error);
            return false;
        }
    }

    /// <summary>
    /// Stops the engine the bar's exit button asked to stop (#W257): the engine scene node is freed, the hand-off is
    /// forgotten, and the shell's own page is visible again. The save file is not touched — this is the same as the
    /// player closing the game.
    /// </summary>
    /// <param name="page">The page the bar lives on.</param>
    /// <returns>Whether an engine node was found and freed.</returns>
    public static bool StopEngine(Control page)
    {
        ArgumentNullException.ThrowIfNull(page);
        bool stopped = false;
        foreach (Node child in page.GetChildren())
        {
#if OME_IOS_PLATFORM
            if (child is Main)
            {
                child.QueueFree();
                stopped = true;
            }
#else
            // A shell-only build has no engine scene to free: the bar still restores the page.
            if (child.Name == "Main")
            {
                child.QueueFree();
                stopped = true;
            }
#endif
        }

        GameLaunchHandoff.Clear();
        if (page.GetNodeOrNull<Control>("Layout") is { } layout)
        {
            layout.Visible = true;
        }

        if (page.GetNodeOrNull<Control>("Scroll") is { } scroll)
        {
            scroll.Visible = true;
        }

        if (page.GetNodeOrNull<ColorRect>("Background") is { } background)
        {
            background.Visible = true;
        }

        page.MouseFilter = Control.MouseFilterEnum.Stop;
        page.SetProcess(true);
        GD.Print($"[engine] stopped scene={EngineScenePath} freed={(stopped ? "1" : "0")}");
        return stopped;
    }

    /// <summary>The token a refused launch uses, so the warning matches the accepted line.</summary>
    private static string Name(GameLaunchSource source) => source switch
    {
        GameLaunchSource.Library => "library",
        GameLaunchSource.Boot => "boot",
        _ => "none",
    };
}
