using Fuju.Accessibility;
using Fuju.Graphics;

namespace Fuju.WebView;

/// <summary>
/// Shows a <see cref="WebPage"/> in its area: the engine's own view placed over the area where the system embeds one
/// (WebView2, WKWebView), or the engine's frames drawn in it with the input passed on (WPE WebKit). Made by
/// <see cref="WebViewUI.WebView"/>. It has no frame, toolbar or placeholder of its own; where the page's engine is not
/// running (the system has none) the area shows nothing.
/// </summary>
/// <remarks>
/// It fills the space it is given, 640 by 400 without any. To assistive technology it is a document named by the page's
/// title.
/// </remarks>
public sealed class WebViewNode : Layout
{
    private const float DefaultWidth = 640; // Ours: a usable page when nothing gives a size.
    private const float DefaultHeight = 400; // Ours.

    private readonly Signal<ICompositedWebViewInstance?> _composited = new(null);
    private IWebViewInstance? _instance;
    private Rect _lastBounds;
    private Rect _lastClip;
    private float _lastAppliedScale;
    private bool _shown;

    internal WebViewNode(WebPage page)
    {
        Page = page;
        AddChild(UI.Show(
            () => _composited.Value is not null,
            () => new CompositedWebViewSurface(_composited.Peek()!).AlignSelf(Align.Stretch, Align.Stretch)));
        this.Role(SemanticRole.Document)
            .Semantics(s =>
            {
                string title = page.Title;
                if (!string.IsNullOrEmpty(title))
                    s.Name(title);
            });
    }

    /// <summary>The page shown.</summary>
    public WebPage Page { get; }

    /// <inheritdoc/>
    protected override void OnMount()
    {
        base.OnMount();
        WindowHost host = WindowHost!;
        if (Page.Show(this, host) is not { } instance)
            return;

        _instance = instance;
        _lastBounds = default;
        _lastClip = default;
        _lastAppliedScale = 0;
        _composited.Value = instance as ICompositedWebViewInstance;
        Placement.Follow(host, this);
        instance.SetVisible(_shown = CanBeSeen());
        InvalidateLayout();
    }

    /// <inheritdoc/>
    protected override void OnUnmount()
    {
        if (WindowHost is { } host)
            Placement.Leave(host, this);
        Disconnect();
        Page.Hide(this);
        base.OnUnmount();
    }

    /// <summary>The page's engine stopped or went to another web view: show nothing.</summary>
    internal void Disconnect()
    {
        _instance = null;
        _composited.Value = null;
    }

    /// <inheritdoc/>
    protected override Size Arrange(LayoutChildren children, Constraints constraints)
    {
        Size own = constraints.Constrain(new Size(
            constraints.HasBoundedWidth ? constraints.MaxWidth : DefaultWidth,
            constraints.HasBoundedHeight ? constraints.MaxHeight : DefaultHeight));
        for (int i = 0; i < children.Count; i++)
        {
            LayoutChild child = children[i];
            child.Measure(Constraints.Tight(own));
            child.Place(0, 0);
        }

        return own;
    }

    /// <summary>Puts the engine's view where the area is drawn now.</summary>
    private void UpdateNativeBounds()
    {
        if (_instance is null || !IsMounted)
            return;
        bool shown = CanBeSeen();
        if (!shown)
            Show(false);
        Rect bounds = BoundsInWindow;
        Rect clip = VisibleClip(bounds);
        // Frames drawn in the area go through the transforms above it with the area: the page keeps the area's own size.
        if (_instance is ICompositedWebViewInstance)
            bounds = new Rect(bounds.Origin, CompositedWebViewSurface.PageSize(Bounds.Size));
        ApplyNativeBounds(bounds, clip, WindowHost!.Scale);
        if (shown)
            Show(true); // Once it is in its place.
    }

    private void Show(bool shown)
    {
        if (_shown == shown || _instance is not { } instance)
            return;
        _shown = shown;
        instance.SetVisible(shown);
    }

    /// <summary>
    /// Whether the area is drawn: it and all it is in are visible, and no other part of the window is full screen over it.
    /// The engine's view is above all that Fuju paints, so nothing else covers it.
    /// </summary>
    private bool CanBeSeen()
    {
        for (Node? node = this; node is not null; node = node.Parent)
        {
            if (!node.IsVisible)
                return false;
        }

        return !FullScreenAreaNode.Covers(this);
    }

    private void ApplyNativeBounds(Rect bounds, Rect clip, float scale)
    {
        if (_instance is not { } instance || (bounds.Equals(_lastBounds) && clip.Equals(_lastClip) && scale.Equals(_lastAppliedScale)))
            return;
        _lastBounds = bounds;
        _lastClip = clip;
        _lastAppliedScale = scale;
        if (instance is IClippedWebViewInstance clipped)
            clipped.SetClippedBounds(bounds, clip, scale);
        else
            instance.SetBounds(bounds, scale);
    }

    /// <summary>The part of the area not cut off by a clipping ancestor or the window's edge.</summary>
    private Rect VisibleClip(Rect bounds)
    {
        Rect visible = bounds;
        for (Node? ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.ClipsContent)
                visible = Intersect(visible, ancestor.BoundsInWindow);
        }

        Size window = AppWindow.Of(this).Size;
        if (window.Width > 0 && window.Height > 0)
            visible = Intersect(visible, new Rect(0, 0, window.Width, window.Height));
        return visible;
    }

    /// <summary>
    /// Places the engines' views of a window after each paint, when the layout, the scrolling and the transforms of what
    /// they are in are those of the frame about to show.
    /// </summary>
    private sealed class Placement : WindowExtension
    {
        private static readonly WindowExtensionSlot<Placement> s_slot = new();
        private readonly List<WebViewNode> _views = [];

        public static void Follow(WindowHost window, WebViewNode view)
        {
            List<WebViewNode> views = window.GetOrCreateExtension(s_slot, static () => new Placement())._views;
            if (!views.Contains(view))
                views.Add(view);
        }

        public static void Leave(WindowHost window, WebViewNode view) => window.GetExtension(s_slot)?._views.Remove(view);

        public override void OnAfterPaint()
        {
            for (int i = _views.Count - 1; i >= 0; i--)
                _views[i].UpdateNativeBounds();
        }
    }

    private static Rect Intersect(Rect a, Rect b)
    {
        float left = MathF.Max(a.X, b.X);
        float top = MathF.Max(a.Y, b.Y);
        float right = MathF.Min(a.X + a.Width, b.X + b.Width);
        float bottom = MathF.Min(a.Y + a.Height, b.Y + b.Height);
        return new Rect(left, top, MathF.Max(0, right - left), MathF.Max(0, bottom - top));
    }
}

/// <summary>The factory of <see cref="WebViewNode"/>.</summary>
public static class WebViewUI
{
    /// <summary>A web view showing <paramref name="page"/>: <c>WebView(page).Height(400)</c>.</summary>
    /// <param name="page">The page.</param>
    /// <returns>The web view.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is <see langword="null"/>.</exception>
    public static WebViewNode WebView(WebPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new WebViewNode(page);
    }
}
