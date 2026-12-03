using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using Fuju.Testing;
using static Fuju.UI;

namespace Fuju.WebView.Tests;

[TestClass]
public sealed class CompositedWebViewTests
{
    private sealed class ClippedFakeBackend : IWebViewBackend
    {
        public List<ClippedFakeInstance> Instances { get; } = [];
        public WebViewBackendKind Kind => WebViewBackendKind.Custom;
        public string Name => "ClippedFake";
        public bool IsAvailable => true;

        public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
        {
            var instance = new ClippedFakeInstance();
            Instances.Add(instance);
            return instance;
        }
    }

    private sealed class ClippedFakeInstance : IClippedWebViewInstance
    {
        public List<(Rect Bounds, Rect Clip, float Scale)> ClippedBoundsCalls { get; } = [];
        public bool IsVisible { get; private set; }
        public bool IsDisposed { get; private set; }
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
        public void Dispose() => IsDisposed = true;
    }

    private sealed class CompositedFakeBackend : IWebViewBackend
    {
        public List<CompositedFakeInstance> Instances { get; } = [];
        public WebViewBackendKind Kind => WebViewBackendKind.Custom;
        public string Name => "CompositedFake";
        public bool IsAvailable => true;

        public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
        {
            var instance = new CompositedFakeInstance();
            Instances.Add(instance);
            return instance;
        }
    }

    private sealed class CompositedFakeInstance : ICompositedWebViewInstance
    {
        public ICompositedWebViewSurface? Surface { get; private set; }
        public Bitmap? NextFrame { get; set; }
        public int TakeFrameCalls { get; private set; }
        public List<(PointerEventKind Kind, PointerButton Button, Point Position)> PointerEvents { get; } = [];
        public List<(float Dx, float Dy)> ScrollEvents { get; } = [];
        public List<KeyEvent> KeyEvents { get; } = [];
        public List<string> TextInputs { get; } = [];
        public List<bool> FocusStates { get; } = [];
        public Rect CaretBounds { get; set; } = new(10, 20, 2, 16);
        public bool WantsTextInput => true;
        public WebViewBackendKind BackendKind => WebViewBackendKind.Custom;
        public bool IsVisible { get; private set; }
        public bool IsDisposed { get; private set; }

        public void AttachSurface(ICompositedWebViewSurface? surface) => Surface = surface;
        public Bitmap? TakeFrame()
        {
            TakeFrameCalls++;
            return NextFrame;
        }
        public void OnPointer(PointerEventKind kind, PointerButton button, Point position, int clickCount, KeyModifiers modifiers) =>
            PointerEvents.Add((kind, button, position));
        public void OnScroll(float deltaX, float deltaY, bool precise, Point position, KeyModifiers modifiers) =>
            ScrollEvents.Add((deltaX, deltaY));
        public bool OnKey(in KeyEvent keyEvent)
        {
            KeyEvents.Add(keyEvent);
            return keyEvent.Key == Key.Tab;
        }
        public void OnTextInput(ReadOnlySpan<char> text) => TextInputs.Add(text.ToString());
        public void OnComposition(ReadOnlySpan<char> text, int caret) { }
        public void OnFocusChanged(bool focused) => FocusStates.Add(focused);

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
        public void Dispose() => IsDisposed = true;
    }

    [TestMethod]
    public void WebViewNodeMeasuresDefaultAndClippedBoundsAndTransfersAcrossViews()
    {
        var backend = new ClippedFakeBackend();
        WebViewBackends.Register(backend);
        try
        {
            var firstWidth = new Signal<float>(200);
            var showSecond = new Signal<bool>(false);
            using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });

            using var ui = UITest.Mount(() =>
                Column(
                    Column(WebViewUI.WebView(page).Width(() => firstWidth.Value).Height(300)).Height(100).Clip(),
                    Show(() => showSecond.Value, () => Column(WebViewUI.WebView(page)).Width(640).Height(400))));

            ClippedFakeInstance instance = backend.Instances.Single();
            Assert.IsTrue(instance.IsVisible);
            Assert.IsNotEmpty(instance.ClippedBoundsCalls);
            (Rect bounds, Rect clip, _) = instance.ClippedBoundsCalls[^1];
            Assert.AreEqual(200f, bounds.Width, 0.5f);
            Assert.AreEqual(300f, bounds.Height, 0.5f);
            Assert.AreEqual(200f, clip.Width, 0.5f);
            Assert.AreEqual(100f, clip.Height, 0.5f);

            int countBefore = instance.ClippedBoundsCalls.Count;
            ui.RunUntilIdle();
            Assert.AreEqual(countBefore, instance.ClippedBoundsCalls.Count, "unchanged geometry does not re-send bounds");

            // Showing the same page in a second WebViewNode reuses the engine and disconnects the first view.
            WebViewNode firstNode = ui.Find<WebViewNode>();
            showSecond.Value = true;
            ui.RunUntilIdle();
            WebViewNode[] nodes = ui.FindAll<WebViewNode>().ToArray();
            Assert.HasCount(2, nodes);
            Assert.AreSame(firstNode, nodes[0]);
            Assert.HasCount(1, backend.Instances);
            Assert.AreEqual(640f, instance.ClippedBoundsCalls[^1].Bounds.Width, 0.5f, "second WebViewNode took over the bounds updates");

            int callsAfterSwitch = instance.ClippedBoundsCalls.Count;
            firstWidth.Value = 240;
            ui.RunUntilIdle();
            Assert.AreEqual(callsAfterSwitch, instance.ClippedBoundsCalls.Count, "disconnected first view ignores subsequent layout updates");

            // Hiding the active view calls SetVisible(false).
            showSecond.Value = false;
            ui.RunUntilIdle();
            Assert.IsFalse(instance.IsVisible);
        }
        finally
        {
            WebViewBackends.Unregister(backend);
        }
    }

    [TestMethod]
    public void CompositedSurfaceForwardsFramesPointerScrollKeyTextAndFocus()
    {
        var backend = new CompositedFakeBackend();
        WebViewBackends.Register(backend);
        try
        {
            using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
            using var ui = UITest.Mount(() => Column(WebViewUI.WebView(page)).Width(320).Height(200));

            CompositedFakeInstance instance = backend.Instances.Single();
            Assert.IsNotNull(instance.Surface);

            using var bitmap = new Bitmap(2, 2, [
                255, 0, 0, 255, 0, 255, 0, 255,
                0, 0, 255, 255, 255, 255, 255, 255,
            ]);
            instance.NextFrame = bitmap;
            instance.Surface!.InvalidateFrame();
            ui.RunUntilIdle();
            Assert.IsGreaterThan(0, instance.TakeFrameCalls);
            Assert.IsNotEmpty(ui.Scene.PolySprites.ToArray(), "composited surface draws the bitmap returned by TakeFrame");

            WebViewNode webView = ui.Find<WebViewNode>();
            ui.Click(webView);
            Assert.Contains(true, instance.FocusStates);
            Assert.IsTrue(instance.PointerEvents.Any(e => e.Kind == PointerEventKind.Down));
            Assert.IsTrue(instance.PointerEvents.Any(e => e.Kind == PointerEventKind.Up));

            ui.Scroll(webView, 0, -24);
            Assert.HasCount(1, instance.ScrollEvents);

            Assert.IsTrue(ui.Press(Key.Tab));
            Assert.IsTrue(instance.KeyEvents.Any(k => k.Key == Key.Tab));

            ui.Commit("hello");
            CollectionAssert.AreEqual(new[] { "hello" }, instance.TextInputs);

            ui.Host.Close();
            ui.RunUntilIdle();
            Assert.IsNull(instance.Surface);
            Assert.IsTrue(instance.IsDisposed);
        }
        finally
        {
            WebViewBackends.Unregister(backend);
        }
    }
}
