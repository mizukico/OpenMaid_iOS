using System.Globalization;
using System.Text;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// Writes a frame's <c>manifest.json</c> the way the frontend does (overlay/godot's <c>IosFrameCapture</c>): the
/// runtime no longer writes one, it validates the one it is given. A test uses this to stand in for the frontend.
/// </summary>
public static class FrontendManifest
{
    /// <summary>Writes the contract's §4 manifest for <paramref name="seq"/>, optionally leaving a field out.</summary>
    public static string Write(string root, int seq, IReadOnlyList<string> layers,
                               IReadOnlyList<string>? missing = null, BuildStamp? stamp = null,
                               string? omitField = null, IReadOnlyList<string>? layerOrder = null,
                               IReadOnlyList<string>? layersMissing = null)
    {
        string directory = Path.Combine(root, "frames", seq.ToString("0000", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "manifest.json");

        var json = new StringBuilder();
        json.Append("{\n");
        json.Append($"  \"seq\": {seq},\n");
        json.Append("  \"captured_at_utc\": \"2026-12-05T04:12:03Z\",\n");
        json.Append("  \"trigger\": \"manual\",\n");
        if (omitField != "build")
            json.Append($"  \"build\": \"{(stamp ?? DefaultStamp()).StampValue}\",\n");
        json.Append("  \"scene\": {\"id\": \"SC3050\", \"mode\": \"adv\", \"chapter\": \"3\", \"script\": \"$3$SC3050.BIN\"},\n");
        json.Append("  \"layer_order\": [");
        json.Append(string.Join(", ", (layerOrder ?? ["bg", "chara", "fx", "ui", "text"]).Select(name => $"\"{name}\"")));
        json.Append("],\n");
        json.Append("  \"layers\": [");
        json.Append(string.Join(", ", layers.Select(layer =>
            $"{{\"name\": \"{layer}\", \"file\": \"pass-{layer}.png\", \"visible\": true}}")));
        json.Append("],\n");
        var gaps = layersMissing ?? missing ?? [];
        json.Append("  \"layers_missing\": [");
        json.Append(string.Join(", ", gaps.Select(name => $"\"{name}\"")));
        json.Append("],\n");
        json.Append("  \"shot\": \"shot.png\",\n");
        json.Append("  \"viewport\": {\"w\": 1280, \"h\": 720, \"scale\": 2},\n");
        json.Append("  \"draw_calls\": {\"file\": \"drawtrace.jsonl\", \"count\": 12}\n");
        json.Append("}\n");
        File.WriteAllText(path, json.ToString(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>The fixture's stamp, for a helper call that does not carry one.</summary>
    public static BuildStamp DefaultStamp() => new()
    {
        Commit = "1a2b3c4",
        BuiltAtUtc = DiagnosticsFixture.BuiltAt,
        Channel = "ci",
        DataVersion = "SYS4438/v2.00/APPEND01-03",
    };
}
