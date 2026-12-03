using System;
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
            GD.Print($"[engine] attached scene={EngineScenePath} root={gameRoot}");
            ShellStatus.Note("engine", $"attached scene={EngineScenePath}");
            return true;
        }
        catch (Exception error)
        {
            ShellUi.ShowFatal(page, "EngineHandover.Attach", error);
            return false;
        }
    }

    /// <summary>The token a refused launch uses, so the warning matches the accepted line.</summary>
    private static string Name(GameLaunchSource source) => source switch
    {
        GameLaunchSource.Library => "library",
        GameLaunchSource.Boot => "boot",
        _ => "none",
    };
}
