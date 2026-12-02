using System.Text;

namespace SpikeCore;

/// <summary>
/// File access on the device: the writable sandbox the engine will keep games, saves and logs in,
/// and the read-only app bundle it ships with. The second half matters as much as the first: OME
/// must never write next to its own assembly on iOS.
/// </summary>
public static class FileProbe
{
    /// <summary>
    /// <paramref name="sandboxRoot"/> is a writable directory (Godot's <c>user://</c> globalised),
    /// <paramref name="bundleFile"/> is a file inside the read-only app bundle (<c>res://</c>).
    /// </summary>
    public static IReadOnlyList<ProbeResult> Run(string sandboxRoot, string bundleFile)
    {
        var results = new List<ProbeResult>();
        Directory.CreateDirectory(sandboxRoot);

        results.Add(Probes.Timed("file.write-read-delete", () =>
        {
            var path = Path.Combine(sandboxRoot, "probe.txt");
            var payload = "openmaid-ios-spike\nline2\naerü";
            File.WriteAllText(path, payload, new UTF8Encoding(false));
            var read = File.ReadAllText(path, new UTF8Encoding(false));
            var bytes = new FileInfo(path).Length;
            File.Delete(path);
            var deleted = !File.Exists(path);
            if (read != payload) throw new InvalidOperationException("round-trip text differs");
            if (!deleted) throw new InvalidOperationException("delete left the file behind");
            return $"utf8+unicode ok; bytes={bytes}; path={path}";
        }));

        results.Add(Probes.Timed("file.append-enumerate", () =>
        {
            var path = Path.Combine(sandboxRoot, "append.txt");
            File.WriteAllText(path, "a");
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None))
            {
                stream.Write("bc"u8);
            }
            var length = new FileInfo(path).Length;
            var found = Directory.EnumerateFiles(sandboxRoot, "*.txt").Any(p => Path.GetFileName(p) == "append.txt");
            File.Delete(path);
            if (length != 3) throw new InvalidOperationException($"appended size {length}, expected 3");
            if (!found) throw new InvalidOperationException("enumerate missed the file");
            return "append and enumerate ok";
        }));

        results.Add(Probes.Timed("file.bundle-read", () =>
        {
            if (!File.Exists(bundleFile)) throw new FileNotFoundException("bundle file missing", bundleFile);
            var text = File.ReadAllText(bundleFile);
            return $"read {text.Length} chars from {bundleFile}";
        }));

        results.Add(Probes.TimedDiagnostic("file.bundle-write-refused", () =>
        {
            // Diagnostic: on iOS the app bundle is not writable. A desktop run may well succeed,
            // which is exactly the difference the platform layer has to hide from the engine.
            var target = Path.Combine(Path.GetDirectoryName(bundleFile) ?? sandboxRoot, "probe-write.txt");
            try
            {
                File.WriteAllText(target, "x");
                File.Delete(target);
                return "writable (desktop-like); iOS must refuse this";
            }
            catch (Exception ex)
            {
                return $"refused as expected on iOS: {ex.GetType().Name}";
            }
        }));

        return results;
    }
}
