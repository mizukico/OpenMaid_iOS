using System.Reflection;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The platform assembly must contain the types the port's behaviour lives in: a source file that a project's glob forgot is
/// silent — nothing fails, the feature simply does not exist (#W135: a flat <c>Host\*.cs</c> left the Godot movie sinks
/// uncompiled for three work items).
/// </summary>
/// <remarks>
/// These are looked up by name rather than through <c>typeof</c>: a missing file then fails with "the assembly has no
/// type …" instead of a compile error in this file, which is the difference between "a gate fired" and "the build broke".
/// The Godot-side host types cannot be seen from here (they are compiled into the game assembly); they are covered by
/// <c>tools/ios/tests/test_compile_items.py</c>, which asks MSBuild for the game project's Compile items.
/// </remarks>
public sealed class CompiledTypesTests
{
    private static readonly string[] Required =
    [
        // the shell's launch bridge (W101/W111)
        "Ome.Platform.Ios.EngineLauncher",
        "Ome.Platform.Ios.EngineLaunchText",
        "Ome.Platform.Ios.EngineEvidence",
        "Ome.Platform.Ios.EngineLaunchRegistration",
        "Ome.Platform.Ios.EngineBootMarks",
        // the startup decision that keeps a data-less install on screen (W157)
        "Ome.Platform.Ios.StartupResolver",
        "Ome.Platform.Ios.StartupDecision",
        "Ome.Platform.Ios.StartupOutcome",
        "Ome.Platform.Ios.StartupFacts",
        "Ome.Platform.Ios.GameInstallScanner",
        "Ome.Platform.Ios.GameInstall",
        "Ome.Platform.Ios.GameWork",
        "Ome.Platform.Ios.Media.MovieFallback",
        // the engine's identity and the resource budget (W113/W122)
        "Ome.Platform.Ios.Engine.EngineIdentity",
        "Ome.Platform.Ios.ResourceCache",
        "Ome.Platform.Ios.CacheStats",
        "Ome.Platform.Ios.Media.ImageBudget",
        "Ome.Platform.Ios.Media.ImageProfile",
        "Ome.Platform.Ios.Media.ImageCache`1",
        "Ome.Platform.Ios.Media.AudioStreamLimiter",
        // the movie player and its capability probe (W92/W135)
        "Ome.Platform.Ios.Media.MoviePlayer",
        "Ome.Platform.Ios.Media.NativeMovieShim",
        "Ome.Platform.Ios.Media.AudioSinkClock",
        "Ome.Platform.Ios.Diagnostics.PerformanceCounters",
        // the prologue's evidence (W116)
        "Ome.Platform.Ios.Diagnostics.GameLog",
        "Ome.Platform.Ios.Diagnostics.GameLogComponent",
        "Ome.Platform.Ios.Diagnostics.GameLogLevel",
        "Ome.Platform.Ios.Diagnostics.PrologueTrace",
        "Ome.Platform.Ios.Diagnostics.PrologueCheckpoint",
        "Ome.Platform.Ios.Diagnostics.AudioStartProbe",
    ];

    [Fact]
    public void EveryTypeThePortNeedsIsInThePlatformAssembly()
    {
        Assembly assembly = typeof(EngineLauncher).Assembly;
        var missing = Required
            .Where(name => assembly.GetType(name, throwOnError: false) is null)
            .ToArray();

        Assert.True(missing.Length == 0,
                    "the platform assembly lacks: " + string.Join(", ", missing)
                    + " (a source file was left out of the project's Compile items)");
    }

    [Fact]
    public void TheRequiredListIsNotEmptyAndUnique()
        => Assert.Equal(Required.Length, Required.Distinct(StringComparer.Ordinal).Count());
}
