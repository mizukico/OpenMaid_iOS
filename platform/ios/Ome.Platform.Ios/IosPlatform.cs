using System.Runtime.InteropServices;

namespace Ome.Platform.Ios;

/// <summary>
/// The one object the iOS host holds: the sandbox, the log, the name resolver and the lifecycle, wired together and
/// started in a fixed order.
/// </summary>
/// <remarks>
/// <para>
/// The host (the Godot build's <c>Main</c>) creates this before it reads any argument and keeps it for the process's
/// life; everything else in the port asks it for a path instead of building one. <see cref="Start"/> is the whole
/// definition of "the app is up": it proves the container was read correctly, creates the six folders, clears the
/// scratch space, and writes the launch banner a support report starts with.
/// </para>
/// <para>
/// It holds no Godot type, so a developer can run the same start-up on a Windows host with a temporary container, and
/// the tests here do exactly that.
/// </para>
/// </remarks>
public sealed class IosPlatform
{
    private IosPlatform(IosSandboxLayout layout, PlatformLog log, AnyCaseNameResolver names, AppActivation activation)
    {
        Layout = layout;
        Log = log;
        Names = names;
        Activation = activation;
    }

    /// <summary>The sandbox folders the app writes to.</summary>
    public IosSandboxLayout Layout { get; }

    /// <summary>The app's log file.</summary>
    public PlatformLog Log { get; }

    /// <summary>Resolves a file by the name AGE records, on a case-sensitive container.</summary>
    public AnyCaseNameResolver Names { get; }

    /// <summary>The app's lifecycle state, which the host feeds from iOS's notifications.</summary>
    public AppActivation Activation { get; }

    /// <summary>
    /// The platform layer over <paramref name="environment"/>, or over the running process's container when it is
    /// null. Nothing is created until <see cref="Start"/>.
    /// </summary>
    /// <param name="environment">The container to use; a test passes a temporary one.</param>
    /// <param name="mirror">Also receives every log line; the Godot host passes its own print.</param>
    public static IosPlatform Create(PlatformEnvironment? environment = null, Action<LogLevel, string>? mirror = null)
    {
        PlatformEnvironment resolved = environment ?? PlatformEnvironment.FromCurrentProcess();
        var layout = new IosSandboxLayout(resolved);
        var log = new PlatformLog(layout.Folder(SandboxFolder.Logs), mirror: mirror);
        return new IosPlatform(layout, log, new AnyCaseNameResolver(namesMatchExactly: true), new AppActivation());
    }

    /// <summary>
    /// Reads the container, creates the folders and records the launch. Throws
    /// <see cref="InvalidOperationException"/> when a folder would lie outside the container it came from, which is the
    /// one condition that must stop the app before it writes anywhere.
    /// </summary>
    /// <returns>The folders this launch created, for the banner and the log.</returns>
    public IReadOnlyList<string> Start()
    {
        if (!Layout.IsWellFormed(out string reason))
            throw new InvalidOperationException($"the app's sandbox layout is not usable: {reason}");

        IReadOnlyList<string> created = Layout.CreateAll();
        int cleared = Layout.ClearTemp();
        var runtime = RuntimeInformation.FrameworkDescription;
        Log.Info("platform", $"OpenMaid iOS platform layer starting on {RuntimeInformation.OSDescription} "
                             + $"({RuntimeInformation.ProcessArchitecture}), {runtime}");
        Log.Info("platform", $"sandbox created {created.Count} folder(s), cleared {cleared} temporary entr"
                             + $"{(cleared == 1 ? "y" : "ies")}");
        foreach (string line in Layout.Describe().Split(Environment.NewLine, StringSplitOptions.None))
            Log.Info("sandbox", line);
        Activation.Activate();
        return created;
    }
}
