namespace Fuju.WebView.Tests;

/// <summary>A registered backend for a page that must reuse a single engine across its views.</summary>
internal sealed class TestBackend<T> : IWebViewBackend, IDisposable where T : IWebViewInstance
{
    private readonly Func<IWebViewCallbacks, T> _create;
    private readonly List<T> _instances = [];

    public TestBackend(Func<IWebViewCallbacks, T> create)
    {
        _create = create;
        WebViewBackends.Register(this);
    }

    public T Instance => _instances.Single();
    public WebViewBackendKind Kind => WebViewBackendKind.Custom;
    public string Name => "Test";
    public bool IsAvailable => true;

    public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        T instance = _create(callbacks);
        _instances.Add(instance);
        return instance;
    }

    public void Dispose() => WebViewBackends.Unregister(this);
}
