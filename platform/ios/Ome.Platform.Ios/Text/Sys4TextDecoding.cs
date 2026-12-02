using System.Text;

namespace Ome.Platform.Ios;

/// <summary>Where a script's bytes came from, which is what decides the text encoding.</summary>
public enum Sys4TextLayer
{
    /// <summary>A loose file in the game root: the Chinese fan-translation layer (GBK).</summary>
    Loose,

    /// <summary>The copy inside a <c>DATA*.ALF</c> / <c>APPEND0*.ALF</c> archive: the untranslated original (CP932).</summary>
    Archive,
}

/// <summary>
/// Picks the text decoder by source layer instead of by guessing from the bytes.
/// </summary>
/// <remarks>
/// <para>
/// Both encodings "decode" almost any byte pair: measured over this release, archive strings decode as GBK
/// without error 70,516 / 70,519 times, and loose strings decode as CP932 31,968 / 66,808 times. Content
/// sniffing therefore cannot tell the layers apart — it would silently render the untranslated original as
/// Chinese mojibake. The only fact that decides the encoding is where the bytes were read from: the engine loads
/// loose files first, and that layer is the GBK translation; the archive copy is the CP932 original.
/// </para>
/// <para>
/// This mirrors the engine's own load order (<c>Sys4AssetStore</c>: loose roots win), so a resource that lost its
/// loose file must be decoded as CP932, not as GBK.
/// </para>
/// </remarks>
public static class Sys4TextDecoding
{
    private static readonly Lazy<Encoding> Gbk = new(() => Create(936));
    private static readonly Lazy<Encoding> Cp932 = new(() => Create(932));

    static Sys4TextDecoding()
    {
        // .NET ships the codepage encodings as an opt-in provider (the assembly is part of the shared framework).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>The layer a resource is read from: loose when the file exists, otherwise the archive copy.</summary>
    /// <param name="loosePresent">Whether the loose file exists in the game root.</param>
    /// <returns><see cref="Sys4TextLayer.Loose"/> or <see cref="Sys4TextLayer.Archive"/>.</returns>
    public static Sys4TextLayer LayerFor(bool loosePresent) =>
        loosePresent ? Sys4TextLayer.Loose : Sys4TextLayer.Archive;

    /// <summary>Decodes one inline string operand with the encoding its layer implies.</summary>
    /// <param name="operandBytes">The operand bytes after the script codec's XOR (not the on-disk bytes).</param>
    /// <param name="layer">Where those bytes were read from.</param>
    /// <returns>The decoded text; undecodable bytes become replacement characters, never an exception.</returns>
    public static string Decode(ReadOnlySpan<byte> operandBytes, Sys4TextLayer layer) =>
        (layer == Sys4TextLayer.Loose ? Gbk.Value : Cp932.Value).GetString(operandBytes);

    /// <summary>
    /// Decodes a resource that may have a loose copy and always has an archive copy. A missing loose file switches
    /// the decoder to CP932 instead of force-reading the archive original as GBK.
    /// </summary>
    /// <param name="looseBytes">The loose file's operand bytes, or <c>null</c>/empty when the file is missing.</param>
    /// <param name="archiveBytes">The archive copy's operand bytes.</param>
    /// <param name="used">Which layer the returned text came from.</param>
    /// <returns>The decoded text from the layer that was actually read.</returns>
    public static string DecodeResource(byte[]? looseBytes, byte[] archiveBytes, out Sys4TextLayer used)
    {
        ArgumentNullException.ThrowIfNull(archiveBytes);
        if (looseBytes is { Length: > 0 })
        {
            used = Sys4TextLayer.Loose;
            return Decode(looseBytes, Sys4TextLayer.Loose);
        }
        used = Sys4TextLayer.Archive;
        return Decode(archiveBytes, Sys4TextLayer.Archive);
    }

    private static Encoding Create(int codePage) =>
        Encoding.GetEncoding(codePage, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
}
