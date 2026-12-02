using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>What the prologue script's text looks like from the data side: where it came from, how much, and whether the font covers it.</summary>
/// <param name="Ok">Whether the script was located, read and held displayable text.</param>
/// <param name="Detail">One line for the checkpoint's <c>detail=</c>: never empty, even on success.</param>
/// <param name="Script">The resource name that was probed.</param>
/// <param name="Layer">The layer the bytes were read from (loose wins, as the engine loads).</param>
/// <param name="Bytes">The script's size on disk (or in the archive).</param>
/// <param name="Strings">Displayable inline strings found.</param>
/// <param name="CjkCharacters">Distinct CJK characters in those strings.</param>
/// <param name="MissingGlyphs">Distinct characters the font has no glyph for; 0 when no font predicate was given.</param>
/// <param name="MissingSamples">The first few missing characters, in reading order.</param>
/// <param name="FontApplied">Whether a font predicate was applied, i.e. whether the glyph claim means anything.</param>
public sealed record PrologueTextReport(
    bool Ok,
    string Detail,
    string Script,
    Sys4TextLayer Layer,
    long Bytes,
    int Strings,
    int CjkCharacters,
    int MissingGlyphs,
    IReadOnlyList<char> MissingSamples,
    bool FontApplied = false);

/// <summary>
/// The two prologue beats the front end can judge without the engine: <c>text-decode</c> (the prologue script's inline
/// strings decode as the layer says) and <c>font-resolve</c> (the device font covers every character those strings use).
/// </summary>
/// <remarks>
/// <para>
/// Both are data-side facts, and the detail line says so: the shell can prove the bytes decode and the glyphs exist, but
/// it cannot see the engine's own decode call, so it must not claim to have watched one. The script is resolved through
/// <see cref="ResourceProvider"/>, which is loose-first — the layer that carries the Chinese translation — and the layer
/// therefore also decides the encoding, never the bytes.
/// </para>
/// <para>
/// The probe reads the script once (a few hundred KiB) and extracts only displayable strings, the same rule the preview
/// page uses, so a "text decoded" claim here means the same thing it means there.
/// </para>
/// </remarks>
public static class PrologueTextProbe
{
    /// <summary>The prologue's first script, the node the static chain starts from.</summary>
    public const string PrologueScript = "SC0000.BIN";

    /// <summary>How many missing characters the detail line names before it says "…".</summary>
    public const int DefaultSampleLimit = 12;

    /// <summary>
    /// Probes one script: resolve it, read it, decode its strings by layer, and (when a font predicate is given) count the
    /// characters that font cannot draw.
    /// </summary>
    /// <param name="provider">The game's resource provider (read-only).</param>
    /// <param name="scriptName">The script to probe; defaults to <see cref="PrologueScript"/>.</param>
    /// <param name="hasGlyph">The font's per-character test (Godot's <c>Font.HasChar</c> on device); null skips coverage.</param>
    /// <param name="sampleLimit">How many missing characters the detail names.</param>
    /// <returns>The report; a failure carries its reason in <see cref="PrologueTextReport.Detail"/>.</returns>
    public static PrologueTextReport Probe(
        ResourceProvider provider,
        string scriptName = PrologueScript,
        Func<char, bool>? hasGlyph = null,
        int sampleLimit = DefaultSampleLimit)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptName);

        ResourceResult<ResourceHandle> resolved = provider.Resolve(scriptName);
        if (!resolved.Ok)
        {
            return Fail(scriptName, $"resolve failed: {resolved.Message}");
        }

        ResourceHandle handle = resolved.Value!;
        ResourceResult<ResourceBytes> read = provider.ReadAll(handle);
        if (!read.Ok)
        {
            return Fail(scriptName, $"read failed: {read.Message}");
        }

        ScriptPreview preview = ScriptPreviewBuilder.Build(
            handle.Name, read.Value!.Bytes, skip: 0, take: int.MaxValue, read.Value.Layer);

        var text = new StringBuilder();
        foreach (PreviewLine line in preview.Lines)
        {
            text.Append(line.Text);
        }

        string joined = text.ToString();
        var cjk = new HashSet<char>();
        foreach (char ch in joined)
        {
            if (Sys4ScriptStrings.ContainsCjk(ch.ToString()))
            {
                cjk.Add(ch);
            }
        }

        IReadOnlyList<char> missing = hasGlyph is null
            ? Array.Empty<char>()
            : HanziCoverage.MissingIn(joined, hasGlyph);

        string source = handle.Archive is null ? "loose" : $"archive {handle.Archive}";
        var detail = new StringBuilder();
        detail.Append($"{handle.Name} {source} {handle.Size:N0} B, layer={read.Value.Layer}, ")
              .Append($"{preview.TotalLines} strings, {cjk.Count} CJK chars");
        if (hasGlyph is not null)
        {
            detail.Append(missing.Count == 0
                ? ", glyphs complete"
                : $", missing {missing.Count}: {string.Join(" ", missing.Take(Math.Max(1, sampleLimit)))}");
        }

        bool ok = preview.TotalLines > 0 && cjk.Count > 0 && (hasGlyph is null || missing.Count == 0);
        return new PrologueTextReport(ok, detail.ToString(), handle.Name, read.Value.Layer, handle.Size,
            preview.TotalLines, cjk.Count, missing.Count, missing.Take(Math.Max(1, sampleLimit)).ToList(),
            hasGlyph is not null);
    }

    /// <summary>The <c>text-decode</c> beat: a report whose strings decoded as displayable text.</summary>
    /// <param name="report">The probe's report.</param>
    /// <returns>Whether the beat passed, and the detail to log.</returns>
    public static (bool Ok, string Detail) TextDecode(PrologueTextReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return (report.Ok, report.Detail);
    }

    /// <summary>
    /// The <c>font-resolve</c> beat: passed only when a font predicate was applied and every character had a glyph.
    /// A probe that ran without a font (the data-only path) cannot claim this beat, so it reports a failure with that
    /// reason rather than a green line.
    /// </summary>
    /// <param name="report">The probe's report.</param>
    /// <returns>Whether the beat passed, and the detail to log.</returns>
    public static (bool Ok, string Detail) FontResolve(PrologueTextReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!report.FontApplied)
        {
            return (false, $"no font applied to {report.Script}: {report.Detail}");
        }
        return (report.MissingGlyphs == 0, report.Detail);
    }

    private static PrologueTextReport Fail(string script, string detail) =>
        new(false, detail, script, Sys4TextLayer.Loose, 0, 0, 0, 0, Array.Empty<char>());
}
