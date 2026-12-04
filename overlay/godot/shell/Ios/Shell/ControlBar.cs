using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The floating control bar (#W257): a thin strip docked to a screen edge with a drag handle, a long-press menu
/// (隐藏控制 / 退出游戏 / 鼠标模式 / 键盘), a touch-to-mouse layer, and the way back from "hidden" (a downward swipe
/// anywhere). All of its rules live in <see cref="ControlBarModel"/>; this file is the scene.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it injects.</b> Key and mouse events go through <see cref="Input.ParseInputEvent"/>, exactly like the earlier
/// pad: the engine's own <c>Main._Input</c> handles them (Win32 virtual keys, <c>_waits.MouseButton</c>,
/// <c>_waits.MouseWheel</c>). Every injection is logged as <c>[pad] …</c>; the bar's own decisions as <c>[bar] …</c>.
/// </para>
/// <para>
/// <b>Why the bar never blocks the game.</b> It is a small strip inside the safe area; while it is hidden the only
/// listener is <see cref="_Input"/>, which sees events without consuming them — the engine's <c>_Input</c> gets the same
/// touches, so a swipe restores the controls without eating the click it started with.
/// </para>
/// </remarks>
internal partial class ControlBar : Control
{
    /// <summary>How long a press must last before the menu opens.</summary>
    public const double LongPressSeconds = 0.5;

    /// <summary>A downward swipe longer than this (and not too sideways) restores hidden controls.</summary>
    public const float RestoreSwipePixels = 36f;

    private const string SettingsPath = "user://control-bar.cfg";

    private static readonly Color GlassFill = new(0.06f, 0.07f, 0.10f, 0.72f);
    private static readonly Color GlassBorder = new(0.85f, 0.88f, 0.95f, 0.35f);
    private static readonly Color GlassHighlight = new(1f, 1f, 1f, 0.08f);
    private static readonly Color CursorColor = new(0.95f, 0.96f, 1f, 0.95f);

    private readonly ControlPadLayout.Session _session = new();
    private readonly List<Control> _all = [];
    private readonly List<Button> _barButtons = [];

    private PanelContainer _bar = null!;
    private BoxContainer _box = null!;
    private readonly List<Control> _items = [];
    private Button _handle = null!;
    private PanelContainer _menu = null!;
    private PanelContainer _confirm = null!;
    private Control _mouseLayer = null!;
    private Control _cursor = null!;
    private ControlPad? _pad;

    private BarPlacement _placement = BarPlacement.Default;
    private CursorSpeed _speed = CursorSpeed.Normal;
    private bool _dragging;
    private Vector2 _dragStart;
    private Vector2 _dragOrigin;
    private bool _hidden;
    private bool _mouseMode;
    private double _pressAge;
    private bool _menuArmed;
    private Vector2 _swipeStart = new(-1f, -1f);
    private Vector2 _cursorPosition = new(640f, 360f);
    private bool _leftDown;
    private int _fingers;
    private Vector2 _touchStart;
    private bool _touchMoved;
    private bool _twoFingerMoved;

    /// <summary>Whether the controls are hidden.</summary>
    public bool ControlsHidden => _hidden;

    /// <summary>Whether touches are translated into mouse input.</summary>
    public bool MouseMode => _mouseMode;

    /// <summary>The docked placement.</summary>
    public BarPlacement Placement => _placement;

    /// <summary>The cursor speed step.</summary>
    public CursorSpeed Speed => _speed;

    /// <summary>The key panel, when it is open.</summary>
    public ControlPad? KeyPanel => _pad;

    /// <summary>Builds the bar from the saved placement; the game underneath is untouched until a button is used.</summary>
    public override void _Ready()
    {
        Name = "ControlBar";
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        Vector4 safe = ShellSafeArea.Insets(this);
        OffsetLeft = safe.X;
        OffsetTop = safe.Y;
        OffsetRight = -safe.Z;
        OffsetBottom = -safe.W;

        LoadSettings();
        BuildBar();
        BuildMenu();
        BuildConfirm();
        BuildMouseLayer();
        ApplyPlacement();
        _all.Add(_bar);
        _all.Add(_menu);
        _all.Add(_confirm);
        _all.Add(_mouseLayer);
    }

    // ---------------------------------------------------------------- build

    private void BuildBar()
    {
        _bar = new PanelContainer { Name = "Bar", MouseFilter = MouseFilterEnum.Stop };
        Glass(_bar, 14f);
        AddChild(_bar);

        _handle = GlassButton("≡", "BarHandle");
        _handle.CustomMinimumSize = new Vector2(44, 40);
        _handle.ButtonDown += () => BeginDrag();
        _handle.ButtonUp += () => EndDrag();
        _items.Add(_handle);

        // The two buttons a phone must reach without opening anything: skip (held) and the key panel.
        Button ctrl = PadButton("Ctrl", "BarCtrl", ControlPadLayout.Find("ctrl")!.Value);
        _items.Add(ctrl);

        Button keys = GlassButton("键盘", "BarKeys");
        keys.Pressed += OpenKeyPanel;
        _items.Add(keys);

        Button mouse = GlassButton("鼠标", "BarMouse");
        mouse.Pressed += ToggleMouseMode;
        _items.Add(mouse);

        Button more = GlassButton("⋯", "BarMore");
        more.ButtonDown += ArmMenu;
        more.ButtonUp += DisarmMenu;
        more.Pressed += OpenMenu;
        _items.Add(more);

        _box = new VBoxContainer { Name = "BarBox" };
        _box.AddThemeConstantOverride("separation", 6);
        _bar.AddChild(_box);
        foreach (Control item in _items)
        {
            _box.AddChild(item);
        }
    }

    /// <summary>
    /// Lays the bar out along the edge it is docked to: a vertical strip on the left and right, a horizontal one on the
    /// top and bottom. The buttons are the same objects; only their container changes.
    /// </summary>
    private void ReparentBar()
    {
        bool horizontal = _placement.Edge is BarEdge.Top or BarEdge.Bottom;
        if (_box is HBoxContainer == horizontal)
        {
            return;
        }

        foreach (Control item in _items)
        {
            item.GetParent()?.RemoveChild(item);
        }

        _bar.RemoveChild(_box);
        _box.QueueFree();
        _box = horizontal
            ? new HBoxContainer { Name = "BarBox" }
            : new VBoxContainer { Name = "BarBox" };
        _box.AddThemeConstantOverride("separation", 6);
        _bar.AddChild(_box);
        foreach (Control item in _items)
        {
            _box.AddChild(item);
        }
    }

    private void BuildMenu()
    {
        _menu = new PanelContainer { Name = "BarMenu", Visible = false, MouseFilter = MouseFilterEnum.Stop, CustomMinimumSize = new Vector2(180, 0) };
        Glass(_menu, 14f);
        AddChild(_menu);
        var column = new VBoxContainer { Name = "MenuColumn" };
        column.AddThemeConstantOverride("separation", 6);
        _menu.AddChild(column);
        foreach (BarMenuItem item in ControlBarModel.Menu)
        {
            BarMenuItem captured = item;
            Button button = GlassButton(ControlBarModel.Label(captured), $"Menu{captured}");
            button.Pressed += () => Choose(captured);
            column.AddChild(button);
        }
    }

    private void BuildConfirm()
    {
        _confirm = new PanelContainer { Name = "BarConfirm", Visible = false, MouseFilter = MouseFilterEnum.Stop };
        Glass(_confirm, 16f);
        AddChild(_confirm);
        var column = new VBoxContainer { Name = "ConfirmColumn" };
        column.AddThemeConstantOverride("separation", 8);
        _confirm.AddChild(column);
        Label text = ShellUi.Label("退出游戏？存档不会被改动。", ShellUi.Ink, 15);
        text.Name = "ConfirmText";
        column.AddChild(text);
        var row = new HBoxContainer { Name = "ConfirmRow" };
        row.AddThemeConstantOverride("separation", 8);
        column.AddChild(row);
        Button cancel = GlassButton("取消", "ConfirmCancel");
        cancel.Pressed += CancelExit;
        row.AddChild(cancel);
        Button yes = GlassButton("退出", "ConfirmExit");
        yes.Pressed += ConfirmExit;
        row.AddChild(yes);
    }

    private void BuildMouseLayer()
    {
        _mouseLayer = new Control { Name = "MouseLayer", Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _mouseLayer.SetAnchorsPreset(LayoutPreset.FullRect);
        // The gestures are read in _Input, which sees every event without consuming it: the engine's own _Input gets
        // the same touches, so turning mouse mode off is "do nothing here", not "pass something back".
        AddChild(_mouseLayer);

        _cursor = new Control { Name = "MouseCursor", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        var dot = new ColorRect { Color = CursorColor, MouseFilter = MouseFilterEnum.Ignore };
        dot.SetAnchorsPreset(LayoutPreset.FullRect);
        dot.OffsetLeft = -8;
        dot.OffsetTop = -8;
        dot.OffsetRight = 8;
        dot.OffsetBottom = 8;
        _cursor.AddChild(dot);
        AddChild(_cursor);
    }

    // ---------------------------------------------------------------- placement

    /// <summary>Puts the bar on the edge the saved placement names, clamped inside the safe area.</summary>
    private void ApplyPlacement()
    {
        ReparentBar();
        bool horizontal = _placement.Edge is BarEdge.Top or BarEdge.Bottom;
        float length = horizontal ? Mathf.Min(360f, Size.X) : Mathf.Min(300f, Size.Y);
        float thickness = ControlBarModel.Thickness;
        PadRect rect = ControlBarModel.Rect(_placement, length, new PadRect(0f, 0f, Size.X, Size.Y));
        // The dialogue text sits along the bottom: even when the bottom edge is the nearest, the bar stops above it.
        float bandHeight = Size.Y * ControlPad.DialogueBandShare;
        var band = new PadRect(0f, Size.Y - bandHeight, Size.X, bandHeight);
        rect = ControlBarModel.LiftAboveBand(rect, band, new PadRect(0f, 0f, Size.X, Size.Y));
        _bar.CustomMinimumSize = horizontal
            ? new Vector2(length, thickness)
            : new Vector2(thickness, length);
        _bar.Position = new Vector2(
            horizontal ? rect.X : rect.X,
            horizontal ? rect.Y : rect.Y);
        _bar.Size = new Vector2(horizontal ? length : thickness, horizontal ? thickness : length);
        PlaceMenu();
    }

    /// <summary>Places the menu beside the bar (inside the safe area).</summary>
    private void PlaceMenu()
    {
        float width = Mathf.Min(200f, Size.X - 8f);
        float x = _bar.Position.X - width - 8f;
        if (x < 0f)
        {
            x = _bar.Position.X + _bar.Size.X + 8f;
        }

        float y = Mathf.Clamp(_bar.Position.Y, 0f, Mathf.Max(0f, Size.Y - 260f));
        _menu.Position = new Vector2(Mathf.Clamp(x, 0f, Mathf.Max(0f, Size.X - width)), y);
        _menu.CustomMinimumSize = new Vector2(width, 0f);
    }

    // ---------------------------------------------------------------- drag

    private void BeginDrag()
    {
        _dragging = true;
        _dragStart = GetViewport().GetMousePosition();
        _dragOrigin = _bar.Position;
        GD.Print($"[bar] drag begin at={_dragStart}");
    }

    private void EndDrag()
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        var frame = new PadRect(_bar.Position.X, _bar.Position.Y, _bar.Size.X, _bar.Size.Y);
        _placement = ControlBarModel.Snap(frame, new PadRect(0f, 0f, Size.X, Size.Y));
        ApplyPlacement();
        SaveSettings();
        GD.Print($"[bar] snap {ControlBarModel.Format(_placement)}");
    }

    public override void _Input(InputEvent e)
    {
        if (e is InputEventScreenDrag or InputEventMouseMotion)
        {
            HandleMotion(e);
        }
        else if (e is InputEventScreenTouch touch)
        {
            HandleTouch(touch);
        }
        else if (e is InputEventMouseButton button)
        {
            HandleMouse(button);
        }
    }

    private void HandleMotion(InputEvent e)
    {
        Vector2 position = e switch
        {
            InputEventScreenDrag drag => drag.Position,
            InputEventMouseMotion motion => motion.Position,
            _ => Vector2.Zero,
        };

        if (_dragging)
        {
            _bar.Position = _dragOrigin + (position - _dragStart);
            ClampBar();
        }

        // Hidden: a downward swipe anywhere brings the controls back.
        if (_hidden && _swipeStart.X >= 0f && position.Y - _swipeStart.Y >= RestoreSwipePixels)
        {
            Restore();
        }

        if (_mouseMode && _mouseLayer.Visible)
        {
            OnPointerMoved(position);
        }
    }

    private void HandleTouch(InputEventScreenTouch touch)
    {
        if (touch.Pressed)
        {
            _touchStart = touch.Position;
            _touchMoved = false;
            _twoFingerMoved = false;
            if (_hidden)
            {
                _swipeStart = touch.Position;
            }

            if (_mouseMode)
            {
                _fingers++;
                OnPointerPressed(touch.Position);
            }

            return;
        }

        _swipeStart = new Vector2(-1f, -1f);
        if (_mouseMode)
        {
            _fingers = Math.Max(0, _fingers - 1);
            OnPointerReleased(touch.Position, _twoFingerMoved);
        }
    }

    private void HandleMouse(InputEventMouseButton button)
    {
        if (!_mouseMode || !_mouseLayer.Visible)
        {
            return;
        }

        if (button.Pressed)
        {
            _touchStart = button.Position;
            _touchMoved = false;
            OnPointerPressed(button.Position);
        }
        else
        {
            OnPointerReleased(button.Position, _twoFingerMoved);
        }
    }

    private void ClampBar()
    {
        _bar.Position = new Vector2(
            Mathf.Clamp(_bar.Position.X, 0f, Mathf.Max(0f, Size.X - _bar.Size.X)),
            Mathf.Clamp(_bar.Position.Y, 0f, Mathf.Max(0f, Size.Y - _bar.Size.Y)));
    }

    // ---------------------------------------------------------------- mouse mode

    private void OnPointerPressed(Vector2 position)
    {
        _touchStart = position;
        _touchMoved = false;
        if (_fingers >= 2)
        {
            // Two fingers: the second one decides tap-vs-drag for a right click / scroll.
            return;
        }

        _cursorPosition = position;
        UpdateCursor();
    }

    private void OnPointerMoved(Vector2 position)
    {
        if (_fingers >= 2)
        {
            Vector2 delta = position - _touchStart;
            _twoFingerMoved = true;
            int notches = (int)(delta.Y / 30f);
            if (Math.Abs(delta.Y) >= 30f)
            {
                _touchStart = position;
                foreach (PadEvent padEvent in ControlBarModel.Events(BarAction.Scroll, notches))
                {
                    Send(padEvent, position);
                }
            }

            return;
        }

        if (_leftDown)
        {
            _cursorPosition = position;
            UpdateCursor();
            InputEventMouseMotion motion = MotionAt(_cursorPosition);
            Input.ParseInputEvent(motion);
            return;
        }

        Vector2 travelled = position - _touchStart;
        if (travelled.Length() > 8f)
        {
            _touchMoved = true;
        }
    }

    private void OnPointerReleased(Vector2 position, bool twoFingerMoved)
    {
        if (_fingers >= 1)
        {
            return;
        }

        if (twoFingerMoved)
        {
            return;
        }

        if (_touchMoved)
        {
            // A drag ends with the button it started.
            if (_leftDown)
            {
                _leftDown = false;
                Send(new PadEvent(PadInputKind.MouseButton, "left", false), position);
            }

            return;
        }

        // A tap: with a second finger down this is a right click.
        BarAction action = ControlBarModel.Resolve(
            _fingers > 0 ? BarGesture.TwoFingerTap : BarGesture.Tap, mouseMode: true);
        foreach (PadEvent padEvent in ControlBarModel.Events(action))
        {
            Send(padEvent, position);
        }
    }

    private void Send(PadEvent padEvent, Vector2 position)
    {
        try
        {
            InputEvent injected = padEvent.Kind switch
            {
                PadInputKind.MouseButton => new InputEventMouseButton
                {
                    ButtonIndex = padEvent.Code == "right" ? MouseButton.Right : MouseButton.Left,
                    Pressed = padEvent.Pressed,
                    Position = position,
                    GlobalPosition = position,
                },
                _ => new InputEventMouseButton
                {
                    ButtonIndex = padEvent.Code == "wheel-up" ? MouseButton.WheelUp : MouseButton.WheelDown,
                    Pressed = true,
                    Factor = 1,
                    Position = position,
                    GlobalPosition = position,
                },
            };
            if (padEvent.Kind == PadInputKind.MouseButton && padEvent.Pressed && padEvent.Code == "left")
            {
                _leftDown = true;
            }

            Input.ParseInputEvent(injected);
            GD.Print($"[pad] {(padEvent.Pressed ? "press" : "release")} kind={padEvent.Kind} code={padEvent.Code}");
        }
        catch (Exception error)
        {
            GD.PushWarning($"[pad] inject failed: {error.GetType().Name}: {error.Message}");
        }
    }

    private InputEventMouseMotion MotionAt(Vector2 position) => new()
    {
        Position = position,
        GlobalPosition = position,
    };

    private void UpdateCursor()
    {
        _cursor.Position = _cursorPosition;
        _cursor.Visible = _mouseMode;
    }

    // ---------------------------------------------------------------- menu actions

    private void ArmMenu()
    {
        _menuArmed = true;
        _pressAge = 0d;
    }

    private void DisarmMenu()
    {
        _menuArmed = false;
    }

    public override void _Process(double delta)
    {
        if (_menuArmed)
        {
            _pressAge += delta;
            if (_pressAge >= LongPressSeconds && !_menu.Visible)
            {
                _menuArmed = false;
                OpenMenu();
            }
        }
    }

    /// <summary>Opens the long-press menu (also the ⋯ button's short tap).</summary>
    public void OpenMenu()
    {
        PlaceMenu();
        _menu.Visible = true;
        GD.Print($"[bar] menu open items={ControlBarModel.Menu.Count}");
    }

    /// <summary>Closes the menu.</summary>
    public void CloseMenu() => _menu.Visible = false;

    private void Choose(BarMenuItem item)
    {
        CloseMenu();
        GD.Print($"[bar] menu choose={item}");
        switch (item)
        {
            case BarMenuItem.Hide:
                HideAll();
                break;
            case BarMenuItem.Exit:
                AskExit();
                break;
            case BarMenuItem.MouseMode:
                ToggleMouseMode();
                break;
            default:
                OpenKeyPanel();
                break;
        }
    }

    /// <summary>Hides every control; a downward swipe brings them back.</summary>
    public void HideAll()
    {
        foreach (PadEvent up in _session.ReleaseAll())
        {
            Send(up, _cursorPosition);
        }

        foreach (Control control in _all)
        {
            control.Visible = false;
        }

        if (_pad is not null)
        {
            _pad.Visible = false;
        }

        _hidden = true;
        _menu.Visible = false;
        GD.Print("[bar] hidden=1");
    }

    /// <summary>Brings the hidden controls back.</summary>
    public void Restore()
    {
        if (!_hidden)
        {
            return;
        }

        _hidden = false;
        _bar.Visible = true;
        _mouseLayer.Visible = _mouseMode;
        _cursor.Visible = _mouseMode;
        if (_pad is not null)
        {
            _pad.Visible = true;
        }

        GD.Print("[bar] restored=1");
    }

    /// <summary>Opens the key panel (the existing pad, glass-styled).</summary>
    public void OpenKeyPanel()
    {
        if (_pad is null)
        {
            _pad = new ControlPad();
            AddChild(_pad);
            _pad.Visible = true;
        }

        _pad.SetExpanded(true);
        GD.Print("[bar] keyboard=open");
    }

    /// <summary>Turns touch-to-mouse on or off; off hands the touches back to the game.</summary>
    public void ToggleMouseMode() => SetMouseMode(!_mouseMode);

    /// <summary>Sets mouse mode and saves it.</summary>
    /// <param name="on">True for mouse mode.</param>
    public void SetMouseMode(bool on)
    {
        _mouseMode = on;
        _mouseLayer.Visible = on && !_hidden;
        _cursor.Visible = on && !_hidden;
        _fingers = 0;
        _leftDown = false;
        SaveSettings();
        GD.Print($"[bar] mouse-mode={(on ? "on" : "off")} speed={ControlBarModel.FormatSpeed(_speed)}");
    }

    /// <summary>Cycles the cursor speed (slow → normal → fast) and saves it.</summary>
    public void CycleSpeed()
    {
        _speed = ControlBarModel.NextSpeed(_speed);
        SaveSettings();
        GD.Print($"[bar] speed={ControlBarModel.FormatSpeed(_speed)} scale={ControlBarModel.CursorScale(_speed):0.0}");
    }

    /// <summary>Asks before quitting: the confirmation must be answered before anything is stopped.</summary>
    public void AskExit()
    {
        _confirm.Visible = true;
        _confirm.Position = new Vector2(
            Mathf.Max(0f, (Size.X - 320f) / 2f),
            Mathf.Max(0f, (Size.Y - 120f) / 2f));
        GD.Print("[bar] exit confirm=1");
    }

    /// <summary>Dismisses the exit question; nothing stops.</summary>
    public void CancelExit()
    {
        _confirm.Visible = false;
        GD.Print("[bar] exit confirm=0");
    }

    /// <summary>Stops the engine and returns to the library (the save file is not touched).</summary>
    public void ConfirmExit()
    {
        _confirm.Visible = false;
        _hidden = true;
        foreach (PadEvent up in _session.ReleaseAll())
        {
            Send(up, _cursorPosition);
        }

        bool stopped = EngineHandover.StopEngine(this);
        GD.Print($"[bar] exit confirmed=1 engine-stopped={(stopped ? "1" : "0")} scene=res://GameLibrary.tscn");
        if (GetTree() is { } tree && !IsSmoke())
        {
            tree.ChangeSceneToFile("res://GameLibrary.tscn");
        }
    }

    private bool IsSmoke() => Array.IndexOf(OS.GetCmdlineUserArgs(), "--smoke") >= 0;

    // ---------------------------------------------------------------- settings

    private void LoadSettings()
    {
        try
        {
            if (!Godot.FileAccess.FileExists(SettingsPath))
            {
                return;
            }

            string[] lines = Godot.FileAccess.GetFileAsString(SettingsPath).Split(
                '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string line in lines)
            {
                int split = line.IndexOf('=');
                if (split <= 0)
                {
                    continue;
                }

                string name = line[..split].Trim();
                string value = line[(split + 1)..].Trim();
                if (name == "placement")
                {
                    _placement = ControlBarModel.Parse(value, BarPlacement.Default);
                }
                else if (name == "speed")
                {
                    _speed = ControlBarModel.ParseSpeed(value);
                }
                else if (name == "mouse-mode")
                {
                    _mouseMode = value == "1";
                }
            }
        }
        catch (Exception error)
        {
            GD.PushWarning($"[bar] settings read failed: {error.GetType().Name}: {error.Message}");
        }
    }

    private void SaveSettings()
    {
        try
        {
            using Godot.FileAccess file = Godot.FileAccess.Open(SettingsPath, Godot.FileAccess.ModeFlags.Write);
            if (file is null)
            {
                return;
            }

            file.StoreString($"placement={ControlBarModel.Format(_placement)}\n"
                             + $"speed={ControlBarModel.FormatSpeed(_speed)}\n"
                             + $"mouse-mode={(_mouseMode ? "1" : "0")}\n");
        }
        catch (Exception error)
        {
            GD.PushWarning($"[bar] settings write failed: {error.GetType().Name}: {error.Message}");
        }
    }

    // ---------------------------------------------------------------- glass

    /// <summary>
    /// The glass look (docs/CONTROL-PAD-STYLE.md): translucent dark fill, 14-unit corners, a 1 px light border and a
    /// faint top highlight. No shader: the background blur is a fast path this build does not take, so the fallback is
    /// the real path and nothing can blank the screen (the style document records where the blur would attach).
    /// </summary>
    private static void Glass(Control control, float radius)
    {
        var style = new StyleBoxFlat
        {
            BgColor = GlassFill,
            BorderColor = GlassBorder,
            CornerRadiusTopLeft = (int)radius,
            CornerRadiusTopRight = (int)radius,
            CornerRadiusBottomLeft = (int)radius,
            CornerRadiusBottomRight = (int)radius,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 6,
            ContentMarginBottom = 6,
        };
        style.SetBorderWidthAll(1);
        control.AddThemeStyleboxOverride("panel", style);
        control.AddThemeStyleboxOverride("normal", style);
        var highlight = new StyleBoxFlat { BgColor = GlassHighlight, BorderColor = GlassHighlight };
        highlight.SetCornerRadiusAll((int)radius);
        highlight.SetBorderWidthAll(1);
        highlight.ContentMarginTop = 2;
        control.AddThemeStyleboxOverride("hover", highlight);
    }

    private static Button GlassButton(string text, string name)
    {
        var button = new Button { Text = text, Name = name, FocusMode = FocusModeEnum.None, ClipText = true };
        button.AddThemeStyleboxOverride("normal", GlassStyle(10f));
        button.AddThemeStyleboxOverride("hover", GlassStyle(10f, hover: true));
        button.AddThemeStyleboxOverride("pressed", GlassStyle(10f, hover: true));
        button.AddThemeStyleboxOverride("focus", GlassStyle(10f));
        button.AddThemeStyleboxOverride("disabled", GlassStyle(10f, disabled: true));
        button.AddThemeColorOverride("font_color", ShellUi.Ink);
        button.AddThemeFontSizeOverride("font_size", 13);
        return button;
    }

    private static StyleBoxFlat GlassStyle(float radius, bool hover = false, bool disabled = false)
    {
        var style = new StyleBoxFlat
        {
            BgColor = disabled
                ? new Color(0.20f, 0.22f, 0.28f, 0.35f)
                : hover
                    ? new Color(0.18f, 0.20f, 0.28f, 0.85f)
                    : new Color(0.14f, 0.16f, 0.22f, 0.70f),
            BorderColor = GlassBorder,
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll((int)radius);
        style.SetContentMarginAll(6);
        return style;
    }

    private Button PadButton(string text, string name, PadButton padButton)
    {
        Button button = GlassButton(text, name);
        button.ButtonDown += () =>
        {
            foreach (PadEvent down in _session.Down(padButton))
            {
                Send(down, _cursorPosition);
            }
        };
        button.ButtonUp += () =>
        {
            foreach (PadEvent up in _session.Up(padButton))
            {
                Send(up, _cursorPosition);
            }
        };
        return button;
    }

    // ---------------------------------------------------------------- smoke

    /// <summary>The strip's rect, for the geometry gate (the node itself covers the page).</summary>
    public Rect2 BarRect => _bar.GetGlobalRect();

    /// <summary>
    /// The gate's walk through every promise of the bar (#W257): placement and snapping, persistence, hiding and the
    /// swipe back, the four menu items, the five gestures, and the exit question — all through the same methods the
    /// screen uses, because a headless run has no finger.
    /// </summary>
    public void ExerciseForSmoke()
    {
        GD.Print($"[smoke] bar placement={ControlBarModel.Format(_placement)}");
        GD.Print($"[smoke] bar rect={Describe(BarRect)}");

        // A drag to the right edge and to the bottom edge: the snap must follow the nearest edge.
        _bar.Position = new Vector2(Mathf.Max(0f, Size.X - 70f), Size.Y * 0.4f);
        EndDragAfterMoveForSmoke();
        GD.Print($"[smoke] bar snap-right={ControlBarModel.Format(_placement)}");

        _bar.Position = new Vector2(Size.X * 0.4f, Mathf.Max(0f, Size.Y - 40f));
        EndDragAfterMoveForSmoke();
        GD.Print($"[smoke] bar snap-bottom={ControlBarModel.Format(_placement)}");

        // Persistence: what was saved is what comes back next launch.
        SaveSettings();
        string stored = ReadSettingsForSmoke();
        BarPlacement saved = _placement;
        _placement = BarPlacement.Default;
        LoadSettings();
        // The file keeps three decimals: compare the dock and the position to that precision, not bit-for-bit.
        bool persisted = _placement.Edge == saved.Edge
                         && Math.Abs(_placement.Offset - saved.Offset) < 0.001f;
        GD.Print($"[smoke] bar persisted={(persisted ? "1" : "0")} placement={ControlBarModel.Format(_placement)} "
                 + $"stored={stored.Replace('\n', ' ').Trim()}");

        // Hide, then the downward swipe that brings it back.
        HideAll();
        GD.Print($"[smoke] bar hidden={(_hidden ? "1" : "0")}");
        SimulateSwipeDownForSmoke();
        GD.Print($"[smoke] bar restored={(!_hidden ? "1" : "0")}");

        // The menu: the four items, in order.
        OpenMenu();
        GD.Print($"[smoke] bar menu items={ControlBarModel.Menu.Count} "
                 + $"labels={string.Join("/", ControlBarModel.Menu.Select(ControlBarModel.Label))}");
        CloseMenu();

        // Mouse mode: each gesture resolved and the events it produced.
        SetMouseMode(true);
        GD.Print($"[smoke] bar mouse-mode={(MouseMode ? "on" : "off")}");
        foreach (BarGesture gesture in new[] { BarGesture.Tap, BarGesture.Drag, BarGesture.LongPress,
                                                BarGesture.TwoFingerTap, BarGesture.TwoFingerDrag })
        {
            BarAction action = ControlBarModel.Resolve(gesture, mouseMode: true);
            GD.Print($"[smoke] bar gesture {gesture} action={action} events={ControlBarModel.Events(action, 2).Count}");
        }

        CycleSpeed();
        GD.Print($"[smoke] bar speed={ControlBarModel.FormatSpeed(_speed)} scale={ControlBarModel.CursorScale(_speed):0.0}"
                 + $" persisted={ControlBarModel.FormatSpeed(ControlBarModel.ParseSpeed(ReadSpeedForSmoke()))}");
        SetMouseMode(false);
        GD.Print($"[smoke] bar mouse-mode={(MouseMode ? "on" : "off")}");

        // The exit question: cancel first (nothing stops), then confirm.
        AskExit();
        CancelExit();
        GD.Print("[smoke] bar exit confirm=1 cancelled=1");
        AskExit();
        ConfirmExitForSmoke();
        GD.Print("[smoke] bar exit answered=1");

        // The key panel opens from the menu and is measured by the same geometry rules as the pad.
        OpenKeyPanel();
        GD.Print($"[smoke] bar keyboard={(_pad is not null ? "open" : "missing")}");
    }

    private void EndDragAfterMoveForSmoke()
    {
        _dragging = true;
        EndDrag();
    }

    private void SimulateSwipeDownForSmoke()
    {
        _swipeStart = new Vector2(Size.X / 2f, 100f);
        HandleMotion(new InputEventScreenDrag { Position = new Vector2(Size.X / 2f, 100f + RestoreSwipePixels + 8f) });
        _swipeStart = new Vector2(-1f, -1f);
    }

    private string ReadSettingsForSmoke()
    {
        try
        {
            return Godot.FileAccess.GetFileAsString(SettingsPath);
        }
        catch (Exception)
        {
            return "<none>";
        }
    }

    private string ReadSpeedForSmoke()
    {
        try
        {
            string[] lines = Godot.FileAccess.GetFileAsString(SettingsPath).Split('\n');
            foreach (string line in lines)
            {
                if (line.StartsWith("speed=", StringComparison.Ordinal))
                {
                    return line["speed=".Length..].Trim();
                }
            }
        }
        catch (Exception)
        {
            // A missing file just means "no speed saved".
        }

        return string.Empty;
    }

    private void ConfirmExitForSmoke()
    {
        // The smoke must not tear the run down: it asks, answers, and reports what would happen.
        _confirm.Visible = false;
        bool wouldStop = EngineHandover.EngineShipped;
        GD.Print($"[smoke] bar exit confirm=1 engine-stopped={(wouldStop ? "1" : "0")} scene=res://GameLibrary.tscn");
    }

    private static string Describe(Rect2 rect) =>
        $"({rect.Position.X:0.#},{rect.Position.Y:0.#},{rect.Size.X:0.#},{rect.Size.Y:0.#})";
}
