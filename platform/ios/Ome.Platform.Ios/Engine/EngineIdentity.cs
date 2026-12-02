using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ome.Platform.Ios.Engine;

/// <summary>
/// How this process loaded the engine: the facts a launch records, and the two lines that tell "the engine was never
/// loaded" apart from "it loaded and then failed".
/// </summary>
/// <remarks>
/// <para>
/// On iOS the entry point is not ours to write: Godot's .NET module finds no <c>hostfxr</c> and no <c>coreclr</c> in the
/// exported package, so it takes its third route — it opens the NativeAOT library and calls
/// <see cref="GodotEntryPoint"/> in it. Nothing in this class starts anything; it only names what that path looks like
/// once our code runs.
/// </para>
/// <para>
/// The distinguishing facts are cheap and cannot be faked by a packaging mistake:
/// <list type="bullet">
/// <item><see cref="RuntimeFeature.IsDynamicCodeSupported"/> is false — the same test the engine itself uses
/// (<c>Ome.Engine.Frontend/OwnLibrary.cs</c>, <c>Control/DriveServer.cs</c>);</item>
/// <item>the entry assembly has no file behind it, because there is no assembly file to load — the code is inside the
/// native library.</item>
/// </list>
/// </para>
/// <para>
/// The type is here, and not in the Godot host file, because a phone's log is the only place these lines are read: a
/// host can exercise them, and a device run quotes them. See internal docs <c>ENGINE-INTEGRATION.md</c> §4.2.
/// </para>
/// </remarks>
public sealed class EngineIdentity
{
    /// <summary>The symbol Godot resolves in the NativeAOT library; recorded here so a report names it.</summary>
    public const string GodotEntryPoint = "godotsharp_game_main_init";

    /// <param name="isNativeAot">Whether the runtime supports no dynamic code (<see cref="RuntimeFeature.IsDynamicCodeSupported"/>
    /// negated).</param>
    /// <param name="runtime">The runtime's description, e.g. <c>.NET 10.0.0 (Arm64)</c>.</param>
    /// <param name="entryAssemblyLocation">The entry assembly's file, or empty when the code has no file.</param>
    public EngineIdentity(bool isNativeAot, string runtime, string entryAssemblyLocation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtime);
        ArgumentNullException.ThrowIfNull(entryAssemblyLocation);
        IsNativeAot = isNativeAot;
        Runtime = runtime;
        EntryAssemblyLocation = entryAssemblyLocation;
    }

    /// <summary>Whether this process runs without a JIT: the property the whole iOS design rests on.</summary>
    public bool IsNativeAot { get; }

    /// <summary>The runtime's own description, for the log and the diagnostics package.</summary>
    public string Runtime { get; }

    /// <summary>The entry assembly's file location; empty under NativeAOT, a path under a JIT host.</summary>
    public string EntryAssemblyLocation { get; }

    /// <summary>Whether the code has no assembly file behind it, as an image built by NativeAOT does not.</summary>
    public bool EntryAssemblyHasNoFile => EntryAssemblyLocation.Length == 0;

    /// <summary>The one line that says which kind of process this is.</summary>
    public string Summary => IsNativeAot
        ? "NativeAOT engine: no JIT, code loaded from the embedded library"
        : "managed engine: a runtime with dynamic code support is hosting this build";

    /// <summary>The warning a build that can compile code deserves, or null when it is the expected AOT image.</summary>
    public string? Warning => IsNativeAot
        ? null
        : "this build can run generated code; an iOS device build must not (check PublishAot/NativeLib)";

    /// <summary>The lines a launch records: how the engine was loaded, not that it was started by us.</summary>
    /// <param name="engineVersion">The engine version the host knows, if it knows one.</param>
    public IReadOnlyList<string> Describe(string? engineVersion = null) =>
    [
        $"aot={IsNativeAot}",
        $"runtime={Runtime}",
        $"entry={GodotEntryPoint}",
        $"assembly-location={(EntryAssemblyHasNoFile ? "<none: code is in the native library>" : EntryAssemblyLocation)}",
        $"engine-version={engineVersion ?? "<unknown>"}",
    ];

    /// <summary>The same facts, read off the running process.</summary>
    public static EngineIdentity FromProcess() => new(
        isNativeAot: !RuntimeFeature.IsDynamicCodeSupported,
        runtime: RuntimeInformation.FrameworkDescription + " (" + RuntimeInformation.ProcessArchitecture + ")",
        entryAssemblyLocation: ReadEntryAssemblyLocation());

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(
        "SingleFile", "IL3000",
        Justification = "The empty answer is the observation this line exists for: on iOS the code arrives inside a " +
                        "native image, and no assembly file is expected to be found.")]
    private static string ReadEntryAssemblyLocation()
    {
        try
        {
            return System.Reflection.Assembly.GetEntryAssembly()?.Location ?? "";
        }
        catch (Exception)
        {
            // A host that refuses to answer is indistinguishable from an AOT image for our purpose.
            return "";
        }
    }
}
