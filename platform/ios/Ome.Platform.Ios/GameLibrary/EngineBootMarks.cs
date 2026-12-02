namespace Ome.Platform.Ios;

/// <summary>
/// The two boot markers, as constants, so the exact strings a device report is grepped for live in one testable place.
/// </summary>
/// <remarks>
/// <c>stage=engine-entry-enter</c> is written from the module initializer — inside the engine entry Godot called, before any
/// scene — and <c>stage=main-ready</c> once the host layer's start has run. The last of the two in <c>boot.log</c> is
/// the answer to "did the entry complete or die": <c>engine-entry-enter</c> alone means the entry began and never reached
/// the app's own code.
/// </remarks>
public static class EngineBootMarks
{
    /// <summary>The engine entry has begun executing the image this code is compiled into.</summary>
    public const string EntryEntered = "stage=engine-entry-enter";

    /// <summary>The app reached its own start, so the entry completed.</summary>
    public const string MainReady = "stage=main-ready";

    /// <summary>The marker line for a stage and a session id (the shape <c>boot.log</c> carries).</summary>
    /// <param name="stage">One of the two stage constants.</param>
    /// <param name="session">The app session's id.</param>
    public static string Marker(string stage, string session) => $"[boot] {stage} session={session}";
}
