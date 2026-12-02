using System.Globalization;
using System.IO.Compression;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>A produced bundle: where it is, and what it had to leave out to fit.</summary>
/// <param name="Path">The zip file, in the app's Documents so the Files app can hand it over.</param>
/// <param name="Summary">Its contents and exclusions.</param>
/// <param name="UncompressedBytes">The size of the files inside it.</param>
public sealed record BundleResult(string Path, BundleSummary Summary, long UncompressedBytes);

/// <summary>
/// Packs <c>Diagnostics/</c> into the zip a user shares, within the contract's size ceiling.
/// </summary>
/// <remarks>
/// <para>
/// The bundle holds the package and nothing else: no game data, no save contents, no device identifier. What does not
/// fit is decided by an order that never costs the newest evidence — oldest frames first, then the oldest log
/// generations — and every omission is written into <c>index.json</c>'s <c>bundle</c> object so a reader can tell a
/// short package from a complete one.
/// </para>
/// <para>
/// Handing the zip to iOS's share sheet is the host's job (a native <c>UIActivityViewController</c> bridge); the
/// runtime guarantees a file at a Files-app-visible path, which is also the fallback when a LiveContainer build has no
/// working export button.
/// </para>
/// </remarks>
public static class DiagnosticsBundle
{
    /// <summary>The folder name the contract gives the package; inside the zip every entry starts with it.</summary>
    public const string PackageFolderName = "Diagnostics";

    /// <summary>
    /// Builds <c>diag-&lt;utc&gt;.zip</c> under <paramref name="exportDirectory"/>.
    /// </summary>
    /// <param name="diagnosticsDirectory">The <c>Diagnostics</c> folder to pack.</param>
    /// <param name="exportDirectory">Where the zip goes; Files-app visible, so the user can also drag it out.</param>
    /// <param name="stamp">The build identity quoted in the zip's <c>index.json</c>.</param>
    /// <param name="saves">Save metadata to record (hashes only), when the caller collected it.</param>
    /// <param name="maxBytes">The zip's ceiling; oldest frames and logs are left out to stay under it.</param>
    /// <param name="now">The time the bundle is made at; defaults to now.</param>
    public static BundleResult Create(string diagnosticsDirectory, string exportDirectory, BuildStamp stamp,
                                      IReadOnlyList<SaveFingerprint>? saves = null,
                                      long maxBytes = 50L * 1024 * 1024,
                                      DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportDirectory);
        ArgumentNullException.ThrowIfNull(stamp);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1024 * 1024);
        DateTimeOffset createdAt = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();

        System.IO.Directory.CreateDirectory(exportDirectory);
        string path = Path.Combine(exportDirectory,
            "diag-" + createdAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip");

        List<BundleFile> plan = Plan(diagnosticsDirectory);
        IReadOnlyList<FrameValidation> frames = FrameIndex.Scan(diagnosticsDirectory);
        var droppedFrames = new List<int>();
        var droppedLogs = new List<string>();

        // Drop from the least valuable end until the zip fits: oldest frame, then oldest log generation. The newest
        // frame, crash.txt, scene.txt, build.txt and the current log are never candidates.
        for (int attempt = 0; attempt < 64; attempt++)
        {
            Write(path, plan, diagnosticsDirectory, stamp, saves, frames, droppedFrames, droppedLogs, createdAt);
            long size = new FileInfo(path).Length;
            if (size <= maxBytes) return Finish(path, plan, droppedFrames, droppedLogs, createdAt, size);

            if (TryDropOldestFrame(plan, frames, droppedFrames)) continue;
            if (TryDropOldestLog(plan, droppedLogs)) continue;
            throw new InvalidOperationException(
                $"the diagnostics bundle cannot fit in {maxBytes} bytes even without frames and older logs ({size})");
        }
        throw new InvalidOperationException("the diagnostics bundle could not be made to fit");
    }

    private static BundleResult Finish(string path, List<BundleFile> plan, List<int> droppedFrames,
                                       List<string> droppedLogs, DateTimeOffset createdAt, long size)
    {
        long payload = plan.Sum(file => file.Bytes);
        var summary = new BundleSummary(createdAt, payload, droppedFrames, droppedLogs);
        return new BundleResult(path, summary, payload);
    }

    private static void Write(string path, List<BundleFile> plan, string diagnosticsDirectory, BuildStamp stamp,
                              IReadOnlyList<SaveFingerprint>? saves, IReadOnlyList<FrameValidation> frames,
                              List<int> droppedFrames, List<string> droppedLogs, DateTimeOffset createdAt)
    {
        string staging = path + ".tmp";
        try
        {
            using (var stream = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (BundleFile file in plan)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(
                        PackageFolderName + "/" + file.Relative.Replace('\\', '/'), CompressionLevel.Fastest);
                    using Stream target = entry.Open();
                    using var source = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    source.CopyTo(target);
                }
                // index.json goes last and carries the export summary, so a reader sees which parts were left out.
                byte[] index = FrameIndex.BuildIndexJson(
                    frames, stamp, saves,
                    new BundleSummary(createdAt, plan.Sum(file => file.Bytes), droppedFrames, droppedLogs),
                    createdAt);
                ZipArchiveEntry indexEntry = zip.CreateEntry(PackageFolderName + "/" + FrameIndex.IndexFileName,
                                                             CompressionLevel.Fastest);
                using Stream indexTarget = indexEntry.Open();
                indexTarget.Write(index);
            }
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A leftover staging file sits in the export folder; the next export replaces it.
            }
        }
    }

    private static List<BundleFile> Plan(string diagnosticsDirectory)
    {
        var files = new List<BundleFile>();
        foreach (string file in System.IO.Directory.EnumerateFiles(diagnosticsDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(diagnosticsDirectory, file);
            // The export folder lives beside the package, never inside it; index.json is rewritten for the bundle.
            if (relative.StartsWith("exports" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            if (string.Equals(relative, FrameIndex.IndexFileName, StringComparison.Ordinal)) continue;
            if (relative.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            files.Add(new BundleFile(relative, file, new FileInfo(file).Length));
        }
        files.Sort((left, right) => string.Compare(left.Relative, right.Relative, StringComparison.Ordinal));
        return files;
    }

    private static bool TryDropOldestFrame(List<BundleFile> plan, IReadOnlyList<FrameValidation> frames,
                                           List<int> droppedFrames)
    {
        foreach (FrameValidation frame in frames)
        {
            if (droppedFrames.Contains(frame.Seq)) continue;
            string prefix = frame.RelativeDirectory;
            int removed = plan.RemoveAll(file => file.Relative.StartsWith(
                prefix + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            if (removed == 0) continue;
            droppedFrames.Add(frame.Seq);
            return true;
        }
        return false;
    }

    private static bool TryDropOldestLog(List<BundleFile> plan, List<string> droppedLogs)
    {
        // Oldest generation by name; the newest log is the current one and stays whatever happens.
        BundleFile? oldest = plan
            .Where(file => Path.GetFileName(file.Relative).StartsWith(DiagnosticsLog.FilePrefix, StringComparison.Ordinal))
            .OrderBy(file => file.Relative, StringComparer.Ordinal)
            .FirstOrDefault();
        if (oldest is null) return false;
        plan.Remove(oldest);
        droppedLogs.Add(Path.GetFileName(oldest.Relative));
        return true;
    }

    private sealed record BundleFile(string Relative, string FullPath, long Bytes);
}
