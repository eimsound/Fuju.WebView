using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using Fuju.Testing;
using static Fuju.UI;

namespace Fuju.WebView.Tests;

[TestClass]
public sealed class CompositedWebViewTests
{
    private sealed class ClippedFakeInstance : IClippedWebViewInstance
    {
        public List<(Rect Bounds, Rect Clip, float Scale)> ClippedBoundsCalls { get; } = [];
        public bool IsVisible { get; private set; }
        public WebViewBackendKind BackendKind => WebViewBackendKind.Custom;

        public void SetClippedBounds(Rect viewportBounds, Rect visibleClipBounds, float scale) =>
            ClippedBoundsCalls.Add((viewportBounds, visibleClipBounds, scale));
        public void SetBounds(Rect logicalBounds, float scale) { }
        public void SetVisible(bool visible) => IsVisible = visible;
        public void Navigate(Uri uri) { }
        public void NavigateToString(string html) { }
        public void GoBack() { }
        public void GoForward() { }
        public void Reload() { }
        public void Stop() { }
        public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public void PostWebMessage(string message) { }
        public void SetZoomFactor(double zoomFactor) { }
        public void Dispose() { }
    }

    private sealed class CompositedFakeInstance : ICompositedWebViewInstance
    {
        public ICompositedWebViewSurface? Surface { get; private set; }
        public Bitmap? NextFrame { get; set; }
        public List<PointerEventKind> PointerEvents { get; } = [];
        public List<(float Dx, float Dy)> ScrollEvents { get; } = [];
        public List<KeyEvent> KeyEvents { get; } = [];
        public List<string> TextInputs { get; } = [];
        public List<bool> FocusStates { get; } = [];
        public Rect CaretBounds { get; } = new(10, 20, 2, 16);
        public bool WantsTextInput => true;
        public WebViewBackendKind BackendKind => WebViewBackendKind.Custom;
        public bool IsDisposed { get; private set; }

        public void AttachSurface(ICompositedWebViewSurface? surface) => Surface = surface;
        public Bitmap? TakeFrame() => NextFrame;
        public void OnPointer(PointerEventKind kind, PointerButton button, Point position, int clickCount, KeyModifiers modifiers) =>
            PointerEvents.Add(kind);
        public Point ScrollPosition { get; private set; }
        public Rect SetTo { get; private set; }
        public void OnScroll(float deltaX, float deltaY, bool precise, Point position, KeyModifiers modifiers)
        {
            ScrollEvents.Add((deltaX, deltaY));
            ScrollPosition = position;
        }
        public bool OnKey(in KeyEvent keyEvent)
        {
            KeyEvents.Add(keyEvent);
            return keyEvent.Key == Key.Tab;
        }
        public void OnTextInput(ReadOnlySpan<char> text) => TextInputs.Add(text.ToString());
        public void OnComposition(ReadOnlySpan<char> text, int caret) { }
        public void OnFocusChanged(bool focused) => FocusStates.Add(focused);

        public void SetBounds(Rect logicalBounds, float scale) => SetTo = logicalBounds;
        public bool IsVisible { get; private set; }
        public void SetVisible(bool visible) => IsVisible = visible;
        public void Navigate(Uri uri) { }
        public void NavigateToString(string html) { }
        public void GoBack() { }
        public void GoForward() { }
        public void Reload() { }
        public void Stop() { }
        public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public void PostWebMessage(string message) { }
        public void SetZoomFactor(double zoomFactor) { }
        public void Dispose() => IsDisposed = true;
    }

    [TestMethod]
    public void ClippedBoundsFollowOnlyTheActiveView()
    {
        using var backend = new TestBackend<ClippedFakeInstance>(_ => new ClippedFakeInstance());
        var firstWidth = new Signal<float>(200);
        var showSecond = new Signal<bool>(false);
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });

        using var ui = UITest.Mount(() =>
            Column(
                Column(WebViewUI.WebView(page).Width(() => firstWidth.Value).Height(300)).Height(100).Clip(),
                Show(() => showSecond.Value, () => Column(WebViewUI.WebView(page)).Width(640).Height(400))));

        ClippedFakeInstance instance = backend.Instance;
        Assert.IsTrue(instance.IsVisible);
        (Rect bounds, Rect clip, _) = instance.ClippedBoundsCalls[^1];
        Assert.AreEqual(200f, bounds.Width, 0.5f);
        Assert.AreEqual(300f, bounds.Height, 0.5f);
        Assert.AreEqual(200f, clip.Width, 0.5f);
        Assert.AreEqual(100f, clip.Height, 0.5f);

        WebViewNode firstNode = ui.Find<WebViewNode>();
        int countBefore = instance.ClippedBoundsCalls.Count;
        firstNode.InvalidatePaint();
        ui.RunUntilIdle();
        Assert.AreEqual(countBefore, instance.ClippedBoundsCalls.Count, "unchanged geometry does not re-send bounds");

        // Showing the same page in a second WebViewNode reuses the engine and disconnects the first view.
        showSecond.Value = true;
        ui.RunUntilIdle();
        Assert.AreEqual(640f, backend.Instance.ClippedBoundsCalls[^1].Bounds.Width, 0.5f, "second WebViewNode took over the bounds updates");

        int callsAfterSwitch = instance.ClippedBoundsCalls.Count;
        firstWidth.Value = 240;
        ui.RunUntilIdle();
        Assert.AreEqual(callsAfterSwitch, instance.ClippedBoundsCalls.Count, "disconnected first view ignores subsequent layout updates");

        // Hiding the active view calls SetVisible(false).
        showSecond.Value = false;
        ui.RunUntilIdle();
        Assert.IsFalse(instance.IsVisible);
    }

    // The engine's own view is placed where the area is drawn, whatever is above it in the tree. The place is checked after
    // a layout alone and after a paint: neither may leave the view somewhere else.
    [TestMethod]
    [DataRow("translate", 30f, 40f, 200f, 100f)]
    [DataRow("scale", 0f, 0f, 100f, 50f)]
    [DataRow("viewbox", 0f, 0f, 400f, 200f)]
    [DataRow("scroll", 0f, -50f, 200f, 100f)]
    [DataRow("right to left", 440f, 0f, 200f, 100f)]
    [DataRow("own transform", 30f, 40f, 200f, 100f)]
    public void TheEnginesViewIsWhereTheAreaIsDrawn(string above, float x, float y, float width, float height)
    {
        using var backend = new TestBackend<ClippedFakeInstance>(_ => new ClippedFakeInstance());
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        var areaWidth = new Signal<float>(200);
        ScrollViewNode? scroller = null;
        using var ui = UITest.Mount(() =>
        {
            WebViewNode view = WebViewUI.WebView(page).Width(() => areaWidth.Value).Height(100);
            return Column(above switch
            {
                "translate" => Column(view).Translate(30, 40),
                "scale" => Column(view).AlignSelf(Align.Start).Scale(0.5f).TransformOrigin(0, 0),
                "viewbox" => Viewbox(view).Width(400).Height(200),
                "scroll" => scroller = ScrollView(Column(view, Stack().Height(600))).Height(300),
                "right to left" => Column(view).Width(640).Direction(LayoutDirection.RightToLeft),
                _ => view.Translate(30, 40),
            });
        }, new Size(640, 480));
        scroller?.ScrollTo(0, 50, animate: false);
        ui.RunUntilIdle();

        WebViewNode node = ui.Find<WebViewNode>();
        var expected = new Rect(x, y, width, height);
        AssertNear(expected, node.BoundsInWindow, "the area");
        AssertNear(expected, backend.Instance.ClippedBoundsCalls[^1].Bounds, "painted");

        backend.Instance.ClippedBoundsCalls.Clear();
        areaWidth.Value = 180;
        ui.RunUntilIdle();
        foreach ((Rect bounds, _, _) in backend.Instance.ClippedBoundsCalls)
            AssertNear(node.BoundsInWindow, bounds, "laid out again");
    }

    // Moving what the area is in moves the engine's view, without a layout.
    [TestMethod]
    public void TheEnginesViewFollowsATransformAboveIt()
    {
        using var backend = new TestBackend<ClippedFakeInstance>(_ => new ClippedFakeInstance());
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        var x = new Signal<float>(0);
        using var ui = UITest.Mount(() => Column(Column(WebViewUI.WebView(page).Width(200).Height(100)).Translate(() => new Point(x.Value, 0))), new Size(640, 480));
        x.Value = 60;
        ui.RunUntilIdle();
        AssertNear(new Rect(60, 0, 200, 100), backend.Instance.ClippedBoundsCalls[^1].Bounds, "moved");
    }

    // The engine's view is above all that Fuju paints, so it is hidden while another part of the window is full screen over
    // it, and not while the page is in that part. An engine whose frames Fuju draws stops drawing them as well.
    [TestMethod]
    public void AnAreaInFullScreenHidesTheEnginesViewsBehindIt()
    {
        using var backend = new TestBackend<ClippedFakeInstance>(_ => new ClippedFakeInstance());
        AssertHiddenBehindFullScreen(() => backend.Instance.IsVisible);
    }

    [TestMethod]
    public void AnAreaInFullScreenStopsTheFramesBehindIt()
    {
        using var backend = new TestBackend<CompositedFakeInstance>(_ => new CompositedFakeInstance());
        AssertHiddenBehindFullScreen(() => backend.Instance.IsVisible);
    }

    private static void AssertHiddenBehindFullScreen(Func<bool> isShown)
    {
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        var other = new Signal<bool>(false);
        using var ui = UITest.Mount(() => Column(
            WebViewUI.WebView(page).Width(200).Height(100),
            FullScreenArea(() => other.Value, v => other.Value = v, Stack().Width(50).Height(50))), new Size(640, 480));
        Assert.IsTrue(isShown());

        other.Value = true;
        ui.RunUntilIdle();
        Assert.IsFalse(isShown(), "behind the content in full screen");

        other.Value = false;
        ui.RunUntilIdle();
        Assert.IsTrue(isShown(), "back in the window");
    }

    [TestMethod]
    public void APageInTheAreaInFullScreenIsShownOverTheWholeWindow()
    {
        using var backend = new TestBackend<ClippedFakeInstance>(_ => new ClippedFakeInstance());
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        var full = new Signal<bool>(false);
        using var ui = UITest.Mount(() => Column(
            Stack().Width(50).Height(50),
            Stack(FullScreenArea(() => full.Value, v => full.Value = v, WebViewUI.WebView(page))).AlignItems(Align.Stretch).Width(200).Height(100).Clip()), new Size(640, 480));

        full.Value = true;
        ui.RunUntilIdle();
        Size window = ui.Host.AppWindow.Size;
        Assert.IsTrue(backend.Instance.IsVisible);
        AssertNear(new Rect(default, window), backend.Instance.ClippedBoundsCalls[^1].Bounds, "in full screen");
        AssertNear(new Rect(default, window), backend.Instance.ClippedBoundsCalls[^1].Clip, "cut off by nothing");

        full.Value = false;
        ui.RunUntilIdle();
        Assert.IsTrue(backend.Instance.IsVisible);
        AssertNear(new Rect(0, 50, 200, 100), backend.Instance.ClippedBoundsCalls[^1].Bounds, "back in its place");
    }

    [TestMethod]
    public void TheEnginesViewIsHiddenWithWhatItIsIn()
    {
        using var backend = new TestBackend<ClippedFakeInstance>(_ => new ClippedFakeInstance());
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        var visible = new Signal<bool>(true);
        using var ui = UITest.Mount(() => Column(Column(WebViewUI.WebView(page).Width(200).Height(100)).Visible(() => visible.Value)), new Size(640, 480));
        visible.Value = false;
        ui.RunUntilIdle();
        Assert.IsFalse(backend.Instance.IsVisible);
        visible.Value = true;
        ui.RunUntilIdle();
        Assert.IsTrue(backend.Instance.IsVisible);
    }

    // An engine that draws its page in whole logical pixels fills an area that ends inside one, and its frame is not
    // squeezed into the area.
    [TestMethod]
    public void APageDrawnInAnAreaOfAFractionalSizeIsWholeAndCutOff()
    {
        using var backend = new TestBackend<CompositedFakeInstance>(_ => new CompositedFakeInstance());
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        using var ui = UITest.Mount(() => Column(WebViewUI.WebView(page).Width(200.4f).Height(100.25f)), new Size(640, 480));
        CompositedFakeInstance instance = backend.Instance;
        Assert.AreEqual(new Size(201, 101), instance.SetTo.Size);

        using var bitmap = new Bitmap(1, 1, [255, 0, 0, 255]);
        instance.NextFrame = bitmap;
        instance.Surface!.InvalidateFrame();
        ui.RunUntilIdle();
        Rect drawn = ui.Scene.PolySprites[0].Bounds;
        Assert.AreEqual(201f, drawn.Width, 0.01f);
        Assert.AreEqual(101f, drawn.Height, 0.01f);
    }

    // Frames drawn in the area are scaled with it: the page keeps the area's own size, and its menu and the wheel are at
    // the page's own points.
    [TestMethod]
    public void APageDrawnInAScaledAreaKeepsItsSizeAndItsPoints()
    {
        using var backend = new TestBackend<CompositedFakeInstance>(_ => new CompositedFakeInstance());
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        using var ui = UITest.Mount(() => Column(Viewbox(WebViewUI.WebView(page).Width(200).Height(100)).Width(400).Height(200)), new Size(640, 480));
        CompositedFakeInstance instance = backend.Instance;
        AssertNear(new Rect(0, 0, 200, 100), instance.SetTo, "the page");

        ui.Scroll(ui.Find<WebViewNode>(), 0, -24); // At the middle.
        Assert.AreEqual(100f, instance.ScrollPosition.X, 0.5f);
        Assert.AreEqual(50f, instance.ScrollPosition.Y, 0.5f);

        instance.Surface!.ShowMenu([MenuFlyoutItem("Reload", static () => { })], new Point(50, 30), static () => { });
        ui.RunUntilIdle();
        Point menu = ui.Window.Popups.Single().Request.Anchor.Origin;
        Assert.AreEqual(100f, menu.X, 0.5f, "The menu opens at the point as it is drawn.");
        Assert.AreEqual(60f, menu.Y, 0.5f);
    }

    // What Fuju draws for a page is in the language of the subtree the page is in, while it is open too.
    [TestMethod]
    public void TheDialogOfAPageFollowsTheLanguage()
    {
        var locale = new Signal<UiLocale>(new UiLocale("en"));
        using var ui = UITest.Mount(() => Column(Stack().TestId("page")).Provide(UiLocale.Key, locale), new Size(640, 480));
        Task<bool> answer = Linux.ScriptDialog.Show(ui.FindByTestId("page"), null, static () => WebViewStrings.Current.LeavePageQuestion, null, cancellable: true);
        ui.RunUntilIdle();
        ui.FindByText("Cancel");
        locale.Value = new UiLocale("de");
        ui.RunUntilIdle();
        ui.FindByText("Abbrechen");
        try
        {
            WebViewStrings.Current = new WebViewStrings { DialogCancel = "Stay" };
            ui.RunUntilIdle();
            ui.FindByText("Stay");
            ui.FindByText("OK");
        }
        finally
        {
            WebViewStrings.UseLocale();
        }

        ui.RunUntilIdle();
        ui.Click(ui.FindByText("Abbrechen"));
        Assert.IsFalse(answer.Result);
    }

    private static void AssertNear(Rect expected, Rect actual, string what)
    {
        Assert.AreEqual(expected.X, actual.X, 0.5f, what);
        Assert.AreEqual(expected.Y, actual.Y, 0.5f, what);
        Assert.AreEqual(expected.Width, actual.Width, 0.5f, what);
        Assert.AreEqual(expected.Height, actual.Height, 0.5f, what);
    }

    [TestMethod]
    public void CompositedSurfaceForwardsFramesPointerScrollKeyTextAndFocus()
    {
        using var backend = new TestBackend<CompositedFakeInstance>(_ => new CompositedFakeInstance());
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        using var ui = UITest.Mount(() => Column(WebViewUI.WebView(page)).Width(320).Height(200));

        CompositedFakeInstance instance = backend.Instance;
        Assert.IsNotNull(instance.Surface);

        using var bitmap = new Bitmap(2, 2, [
            255, 0, 0, 255, 0, 255, 0, 255,
            0, 0, 255, 255, 255, 255, 255, 255,
        ]);
        instance.NextFrame = bitmap;
        instance.Surface!.InvalidateFrame();
        ui.RunUntilIdle();
        Assert.IsFalse(ui.Scene.PolySprites.IsEmpty, "composited surface draws the bitmap returned by TakeFrame");

        WebViewNode webView = ui.Find<WebViewNode>();
        ui.Click(webView);
        Assert.Contains(true, instance.FocusStates);
        Assert.Contains(PointerEventKind.Down, instance.PointerEvents);
        Assert.Contains(PointerEventKind.Up, instance.PointerEvents);

        ui.Scroll(webView, 0, -24);
        Assert.AreEqual((0f, -24f), instance.ScrollEvents.Single());

        Assert.IsTrue(ui.Press(Key.Tab));
        Assert.IsTrue(instance.KeyEvents.Any(k => k.Key == Key.Tab));

        ui.Commit("hello");
        CollectionAssert.AreEqual(new[] { "hello" }, instance.TextInputs);

        ui.Host.Close();
        ui.RunUntilIdle();
        Assert.IsNull(instance.Surface);
        Assert.IsTrue(instance.IsDisposed);
    }
}
