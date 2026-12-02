using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// #W119: every one of the prologue chain's required resources must be readable through
/// <see cref="ResourceProvider"/> — resolvable, inside its archive, and holding the magic its type claims. The report
/// lands in the workspace's artifacts folder so the document can quote exact numbers.
/// </summary>
public sealed class PrologueChainResourceTests
{
    private static readonly string RealData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static readonly string ChainJson = Environment.GetEnvironmentVariable("OME_PROLOGUE_JSON")
        ?? @"D:\Open-work\bots\frontend2\repo\internal\docs\ios\prologue-chain.json";

    private static readonly string ReportPath = Environment.GetEnvironmentVariable("OME_PROLOGUE_REPORT")
        ?? @"D:\Open-work\bots\frontend2\artifacts\prologue-chain-validation.json";

    [Fact]
    public void EveryRequiredResourceResolvesAndMatchesItsMagic()
    {
        if (!Directory.Exists(RealData) || !File.Exists(ChainJson))
        {
            return;
        }
        ResourceProvider resources = ResourceProvider.Open(RealData);
        JsonArray nodes = (JsonArray)JsonNode.Parse(File.ReadAllText(ChainJson))!["nodes"]!;
        var required = nodes.Where(n => n?["group"]?.GetValue<string>() == "必需").ToList();

        Assert.Equal(135, required.Count);

        var failures = new List<object>();
        var durations = new List<double>();
        long totalBytes = 0;
        int passed = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (JsonNode? node in required)
        {
            string name = node!["name"]!.GetValue<string>();
            string type = node["type"]!.GetValue<string>();
            long? id = node["id"]?.GetValue<long>();
            long expectedOffset = node["offset"]?.GetValue<long>() ?? 0;
            long expectedSize = node["size"]?.GetValue<long>() ?? 0;
            string expectedMagic = node["magic"]?.GetValue<string>() ?? string.Empty;

            ResourceResult<ResourceHandle> resolved = id is { } packed ? resources.Resolve(packed) : resources.Resolve(name);
            if (!resolved.Ok)
            {
                failures.Add(new { name, id, reason = "resolve", error = resolved.Error.ToString(), message = resolved.Message });
                continue;
            }
            ResourceHandle handle = resolved.Value!;
            if (!string.Equals(handle.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                failures.Add(new { name, id, reason = "name-mismatch", actual = handle.Name });
                continue;
            }
            if (handle.Offset != expectedOffset || handle.Size != expectedSize)
            {
                failures.Add(new { name, id, reason = "range-mismatch", expected = new { expectedOffset, expectedSize },
                                   actual = new { handle.Offset, handle.Size } });
                continue;
            }

            var clock = Stopwatch.StartNew();
            ResourceResult<ResourceBytes> header = resources.ReadHeader(handle, 16);
            clock.Stop();
            durations.Add(clock.Elapsed.TotalMilliseconds);
            if (!header.Ok)
            {
                failures.Add(new { name, id, reason = "read", error = header.Error.ToString(), message = header.Message });
                continue;
            }

            string actual = Convert.ToHexString(header.Value!.Bytes[..Math.Min(12, header.Value.Bytes.Length)]).ToLowerInvariant();
            bool magicOk = expectedMagic.Length == 0 || actual.StartsWith(expectedMagic.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase);
            ResourceKind expectedKind = type switch
            {
                "image" => ResourceKind.Image,
                "audio" => ResourceKind.Audio,
                "script" => ResourceKind.Script,
                "movie" => ResourceKind.Movie,
                _ => ResourceKind.Unknown,
            };
            if (!magicOk || header.Value.Kind != expectedKind)
            {
                failures.Add(new { name, id, reason = "magic", expectedMagic, actualMagic = actual,
                                   expectedKind = expectedKind.ToString(), actualKind = header.Value.Kind.ToString() });
                continue;
            }

            if (seen.Add(name))
            {
                totalBytes += handle.Size;
            }
            passed++;
        }

        durations.Sort();
        double p50 = durations.Count == 0 ? 0 : durations[durations.Count / 2];
        double p95 = durations.Count == 0 ? 0 : durations[(int)Math.Min(durations.Count - 1, durations.Count * 0.95)];
        var report = new JsonObject
        {
            ["source"] = ChainJson,
            ["data"] = RealData,
            ["required"] = required.Count,
            ["passed"] = passed,
            ["failed"] = failures.Count,
            ["total_bytes"] = totalBytes,
            ["header_read_ms"] = new JsonObject { ["p50"] = p50, ["p95"] = p95, ["max"] = durations.Count == 0 ? 0 : durations[^1] },
            ["failures"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(failures)),
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
            File.WriteAllText(ReportPath, report.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException)
        {
            // A report the test cannot write must not change the verdict.
        }

        Assert.True(failures.Count == 0,
            $"{failures.Count} required resource(s) failed: " + string.Join("; ",
                failures.Take(5).Select(f => System.Text.Json.JsonSerializer.Serialize(f))));
        Assert.Equal(required.Count, passed);
        Assert.True(totalBytes > 0);
    }

    [Fact]
    public void LooseFirstIsObservableAndTheUnresolvedIdIsNotOnTheProloguePath()
    {
        if (!Directory.Exists(RealData) || !File.Exists(ChainJson))
        {
            return;
        }
        ResourceProvider resources = ResourceProvider.Open(RealData);

        // INIT2.BIN exists both loose (6,148 B) and in DATA1.ALF (3,156 B); the engine loads loose first.
        ResourceResult<ResourceHandle> init2 = resources.Resolve(21_254);
        Assert.True(init2.Ok);
        Assert.Equal("INIT2.BIN", init2.Value!.Name);
        Assert.Null(init2.Value.Archive);
        Assert.Equal(6_148, init2.Value.Size);
        Assert.Equal(Sys4TextLayer.Loose, init2.Value.Layer);

        // The one unresolved set-texture id (global 12613) is not among the required resources.
        JsonArray nodes = (JsonArray)JsonNode.Parse(File.ReadAllText(ChainJson))!["nodes"]!;
        var requiredNames = nodes.Where(n => n?["group"]?.GetValue<string>() == "必需")
            .Select(n => n!["name"]!.GetValue<string>())
            .ToList();
        Assert.DoesNotContain("unresolved-id:", requiredNames);
        Assert.DoesNotContain(requiredNames, n => n.StartsWith("unresolved", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(nodes, n => n?["group"]?.GetValue<string>() == "未解析");
    }
}
