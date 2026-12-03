namespace Fuju.WebView;

/// <summary>
/// A web page: what a web view shows, navigated and scripted from C#, with what it is doing as state
/// (<see cref="Uri"/>, <see cref="Title"/>, <see cref="IsLoading"/>, <see cref="CanGoBack"/>) for any interface to read.
/// It draws nothing: <see cref="WebViewUI.WebView"/> shows it, and an application's own toolbar reads it and calls it.
/// </summary>
/// <remarks>
/// <para>
/// Create it on the UI thread. One created in a scope (a component's <c>Build</c>, a field of a component built in
/// another's) is disposed with that scope, as an effect is; one created outside every scope lives until
/// <see cref="Dispose"/>.
/// </para>
/// <para>
/// The browser engine starts when a web view showing the page is first mounted, and goes to the page's current address
/// or document. It keeps running, with the page's history and script state, while the web view is unmounted, and is
/// shown again when a web view of the page is mounted in the same window. In another window the engine starts anew at
/// the current address. It stops when the page is disposed or its window closes. A page shows in one web view at a time:
/// the one mounted last.
/// </para>
/// <para>
/// Navigation and scripting before the engine runs are kept until it does: the last address or document is loaded, and
/// <see cref="ExecuteScriptAsync"/> and <see cref="PostWebMessage"/> do nothing. Where the system has no engine
/// (<see cref="IsSupported"/>), every call does nothing.
/// </para>
/// </remarks>
public sealed class WebPage : Observable, IDisposable
{
    private readonly Sink _sink;
    private readonly Inbox<Action> _inbox;
    private readonly int _uiThreadId;
    private readonly CancellationTokenRegistration _scopeRegistration;

    private IWebViewInstance? _instance;
    private WindowHost? _instanceWindow;
    private WebViewNode? _view;
    private int _generation;
    private bool _disposed;

    private Uri? _uri;
    private string? _html;
    private string _title = string.Empty;
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isLoading;
    private double _zoomFactor = 1.0;
    private byte _backend = (byte)WebViewBackendKind.Auto; // A WebViewBackendKind, stored as a byte (FUJU0204).

    /// <summary>Creates a page. Call it on the UI thread.</summary>
    /// <param name="options">The engine's settings; the defaults without.</param>
    public WebPage(WebViewOptions? options = null)
    {
        Options = options ?? new WebViewOptions();
        _sink = new Sink(this);
        _uiThreadId = Environment.CurrentManagedThreadId;
        _inbox = new Inbox<Action>(static action => action());
        if (Scope.Current is { } scope)
            _scopeRegistration = scope.CancellationToken.Register(static p => ((WebPage)p!).Dispose(), this);
    }

    /// <summary>Whether this system has a browser engine a page can run on.</summary>
    public static bool IsSupported => WebViewBackends.Resolve() is not null;

    /// <summary>The engine's settings.</summary>
    public WebViewOptions Options { get; }

    /// <summary>The page's address, or <see langword="null"/> while it shows a document given as text or nothing. Tracked.</summary>
    public Uri? Uri => Get(ref _uri);

    /// <summary>The document last given to <see cref="NavigateToString"/>, while it is shown; otherwise <see langword="null"/>. Tracked.</summary>
    public string? Html => Get(ref _html);

    /// <summary>The document's title. Tracked.</summary>
    public string Title => Get(ref _title);

    /// <summary>Whether there is a page to go back to. Tracked.</summary>
    public bool CanGoBack => Get(ref _canGoBack);

    /// <summary>Whether there is a page to go forward to. Tracked.</summary>
    public bool CanGoForward => Get(ref _canGoForward);

    /// <summary>Whether a navigation is in progress. Tracked.</summary>
    public bool IsLoading => Get(ref _isLoading);

    /// <summary>The engine running the page, or <see cref="WebViewBackendKind.Auto"/> while none is. Tracked.</summary>
    public WebViewBackendKind Backend => (WebViewBackendKind)Get(ref _backend);

    /// <summary>The page's zoom, 1 for 100%. Tracked.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite and positive.</exception>
    public double ZoomFactor
    {
        get => Get(ref _zoomFactor);
        set
        {
            if (!(value > 0) || !double.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), "Zoom factor must be positive and finite.");
            if (Set(ref _zoomFactor, value))
                _instance?.SetZoomFactor(value);
        }
    }

    /// <summary>Before a navigation starts; setting <see cref="WebViewNavigationStartingEventArgs.Cancel"/> stops it.</summary>
    public event Action<WebViewNavigationStartingEventArgs>? NavigationStarting;

    /// <summary>When a navigation has finished or failed.</summary>
    public event Action<WebViewNavigationCompletedEventArgs>? NavigationCompleted;

    /// <summary>When the page's script posts a message (<c>window.chrome.webview.postMessage</c>).</summary>
    public event Action<WebViewMessageReceivedEventArgs>? MessageReceived;

    /// <summary>When the page asks to open a new window.</summary>
    public event Action<WebViewNewWindowRequestedEventArgs>? NewWindowRequested;

    /// <summary>Goes to an address.</summary>
    /// <param name="uri">The address.</param>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    public void Navigate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        SetLocation(uri, null);
        if (_instance is { } instance)
        {
            Set(ref _isLoading, true);
            instance.Navigate(uri);
        }
    }

    /// <summary>
    /// Goes to an address typed as a person types one: a full URL, a host name (<c>example.com</c>, <c>localhost:5000</c>,
    /// given <c>https://</c>, or <c>http://</c> for the local machine) or a file path.
    /// </summary>
    /// <param name="url">The address.</param>
    /// <exception cref="ArgumentNullException"><paramref name="url"/> is <see langword="null"/>.</exception>
    /// <exception cref="UriFormatException"><paramref name="url"/> is not an address.</exception>
    public void Navigate(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!TryParseAddress(url, out Uri? uri))
            throw new UriFormatException($"'{url}' is not a web address.");
        Navigate(uri);
    }

    /// <summary>Shows a document given as HTML text.</summary>
    /// <param name="html">The document.</param>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is <see langword="null"/>.</exception>
    public void NavigateToString(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        SetLocation(null, html);
        if (_instance is { } instance)
        {
            Set(ref _isLoading, true);
            instance.NavigateToString(html);
        }
    }

    /// <summary>Goes back a page. In a browser, where a page keeps no history, does nothing.</summary>
    public void GoBack() => _instance?.GoBack();

    /// <summary>Goes forward a page. In a browser, where a page keeps no history, does nothing.</summary>
    public void GoForward() => _instance?.GoForward();

    /// <summary>Loads the page again.</summary>
    public void Reload()
    {
        if (_instance is not { } instance)
            return;
        Set(ref _isLoading, true);
        instance.Reload();
    }

    /// <summary>Stops loading.</summary>
    public void Stop()
    {
        if (_instance is not { } instance)
            return;
        instance.Stop();
        Set(ref _isLoading, false);
    }

    /// <summary>Runs script in the page and returns its result as JSON.</summary>
    /// <param name="script">The script.</param>
    /// <param name="cancellationToken">Cancels the wait for the result.</param>
    /// <returns>The result as JSON, or <see langword="null"/> while the engine is not running.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="script"/> is <see langword="null"/>.</exception>
    public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        return _instance is { } instance ? instance.ExecuteScriptAsync(script, cancellationToken) : Task.FromResult<string?>(null);
    }

    /// <summary>Sends the page's script a message (a <c>message</c> event on <c>window.chrome.webview</c>).</summary>
    /// <param name="message">The message: text, or JSON the page receives parsed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
    public void PostWebMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _instance?.PostWebMessage(message);
    }

    /// <summary>Stops the engine. The page is unusable afterwards.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _scopeRegistration.Dispose();
        _view = null;
        Release();
        _inbox.Dispose();
    }

    // ---- The engine and the view showing it ----

    /// <summary>The engine while it runs.</summary>
    internal IWebViewInstance? Instance => _instance;

    /// <summary>
    /// A web view showing the page was mounted: the engine is started, or shown again in the same window, or started anew
    /// in another. Returns the running engine, or <see langword="null"/> where there is none.
    /// </summary>
    internal IWebViewInstance? Show(WebViewNode view, WindowHost window)
    {
        if (_disposed)
            return null;
        if (_view is { } previous && previous != view)
            previous.Disconnect();
        _view = view;

        if (_instance is not null && !ReferenceEquals(window, _instanceWindow))
            Release();
        if (_instance is null)
            Start(window);
        return _instance;
    }

    /// <summary>The web view showing the page was unmounted: the engine is hidden and keeps running.</summary>
    internal void Hide(WebViewNode view)
    {
        if (_view != view)
            return;
        _view = null;
        _instance?.SetVisible(false);
    }

    private void Start(WindowHost window)
    {
        IWebViewBackend? backend = WebViewBackends.Resolve(Options.PreferredBackend);
        if (backend is null || (WebViewBackends.IsBuiltIn(backend) && window.AppWindow.NativeHandle == 0))
            return;

        IWebViewInstance instance;
        try
        {
            instance = backend.Create(window.AppWindow, Options, _sink);
        }
        catch (Exception) when (WebViewBackends.IsBuiltIn(backend))
        {
            return; // The system's engine would not start: the page shows nothing, as where there is none.
        }

        _instance = instance;
        _instanceWindow = window;
        _generation++;
        WindowClosing.Watch(window, this);
        Set(ref _backend, (byte)instance.BackendKind);
        if (!_zoomFactor.Equals(1.0))
            instance.SetZoomFactor(_zoomFactor);

        if (_uri is { } uri)
        {
            Set(ref _isLoading, true);
            instance.Navigate(uri);
        }
        else if (_html is { } html)
        {
            Set(ref _isLoading, true);
            instance.NavigateToString(html);
        }
    }

    /// <summary>Stops the engine; the page keeps its address and shows it again when a web view is next mounted.</summary>
    internal void Release()
    {
        IWebViewInstance? instance = _instance;
        if (instance is null)
            return;
        if (_instanceWindow is { } window)
            WindowClosing.Forget(window, this);
        _instance = null;
        _instanceWindow = null;
        _generation++;
        _view?.Disconnect();
        try
        {
            instance.SetVisible(false);
        }
        finally
        {
            instance.Dispose();
        }

        Set(ref _isLoading, false);
        Set(ref _canGoBack, false);
        Set(ref _canGoForward, false);
        Set(ref _backend, (byte)WebViewBackendKind.Auto);
    }

    private void SetLocation(Uri? uri, string? html)
    {
        Set(ref _uri, uri);
        Set(ref _html, html);
    }

    /// <summary>Runs an engine's report on the UI thread, unless the engine has stopped since.</summary>
    private void Dispatch(Action action)
    {
        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            action();
            return;
        }

        int generation = _generation;
        _inbox.Send(() =>
        {
            if (_generation == generation)
                action();
        });
    }

    private void OnNavigationStarting(WebViewNavigationStartingEventArgs e)
    {
        NavigationStarting?.Invoke(e);
        if (e.Cancel)
            return;
        Set(ref _isLoading, true);
        if (e.Uri is not null && (_html is null || !IsAboutBlank(e.Uri)))
            SetLocation(e.Uri, null);
    }

    private void OnNavigationCompleted(WebViewNavigationCompletedEventArgs e)
    {
        Set(ref _isLoading, false);
        if (e.Uri is not null && (_html is null || !IsAboutBlank(e.Uri)))
            SetLocation(e.Uri, null);
        NavigationCompleted?.Invoke(e);
    }

    private void OnTitleChanged(string title) => Set(ref _title, title);

    private void OnHistoryChanged(bool canGoBack, bool canGoForward)
    {
        Set(ref _canGoBack, canGoBack);
        Set(ref _canGoForward, canGoForward);
    }

    private static bool IsAboutBlank(Uri uri) =>
        uri.IsAbsoluteUri && string.Equals(uri.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseAddress(string raw, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        string text = raw.Trim();
        uri = null;
        if (text.Length == 0)
            return false;

        if (text.Contains("://", StringComparison.Ordinal)
            || text.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(text, UriKind.Absolute, out uri);
        }

        if ((text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/'))
            || text.StartsWith(@"\\", StringComparison.Ordinal)
            || text[0] == '/')
        {
            return Uri.TryCreate(text, UriKind.Absolute, out uri);
        }

        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
                return false;
        }

        string scheme = IsLoopback(text) ? "http://" : "https://";
        if (Uri.TryCreate(scheme + text, UriKind.Absolute, out Uri? parsed) && parsed.Host.Length > 0)
        {
            uri = parsed;
            return true;
        }

        return false;
    }

    private static bool IsLoopback(string text) =>
        StartsWithHost(text, "localhost") || StartsWithHost(text, "127.0.0.1") || StartsWithHost(text, "[::1]");

    private static bool StartsWithHost(string text, string host) =>
        text.StartsWith(host, StringComparison.OrdinalIgnoreCase)
        && (text.Length == host.Length || text[host.Length] is ':' or '/' or '?' or '#');

    /// <summary>Receives the engine's reports, from whichever thread makes them, and hands them to the UI thread.</summary>
    private sealed class Sink(WebPage page) : IWebViewCallbacks
    {
        public void OnNavigationStarting(WebViewNavigationStartingEventArgs e)
        {
            ArgumentNullException.ThrowIfNull(e);
            page.Dispatch(() => page.OnNavigationStarting(e));
        }

        public void OnNavigationCompleted(WebViewNavigationCompletedEventArgs e)
        {
            ArgumentNullException.ThrowIfNull(e);
            page.Dispatch(() => page.OnNavigationCompleted(e));
        }

        public void OnTitleChanged(string title)
        {
            ArgumentNullException.ThrowIfNull(title);
            page.Dispatch(() => page.OnTitleChanged(title));
        }

        public void OnHistoryChanged(bool canGoBack, bool canGoForward) =>
            page.Dispatch(() => page.OnHistoryChanged(canGoBack, canGoForward));

        public void OnMessageReceived(WebViewMessageReceivedEventArgs e)
        {
            ArgumentNullException.ThrowIfNull(e);
            page.Dispatch(() => page.MessageReceived?.Invoke(e));
        }

        public void OnNewWindowRequested(WebViewNewWindowRequestedEventArgs e)
        {
            ArgumentNullException.ThrowIfNull(e);
            page.Dispatch(() => page.NewWindowRequested?.Invoke(e));
        }
    }

    /// <summary>Stops the engines of the pages running in a window when it closes, before their native parent goes.</summary>
    private sealed class WindowClosing : WindowExtension
    {
        private static readonly WindowExtensionSlot<WindowClosing> s_slot = new();
        private readonly List<WebPage> _pages = [];

        public static void Watch(WindowHost window, WebPage page)
        {
            WindowClosing closing = window.GetOrCreateExtension(s_slot, static () => new WindowClosing());
            if (!closing._pages.Contains(page))
                closing._pages.Add(page);
        }

        public static void Forget(WindowHost window, WebPage page) => window.GetExtension(s_slot)?._pages.Remove(page);

        public override void OnClosing()
        {
            WebPage[] pages = _pages.ToArray();
            _pages.Clear();
            foreach (WebPage page in pages)
                page.Release();
        }
    }
}
