using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpikeCore;

/// <summary>
/// The whole device-side result of one spike run: what the app is, where it ran, and every probe.
/// It is written to <c>user://spike_report.json</c> on the device and printed to the Xcode console,
/// so the Phase 1 gate can be judged from evidence instead of a screenshot.
/// </summary>
public sealed class SpikeReport
{
    public string Schema { get; init; } = "openmaid.ios.spike/2";

    /// <summary>Why the run happened: <c>startup</c>, <c>manual</c> or <c>resume</c>.</summary>
    public string Reason { get; init; } = "";

    public string GeneratedAtUtc { get; init; } = "";

    /// <summary>Where the report file lives on the device (iOS sandbox path).</summary>
    public string ReportPath { get; init; } = "";

    /// <summary>The detected install layout, and what it means for the probes' expectations.</summary>
    public string Layout { get; init; } = "";

    public string GodotVersion { get; init; } = "";

    public string AppVersion { get; init; } = "";

    public List<ProbeResult> Results { get; init; } = [];

    [JsonIgnore]
    public int FailedCount => Results.Count(r => !r.Ok && !r.Diagnostic);

    [JsonIgnore]
    public bool Passed => FailedCount == 0;

    public static string ToJson(SpikeReport report) =>
        JsonSerializer.Serialize(report, SpikeJsonContext.Default.SpikeReport);

    public static SpikeReport? FromJson(string json) =>
        JsonSerializer.Deserialize(json, SpikeJsonContext.Default.SpikeReport);
}

/// <summary>
/// Source-generated serialization: the AOT-safe path. The reflection-based overload the engine
/// might otherwise use is probed separately, and the difference is the finding.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SpikeReport))]
[JsonSerializable(typeof(ProbeResult))]
internal sealed partial class SpikeJsonContext : JsonSerializerContext;
