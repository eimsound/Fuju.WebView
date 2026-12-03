using Fuju.Testing;

namespace Fuju.WebView.Tests;

[TestClass]
public sealed class WebPageTests
{
    private sealed class FakeBackend : IWebViewBackend
    {
        public List<FakeInstance> Instances { get; } = [];
        public WebViewBackendKind Kind => WebViewBackendKind.Custom;
        public string Name => "Fake";
        public bool IsAvailable => true;

        public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
        {
            var instance = new FakeInstance(callbacks);
            Instances.Add(instance);
            return instance;
        }
    }

    private sealed class FakeInstance(IWebViewCallbacks callbacks) : IWebViewInstance
    {
        public IWebViewCallbacks Callbacks { get; } = callbacks;
        public WebViewBackendKind BackendKind => WebViewBackendKind.Custom;
        public List<Uri> NavigatedUris { get; } = [];
        public List<string> NavigatedHtml { get; } = [];
        public List<string> PostedMessages { get; } = [];
        public List<double> ZoomHistory { get; } = [];
        public int GoBackCount { get; private set; }
        public int GoForwardCount { get; private set; }
        public int ReloadCount { get; private set; }
        public int StopCount { get; private set; }
        public bool IsVisible { get; private set; }
        public bool IsDisposed { get; private set; }
        public string? NextScriptResult { get; set; } = "\"ok\"";

        public void Navigate(Uri uri) => NavigatedUris.Add(uri);
        public void NavigateToString(string html) => NavigatedHtml.Add(html);
        public void GoBack() => GoBackCount++;
        public void GoForward() => GoForwardCount++;
        public void Reload() => ReloadCount++;
        public void Stop() => StopCount++;
        public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default) => Task.FromResult(NextScriptResult);
        public void PostWebMessage(string message) => PostedMessages.Add(message);
        public void SetBounds(Rect logicalBounds, float scale) { }
        public void SetVisible(bool visible) => IsVisible = visible;
        public void SetZoomFactor(double zoomFactor) => ZoomHistory.Add(zoomFactor);
        public void Dispose() => IsDisposed = true;
    }

    [TestMethod]
    public void NavigateParsesUrlsHostnamesLoopbackFilePathsAndRejectsInvalidInput()
    {
        using var page = new WebPage();

        page.Navigate("example.com/docs?q=1");
        Assert.AreEqual(new Uri("https://example.com/docs?q=1"), page.Uri);
        Assert.IsNull(page.Html);

        page.Navigate("localhost:5000/app");
        Assert.AreEqual(new Uri("http://localhost:5000/app"), page.Uri);

        page.Navigate("127.0.0.1:8080");
        Assert.AreEqual(new Uri("http://127.0.0.1:8080/"), page.Uri);

        page.Navigate("[::1]:9000");
        Assert.AreEqual(new Uri("http://[::1]:9000/"), page.Uri);

        page.Navigate("about:blank");
        Assert.AreEqual(new Uri("about:blank"), page.Uri);

        page.Navigate("data:text/plain,hello");
        Assert.AreEqual("data", page.Uri!.Scheme);

        string localPath = OperatingSystem.IsWindows() ? @"C:\tmp\page.html" : "/tmp/page.html";
        page.Navigate(localPath);
        Assert.AreEqual(new Uri(OperatingSystem.IsWindows() ? "file:///C:/tmp/page.html" : "file:///tmp/page.html"), page.Uri);

        Assert.ThrowsExactly<UriFormatException>(() => page.Navigate(""));
        Assert.ThrowsExactly<UriFormatException>(() => page.Navigate("   "));
        Assert.ThrowsExactly<UriFormatException>(() => page.Navigate("two words"));
        Assert.ThrowsExactly<ArgumentNullException>(() => page.Navigate((string)null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => page.Navigate((Uri)null!));
    }

    [TestMethod]
    public void NavigationLifecyclePreservesHtmlAcrossAboutBlankAndDispatchesCrossThreadCallbacks()
    {
        var backend = new FakeBackend();
        WebViewBackends.Register(backend);
        try
        {
            using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
            page.NavigateToString("<p>hi</p>");
            page.ZoomFactor = 1.25;

            var starting = new List<WebViewNavigationStartingEventArgs>();
            var completed = new List<WebViewNavigationCompletedEventArgs>();
            var messages = new List<WebViewMessageReceivedEventArgs>();
            var newWindows = new List<WebViewNewWindowRequestedEventArgs>();
            page.NavigationStarting += e =>
            {
                starting.Add(e);
                if (e.Uri == new Uri("https://blocked.test/"))
                    e.Cancel = true;
            };
            page.NavigationCompleted += completed.Add;
            page.MessageReceived += messages.Add;
            page.NewWindowRequested += newWindows.Add;

            using var ui = UITest.Mount(() => WebViewUI.WebView(page));
            FakeInstance instance = backend.Instances.Single();

            Assert.AreEqual(WebViewBackendKind.Custom, page.Backend);
            Assert.IsTrue(page.IsLoading);
            CollectionAssert.AreEqual(new[] { "<p>hi</p>" }, instance.NavigatedHtml);
            CollectionAssert.AreEqual(new[] { 1.25 }, instance.ZoomHistory);

            // An about:blank callback from NavigateToString preserves Html and keeps Uri null.
            instance.Callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(new Uri("about:blank"), true, 200, null));
            Assert.IsFalse(page.IsLoading);
            Assert.AreEqual("<p>hi</p>", page.Html);
            Assert.IsNull(page.Uri);

            // Canceled navigation keeps IsLoading false.
            instance.Callbacks.OnNavigationStarting(new WebViewNavigationStartingEventArgs(new Uri("https://blocked.test/"), false));
            Assert.IsFalse(page.IsLoading);
            Assert.HasCount(1, starting);

            // Cross-thread callbacks dispatch onto the UI thread cleanly.
            var bg = Task.Run(() =>
            {
                instance.Callbacks.OnNavigationStarting(new WebViewNavigationStartingEventArgs(new Uri("https://allowed.test/"), false));
                instance.Callbacks.OnTitleChanged("Allowed Title");
                instance.Callbacks.OnHistoryChanged(canGoBack: true, canGoForward: false);
                instance.Callbacks.OnMessageReceived(new WebViewMessageReceivedEventArgs("payload", new Uri("https://allowed.test/")));
                instance.Callbacks.OnNewWindowRequested(new WebViewNewWindowRequestedEventArgs(new Uri("https://popup.test/")));
                instance.Callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(new Uri("https://allowed.test/"), true, 200, null));
            });
            ui.Await(bg);

            Assert.AreEqual("Allowed Title", page.Title);
            Assert.IsTrue(page.CanGoBack);
            Assert.IsFalse(page.CanGoForward);
            Assert.AreEqual(new Uri("https://allowed.test/"), page.Uri);
            Assert.IsNull(page.Html);
            Assert.IsFalse(page.IsLoading);
            Assert.HasCount(1, messages);
            Assert.AreEqual("payload", messages[0].Message);
            Assert.HasCount(1, newWindows);
            Assert.HasCount(2, completed);

            page.GoBack();
            page.GoForward();
            page.Reload();
            Assert.IsTrue(page.IsLoading);
            page.Stop();
            Assert.IsFalse(page.IsLoading);
            page.PostWebMessage("hello");
            string? scriptResult = ui.Await(page.ExecuteScriptAsync("1+1"));
            Assert.AreEqual("\"ok\"", scriptResult);
            Assert.AreEqual(1, instance.GoBackCount);
            Assert.AreEqual(1, instance.GoForwardCount);
            Assert.AreEqual(1, instance.ReloadCount);
            Assert.AreEqual(1, instance.StopCount);
            CollectionAssert.AreEqual(new[] { "hello" }, instance.PostedMessages);

            // Queued cross-thread callback before Release() is dropped once Release() increments _generation.
            var worker = new Thread(() => instance.Callbacks.OnTitleChanged("Stale Queued Title"));
            worker.Start();
            worker.Join();
            ui.Host.Close();
            ui.RunUntilIdle();
            Assert.IsTrue(instance.IsDisposed);
            Assert.AreEqual(WebViewBackendKind.Auto, page.Backend);
            Assert.AreEqual("Allowed Title", page.Title);
        }
        finally
        {
            WebViewBackends.Unregister(backend);
        }
    }

    [TestMethod]
    public void ValidationAndPreStartNoOpsHoldWithoutAnInstance()
    {
        using var page = new WebPage();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => page.ZoomFactor = 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => page.ZoomFactor = -1);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => page.ZoomFactor = double.NaN);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => page.ZoomFactor = double.PositiveInfinity);
        Assert.ThrowsExactly<ArgumentNullException>(() => page.NavigateToString(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => page.PostWebMessage(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => page.ExecuteScriptAsync(null!));

        page.GoBack();
        page.GoForward();
        page.Reload();
        page.Stop();
        page.PostWebMessage("ignored");
        Assert.IsNull(page.ExecuteScriptAsync("1").GetAwaiter().GetResult());
    }
}
