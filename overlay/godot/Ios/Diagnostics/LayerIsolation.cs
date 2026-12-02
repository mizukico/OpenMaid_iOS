using System;
using System.Collections.Generic;
using Godot;

namespace Ome.Ios.Diagnostics;

/// <summary>
/// Contract §1's <c>pass-&lt;layer&gt;.png</c>, over the composite layers this front end really has.
///
/// The engine composites a frame into one picture (<c>FrameDescription</c>), which the front end shows as a single
/// CanvasItem; the other composite layers are the shell's own (the menu bar, the exit dim, a frozen frame, dialogs,
/// the locator HUD). So the layer list is derived from the node tree — one group per <see cref="CanvasLayer"/> child
/// and one for the plain canvas items — rather than from names this engine never had. That derivation is why nothing
/// here hard-codes "bg" or "chara": if the tree changes, the list changes with it.
///
/// Isolation only touches <c>Visible</c>. Transforms, modulate, blend and z-order are untouched, so a layer's pixels
/// are exactly what the composition shows of it.
/// </summary>
public static class LayerIsolation
{
    /// <summary>One composite layer: the nodes that make it up, and whether it was visible before the capture.</summary>
    public sealed record LayerGroup(string Name, IReadOnlyList<CanvasItem> Items);

    private const string PlainCanvasName = "canvas";

    /// <summary>The composite layers of <paramref name="root"/>, in the tree's order (bottom-ish first, as Godot
    /// draws: plain canvas items, then CanvasLayers by their layer number).</summary>
    public static IReadOnlyList<LayerGroup> Enumerate(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var plain = new List<CanvasItem>();
        var layers = new List<(int Layer, string Name, CanvasItem Item)>();
        foreach (Node child in root.GetChildren())
        {
            switch (child)
            {
                case CanvasLayer canvasLayer:
                    layers.Add((canvasLayer.Layer, canvasLayer.Name.ToString(), canvasLayer));
                    break;
                case CanvasItem canvasItem:
                    plain.Add(canvasItem);
                    break;
                default:
                    continue;   // a plain Node draws nothing and has no place in the composite
            }
        }
        layers.Sort((left, right) => left.Layer.CompareTo(right.Layer));

        var groups = new List<LayerGroup>(1 + layers.Count);
        if (plain.Count > 0) groups.Add(new LayerGroup(PlainCanvasName, plain));
        foreach ((int layer, string name, CanvasItem item) in layers)
            groups.Add(new LayerGroup(string.IsNullOrWhiteSpace(name) ? $"layer{layer}" : name, [item]));
        return groups;
    }

    /// <summary>Make only <paramref name="visible"/> visible among the tree's composite layers.</summary>
    public static void Isolate(Node root, LayerGroup visible)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(visible);
        var shown = new HashSet<CanvasItem>(visible.Items);
        foreach (Node child in root.GetChildren())
            if (child is CanvasItem item)
                item.Visible = shown.Contains(item);
    }

    /// <summary>Hide every composite layer: the empty composition, which tells a capture apart from a failed one.</summary>
    public static void HideAll(Node root)
    {
        foreach (Node child in root.GetChildren())
            if (child is CanvasItem item)
                item.Visible = false;
    }

    /// <summary>
    /// Put the tree back exactly as it was. The capture wraps every isolation in this, in a <c>finally</c>: a capture
    /// that leaves a layer hidden is a visible bug for the player, which the contract forbids (§1 and the task's
    /// "采集过程不得留下永久可见性副作用").
    /// </summary>
    public sealed class Restore : IDisposable
    {
        private readonly List<(CanvasItem Item, bool Visible)> _saved = [];
        private bool _disposed;

        public Restore(Node root)
        {
            ArgumentNullException.ThrowIfNull(root);
            foreach (Node child in root.GetChildren())
                if (child is CanvasItem item)
                    _saved.Add((item, item.Visible));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach ((CanvasItem item, bool visible) in _saved)
                if (GodotObject.IsInstanceValid(item)) item.Visible = visible;
        }
    }
}
