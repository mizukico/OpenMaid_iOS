using System;
using System.Collections.Generic;

namespace Ome.Platform.Ios;

/// <summary>
/// The facts the shell's status page shows and its log records, as plain values: the shell gathers them from Godot, this
/// layer formats them, so the one-line summary and the page layout can be tested without an engine.
/// </summary>
/// <param name="Version">The app version, e.g. <c>v0.3.0</c>.</param>
/// <param name="OsVersion">The OS version the platform reports.</param>
/// <param name="LogicalSize">The layout size in logical units, e.g. <c>1280x720</c>.</param>
/// <param name="PixelSize">The window/screen size in device pixels.</param>
/// <param name="SafeArea">The safe-area insets, e.g. <c>left=0 top=59 right=0 bottom=34</c>.</param>
/// <param name="BundleId">The app's bundle identifier, or <c>unknown</c>.</param>
/// <param name="DocumentsPath">The Documents directory in the sandbox.</param>
/// <param name="GamesPath">The <c>Documents/Games</c> root.</param>
/// <param name="GamesCount">How many directories the library scan found.</param>
/// <param name="Library">One line per library entry: name, work key, state.</param>
/// <param name="FontFamily">The resolved UI font's family, or <c>?</c>.</param>
/// <param name="FontSource">Where the font came from: a path, <c>system</c> or <c>engine-default</c>.</param>
/// <param name="FontGlyphs">The probe coverage, e.g. <c>6/6</c>.</param>
/// <param name="FontHasCjk">Whether the UI font can draw the probe hanzi.</param>
/// <param name="PagesState">The pages state, e.g. <c>4/4 ok</c>.</param>
/// <param name="LogPath">The run log's full path.</param>
/// <param name="LogBytes">The log's size on disk.</param>
public sealed record ShellFacts(
    string Version,
    string OsVersion,
    string LogicalSize,
    string PixelSize,
    string SafeArea,
    string BundleId,
    string DocumentsPath,
    string GamesPath,
    int GamesCount,
    IReadOnlyList<string> Library,
    string FontFamily,
    string FontSource,
    string FontGlyphs,
    bool FontHasCjk,
    string PagesState,
    string LogPath,
    long LogBytes);

/// <summary>
/// Formats the shell's status: the one-line summary the player can copy, the labelled fields of the status page, and the
/// same text written to the log. Pure string work, so a desktop test owns the exact shape the smoke asserts.
/// </summary>
public static class ShellReport
{
    /// <summary>How the font's CJK coverage reads in the summary: <c>ok</c> or <c>missing-cjk</c>.</summary>
    /// <param name="hasCjk">Whether the UI font can draw the probe hanzi.</param>
    /// <returns>The token.</returns>
    public static string FontState(bool hasCjk) => hasCjk ? "ok" : "missing-cjk";

    /// <summary>
    /// The one-line summary, in the fixed shape <c>{version} shell | {os} | {logical} | Games: {n} | font={family}/{state} | pages: {pages}</c>.
    /// </summary>
    /// <param name="facts">The run's facts.</param>
    /// <returns>One line, no newline.</returns>
    public static string Summary(ShellFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return $"{facts.Version} shell | {facts.OsVersion} | {facts.LogicalSize} | Games: {facts.GamesCount}"
               + $" | font={facts.FontFamily}/{FontState(facts.FontHasCjk)} | pages: {facts.PagesState}";
    }

    /// <summary>The status page's labelled fields, in display order.</summary>
    /// <param name="facts">The run's facts.</param>
    /// <returns>One line per field, plus one line per library entry.</returns>
    public static IReadOnlyList<string> PageLines(ShellFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var lines = new List<string>
        {
            $"version    {facts.Version}",
            $"os         {facts.OsVersion}",
            $"screen     {facts.LogicalSize} logical / {facts.PixelSize} px",
            $"safe-area  {facts.SafeArea}",
            $"bundle     {facts.BundleId}",
            $"documents  {facts.DocumentsPath}",
            $"games      {facts.GamesPath}  ({facts.GamesCount} entr{(facts.GamesCount == 1 ? "y" : "ies")})",
            $"font       {facts.FontFamily} | {facts.FontSource} | glyphs {facts.FontGlyphs} | {FontState(facts.FontHasCjk)}",
            $"pages      {facts.PagesState}",
            $"log        {facts.LogPath}  ({facts.LogBytes} bytes)",
        };

        foreach (string entry in facts.Library)
        {
            lines.Add($"library    {entry}");
        }

        return lines;
    }

    /// <summary>The log file's first lines for one run: the summary, then the same fields.</summary>
    /// <param name="facts">The run's facts.</param>
    /// <returns>The lines to append.</returns>
    public static IReadOnlyList<string> LogLines(ShellFacts facts) => [Summary(facts), .. PageLines(facts)];
}
