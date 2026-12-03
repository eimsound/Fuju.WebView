using Fuju.Platform;

namespace Fuju.WebView.Tests;

[TestClass]
public sealed class WebViewBackendsTests
{
    private sealed class StubBackend(WebViewBackendKind kind, string name, bool available) : IWebViewBackend
    {
        public WebViewBackendKind Kind { get; } = kind;
        public string Name { get; } = name;
        public bool IsAvailable { get; } = available;
        public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks) =>
            throw new NotSupportedException();
    }

    [TestMethod]
    public void RegisterUnregisterAndResolveHonorAvailabilityAndPreference()
    {
        var unavailable = new StubBackend(WebViewBackendKind.Custom, "Unavailable Custom", available: false);
        var custom = new StubBackend(WebViewBackendKind.Custom, "Available Custom", available: true);
        WebViewBackends.Register(unavailable);
        WebViewBackends.Register(unavailable); // Duplicate registration is ignored.
        WebViewBackends.Register(custom);
        try
        {
            IWebViewBackend[] registered = WebViewBackends.GetRegistered();
            Assert.AreEqual(1, registered.Count(b => ReferenceEquals(b, unavailable)));
            Assert.AreSame(custom, WebViewBackends.Resolve(WebViewBackendKind.Custom), "preferred available backend is chosen even after an unavailable one");

            Assert.IsTrue(WebViewBackends.Unregister(custom));
            Assert.IsFalse(WebViewBackends.Unregister(custom));
            Assert.IsNull(WebViewBackends.Resolve(WebViewBackendKind.Custom), "unavailable preferred backend returns null");
        }
        finally
        {
            WebViewBackends.Unregister(unavailable);
            WebViewBackends.Unregister(custom);
        }
    }
}
