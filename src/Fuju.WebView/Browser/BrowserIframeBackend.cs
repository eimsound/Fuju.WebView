using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fuju.WebView.Interop;

namespace Fuju.WebView.Browser;

/// <summary>
/// Built-in browser backend hosting an HTML <c>&lt;iframe&gt;</c> element positioned over a Fuju window's canvas.
/// Same-origin and <see cref="WebPage.NavigateToString"/> documents support the <c>window.chrome.webview</c> script
/// bridge and <see cref="IWebViewInstance.ExecuteScriptAsync"/>; cross-origin frames obey the browser's same-origin
/// policy and are display-only with respect to script execution.
/// </summary>
internal sealed unsafe class BrowserIframeBackend : IWebViewBackend
{
    private const int InitialScratchChars = 4096;

    internal static BrowserIframeBackend Instance { get; } = new();

    private static readonly Lock s_gate = new();
    private static readonly Dictionary<int, BrowserIframeInstance> s_views = new();
    private static readonly Dictionary<int, PendingScript> s_pendingScripts = new();

    private static bool s_initialized;
    private static int s_nextId = 1;
    private static int s_nextRequestId = 1;
    private static char* s_scratch;
    private static int s_scratchChars;

    private BrowserIframeBackend()
    {
    }

    public WebViewBackendKind Kind => WebViewBackendKind.BrowserIframe;

    public string Name => "Browser iframe";

    public bool IsAvailable => OperatingSystem.IsBrowser();

    public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        if (!OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("Browser iframe hosting is only supported in the browser.");

        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(callbacks);

        nint windowHandle = window.NativeHandle;
        if (windowHandle == 0)
            throw new InvalidOperationException("Host window has no native handle.");

        EnsureInitialized();
        int id;
        lock (s_gate)
            id = s_nextId++;

        var instance = new BrowserIframeInstance(id, callbacks);
        lock (s_gate)
            s_views[id] = instance;

        try
        {
            BrowserWebView.fuju_webview_create(
                id,
                checked((int)windowHandle),
                options.EnableJavaScript ? 1 : 0,
                options.EnableContextMenus ? 1 : 0);
        }
        catch
        {
            lock (s_gate)
                s_views.Remove(id);
            throw;
        }

        return instance;
    }

    internal static int RegisterScript(PendingScript pending)
    {
        lock (s_gate)
        {
            int requestId = s_nextRequestId++;
            s_pendingScripts[requestId] = pending;
            return requestId;
        }
    }

    internal static void RemoveScript(int requestId)
    {
        lock (s_gate)
            s_pendingScripts.Remove(requestId);
    }

    internal static void RemoveView(int id)
    {
        lock (s_gate)
            s_views.Remove(id);
    }

    private static void EnsureInitialized()
    {
        if (s_initialized)
            return;

        lock (s_gate)
        {
            if (s_initialized)
                return;

            s_scratch = (char*)NativeMemory.Alloc(InitialScratchChars, sizeof(char));
            s_scratchChars = InitialScratchChars;

            void** callbacks = stackalloc void*[BrowserWebView.Callbacks.Count];
            callbacks[BrowserWebView.Callbacks.Scratch] = (delegate* unmanaged<int, nint>)&OnGrowScratch;
            callbacks[BrowserWebView.Callbacks.NavigationStarting] = (delegate* unmanaged<int, int, int, int>)&OnNavigationStarting;
            callbacks[BrowserWebView.Callbacks.NavigationCompleted] = (delegate* unmanaged<int, int, int, int, int, void>)&OnNavigationCompleted;
            callbacks[BrowserWebView.Callbacks.TitleChanged] = (delegate* unmanaged<int, int, void>)&OnTitleChanged;
            callbacks[BrowserWebView.Callbacks.MessageReceived] = (delegate* unmanaged<int, int, int, void>)&OnMessageReceived;
            callbacks[BrowserWebView.Callbacks.ScriptResult] = (delegate* unmanaged<int, int, int, void>)&OnScriptResult;

            BrowserWebView.fuju_webview_init(callbacks, BrowserWebView.Callbacks.Count, s_scratch, s_scratchChars);
            s_initialized = true;
        }
    }

    private static BrowserIframeInstance? GetView(int id)
    {
        lock (s_gate)
            return s_views.TryGetValue(id, out BrowserIframeInstance? view) ? view : null;
    }

    private static string ReadScratchString(int start, int length)
    {
        if (s_scratch == null || start < 0 || length <= 0 || start + length > s_scratchChars)
            return string.Empty;
        return new string(s_scratch + start, 0, length);
    }

    [UnmanagedCallersOnly]
    private static nint OnGrowScratch(int minChars)
    {
        if (minChars <= 0)
            return 0;

        int capacity = Math.Max(minChars, Math.Max(InitialScratchChars, s_scratchChars * 2));
        char* buffer = (char*)NativeMemory.Realloc(s_scratch, (nuint)capacity * sizeof(char));
        if (buffer == null)
            return 0;

        s_scratch = buffer;
        s_scratchChars = capacity;
        return (nint)buffer;
    }

    [UnmanagedCallersOnly]
    private static int OnNavigationStarting(int id, int uriLength, int isRedirected)
    {
        try
        {
            if (GetView(id) is not { } view)
                return 0;

            Uri? uri = null;
            if (uriLength > 0)
                Uri.TryCreate(ReadScratchString(0, uriLength), UriKind.Absolute, out uri);

            var args = new WebViewNavigationStartingEventArgs(uri, isRedirected != 0);
            view.Callbacks.OnNavigationStarting(args);
            return args.Cancel ? 1 : 0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnNavigationCompleted(int id, int uriLength, int isSuccess, int httpStatusCode, int errorLength)
    {
        try
        {
            if (GetView(id) is not { } view)
                return;

            Uri? uri = null;
            if (uriLength > 0)
                Uri.TryCreate(ReadScratchString(0, uriLength), UriKind.Absolute, out uri);

            string? error = isSuccess == 0 && errorLength > 0
                ? ReadScratchString(uriLength, errorLength)
                : isSuccess == 0 ? "The page could not be loaded." : null;

            view.Callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(uri, isSuccess != 0, httpStatusCode, error));
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly]
    private static void OnTitleChanged(int id, int titleLength)
    {
        try
        {
            if (GetView(id) is not { } view)
                return;

            string title = titleLength > 0 ? ReadScratchString(0, titleLength) : string.Empty;
            view.Callbacks.OnTitleChanged(title);
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly]
    private static void OnMessageReceived(int id, int messageLength, int sourceUriLength)
    {
        try
        {
            if (GetView(id) is not { } view)
                return;

            string message = messageLength > 0 ? ReadScratchString(0, messageLength) : string.Empty;
            Uri? sourceUri = null;
            if (sourceUriLength > 0)
                Uri.TryCreate(ReadScratchString(messageLength, sourceUriLength), UriKind.Absolute, out sourceUri);

            view.Callbacks.OnMessageReceived(new WebViewMessageReceivedEventArgs(message, sourceUri));
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly]
    private static void OnScriptResult(int requestId, int hasResult, int resultLength)
    {
        try
        {
            PendingScript? pending;
            lock (s_gate)
            {
                if (!s_pendingScripts.Remove(requestId, out pending))
                    return;
            }

            string? result = hasResult != 0 ? ReadScratchString(0, resultLength) : null;
            pending.Complete(result);
        }
        catch
        {
        }
    }
}

/// <summary>Pending <see cref="BrowserIframeInstance.ExecuteScriptAsync"/> request state.</summary>
internal sealed class PendingScript
{
    private readonly BrowserIframeInstance _owner;
    private readonly TaskCompletionSource<string?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _requestId;
    private CancellationTokenRegistration _registration;
    private int _completed;

    internal PendingScript(BrowserIframeInstance owner, CancellationToken cancellationToken)
    {
        _owner = owner;
        if (cancellationToken.CanBeCanceled)
        {
            _registration = cancellationToken.Register(
                static state => ((PendingScript)state!).Cancel(),
                this);
        }
    }

    internal Task<string?> Task => _tcs.Task;

    internal void Bind(int requestId)
    {
        _requestId = requestId;
        if (Volatile.Read(ref _completed) != 0)
            BrowserIframeBackend.RemoveScript(requestId);
    }

    internal void Complete(string? result)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
            return;
        _registration.Dispose();
        _owner.UntrackScript(this);
        _tcs.TrySetResult(result);
    }

    internal void Cancel()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
            return;
        _registration.Dispose();
        if (_requestId != 0)
            BrowserIframeBackend.RemoveScript(_requestId);
        _owner.UntrackScript(this);
        _tcs.TrySetCanceled();
    }
}

/// <summary>An HTML <c>&lt;iframe&gt;</c> WebView instance hosted inside a browser Fuju window.</summary>
internal sealed unsafe class BrowserIframeInstance : IClippedWebViewInstance
{
    private readonly int _id;
    private readonly List<PendingScript> _activeScripts = [];
    private Rect _bounds;
    private Rect _clip;
    private bool _hasBounds;
    private double _zoom = 1.0;
    private bool _visible = true;
    private bool _disposed;

    internal BrowserIframeInstance(int id, IWebViewCallbacks callbacks)
    {
        _id = id;
        Callbacks = callbacks;
    }

    internal IWebViewCallbacks Callbacks { get; }

    public WebViewBackendKind BackendKind => WebViewBackendKind.BrowserIframe;

    public void Navigate(Uri uri)
    {
        if (_disposed)
            return;

        ArgumentNullException.ThrowIfNull(uri);
        string text = uri.AbsoluteUri;
        fixed (char* ptr = text)
            BrowserWebView.fuju_webview_navigate(_id, ptr, text.Length);
    }

    public void NavigateToString(string html)
    {
        if (_disposed)
            return;

        ArgumentNullException.ThrowIfNull(html);
        fixed (char* ptr = html)
            BrowserWebView.fuju_webview_navigate_html(_id, ptr, html.Length);
    }

    // A frame has no history of its own: its history object walks the whole tab's, so going back from the frame could
    // take the application's page away. The application keeps its own list of the addresses it navigated to.
    public void GoBack()
    {
    }

    public void GoForward()
    {
    }

    public void Reload()
    {
        if (!_disposed)
            BrowserWebView.fuju_webview_reload(_id);
    }

    public void Stop()
    {
        if (!_disposed)
            BrowserWebView.fuju_webview_stop(_id);
    }

    public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (_disposed)
            return Task.FromResult<string?>(null);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<string?>(cancellationToken);

        var pending = new PendingScript(this, cancellationToken);
        lock (_activeScripts)
        {
            if (_disposed)
                return Task.FromResult<string?>(null);
            _activeScripts.Add(pending);
        }

        int requestId = BrowserIframeBackend.RegisterScript(pending);
        pending.Bind(requestId);
        if (cancellationToken.IsCancellationRequested)
            return pending.Task;

        fixed (char* ptr = script)
            BrowserWebView.fuju_webview_execute_script(_id, requestId, ptr, script.Length);

        return pending.Task;
    }

    public void PostWebMessage(string message)
    {
        if (_disposed)
            return;

        ArgumentNullException.ThrowIfNull(message);
        ReadOnlySpan<char> trimmed = message.AsSpan().TrimStart();
        int isJson = trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '[') ? 1 : 0;
        fixed (char* ptr = message)
            BrowserWebView.fuju_webview_post_message(_id, ptr, message.Length, isJson);
    }

    public void SetBounds(Rect logicalBounds, float scale) => SetClippedBounds(logicalBounds, logicalBounds, scale);

    public void SetClippedBounds(Rect viewportBounds, Rect visibleClipBounds, float scale)
    {
        if (_disposed)
            return;

        _bounds = viewportBounds;
        _clip = visibleClipBounds;
        _hasBounds = true;
        PushBounds();
    }

    public void SetVisible(bool visible)
    {
        if (_disposed || _visible == visible)
            return;

        _visible = visible;
        BrowserWebView.fuju_webview_set_visible(_id, visible ? 1 : 0);
    }

    public void SetZoomFactor(double zoomFactor)
    {
        if (_disposed || !(zoomFactor > 0) || !double.IsFinite(zoomFactor))
            return;

        _zoom = zoomFactor;
        if (_hasBounds)
            PushBounds();
    }

    internal void UntrackScript(PendingScript pending)
    {
        lock (_activeScripts)
            _activeScripts.Remove(pending);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        PendingScript[] pending;
        lock (_activeScripts)
        {
            pending = _activeScripts.ToArray();
            _activeScripts.Clear();
        }

        foreach (PendingScript item in pending)
            item.Complete(null);

        BrowserIframeBackend.RemoveView(_id);
        BrowserWebView.fuju_webview_destroy(_id);
    }

    private void PushBounds()
    {
        BrowserWebView.fuju_webview_set_bounds(
            _id,
            _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            _clip.X, _clip.Y, _clip.Width, _clip.Height,
            _zoom);
    }
}
