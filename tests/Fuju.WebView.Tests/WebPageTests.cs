using Fuju.Testing;

namespace Fuju.WebView.Tests;

[TestClass]
public sealed class WebPageTests
{
    private sealed class FakeInstance(IWebViewCallbacks callbacks) : IWebViewInstance
    {
        public IWebViewCallbacks Callbacks { get; } = callbacks;
        public WebViewBackendKind BackendKind => WebViewBackendKind.Custom;
        public List<string> NavigatedHtml { get; } = [];
        public List<string> PostedMessages { get; } = [];
        public List<double> ZoomHistory { get; } = [];
        public int GoBackCount { get; private set; }
        public int GoForwardCount { get; private set; }
        public int ReloadCount { get; private set; }
        public int StopCount { get; private set; }
        public bool IsDisposed { get; private set; }

        public void Navigate(Uri uri) { }
        public void NavigateToString(string html) => NavigatedHtml.Add(html);
        public void GoBack() => GoBackCount++;
        public void GoForward() => GoForwardCount++;
        public void Reload() => ReloadCount++;
        public void Stop() => StopCount++;
        public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default) =>
            Task.FromResult(script == "1+1" ? "2" : null);
        public void PostWebMessage(string message) => PostedMessages.Add(message);
        public void SetBounds(Rect logicalBounds, float scale) { }
        public void SetVisible(bool visible) { }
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
        using var backend = new TestBackend<FakeInstance>(callbacks => new FakeInstance(callbacks));
        using var page = new WebPage(new WebViewOptions { PreferredBackend = WebViewBackendKind.Custom });
        page.NavigateToString("<p>hi</p>");
        page.ZoomFactor = 1.25;

        int uiThread = Environment.CurrentManagedThreadId;
        int completions = 0;
        var messages = new List<(int Thread, string Message)>();
        var newWindows = new List<WebViewNewWindowRequestedEventArgs>();
        page.NavigationStarting += e =>
        {
            if (e.Uri == new Uri("https://blocked.test/"))
                e.Cancel = true;
        };
        page.NavigationCompleted += _ => completions++;
        page.MessageReceived += e => messages.Add((Environment.CurrentManagedThreadId, e.Message));
        page.NewWindowRequested += newWindows.Add;

        using var ui = UITest.Mount(() => WebViewUI.WebView(page));
        FakeInstance instance = backend.Instance;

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
        var blocked = new WebViewNavigationStartingEventArgs(new Uri("https://blocked.test/"), false);
        instance.Callbacks.OnNavigationStarting(blocked);
        Assert.IsTrue(blocked.Cancel);
        Assert.IsFalse(page.IsLoading);
        instance.Callbacks.OnHistoryChanged(canGoBack: false, canGoForward: true);
        Assert.IsTrue(page.CanGoForward);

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
        Assert.AreEqual((uiThread, "payload"), messages.Single());
        Assert.AreEqual(new Uri("https://popup.test/"), newWindows.Single().Uri);
        Assert.AreEqual(2, completions);

        page.GoBack();
        page.GoForward();
        page.Reload();
        Assert.IsTrue(page.IsLoading);
        page.Stop();
        Assert.IsFalse(page.IsLoading);
        page.PostWebMessage("hello");
        Assert.AreEqual("2", ui.Await(page.ExecuteScriptAsync("1+1")));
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
}
