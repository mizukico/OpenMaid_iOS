using System.Diagnostics;

namespace SpikeCore;

/// <summary>One data pack found beside the executable.</summary>
public sealed record PackFile(string FullPath, string Name, long Bytes)
{
    /// <summary>"data.pck 12345 bytes", the form the report uses.</summary>
    public string Describe() => $"{Name} {Bytes} bytes";
}

/// <summary>
/// The platform-independent half of the engine/bundle probes: where the pack is, whether the bundle can be written, and
/// what a loose file view would show. Everything here works from paths, so it is unit-tested on a development host; the
/// one probe that needs the engine's own virtual file system lives on the Godot side and asks this type only for the
/// app directory.
/// </summary>
/// <remarks>
/// Every method answers with a <see cref="ProbeResult"/> rather than throwing: an unknown app directory and a missing
/// pack are findings, not exceptions, and the device report has to say which one happened.
/// </remarks>
public static class BundleProbes
{
    /// <summary>The file a write probe creates and removes; named so a leftover is recognisable.</summary>
    public const string WriteProbeFileName = "probe-write.txt";

    /// <summary>The failure a probe reports when it needed the app directory and there is none.</summary>
    public static ProbeResult NeedsDirectory(string name, AppLocation location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(location);
        return Failed(name, $"app directory is unknown: {location.Problem}");
    }

    /// <summary>
    /// <c>bundle.pack-present</c>: the engine's data pack beside the executable. Fails when the directory is unknown, when
    /// nothing is there, and when the scan itself cannot read it; the detail always names the directory it looked in.
    /// </summary>
    public static ProbeResult PackPresent(AppLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var watch = Stopwatch.StartNew();
        const string name = "bundle.pack-present";
        if (!location.Resolved) return NeedsDirectory(name, location);

        string directory = location.Directory;
        try
        {
            IReadOnlyList<PackFile> packs = PacksIn(directory);
            watch.Stop();
            if (packs.Count == 0)
            {
                return Failed(name, $"no .pck in {directory}: the engine's data pack is not beside the executable",
                    watch.ElapsedMilliseconds);
            }

            string listed = string.Join(", ", packs.Select(pack => pack.Describe()));
            return Ok(name, $"{packs.Count} pack(s) in {directory}: {listed}", watch.ElapsedMilliseconds);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or DirectoryNotFoundException)
        {
            watch.Stop();
            return Failed(name, $"scanning {directory} failed: {error.GetType().Name}: {error.Message}",
                watch.ElapsedMilliseconds);
        }
    }

    /// <summary>The packs in a directory, by name, with their sizes. Throws for a directory that is not one.</summary>
    public static IReadOnlyList<PackFile> PacksIn(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Path.IsPathRooted(directory))
            throw new ArgumentException($"'{directory}' is a relative path; the pack scan needs an absolute directory",
                nameof(directory));
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"'{directory}' does not exist");

        return Directory
            .GetFiles(directory, "*.pck")
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new PackFile(path, Path.GetFileName(path), new FileInfo(path).Length))
            .ToArray();
    }

    /// <summary>
    /// <c>bundle.write-per-layout</c>: can the app write beside its own executable, and is that what this layout expects?
    /// The file is created at an absolute path under the resolved app directory, checked to exist there, then removed; the
    /// detail always names the path that was actually written.
    /// </summary>
    public static ProbeResult WritePerLayout(AppLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var watch = Stopwatch.StartNew();
        const string name = "bundle.write-per-layout";
        if (!location.Resolved) return NeedsDirectory(name, location);

        AppLayout layout = LayoutDetector.Detect(location.ExecutablePath, location.Directory);
        bool expectedWritable = LayoutDetector.ExpectsWritableBundle(layout);
        string target = Path.Combine(location.Directory, WriteProbeFileName);
        if (!Path.IsPathRooted(target))
        {
            watch.Stop();
            return Failed(name, $"refusing to write a relative path '{target}' for layout={layout}", watch.ElapsedMilliseconds);
        }

        bool wrote = false;
        string? failure = null;
        try
        {
            File.WriteAllText(target, "x");
            // The point of the probe is that the app directory accepted the file, so check the path rather than trust the
            // call: a relative write would succeed somewhere else and report a false positive.
            wrote = File.Exists(target);
            if (!wrote) failure = "the file was not at the path afterwards";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException)
        {
            failure = $"{error.GetType().Name}: {error.Message}";
        }
        finally
        {
            try
            {
                if (File.Exists(target)) File.Delete(target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failure ??= "the probe file could not be removed";
            }
        }

        watch.Stop();
        string expected = expectedWritable ? "writable" : "read-only";
        string observed = wrote ? "writable" : "read-only";
        // The audit's acceptance line is "target=" in the detail: the path is the evidence, a relative one would not be.
        string detail = $"layout={layout} expects {expected}, observed {observed}; target={target}";
        if (failure is not null) detail += $" ({failure})";
        detail += "; " + LayoutDetector.Describe(layout);
        return wrote == expectedWritable
            ? Ok(name, detail, watch.ElapsedMilliseconds)
            : Failed(name, detail + "; UNEXPECTED for this layout, reported as a failure", watch.ElapsedMilliseconds);
    }

    /// <summary>
    /// <c>bundle.loose-file-view</c>, recorded rather than asserted: what a plain file check sees where the engine's pack
    /// holds the data. It never fails a run, but it does say when the app directory is unknown.
    /// </summary>
    public static string LooseFileDetail(AppLocation location, string fileName)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (!location.Resolved) return $"app directory is unknown, so no loose copy could be looked for: {location.Problem}";

        string loose = Path.Combine(location.Directory, fileName);
        bool exists = File.Exists(loose);
        bool remapped = File.Exists(loose + ".remap");
        return exists
            ? $"a loose {fileName} also exists at {loose}"
            : $"no loose {fileName} at {loose} - expected, the data ships inside the .pck"
              + (remapped ? $" (a {fileName}.remap is there, which is how an exported project stores it)" : "");
    }

    private static ProbeResult Ok(string name, string detail, long elapsedMs = 0) =>
        new() { Name = name, Ok = true, Detail = detail, ElapsedMs = elapsedMs };

    private static ProbeResult Failed(string name, string detail, long elapsedMs = 0) =>
        new() { Name = name, Ok = false, Detail = detail, ElapsedMs = elapsedMs };
}
