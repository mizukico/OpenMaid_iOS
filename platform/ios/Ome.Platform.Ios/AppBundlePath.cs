using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Ome.Platform.Ios;

/// <summary>
/// Finds an application's bundle identifier from the running executable alone: the <c>*.app</c> directory that contains
/// it, that bundle's <c>Info.plist</c>, and — when the plist cannot be read — the bundle's own name.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not the platform API.</b> The shell runs inside Godot, which exposes no bundle-id call, and on iOS the answer
/// is always on disk: the executable lives under <c>…/Applications/&lt;id&gt;.app/</c>. Reading that path is what makes a
/// LiveContainer install report its real identifier instead of a bare <c>unknown</c>.
/// </para>
/// <para>
/// <b>Why the fallback says what is missing.</b> A status page that prints <c>unknown</c> tells the person holding the
/// phone nothing. <see cref="Unknown"/> names what was looked for, so a screenshot separates "this build has no plist"
/// from "the lookup crashed".
/// </para>
/// </remarks>
public static class AppBundlePath
{
    /// <summary>The text shown when no identifier can be resolved.</summary>
    public const string Unknown = "unknown (no Info.plist next to the executable)";

    private const string Suffix = ".app";

    private static readonly Regex PlistBundle = new(
        "<key>CFBundleIdentifier</key>\\s*<string>([^<]+)</string>",
        RegexOptions.CultureInvariant);

    /// <summary>The <c>*.app</c> directory that contains <paramref name="executable"/>, if there is one.</summary>
    /// <param name="executable">The executable's path, e.g. <c>…/Applications/org.openmaid.ome.app/ome</c>.</param>
    /// <returns>The bundle root, or null for a plain directory layout (a desktop build).</returns>
    public static string? BundleRoot(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            return null;
        }

        string? directory = Path.GetDirectoryName(executable);
        while (!string.IsNullOrEmpty(directory))
        {
            string name = Path.GetFileName(directory);
            if (name.Length > Suffix.Length && name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            {
                return directory;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    /// <summary>The identifier carried by a bundle directory's name (<c>org.openmaid.ome.app</c> → <c>org.openmaid.ome</c>).</summary>
    /// <param name="bundleRoot">The <c>*.app</c> directory.</param>
    /// <returns>The identifier, or null when the name is not a bundle name.</returns>
    public static string? FromBundleName(string? bundleRoot)
    {
        if (string.IsNullOrWhiteSpace(bundleRoot))
        {
            return null;
        }

        string name = Path.GetFileName(bundleRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return name.Length > Suffix.Length && name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)
            ? name[..^Suffix.Length]
            : null;
    }

    /// <summary>The <c>CFBundleIdentifier</c> in an <c>Info.plist</c>'s text.</summary>
    /// <param name="plist">The file's contents.</param>
    /// <returns>The identifier, or null when the key is absent.</returns>
    public static string? FromInfoPlist(string? plist)
    {
        if (string.IsNullOrWhiteSpace(plist))
        {
            return null;
        }

        Match match = PlistBundle.Match(plist);
        return match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value) ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// Resolves the identifier the way a build must: an explicit value first, then the bundle's plist, then the bundle's
    /// name, and only then <see cref="Unknown"/>.
    /// </summary>
    /// <param name="explicitId">A value from the command line or the project settings.</param>
    /// <param name="executable">The running executable's path.</param>
    /// <param name="readFile">Reads a text file; returns null when it does not exist or cannot be read.</param>
    /// <param name="exists">Whether a file exists.</param>
    /// <returns>The identifier, or <see cref="Unknown"/>.</returns>
    public static string Resolve(string? explicitId, string? executable, Func<string, bool>? exists = null,
        Func<string, string?>? readFile = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitId))
        {
            return explicitId;
        }

        string? root = BundleRoot(executable);
        if (root is not null)
        {
            string plist = Path.Combine(root, "Info.plist");
            if ((exists?.Invoke(plist) ?? File.Exists(plist)))
            {
                string? fromPlist = FromInfoPlist(readFile?.Invoke(plist) ?? SafeRead(plist));
                if (fromPlist is not null)
                {
                    return fromPlist;
                }
            }

            string? fromName = FromBundleName(root);
            if (fromName is not null)
            {
                return fromName;
            }
        }

        string? directory = string.IsNullOrWhiteSpace(executable) ? null : Path.GetDirectoryName(executable);
        if (!string.IsNullOrEmpty(directory))
        {
            string plist = Path.Combine(directory, "Info.plist");
            if (exists?.Invoke(plist) ?? File.Exists(plist))
            {
                string? fromPlist = FromInfoPlist(readFile?.Invoke(plist) ?? SafeRead(plist));
                if (fromPlist is not null)
                {
                    return fromPlist;
                }
            }
        }

        return Unknown;
    }

    private static string? SafeRead(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
