using System;
using System.IO;

namespace Ome.Platform.Ios;

/// <summary>Which shell route asked the engine to start.</summary>
public enum GameLaunchSource
{
    /// <summary>Nobody asked; nothing has been handed over.</summary>
    None,

    /// <summary>The game library's <c>[Enter]</c> button: the player picked a card.</summary>
    Library,

    /// <summary>The boot page: the app was started with <c>--game-root</c> and went straight to the engine.</summary>
    Boot,
}

/// <summary>One accepted hand-off: the absolute game root and who asked for it.</summary>
/// <param name="GameRoot">The layer that carries the catalog (the resolved root, not the folder the player copied).</param>
/// <param name="Source">Library or boot.</param>
public readonly record struct GameLaunchRequest(string GameRoot, GameLaunchSource Source)
{
    /// <summary>The token the log lines use: <c>library</c> or <c>boot</c>.</summary>
    public string SourceName => Source switch
    {
        GameLaunchSource.Library => "library",
        GameLaunchSource.Boot => "boot",
        _ => "none",
    };
}

/// <summary>
/// The in-process hand-off of the game root from the shell to the engine's startup resolution (#W225).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not the command line.</b> The single package starts on the shell (<c>res://IosBoot.tscn</c>) and instantiates
/// <c>res://Main.tscn</c> — the engine — in the same process. The engine's startup reads <c>--game-root</c> from the
/// process arguments, and a running process cannot rewrite them: whatever the app was launched with is what the engine
/// would see. So the shell's choice travels through this slot instead, and the host passes it to
/// <see cref="StartupResolver"/> exactly where the command-line root would go (<c>source=shell-arg</c> in the log).
/// </para>
/// <para>
/// <b>Why the checks are here.</b> A root that the engine cannot use is worse than none: the resolver would leave the
/// engine's guidance screen with a real failure behind it. The hand-off therefore refuses an empty, relative, missing or
/// catalog-less folder <i>before</i> the shell changes anything, and says which check failed.
/// </para>
/// </remarks>
public static class GameLaunchHandoff
{
    private static GameLaunchRequest? _pending;

    /// <summary>The hand-off waiting for the engine's startup resolution, or null.</summary>
    public static GameLaunchRequest? Pending => _pending;

    /// <summary>The pending root, or null — the value the host passes as the resolver's <c>shellRoot</c>.</summary>
    public static string? GameRoot => _pending?.GameRoot;

    /// <summary>Records the shell's choice, after proving the engine can start on it.</summary>
    /// <param name="gameRoot">The resolved game root (the layer that carries the catalog).</param>
    /// <param name="source">Which route asked.</param>
    /// <param name="request">The accepted request, when this returns true.</param>
    /// <param name="problem">Why it was refused, when this returns false; empty otherwise.</param>
    /// <returns>Whether the hand-off was accepted.</returns>
    public static bool HandOver(string? gameRoot, GameLaunchSource source,
        out GameLaunchRequest request, out string problem)
    {
        request = default;
        problem = string.Empty;

        if (source == GameLaunchSource.None)
        {
            problem = "no launch source";
            return false;
        }

        if (string.IsNullOrWhiteSpace(gameRoot))
        {
            problem = "the game root is empty";
            return false;
        }

        if (!Path.IsPathRooted(gameRoot))
        {
            problem = $"the game root is not absolute: {gameRoot}";
            return false;
        }

        if (!Directory.Exists(gameRoot))
        {
            problem = $"the game root does not exist: {gameRoot}";
            return false;
        }

        // The catalog is what makes the folder an install: the library's resolved root always has it, the folder the
        // player copied may not (that is the header check the library already shows).
        if (ResolveCatalog(gameRoot) is null)
        {
            problem = $"no {IosLaunchPlan.CatalogName} under {gameRoot}";
            return false;
        }

        request = new GameLaunchRequest(Path.GetFullPath(gameRoot), source);
        _pending = request;
        return true;
    }

    /// <summary>Forgets the hand-off (the shell calls this when it leaves the launch path).</summary>
    public static void Clear() => _pending = null;

    /// <summary>The catalog's real name under <paramref name="gameRoot"/>, exact match first then any case.</summary>
    /// <param name="gameRoot">The directory to look in.</param>
    /// <returns>The catalog's path, or null.</returns>
    private static string? ResolveCatalog(string gameRoot)
    {
        try
        {
            string exact = Path.Combine(gameRoot, IosLaunchPlan.CatalogName);
            if (File.Exists(exact))
            {
                return exact;
            }

            foreach (string candidate in Directory.EnumerateFiles(gameRoot))
            {
                if (string.Equals(Path.GetFileName(candidate), IosLaunchPlan.CatalogName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }
}
