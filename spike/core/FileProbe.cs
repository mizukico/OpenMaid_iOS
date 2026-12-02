using System.Text;

namespace SpikeCore;

/// <summary>
/// File access in the writable sandbox the engine will keep games, saves and logs in. Bundle reads
/// are not here: an exported Godot app ships its data inside a .pck, so reading next to the
/// executable with System.IO proves nothing. That belongs to the engine's own VFS, which the
/// Godot-side bundle probe exercises.
/// </summary>
public static class FileProbe
{
    /// <param name="sandboxRoot">A writable directory (Godot's <c>user://</c>, globalised).</param>
    public static IReadOnlyList<ProbeResult> Run(string sandboxRoot)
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

        return results;
    }
}
