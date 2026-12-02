using System;
using System.Text;

namespace Ome.Platform.Ios;

/// <summary>One rendered line of the body-text preview: where it sits in the file and what it says.</summary>
/// <param name="Offset">File offset of the string operand (same coordinate the corpus statistics quote).</param>
/// <param name="Text">The decoded text.</param>
/// <param name="IsKnownSample">Whether this line is the calibration line the project quotes everywhere.</param>
public sealed record PreviewLine(int Offset, string Text, bool IsKnownSample = false);

/// <summary>A page of decoded body text from one script file.</summary>
/// <param name="File">The file the lines came from.</param>
/// <param name="Layer">The layer the bytes were read from (this preview always reads loose files).</param>
/// <param name="TotalLines">How many text lines the file holds in total.</param>
/// <param name="Skip">Index of the first line in this page.</param>
/// <param name="Take">Requested page size.</param>
/// <param name="Lines">This page's lines.</param>
public sealed record ScriptPreview(
    string File,
    Sys4TextLayer Layer,
    int TotalLines,
    int Skip,
    int Take,
    IReadOnlyList<PreviewLine> Lines)
{
    /// <summary>The calibration sample: <c>SC0000.BIN</c> at <c>0x373FC</c> must read 被鲜红的远海怀抱着.</summary>
    public const string KnownFile = "SC0000.BIN";

    /// <summary>Offset of the calibration sample in <see cref="KnownFile"/>.</summary>
    public const int KnownOffset = 0x373FC;

    /// <summary>What the calibration sample decodes to as GBK.</summary>
    public const string KnownText = "被鲜红的远海怀抱着";

    /// <summary>Whether this page actually shows the calibration line.</summary>
    public bool ShowsKnownSample => Lines.Any(l => l.IsKnownSample);

    /// <summary>Whether the preview has another page after this one.</summary>
    public bool HasMore => Skip + Lines.Count < TotalLines;
}

/// <summary>
/// The body-text preview: reads one loose script, extracts its text operands and decodes them with the layer rule,
/// so a build can show the prologue line in Chinese without the engine. Pure logic; the Godot page only renders it.
/// </summary>
public static class ScriptPreviewBuilder
{
    /// <summary>Default page size (the task quotes 30 lines).</summary>
    public const int DefaultPageSize = 30;

    /// <summary>Scripts offered in the page's file selector.</summary>
    public static readonly IReadOnlyList<string> KnownFiles = ["SYSTEM4.BIN", "SC0000.BIN", "MENU.BIN", "CDINIT.BIN"];

    /// <summary>Builds one page of decoded text from a loose script file.</summary>
    /// <param name="path">Path of the loose script file.</param>
    /// <param name="skip">Index of the first line to show.</param>
    /// <param name="take">Page size.</param>
    /// <returns>The page; totals are always the whole file's.</returns>
    public static ScriptPreview Build(string path, int skip = 0, int take = DefaultPageSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] script = File.ReadAllBytes(path);
        return Build(Path.GetFileName(path), script, skip, take, Sys4TextLayer.Loose);
    }

    /// <summary>Builds one page from script bytes (a test or a caller that already read them).</summary>
    /// <param name="fileName">File name used for the header and the known-sample check.</param>
    /// <param name="script">The whole script file.</param>
    /// <param name="skip">Index of the first line to show.</param>
    /// <param name="take">Page size.</param>
    /// <param name="layer">The layer the bytes came from; the preview page uses Loose.</param>
    /// <returns>The page.</returns>
    public static ScriptPreview Build(string fileName, byte[] script, int skip, int take, Sys4TextLayer layer)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(script);
        skip = Math.Max(0, skip);
        take = Math.Max(1, take);

        var all = new List<PreviewLine>();
        foreach (Sys4ScriptString operand in Sys4ScriptStrings.ExtractWithOffsets(script))
        {
            if (!Sys4ScriptStrings.IsDisplayable(operand.Bytes))
            {
                continue;
            }
            string text;
            try
            {
                text = Sys4TextDecoding.Decode(operand.Bytes, layer);
            }
            catch (DecoderFallbackException)
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }
            bool known = string.Equals(fileName, ScriptPreview.KnownFile, StringComparison.OrdinalIgnoreCase) &&
                         operand.Offset == ScriptPreview.KnownOffset;
            all.Add(new PreviewLine(operand.Offset, text, known));
        }

        var page = all.Skip(skip).Take(take).ToList();
        return new ScriptPreview(fileName, layer, all.Count, skip, take, page);
    }
}
