using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Ome.Engine.Devices;
using Ome.Engine.Model;

namespace Ome.Ios.Diagnostics;

/// <summary>
/// Contract §5: one line per draw, in drawing order. The draws come from the frame description the front end is
/// showing (<c>FrameDescription.Items</c>, bottom first), which is the only ordered draw list this engine has: the
/// renderers draw exactly these items and nothing else.
/// </summary>
public static class DrawTrace
{
    /// <summary>What one line records, before it is written.</summary>
    private readonly record struct Line(
        int Index,
        string Layer,
        string Texture,
        int SourceX,
        int SourceY,
        int SourceWidth,
        int SourceHeight,
        int DestinationX,
        int DestinationY,
        int DestinationWidth,
        int DestinationHeight,
        float Alpha,
        string Blend,
        int Red,
        int Green,
        int Blue);

    /// <summary>
    /// Write the frame's draws. <paramref name="textureName"/> resolves a readable resource name (AGF entry plus ALF
    /// package); <paramref name="layer"/> names the draw list the item came from, the only real partition the engine
    /// has (a frame's own items, and a screen transition's two flattened frames).
    /// </summary>
    public static (string Text, int Count, bool Truncated) Write(
        FrameDescription? frame, Func<FrameItem, string> textureName, int limit = DiagnosticsSchema.MaxDrawCallsPerFrame)
    {
        ArgumentNullException.ThrowIfNull(textureName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var lines = new List<Line>(frame?.Items.Count ?? 0);
        bool truncated = false;

        if (frame != null)
        {
            Append("frame", frame.Items);
            if (frame.ScreenTransition is { } transition)
            {
                Append("transition-source", transition.Source);
                Append("transition-target", transition.Target);
            }
        }

        var text = new StringBuilder(lines.Count * 160);
        foreach (Line line in lines) AppendLine(text, line);
        return (text.ToString(), lines.Count, truncated);

        void Append(string layer, List<FrameItem> items)
        {
            foreach (FrameItem item in items)
            {
                if (lines.Count >= limit)
                {
                    truncated = true;
                    return;
                }
                lines.Add(Describe(lines.Count + 1, layer, item, textureName(item)));
            }
        }
    }

    /// <summary>
    /// How many lines a rendered trace holds. Contract §7 asks that this equal the draw count; the capture compares
    /// the two so a formatting bug cannot pass as a correct trace.
    /// </summary>
    /// <param name="text">The trace text the writer produced.</param>
    /// <returns>The number of JSON lines.</returns>
    public static int CountLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int lines = 0;
        foreach (char c in text)
            if (c == '\n') lines++;
        return lines;
    }

    private static Line Describe(int index, string layer, in FrameItem item, string texture)
    {
        // A polygon carries no matrix: its vertices are already canvas pixels, so its destination is their bounds.
        if (item.Kind == FrameItemKind.Polygon && item.Polygon is { } polygon)
        {
            (int left, int top, int right, int bottom) = PolygonBounds(polygon);
            int imageWidth = item.Pixels?.Width ?? 0, imageHeight = item.Pixels?.Height ?? 0;
            return new Line(index, layer, texture, 0, 0, imageWidth, imageHeight,
                            left, top, Math.Max(0, right - left), Math.Max(0, bottom - top),
                            Clamp01(item.Opacity), BlendName(item.Blend),
                            (int)((item.Tint >> 16) & 0xff), (int)((item.Tint >> 8) & 0xff), (int)(item.Tint & 0xff));
        }

        // A texture or fill: the source rectangle is the item's, the destination the box its affine maps that rectangle
        // onto. A rotated or scaled quad is recorded as its axis-aligned box, which is all the contract's [x,y,w,h]
        // can hold; the exact quad stays in the engine's frame description.
        int width = item.Width, height = item.Height;
        (int x, int y, int w, int h) = MappedBox(item.Matrix, width, height);
        return new Line(index, layer, texture,
                        item.SourceX, item.SourceY, Math.Max(0, width), Math.Max(0, height),
                        x, y, w, h,
                        Clamp01(item.Opacity), BlendName(item.Blend),
                        (int)((item.Tint >> 16) & 0xff), (int)((item.Tint >> 8) & 0xff), (int)(item.Tint & 0xff));
    }

    private static (int Left, int Top, int Right, int Bottom) PolygonBounds(FramePolygonGeometry polygon)
    {
        double left = double.PositiveInfinity, top = double.PositiveInfinity;
        double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        foreach (FramePolygonVertex vertex in polygon.Vertices)
        {
            left = Math.Min(left, vertex.X);
            top = Math.Min(top, vertex.Y);
            right = Math.Max(right, vertex.X);
            bottom = Math.Max(bottom, vertex.Y);
        }
        if (polygon.Vertices.Length == 0) return (0, 0, 0, 0);
        return ((int)Math.Floor(left), (int)Math.Floor(top), (int)Math.Ceiling(right), (int)Math.Ceiling(bottom));
    }

    /// <summary>The axis-aligned box of the rectangle (0,0)-(width,height) mapped by <paramref name="matrix"/>.</summary>
    private static (int X, int Y, int Width, int Height) MappedBox(Affine2D matrix, int width, int height)
    {
        // A texture's source rectangle maps onto the canvas by its matrix; a fill's box is its own size at its origin.
        double boxWidth = Math.Max(0, width), boxHeight = Math.Max(0, height);
        double left = double.PositiveInfinity, top = double.PositiveInfinity;
        double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        foreach ((double x, double y) in new[] { (0.0, 0.0), (boxWidth, 0.0), (0.0, boxHeight), (boxWidth, boxHeight) })
        {
            double tx = matrix.XX * x + matrix.YX * y + matrix.TX;
            double ty = matrix.XY * x + matrix.YY * y + matrix.TY;
            left = Math.Min(left, tx);
            top = Math.Min(top, ty);
            right = Math.Max(right, tx);
            bottom = Math.Max(bottom, ty);
        }
        int boxLeft = (int)Math.Floor(left), boxTop = (int)Math.Floor(top);
        return (boxLeft, boxTop, (int)Math.Ceiling(right) - boxLeft, (int)Math.Ceiling(bottom) - boxTop);
    }

    /// <summary>The contract's blend words. The engine's names are its own; the mapping is documented with the team's
    /// <c>RENDER-DUMP.md</c> so the reader never has to guess.</summary>
    public static string BlendName(BlendKind blend) => blend switch
    {
        BlendKind.Opaque => "opaque",
        BlendKind.Alpha => "mix",
        BlendKind.Additive => "add",
        BlendKind.Subtractive => "sub",
        BlendKind.Copy => "copy",
        BlendKind.CopyAll => "copy_all",
        _ => blend.ToString().ToLowerInvariant(),
    };

    private static float Clamp01(float value) => value <= 0f ? 0f : value >= 1f ? 1f : value;

    private static void AppendLine(StringBuilder text, in Line line)
    {
        text.Append("{\"i\":").Append(line.Index.ToString(CultureInfo.InvariantCulture))
            .Append(",\"layer\":\"");
        AppendEscaped(text, line.Layer);
        text.Append("\",\"tex\":\"");
        AppendEscaped(text, line.Texture);
        text.Append("\",\"src\":[").Append(line.SourceX.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.SourceY.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.SourceWidth.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.SourceHeight.ToString(CultureInfo.InvariantCulture))
            .Append("],\"dst\":[").Append(line.DestinationX.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.DestinationY.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.DestinationWidth.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.DestinationHeight.ToString(CultureInfo.InvariantCulture))
            .Append("],\"alpha\":").Append(line.Alpha.ToString("0.####", CultureInfo.InvariantCulture))
            .Append(",\"blend\":\"").Append(line.Blend)
            .Append("\",\"modulate\":[").Append(line.Red.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.Green.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(line.Blue.ToString(CultureInfo.InvariantCulture)).Append(",255")
            .Append("],\"clip\":null}")
            .Append('\n');
    }

    // Resource names are catalog strings: ASCII mostly, but a scene's name can carry anything, so escape defensively.
    private static void AppendEscaped(StringBuilder text, string value)
    {
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    if (c < 0x20) text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else text.Append(c);
                    break;
            }
        }
    }
}
