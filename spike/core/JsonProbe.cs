using System.Text.Json;

namespace SpikeCore;

/// <summary>
/// JSON, both ways. The source-generated path must work on the device; the reflection path is
/// recorded because if OME's save/profile code relies on it, iOS AOT decides whether that code
/// survives trimming.
/// </summary>
public static class JsonProbe
{
    public static IReadOnlyList<ProbeResult> Run(IReadOnlyList<ProbeResult> soFar)
    {
        var results = new List<ProbeResult>();

        results.Add(Probes.Timed("json.sourcegen-roundtrip", () =>
        {
            var report = new SpikeReport
            {
                Reason = "json-probe",
                GeneratedAtUtc = DateTime.UtcNow.ToString("O"),
                Results = [.. soFar],
            };
            var json = SpikeReport.ToJson(report);
            var back = SpikeReport.FromJson(json);
            if (back is null) throw new InvalidOperationException("deserialized to null");
            if (back.Results.Count != soFar.Count)
                throw new InvalidOperationException($"results {back.Results.Count} != {soFar.Count}");
            if (back.Schema != report.Schema) throw new InvalidOperationException("schema lost");
            return $"serialized {json.Length} chars, {back.Results.Count} results back";
        }));

        results.Add(Probes.TimedDiagnostic("json.reflection", () =>
        {
            // Diagnostic: reflection-based JSON is the pattern iOS AOT cannot serve in general.
            // Whether it runs here is the finding, not a failure of the spike.
            var report = new SpikeReport { Reason = "reflection-probe", Results = [.. soFar] };
#pragma warning disable IL2026, IL3050 // Probing the unsupported path is the point of this probe.
            var json = JsonSerializer.Serialize(report);
            var back = JsonSerializer.Deserialize<SpikeReport>(json);
#pragma warning restore IL2026, IL3050
            return $"supported: {json.Length} chars, results back {back?.Results.Count ?? -1}";
        }));

        return results;
    }
}
