namespace Ome.Platform.Ios;

/// <summary>
/// What the host could observe about the engine in this process: whether the process is an AOT one, where the engine image
/// should be and whether it carries Godot's entry point, whether the engine's own assembly is loaded, and whether the game
/// root still exists.
/// </summary>
/// <param name="ProcessIsAot">Whether this process runs without a JIT (<c>!RuntimeFeature.IsDynamicCodeSupported</c>).</param>
/// <param name="Runtime">The runtime's description, for the identifier the screen shows.</param>
/// <param name="EngineImagePath">Where the engine image was looked for (<c>Frameworks/OME.framework/OME</c> or a sibling dylib).</param>
/// <param name="ImageExists">Whether that file is there.</param>
/// <param name="ImageExportsEntryPoint">Whether it exports <see cref="EngineEvidence.EntryPoint"/>.</param>
/// <param name="EngineAssemblyLoaded">Whether the engine's own assembly (<c>OME</c>) is loaded in this process.</param>
/// <param name="GameRootExists">Whether the directory the player picked is still there.</param>
public readonly record struct EngineImageFacts(
    bool ProcessIsAot,
    string Runtime,
    string? EngineImagePath,
    bool ImageExists,
    bool ImageExportsEntryPoint,
    bool EngineAssemblyLoaded,
    bool GameRootExists)
{
    /// <summary>Facts for a process whose engine state could not be inspected at all (a managed shell).</summary>
    /// <param name="processIsAot">Whether the process is an AOT one.</param>
    /// <param name="runtime">The runtime description.</param>
    public static EngineImageFacts None(bool processIsAot, string runtime) =>
        new(processIsAot, runtime, null, false, false, false, false);
}

/// <summary>
/// The rule that decides whether the shell may show the green "engine started" state: <b>the engine image must be there and
/// must carry Godot's entry point</b>, and the game root must still exist.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the process being AOT is not enough.</b> On iOS Godot publishes the <i>game project's</i> assembly as a NativeAOT
/// image too, so a shell-only build (the Phase-1 spike, or a build whose engine was not packaged) is also an AOT process:
/// <c>IsNativeAot</c> is a property of the process, not of the engine. Answering green on it means the yellow state is
/// unreachable in exactly the builds it was written for. The evidence that cannot be faked is the engine image's own export
/// table: <c>godotsharp_game_main_init</c> is the symbol Godot calls into that image (<c>gd_mono.cpp:517</c>).
/// </para>
/// <para>
/// The checks are ordered so the yellow state means "not packaged" and red means "packaged but broken", which is what the
/// two colours are for.
/// </para>
/// </remarks>
public static class EngineEvidence
{
    /// <summary>The one symbol that proves an image is an engine build rather than a shell.</summary>
    public const string EntryPoint = "godotsharp_game_main_init";

    /// <summary>
    /// Decides the launch outcome from observable facts. Pure: the host gathers the facts (files, exports, assemblies), a
    /// test supplies them.
    /// </summary>
    /// <param name="facts">What was observed.</param>
    /// <param name="gameRoot">The directory the player picked, for the sentence and the identifier.</param>
    /// <returns>Started, NotAvailable (not packaged) or Failed (packaged but broken).</returns>
    public static EngineStartReport Decide(in EngineImageFacts facts, string gameRoot)
    {
        if (!facts.ProcessIsAot)
        {
            return EngineStartReport.NotAvailable(
                $"aot=False runtime={facts.Runtime}: this is a managed process, so no engine image is loaded");
        }

        if (facts.EngineImagePath is null || !facts.ImageExists)
        {
            return EngineStartReport.NotAvailable(
                $"aot=True runtime={facts.Runtime} image={facts.EngineImagePath ?? "<not looked for>"}: "
                + "the process is AOT but this build carries no engine image");
        }

        if (!facts.ImageExportsEntryPoint)
        {
            return EngineStartReport.Failed(
                $"引擎镜像存在但没有入口符号 {EntryPoint}，这个包里的不是可用的引擎",
                facts.EngineImagePath);
        }

        if (!facts.GameRootExists)
        {
            return EngineStartReport.Failed($"游戏目录不存在：{gameRoot}", "DirectoryNotFound");
        }

        string root = Path.GetFileName(gameRoot.TrimEnd(Path.DirectorySeparatorChar, '/'));
        string loaded = facts.EngineAssemblyLoaded ? "assembly=loaded" : "assembly=unlisted";
        return EngineStartReport.Started(
            $"aot=True runtime={facts.Runtime} entry={EntryPoint} {loaded} root={root}");
    }
}
