using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;

namespace Fuju.WebView;

/// <summary>
/// A web view instance that renders off screen instead of placing a native view over the window: the engine hands its
/// frames to Fuju, which draws them as part of the scene, and Fuju forwards input to it. Used where the window system has
/// no way to embed another toolkit's surface (Linux under Wayland, with WPE WebKit).
/// </summary>
/// <remarks>Every member is called on the UI thread.</remarks>
internal interface ICompositedWebViewInstance : IWebViewInstance
{
    /// <summary>Connects the node that draws this instance's frames, or disconnects it (<see langword="null"/>).</summary>
    void AttachSurface(ICompositedWebViewSurface? surface);

    /// <summary>
    /// The newest frame, copied into a bitmap the instance owns, or <see langword="null"/> before the first frame. Called
    /// while the surface paints; taking a frame lets the engine produce the next one.
    /// </summary>
    Bitmap? TakeFrame();

    /// <summary>A pointer event over the surface, in the surface's logical coordinates.</summary>
    void OnPointer(PointerEventKind kind, PointerButton button, Point position, int clickCount, KeyModifiers modifiers);

    /// <summary>A scroll over the surface: deltas in logical pixels (<paramref name="precise"/>) or wheel steps.</summary>
    void OnScroll(float deltaX, float deltaY, bool precise, Point position, KeyModifiers modifiers);

    /// <summary>A key press or release while the surface has the focus.</summary>
    /// <returns>Whether the page took the key, which then does not go on to Fuju's own key handling.</returns>
    bool OnKey(in KeyEvent keyEvent);

    /// <summary>Text the keyboard or an input method produced while the surface has the focus.</summary>
    void OnTextInput(ReadOnlySpan<char> text);

    /// <summary>An input method's composition while the surface has the focus; empty text ends it.</summary>
    void OnComposition(ReadOnlySpan<char> text, int caret);

    /// <summary>Whether the page has an editable element focused, so that text input should be routed to it.</summary>
    bool WantsTextInput { get; }

    /// <summary>The caret rectangle of the page's focused editable element, in surface coordinates, for input method popups.</summary>
    Rect CaretBounds { get; }

    /// <summary>The surface gained or lost the keyboard focus.</summary>
    void OnFocusChanged(bool focused);
}

/// <summary>What a composited instance asks of the node that draws it.</summary>
internal interface ICompositedWebViewSurface
{
    /// <summary>A new frame is ready: paint again.</summary>
    void InvalidateFrame();

    /// <summary>The page asks for another pointer cursor over the surface.</summary>
    void SetCursor(CursorShape cursor);

    /// <summary>The page wants the keyboard focus (a script focused an element, or a click landed in the page).</summary>
    void RequestFocus();

    /// <summary>The surface node, in whose window dialogs open; <see langword="null"/> while it is not mounted.</summary>
    Node? Node { get; }

    /// <summary>
    /// Opens a menu (a <c>&lt;select&gt;</c>'s options, the page's context menu) with its top-start corner at
    /// <paramref name="at"/>, in surface coordinates. <paramref name="closed"/> runs once it closes, after any item's action.
    /// </summary>
    void ShowMenu(MenuEntry[] entries, Point at, Action closed);
}

/// <summary>
/// The node filling a <see cref="WebViewNode"/> that draws a composited instance's frames and forwards pointer,
/// scroll, key, text and focus events to it.
/// </summary>
internal sealed class CompositedWebViewSurface : Layout, ICompositedWebViewSurface, ITextInputTarget
{
    private readonly ICompositedWebViewInstance _instance;
    private Node? _menuAnchor;
    private Effect? _menuWatch;
    private Action? _menuClosed;

    public CompositedWebViewSurface(ICompositedWebViewInstance instance)
    {
        _instance = instance;
        this.Focusable()
            .OnPointerPressed(e => Pointer(e, PointerEventKind.Down))
            .OnPointerReleased(e => Pointer(e, PointerEventKind.Up))
            .OnPointerMoved(e => Pointer(e, PointerEventKind.Move))
            .OnScroll(OnScrolled)
            .OnKeyDown(OnKeyEvent)
            .OnKeyUp(OnKeyEvent)
            .OnFocusChanged(focused => _instance.OnFocusChanged(focused));
    }

    /// <summary>
    /// The size of the page shown in an area: the engine lays a page out in whole logical pixels, and the area's last
    /// fraction of one shows the start of the page's last pixel.
    /// </summary>
    public static Size PageSize(Size area)
    {
        const float Tolerance = 0.01f; // Ours: a width that is whole but for the rounding of its arithmetic is whole.
        return new Size(MathF.Ceiling(area.Width - Tolerance), MathF.Ceiling(area.Height - Tolerance));
    }

    TextInputPurpose ITextInputTarget.Purpose => TextInputPurpose.Text;

    Rect ITextInputTarget.CaretBounds => _instance.CaretBounds;

    void ICompositedWebViewSurface.InvalidateFrame() => InvalidatePaint();

    void ICompositedWebViewSurface.SetCursor(CursorShape cursor) => this.Cursor(cursor);

    void ICompositedWebViewSurface.RequestFocus()
    {
        if (IsMounted && !IsFocused)
            Focus();
    }

    Node? ICompositedWebViewSurface.Node => IsMounted ? this : null;

    void ICompositedWebViewSurface.ShowMenu(MenuEntry[] entries, Point at, Action closed)
    {
        CloseMenu();
        if (!IsMounted)
        {
            closed();
            return;
        }

        // A menu is attached to a node; an empty anchor child of the surface carries this one and goes with it.
        Node anchor = UI.Stack().ContextMenu(entries);
        AddChild(anchor);
        _menuAnchor = anchor;
        _menuClosed = closed;
        MenuBehaviour menu = MenuBehaviour.Of(anchor)!;
        menu.OpenAt(PointToWindow(at));
        _menuWatch = Effect.Start(() =>
        {
            if (!menu.IsOpen)
                AppWindow.Of(this).Post(CloseMenu); // Not from inside the effect that observed it: closing disposes it.
        });
    }

    private void CloseMenu()
    {
        if (_menuAnchor is not { } anchor)
            return;
        _menuAnchor = null;
        _menuWatch?.Dispose();
        _menuWatch = null;
        if (MenuBehaviour.Of(anchor) is { IsOpen: true } menu)
            menu.Close();
        if (Children.Length > 0)
            RemoveChildAt(0);
        Action? closed = _menuClosed;
        _menuClosed = null;
        closed?.Invoke();
    }

    /// <inheritdoc/>
    protected override void OnMount()
    {
        base.OnMount();
        _instance.AttachSurface(this);
    }

    /// <inheritdoc/>
    protected override void OnUnmount()
    {
        CloseMenu();
        _instance.AttachSurface(null);
        base.OnUnmount();
    }

    /// <inheritdoc/>
    protected override Size Arrange(LayoutChildren children, Constraints constraints)
    {
        for (int i = 0; i < children.Count; i++)
        {
            LayoutChild child = children[i]; // A menu's anchor: nothing to show.
            child.Measure(Constraints.Tight(new Size(0, 0)));
            child.Place(0, 0);
        }

        return constraints.Constrain(new Size(
            constraints.HasBoundedWidth ? constraints.MaxWidth : 0,
            constraints.HasBoundedHeight ? constraints.MaxHeight : 0));
    }

    /// <inheritdoc/>
    protected override void PaintContent(PaintContext context)
    {
        base.PaintContent(context);
        if (_instance.TakeFrame() is not { IsDisposed: false } frame)
            return;
        var area = new Rect(default, Bounds.Size);
        Size page = PageSize(area.Size); // Not the area's: a frame a fraction narrower than the page would blur its text.
        if (!context.PushClip(area, default))
            return;
        context.DrawImage(frame, new Rect(default, page));
        context.PopClip();
    }

    void ITextInputTarget.OnTextInput(ReadOnlySpan<char> text) => _instance.OnTextInput(text);

    void ITextInputTarget.OnCompositionStart()
    {
    }

    void ITextInputTarget.OnCompositionUpdate(ReadOnlySpan<char> text, int selectionStart, int selectionLength) =>
        _instance.OnComposition(text, selectionStart);

    void ITextInputTarget.OnCompositionEnd() => _instance.OnComposition([], 0);

    private void Pointer(PointerEventArgs e, PointerEventKind kind)
    {
        if (kind == PointerEventKind.Down && !IsFocused)
            Focus();
        _instance.OnPointer(kind, e.Button, e.Position, e.ClickCount, e.Modifiers);
        e.Handled = true;
    }

    private void OnScrolled(ScrollEventArgs e)
    {
        _instance.OnScroll(e.DeltaX, e.DeltaY, e.IsPrecise, PointFromWindow(e.Position), e.Modifiers);
        e.Handled = true;
    }

    private void OnKeyEvent(KeyEventArgs e)
    {
        if (e.Handled)
            return;
        if (_instance.OnKey(e.Event))
            e.Handled = true;
    }
}
