using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The on-screen control pad (#W248): the keys a phone has no way to press, plus a character page for name fields.
/// Collapsed it is one button in the top-right corner of the safe area; expanded it covers the lower half with a
/// translucent background and a "收起" button. Every press is injected through <see cref="Input.ParseInputEvent"/> — the
/// same entry Godot uses for a real device event — so the engine's own <c>Main._Input</c> handles it exactly as it would
/// handle a keyboard: <c>Win32VirtualKeyTranslator</c> → <c>_waits.Key(vk, pressed)</c>, mouse buttons →
/// <c>_waits.MouseButton</c>, the wheel → <c>_waits.MouseWheel</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the top-right corner.</b> The dialogue box sits along the bottom in both games, so the collapsed button stays
/// out of it: the gate asserts its rect does not intersect the bottom band of the game area.
/// </para>
/// <para>
/// <b>Why the events are built here and not drawn.</b> The button table and the press/release sequences live in
/// <see cref="ControlPadLayout"/> (platform layer, unit-tested). This file only converts one <see cref="PadEvent"/> into
/// the Godot event it names, and every injection is logged as <c>[pad] …</c> so a device run shows what was sent.
/// </para>
/// </remarks>
internal partial class ControlPad : Control
{
    /// <summary>The collapsed button's size in logical units.</summary>
    public const float ToggleSize = 64f;

    /// <summary>How much of the game area's height the expanded panel covers (the lower half).</summary>
    public const float PanelHeightShare = 0.5f;

    /// <summary>The game area the panel must not cover when collapsed: the bottom of the screen.</summary>
    public const float DialogueBandShare = 0.3f;

    /// <summary>The smallest a cell may get before the panel is considered too small for the page.</summary>
    private const float MinCellHeight = 24f;

    /// <summary>
    /// How far a cell may shrink on a short screen (844×390): the character page needs four rows there, and a panel that
    /// grows to fit them would leave the safe area. Small cells are ugly; a row outside the screen is a defect.
    /// </summary>
    private const float MinCellHeightOnShortScreen = 18f;

    private readonly ControlPadLayout.Session _session = new();
    private readonly List<Button> _buttons = [];

    private Button _toggle = null!;
    private PanelContainer _panel = null!;
    private HBoxContainer _header = null!;
    private GridContainer _grid = null!;
    private Button? _textPageButton;
    private Label? _textHint;
    private PadPage _page = PadPage.Keys;
    private bool _expanded;

    /// <summary>Whether the panel is expanded.</summary>
    public bool Expanded => _expanded;

    /// <summary>The page whose buttons are shown.</summary>
    public PadPage Page => _page;

    /// <summary>Builds the collapsed button and the (hidden) panel.</summary>
    public override void _Ready()
    {
        Name = "ControlPad";
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;

        // Inside the safe area: the notch and the Home indicator are carved out before anything is placed.
        Vector4 safe = ShellSafeArea.Insets(this);
        OffsetLeft = safe.X;
        OffsetTop = safe.Y;
        OffsetRight = -safe.Z;
        OffsetBottom = -safe.W;

        BuildToggle();
        BuildPanel();
    }

    /// <summary>One button, top-right, inside the safe area.</summary>
    private void BuildToggle()
    {
        _toggle = new Button
        {
            Name = "PadToggle",
            Text = "⌨",
            TooltipText = "按键面板",
            CustomMinimumSize = new Vector2(ToggleSize, ToggleSize),
            FocusMode = FocusModeEnum.None,
        };
        ShellUi.Style(_toggle);
        _toggle.SetAnchorsPreset(LayoutPreset.TopRight);
        _toggle.Position = new Vector2(-ToggleSize, 0);
        _toggle.Pressed += () => SetExpanded(!_expanded);
        AddChild(_toggle);
    }

    /// <summary>The expanded panel: a translucent lower half with its own collapse button and the page's buttons.</summary>
    private void BuildPanel()
    {
        _panel = new PanelContainer
        {
            Name = "PadPanel",
            Visible = false,
            MouseFilter = MouseFilterEnum.Stop,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.06f, 0.09f, 0.88f),
            BorderColor = new Color(0.40f, 0.44f, 0.55f, 0.9f),
        };
        style.SetBorderWidthAll(1);
        style.SetContentMarginAll(8);
        _panel.AddThemeStyleboxOverride("panel", style);
        _panel.SetAnchorsPreset(LayoutPreset.BottomWide);
        AddChild(_panel);

        var column = new VBoxContainer { Name = "PadColumn" };
        column.AddThemeConstantOverride("separation", 6);
        _panel.AddChild(column);

        var header = new HBoxContainer { Name = "PadHeader" };
        _header = header;
        header.AddThemeConstantOverride("separation", 8);
        column.AddChild(header);
        var title = ShellUi.Label("按键面板", ShellUi.Ink, 15, wrap: false);
        title.Name = "PadTitle";
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);

        Button keys = ShellUi.Button("[Keys]", "按键", () => ShowPage(PadPage.Keys));
        keys.Name = "PadPageKeys";
        header.AddChild(keys);
        Button text = ShellUi.Button("[Text]", "键盘", () => ShowPage(PadPage.Text));
        text.Name = "PadPageText";
        _textPageButton = text;
        header.AddChild(text);
        Button collapse = ShellUi.Button("[Hide]", "收起", () => SetExpanded(false));
        collapse.Name = "PadCollapse";
        header.AddChild(collapse);

        _textHint = ShellUi.Label("没有输入框：等存档命名等输入框出现再打字", ShellUi.Warn, 12);
        _textHint.Name = "PadTextHint";
        column.AddChild(_textHint);

        _grid = new GridContainer { Name = "PadGrid", SizeFlagsVertical = SizeFlags.ExpandFill };
        _grid.AddThemeConstantOverride("h_separation", 6);
        _grid.AddThemeConstantOverride("v_separation", 6);
        column.AddChild(_grid);

        Rebuild();
    }

    /// <summary>Shows one page's buttons, sized so the whole page fits the panel (no scrolling, no overlap).</summary>
    /// <param name="page">The page.</param>
    public void ShowPage(PadPage page)
    {
        _page = page;
        Rebuild();
    }

    /// <summary>Expands or collapses the panel; collapsing releases every held key.</summary>
    /// <param name="expanded">True to expand.</param>
    public void SetExpanded(bool expanded)
    {
        _expanded = expanded;
        _panel.Visible = expanded;
        _toggle.Visible = !expanded;
        if (!expanded)
        {
            // A finger that lifted while closing must still produce its key-up, or the engine keeps skipping.
            foreach (PadEvent up in _session.ReleaseAll())
            {
                Send(up);
            }
        }
        else
        {
            CallDeferred(nameof(FitPanel));
        }
    }

    /// <summary>Places the panel on the lower half and sizes the cells to it (the smoke calls it without a frame).</summary>
    public void FitPanelForSmoke() => FitPanel();

    /// <summary>
    /// Places the panel on the lower half of the safe area and sizes the cells so the page fits without a scroll view:
    /// a panel whose content is taller than the space it was given would put its last row outside the safe area (and a
    /// scrolled row is exactly what the gate must not hide). When the header and the rows need more than half the
    /// screen, the panel grows upward but never past the safe area.
    /// </summary>
    private void FitPanel()
    {
        int rows = Rows();
        // Two passes: cells at the minimum first, so the panel's own minimum size is exactly its fixed chrome (header,
        // hint label, margins) plus one row per row; then the panel takes the larger of half the screen and that
        // minimum — and when even the minimum does not fit (a short screen, the character page), the cells give way
        // instead of the panel growing past the safe area.
        Rebuild(MinCellHeight);
        float needed = _panel.GetCombinedMinimumSize().Y;
        float target = Size.Y * PanelHeightShare;
        float height = Mathf.Min(Size.Y, Mathf.Max(target, Mathf.Min(needed, Size.Y)));
        _panel.OffsetLeft = 0;
        _panel.OffsetTop = -height;
        _panel.OffsetRight = 0;
        _panel.OffsetBottom = 0;
        float perRow = (height - needed) / rows;
        Rebuild(Mathf.Clamp(MinCellHeight + perRow, MinCellHeightOnShortScreen, 140f));
    }

    /// <summary>How many rows the current page needs at its column count.</summary>
    private int Rows()
    {
        int columns = Columns();
        return (int)Math.Ceiling(ControlPadLayout.Page(_page).Count / (double)columns);
    }

    /// <summary>The column count: the keys page is a short row, the character page a phone-keyboard grid.</summary>
    private int Columns() => _page == PadPage.Keys ? 6 : 11;

    public override void _Notification(int what)
    {
        if (what == (int)NotificationResized && _panel is not null)
        {
            FitPanel();
        }
    }

    /// <summary>Rebuilds the current page's cells at an exact cell height (the panel was sized for it).</summary>
    private void Rebuild() => Rebuild(MinCellHeight);

    private void Rebuild(float cellHeight)
    {
        foreach (Node child in _grid.GetChildren())
        {
            _grid.RemoveChild(child);
            child.QueueFree();
        }

        _buttons.Clear();
        IReadOnlyList<PadButton> buttons = ControlPadLayout.Page(_page);
        int columns = Columns();
        _grid.Columns = columns;
        float cellWidth = Mathf.Max(36f, (Size.X - 16f - 6f * (columns - 1)) / columns);
        foreach (PadButton padButton in buttons)
        {
            var button = new Button
            {
                Name = $"Pad_{padButton.Id}",
                Text = padButton.Label,
                CustomMinimumSize = new Vector2(cellWidth, cellHeight),
                FocusMode = FocusModeEnum.None,
                ClipText = true,
            };
            ShellUi.Style(button);
            button.AddThemeFontSizeOverride("font_size", cellHeight >= 34f ? 14 : 11);
            PadButton captured = padButton;
            button.ButtonDown += () => Begin(captured);
            button.ButtonUp += () => End(captured);
            // The character page is inert until a text field has focus: a keyboard that types nowhere is decoration.
            if (_page == PadPage.Text && !TextAvailable)
            {
                button.Disabled = true;
            }
            _grid.AddChild(button);
            _buttons.Add(button);
        }
    }

    /// <summary>Whether a text field currently has focus, so the character page may type.</summary>
    public bool TextAvailable { get; private set; }

    /// <summary>
    /// A phone keyboard must not pretend to type: the character page is enabled only while a text field (the engine's
    /// own name-entry dialog, a Godot <see cref="LineEdit"/>) has focus. Checked every frame — focus changes without an
    /// event of ours.
    /// </summary>
    private void UpdateTextAvailability()
    {
        bool available = GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit;
        if (available == TextAvailable)
        {
            return;
        }

        TextAvailable = available;
        foreach (Button button in _buttons)
        {
            button.Disabled = !available && _page == PadPage.Text;
        }

        if (_textPageButton is not null)
        {
            _textPageButton.Disabled = !available;
        }

        if (_textHint is not null)
        {
            _textHint.Text = available ? "可以输入" : "没有输入框：等存档命名等输入框出现再打字";
            _textHint.AddThemeColorOverride("font_color", available ? ShellUi.Ok : ShellUi.Warn);
        }

        GD.Print($"[pad] text-page available={(available ? "1" : "0")}");
    }

    public override void _Process(double delta) => UpdateTextAvailability();

    /// <summary>A finger went down on one button.</summary>
    /// <param name="button">The button.</param>
    public void Begin(PadButton button)
    {
        foreach (PadEvent down in _session.Down(button))
        {
            Send(down);
        }
    }

    /// <summary>The finger lifted.</summary>
    /// <param name="button">The button.</param>
    public void End(PadButton button)
    {
        foreach (PadEvent up in _session.Up(button))
        {
            Send(up);
        }
    }

    /// <summary>Turns one abstract event into the Godot event it names and injects it.</summary>
    /// <param name="padEvent">The event.</param>
    public void Send(PadEvent padEvent)
    {
        string verb = padEvent.Pressed ? "press" : "release";
        try
        {
            InputEvent? injected = padEvent.Kind switch
            {
                PadInputKind.Key => KeyEvent(padEvent),
                PadInputKind.MouseButton => MouseButtonEvent(padEvent),
                _ => WheelEvent(padEvent),
            };
            if (injected is null)
            {
                GD.PushWarning($"[pad] {verb} code={padEvent.Code} skipped: unknown key");
                return;
            }

            Input.ParseInputEvent(injected);
            GD.Print($"[pad] {verb} kind={padEvent.Kind} code={padEvent.Code}");
        }
        catch (Exception error)
        {
            GD.PushWarning($"[pad] {verb} code={padEvent.Code} failed: {error.GetType().Name}: {error.Message}");
        }
    }

    private static InputEvent? KeyEvent(PadEvent padEvent)
    {
        var key = new InputEventKey { Pressed = padEvent.Pressed };
        if (padEvent.Code.Length == 1)
        {
            // A character: the engine's translator reads the physical key, Godot's own text controls read the unicode.
            var value = (Key)padEvent.Code[0];
            key.Keycode = value;
            key.PhysicalKeycode = value;
            key.Unicode = padEvent.Code[0];
            return key;
        }

        if (!Enum.TryParse(padEvent.Code, ignoreCase: false, out Key named))
        {
            return null;
        }

        key.Keycode = named;
        key.PhysicalKeycode = named;
        key.Unicode = named switch
        {
            Key.Space => ' ',
            Key.Enter or Key.KpEnter => '\n',
            _ => 0,
        };
        return key;
    }

    private InputEvent MouseButtonEvent(PadEvent padEvent) => new InputEventMouseButton
    {
        ButtonIndex = padEvent.Code == "right" ? MouseButton.Right : MouseButton.Left,
        Pressed = padEvent.Pressed,
        Position = PointerPoint(),
        GlobalPosition = PointerPoint(),
    };

    private InputEvent WheelEvent(PadEvent padEvent) => new InputEventMouseButton
    {
        ButtonIndex = padEvent.Code == "wheel-up" ? MouseButton.WheelUp : MouseButton.WheelDown,
        Pressed = true,
        Factor = 1,
        Position = PointerPoint(),
        GlobalPosition = PointerPoint(),
    };

    /// <summary>Where a synthetic click lands: the middle of the game area, which the panel never covers.</summary>
    private Vector2 PointerPoint() => new(Size.X / 2f, Size.Y / 2f);

    /// <summary>Every button of both pages, for the smoke: it cannot tap, and this is the same code a tap runs.</summary>
    /// <returns>How many buttons were exercised.</returns>
    public int ExerciseAll()
    {
        int count = 0;
        foreach (PadPage page in new[] { PadPage.Keys, PadPage.Text })
        {
            ShowPage(page);
            foreach (PadButton button in ControlPadLayout.Page(page))
            {
                Begin(button);
                End(button);
                count++;
            }
        }

        ShowPage(PadPage.Keys);
        return count;
    }

    /// <summary>The buttons currently shown, for the geometry gate.</summary>
    public IReadOnlyList<Button> ShownButtons => _buttons;

    /// <summary>Recomputes the character page's availability now (the smoke has no frame to wait for).</summary>
    public void UpdateTextForSmoke() => UpdateTextAvailability();

    /// <summary>How many of the shown buttons are disabled (the character page without a focused field).</summary>
    public int DisabledShownCount => _buttons.Count(button => button.Disabled);
}
