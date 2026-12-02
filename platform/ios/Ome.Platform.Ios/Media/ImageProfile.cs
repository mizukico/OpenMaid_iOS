namespace Ome.Platform.Ios.Media;

/// <summary>
/// One work's picture limits: how many pixels may be decoded as-is, and how long an edge may be. The library's largest
/// picture differs per work, so the guard rail is a profile rather than a constant.
/// </summary>
/// <remarks>
/// <para>
/// <b>arterial</b> (《创刻的脉动》, SYS4438): the largest AGF is 2048×1152 = 2,359,296 px, so that is the threshold and 2048
/// the long edge — nothing in that library is ever scaled.
/// </para>
/// <para>
/// <b>madou</b> (《魔导巧壳》, SYS4443): the media census found 11 pictures (0.20%) above 2.36 MP, the largest being
/// 2000×2000 = 4,000,000 px, so a threshold of 4,000,000 px lets every shipped picture decode unchanged while still
/// catching anything a mod adds. The long edge follows it to 2080.
/// </para>
/// <para>
/// These are the only values the guard rail owns: the decoder, the LRU and the byte ceiling are untouched by a profile.
/// </para>
/// </remarks>
public sealed record ImageProfile(string Name, int MaxPixels, int MaxLongEdge)
{
    /// <summary>《创刻的脉动》: the picture set's own maximum, 2048×1152, and a 2048 long edge.</summary>
    public static readonly ImageProfile Arterial = new("arterial", 2_359_296, 2048);

    /// <summary>《魔导巧壳》: 4.0 MP (2000×2000, the largest shipped picture) and a 2080 long edge.</summary>
    public static readonly ImageProfile Madou = new("madou", 4_000_000, 2080);

    /// <summary>The profile an unrecognised or missing identity gets: the stricter one.</summary>
    public static ImageProfile Default => Arterial;

    /// <summary>The profile a work's identity names, from <c>SYSTEM4.BIN</c>'s version string (e.g. <c>SYS4438</c>).</summary>
    /// <param name="systemVersion">The version string, with or without its trailing space/byte; null is unknown.</param>
    /// <returns>The work's profile; <see cref="Default"/> when the identity is not one we ship.</returns>
    public static ImageProfile ForSystemVersion(string? systemVersion)
    {
        if (string.IsNullOrWhiteSpace(systemVersion)) return Default;
        string trimmed = systemVersion.Trim();
        if (trimmed.StartsWith("SYS4438", StringComparison.OrdinalIgnoreCase)) return Arterial;
        if (trimmed.StartsWith("SYS4443", StringComparison.OrdinalIgnoreCase)) return Madou;
        return Default;
    }

    /// <summary>
    /// The profile read off the first bytes of <c>SYSTEM4.BIN</c> (the identity's magic), so a caller that already has the
    /// header bytes needs no second read of the file.
    /// </summary>
    /// <param name="header">The first bytes of the file; fewer than eight is treated as unknown.</param>
    /// <returns>The work's profile; <see cref="Default"/> when the magic is not one we ship.</returns>
    public static ImageProfile Detect(ReadOnlySpan<byte> header)
    {
        // "SYS4438 " + 0x0b / "SYS4443 " — the digits are what tells the two apart.
        if (header.Length >= 8 && header[..3].SequenceEqual("SYS"u8))
        {
            ReadOnlySpan<byte> digits = header[3..8];
            if (digits.SequenceEqual("4438 "u8)) return Arterial;
            if (digits.SequenceEqual("4443 "u8)) return Madou;
        }

        return Default;
    }
}
