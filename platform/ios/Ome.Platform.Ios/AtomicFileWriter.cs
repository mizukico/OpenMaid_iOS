namespace Ome.Platform.Ios;

/// <summary>
/// Writes a file so that a reader never sees half of it, which an iOS process being killed mid-write makes likely.
/// </summary>
/// <remarks>
/// The bytes go to a sibling temporary file in the same folder (same volume, so the last step is a rename), are flushed
/// to the file system, and only then replace the target. A save or a settings file is therefore either the old content
/// or the new one, never a mixture; a leftover temporary file is harmless and is cleaned with the folder's own scratch
/// space.
/// </remarks>
public static class AtomicFileWriter
{
    /// <summary>Replaces <paramref name="path"/> with <paramref name="bytes"/>, creating its folder when missing.</summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string target = SandboxPathPolicy.Normalize(path);
        string directory = Path.GetDirectoryName(target)
                           ?? throw new ArgumentException($"'{path}' has no folder", nameof(path));
        Directory.CreateDirectory(directory);

        string staging = Path.Combine(directory, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, target, overwrite: true);
        }
        finally
        {
            // A failed move leaves the staging file behind nothing reads; removing it keeps a folder like Saves tidy.
            try
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Best effort: a stale .tmp file is inert.
            }
        }
    }

    /// <summary>Replaces <paramref name="path"/> with <paramref name="text"/> in UTF-8 without a byte-order mark.</summary>
    public static void WriteAllText(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(text));
    }
}
