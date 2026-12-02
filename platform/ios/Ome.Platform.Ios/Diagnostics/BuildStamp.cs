using System.Globalization;
using System.Reflection;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// What build produced this app, in the form the bug report quotes (`DIAGNOSTICS-SCHEMA.md` §2).
/// </summary>
/// <remarks>
/// <para>
/// The stamp comes from an embedded <c>build-stamp.txt</c> that the project's own target writes at build time, so no
/// reflection over assembly attributes is involved (an AOT/trimmed build may drop them, a manifest resource cannot be
/// dropped). The environment overrides exist for tests and for a CI that runs the tests without building the stamp.
/// </para>
/// <para>
/// The data version is not a build fact: it is read from the game that the user imported, so it is attached at
/// startup (<see cref="DiagnosticsSession.AttachGame"/>) and appears on <c>build.txt</c>'s second line.
/// </para>
/// </remarks>
public sealed record BuildStamp
{
    /// <summary>The embedded file the build writes.</summary>
    public const string ResourceName = "Ome.Platform.Ios.build-stamp.txt";

    /// <summary>The short commit the app was built from, or <c>unknown</c>.</summary>
    public required string Commit { get; init; }

    /// <summary>When it was built, UTC.</summary>
    public required DateTimeOffset BuiltAtUtc { get; init; }

    /// <summary>How it was built: <c>ci</c>, <c>local</c>, or whatever the pipeline names itself.</summary>
    public required string Channel { get; init; }

    /// <summary>The imported game's identity, e.g. <c>SYS4438/v2.00/APPEND01-03</c>; <c>unknown</c> until attached.</summary>
    public string DataVersion { get; init; } = "unknown";

    /// <summary>The value the report quotes, without its <c>build=</c> label: <c>20261205-1a2b3c4+ci@…</c>.</summary>
    public string StampValue =>
        $"{BuiltAtUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{Commit}+{Channel}"
        + $"@{BuiltAtUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}";

    /// <summary>The first line of <c>build.txt</c>: date, commit, channel and the exact build time.</summary>
    public string BuildLine => "build=" + StampValue;

    /// <summary>The second line of <c>build.txt</c>.</summary>
    public string DataLine => $"data={DataVersion}";

    /// <summary>What the app shows and every report quotes.</summary>
    public string Summary => $"{BuildLine} {DataLine}";

    /// <summary>The stamp this build recorded, with the environment overriding it when the variables are set.</summary>
    public static BuildStamp FromBuild()
    {
        string commit = "unknown";
        string channel = "local";
        DateTimeOffset builtAt = DateTimeOffset.UtcNow;

        if (Environment.GetEnvironmentVariable("OME_BUILD_COMMIT") is { Length: > 0 } fromEnvironment)
            commit = fromEnvironment;
        if (Environment.GetEnvironmentVariable("OME_BUILD_CHANNEL") is { Length: > 0 } channelFromEnvironment)
            channel = channelFromEnvironment;
        if (Environment.GetEnvironmentVariable("OME_BUILD_UTC") is { Length: > 0 } utcFromEnvironment
            && DateTimeOffset.TryParse(utcFromEnvironment, CultureInfo.InvariantCulture,
                                       DateTimeStyles.AssumeUniversal, out DateTimeOffset parsedUtc))
            builtAt = parsedUtc;

        if (TryReadEmbedded(out string? embeddedCommit, out DateTimeOffset? embeddedAt, out string? embeddedChannel))
        {
            if (embeddedCommit is { Length: > 0 }) commit = embeddedCommit;
            if (embeddedChannel is { Length: > 0 }) channel = embeddedChannel;
            if (embeddedAt is { } at) builtAt = at;
        }

        return new BuildStamp { Commit = commit, BuiltAtUtc = builtAt.ToUniversalTime(), Channel = channel };
    }

    /// <summary>The two lines of <c>build.txt</c>, newline-terminated as the file is written.</summary>
    public string ToFileText() => BuildLine + "\n" + DataLine + "\n";

    private static bool TryReadEmbedded(out string? commit, out DateTimeOffset? builtAt, out string? channel)
    {
        commit = null;
        builtAt = null;
        channel = null;
        try
        {
            using Stream? stream = typeof(BuildStamp).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null) return false;
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                int equals = line.IndexOf('=');
                if (equals <= 0) continue;
                string key = line[..equals].Trim();
                string value = line[(equals + 1)..].Trim();
                switch (key)
                {
                    case "commit":
                        commit = value;
                        break;
                    case "channel":
                        channel = value;
                        break;
                    case "built_utc" when DateTimeOffset.TryParse(
                        value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at):
                        builtAt = at;
                        break;
                }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            // A build without the stamp file still runs; the report then says "unknown", which is itself the answer.
            return false;
        }
    }
}
