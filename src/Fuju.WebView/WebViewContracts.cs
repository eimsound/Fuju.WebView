using System.Runtime.InteropServices;

namespace Fuju.WebView;

/// <summary>
/// Identifies the native browser engine running a <see cref="WebPage"/>.
/// </summary>
public enum WebViewBackendKind : byte
{
    /// <summary>Automatically selects the preferred available native backend for the current platform.</summary>
    Auto,

    /// <summary>Microsoft Edge WebView2 on Windows.</summary>
    WebView2,

    /// <summary>Apple WebKit (<c>WKWebView</c>) on macOS and iOS.</summary>
    WKWebView,

    /// <summary>WebKitGTK (<c>WebKitWebView</c>) on Linux.</summary>
    WebKitGtk,

    /// <summary>An application-supplied or test-supplied custom backend implementation.</summary>
    Custom,

    /// <summary>
    /// WPE WebKit 2.54 or later on Linux, rendered off screen and drawn by Fuju, under Wayland and X11 alike. Loaded from
    /// <c>wpe/lib</c> beside the application or from the system.
    /// </summary>
    WpeWebKit,

    /// <summary>
    /// An HTML <c>&lt;iframe&gt;</c> overlay positioned over the canvas when running in a browser: full scripting and
    /// script bridge support for same-origin and <see cref="WebPage.NavigateToString"/> documents, display-only across
    /// cross-origin boundaries per the browser's same-origin policy.
    /// </summary>
    BrowserIframe,

    /// <summary>The system WebView (<c>android.webkit.WebView</c>, Chromium) on Android.</summary>
    AndroidWebView,
}

/// <summary>
/// The settings of a <see cref="WebPage"/>'s engine, applied when it starts.
/// </summary>
public sealed class WebViewOptions
{
    /// <summary>The engine to use; <see cref="WebViewBackendKind.Auto"/>, the default, for the system's own.</summary>
    public WebViewBackendKind PreferredBackend { get; set; } = WebViewBackendKind.Auto;

    /// <summary>Whether browser developer tools are enabled; <see langword="false"/> by default.</summary>
    public bool EnableDevTools { get; set; }

    /// <summary>Whether JavaScript execution is enabled in web content; <see langword="true"/> by default.</summary>
    public bool EnableJavaScript { get; set; } = true;

    /// <summary>Whether default browser context menus are enabled; <see langword="true"/> by default.</summary>
    public bool EnableContextMenus { get; set; } = true;

    /// <summary>An optional custom User-Agent header string, or <see langword="null"/> for the platform default.</summary>
    public string? UserAgent { get; set; }

    /// <summary>
    /// An optional directory path for persistent browser profile data, cookies, and cache. Without one, WebView2 uses
    /// <c>%LOCALAPPDATA%\&lt;id&gt;\WebView2</c>, named by the application's identifier (its declared
    /// <c>FujuApplicationId</c>, else <c>FujuBundleIdentifier</c>, else the program's name), WKWebView uses the
    /// application's default data store and WPE WebKit its default network session.
    /// </summary>
    public string? UserDataFolder { get; set; }
}

/// <summary>
/// Event data raised before a WebView starts navigating to a URI, allowing cancellation.
/// </summary>
/// <param name="uri">The destination URI of the navigation, if known.</param>
/// <param name="isRedirected">Whether this navigation was triggered by an HTTP or script redirect.</param>
public sealed class WebViewNavigationStartingEventArgs(Uri? uri, bool isRedirected)
{
    /// <summary>The destination URI of the navigation, if known.</summary>
    public Uri? Uri { get; } = uri;

    /// <summary>Whether this navigation was triggered by a redirect.</summary>
    public bool IsRedirected { get; } = isRedirected;

    /// <summary>Set to <see langword="true"/> to cancel the navigation.</summary>
    public bool Cancel { get; set; }
}

/// <summary>
/// Event data raised when a WebView finishes loading or fails to load a navigation target.
/// </summary>
/// <param name="uri">The final URI associated with the completed navigation, if known.</param>
/// <param name="isSuccess">Whether the navigation succeeded.</param>
/// <param name="httpStatusCode">The HTTP response status code, or zero when not applicable.</param>
/// <param name="errorMessage">A descriptive error message when <paramref name="isSuccess"/> is <see langword="false"/>, or <see langword="null"/>.</param>
public sealed class WebViewNavigationCompletedEventArgs(Uri? uri, bool isSuccess, int httpStatusCode, string? errorMessage)
{
    /// <summary>The final URI associated with the completed navigation, if known.</summary>
    public Uri? Uri { get; } = uri;

    /// <summary>Whether the navigation succeeded.</summary>
    public bool IsSuccess { get; } = isSuccess;

    /// <summary>The HTTP response status code, or zero when not applicable.</summary>
    public int HttpStatusCode { get; } = httpStatusCode;

    /// <summary>A descriptive error message when <see cref="IsSuccess"/> is <see langword="false"/>, or <see langword="null"/>.</summary>
    public string? ErrorMessage { get; } = errorMessage;
}

/// <summary>
/// Event data raised when web script posts a message to the host application.
/// </summary>
/// <param name="message">The posted message payload.</param>
/// <param name="sourceUri">The origin URI of the document or frame that sent the message, if known.</param>
/// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
public sealed class WebViewMessageReceivedEventArgs(string message, Uri? sourceUri)
{
    /// <summary>The posted message payload.</summary>
    public string Message { get; } = message ?? throw new ArgumentNullException(nameof(message));

    /// <summary>The origin URI of the document or frame that sent the message, if known.</summary>
    public Uri? SourceUri { get; } = sourceUri;
}

/// <summary>
/// Event data raised when web content requests opening a new window or tab.
/// </summary>
/// <param name="uri">The requested target URI, if known.</param>
public sealed class WebViewNewWindowRequestedEventArgs(Uri? uri)
{
    /// <summary>The requested target URI, if known.</summary>
    public Uri? Uri { get; } = uri;

    /// <summary>Set to <see langword="true"/> when the host application has handled the request.</summary>
    public bool Handled { get; set; }
}

/// <summary>
/// Describes the native WebView runtime detected on the current operating system.
/// </summary>
/// <param name="kind">The native backend kind expected for this operating system.</param>
/// <param name="isRuntimeAvailable">Whether the native runtime library could be probed successfully.</param>
/// <param name="runtimeDescription">A human-readable summary of the detected runtime or missing dependency.</param>
/// <exception cref="ArgumentNullException"><paramref name="runtimeDescription"/> is <see langword="null"/>.</exception>
public sealed class WebViewEnvironmentInfo(WebViewBackendKind kind, bool isRuntimeAvailable, string runtimeDescription)
{
    /// <summary>The native backend kind expected for this operating system.</summary>
    public WebViewBackendKind Kind { get; } = kind;

    /// <summary>Whether the native runtime library was found and could be loaded.</summary>
    public bool IsRuntimeAvailable { get; } = isRuntimeAvailable;

    /// <summary>A human-readable summary of the detected runtime or missing dependency.</summary>
    public string RuntimeDescription { get; } = runtimeDescription ?? throw new ArgumentNullException(nameof(runtimeDescription));
}

/// <summary>
/// Host callbacks invoked by an <see cref="IWebViewInstance"/> to report navigation, history, title, script messages, and popup requests.
/// </summary>
public interface IWebViewCallbacks
{
    /// <summary>Reports that a navigation is starting and gives the host an opportunity to cancel it.</summary>
    /// <param name="e">The navigation starting arguments.</param>
    void OnNavigationStarting(WebViewNavigationStartingEventArgs e);

    /// <summary>Reports that the current navigation has completed or failed.</summary>
    /// <param name="e">The navigation completed arguments.</param>
    void OnNavigationCompleted(WebViewNavigationCompletedEventArgs e);

    /// <summary>Reports that the loaded document's title has changed.</summary>
    /// <param name="title">The updated document title.</param>
    void OnTitleChanged(string title);

    /// <summary>Reports updated back/forward navigation history availability.</summary>
    /// <param name="canGoBack">Whether backward navigation is currently possible.</param>
    /// <param name="canGoForward">Whether forward navigation is currently possible.</param>
    void OnHistoryChanged(bool canGoBack, bool canGoForward);

    /// <summary>Reports a message posted from web content to the host.</summary>
    /// <param name="e">The received message arguments.</param>
    void OnMessageReceived(WebViewMessageReceivedEventArgs e);

    /// <summary>Reports that web content requested opening a new window.</summary>
    /// <param name="e">The new window request arguments.</param>
    void OnNewWindowRequested(WebViewNewWindowRequestedEventArgs e);
}

/// <summary>
/// A running browser engine: a <see cref="WebPage"/>'s, placed over its <see cref="WebViewNode"/>'s area.
/// </summary>
public interface IWebViewInstance : IDisposable
{
    /// <summary>The backend kind implemented by this instance.</summary>
    WebViewBackendKind BackendKind { get; }

    /// <summary>Navigates the browser instance to the specified URI.</summary>
    /// <param name="uri">The destination URI.</param>
    void Navigate(Uri uri);

    /// <summary>Loads the provided HTML document string into the browser instance.</summary>
    /// <param name="html">The HTML markup string.</param>
    void NavigateToString(string html);

    /// <summary>Navigates one step back in session history, if available.</summary>
    void GoBack();

    /// <summary>Navigates one step forward in session history, if available.</summary>
    void GoForward();

    /// <summary>Reloads the current page.</summary>
    void Reload();

    /// <summary>Cancels any in-progress navigation or resource loading.</summary>
    void Stop();

    /// <summary>Evaluates a JavaScript snippet in the current document and returns its JSON-serialized result.</summary>
    /// <param name="script">The JavaScript code to evaluate.</param>
    /// <param name="cancellationToken">A token that cancels the pending evaluation.</param>
    /// <returns>The JSON-encoded evaluation result, or <see langword="null"/> when unavailable.</returns>
    Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default);

    /// <summary>Posts a string or JSON message from the host application to web scripts.</summary>
    /// <param name="message">The message payload to deliver.</param>
    void PostWebMessage(string message);

    /// <summary>Updates the native surface bounds relative to the host window's client area.</summary>
    /// <param name="logicalBounds">The viewport rectangle in logical pixels relative to the host window.</param>
    /// <param name="scale">Device pixels per logical pixel.</param>
    void SetBounds(Rect logicalBounds, float scale);

    /// <summary>Shows or hides the underlying native surface.</summary>
    /// <param name="visible">Whether the native view should be visible.</param>
    void SetVisible(bool visible);

    /// <summary>Sets the page zoom factor (where <c>1.0</c> is 100%).</summary>
    /// <param name="zoomFactor">The positive zoom multiplier.</param>
    void SetZoomFactor(double zoomFactor);
}

/// <summary>
/// Factory contract for pluggable native WebView backend providers.
/// </summary>
public interface IWebViewBackend
{
    /// <summary>The backend kind provided by this implementation.</summary>
    WebViewBackendKind Kind { get; }

    /// <summary>A human-readable display name for this backend.</summary>
    string Name { get; }

    /// <summary>Whether this backend can currently create instances on the host machine.</summary>
    bool IsAvailable { get; }

    /// <summary>Creates a native WebView instance hosted inside the specified window.</summary>
    /// <param name="window">The window of the <see cref="WebViewNode"/> showing the page.</param>
    /// <param name="options">Configuration options for the new instance.</param>
    /// <param name="callbacks">Callback sink receiving browser events.</param>
    /// <returns>The created native WebView instance.</returns>
    IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks);
}

/// <summary>
/// Thread-safe registry and runtime probe for <see cref="IWebViewBackend"/> implementations.
/// </summary>
public static class WebViewBackends
{
    private static readonly Lock s_gate = new();
    private static readonly List<IWebViewBackend> s_backends = [];

    /// <summary>Registers a WebView backend implementation if it is not already registered.</summary>
    /// <param name="backend">The backend instance to register.</param>
    /// <exception cref="ArgumentNullException"><paramref name="backend"/> is <see langword="null"/>.</exception>
    public static void Register(IWebViewBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        lock (s_gate)
        {
            for (int i = 0; i < s_backends.Count; i++)
            {
                if (ReferenceEquals(s_backends[i], backend))
                    return;
            }

            s_backends.Add(backend);
        }
    }

    /// <summary>Removes a previously registered WebView backend implementation.</summary>
    /// <param name="backend">The backend instance to remove.</param>
    /// <returns><see langword="true"/> if the backend was found and removed; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="backend"/> is <see langword="null"/>.</exception>
    public static bool Unregister(IWebViewBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        lock (s_gate)
        {
            for (int i = 0; i < s_backends.Count; i++)
            {
                if (ReferenceEquals(s_backends[i], backend))
                {
                    s_backends.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Returns a snapshot of all currently registered WebView backends.</summary>
    /// <returns>An array containing the registered backends in registration order.</returns>
    public static IWebViewBackend[] GetRegistered()
    {
        lock (s_gate)
            return s_backends.ToArray();
    }

    /// <summary>
    /// Selects the best available registered backend matching <paramref name="preferred"/>, or
    /// <see langword="null"/> when no matching backend is available.
    /// </summary>
    /// <param name="preferred">The preferred backend kind, or <see cref="WebViewBackendKind.Auto"/> to pick the platform default.</param>
    /// <returns>An available <see cref="IWebViewBackend"/>, or <see langword="null"/>.</returns>
    public static IWebViewBackend? Resolve(WebViewBackendKind preferred = WebViewBackendKind.Auto)
    {
        IWebViewBackend[] snapshot = GetRegistered();
        if (preferred != WebViewBackendKind.Auto)
        {
            for (int i = 0; i < snapshot.Length; i++)
            {
                IWebViewBackend candidate = snapshot[i];
                if (candidate.Kind == preferred && candidate.IsAvailable)
                    return candidate;
            }

            if (BuiltInBackend() is { } builtIn && builtIn.Kind == preferred)
                return builtIn;

            return null;
        }

        WebViewBackendKind platformKind = OperatingSystem.IsWindows() ? WebViewBackendKind.WebView2
            : OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? WebViewBackendKind.WKWebView
            : OperatingSystem.IsLinux() ? WebViewBackendKind.WpeWebKit
            : OperatingSystem.IsBrowser() ? WebViewBackendKind.BrowserIframe
            : OperatingSystem.IsAndroid() ? WebViewBackendKind.AndroidWebView
            : WebViewBackendKind.Auto;

        if (platformKind != WebViewBackendKind.Auto)
        {
            for (int i = 0; i < snapshot.Length; i++)
            {
                IWebViewBackend candidate = snapshot[i];
                if (candidate.Kind == platformKind && candidate.IsAvailable)
                    return candidate;
            }
        }

        if (BuiltInBackend() is { } platformBackend)
            return platformBackend;

        for (int i = 0; i < snapshot.Length; i++)
        {
            IWebViewBackend candidate = snapshot[i];
            if (candidate.IsAvailable)
                return candidate;
        }

        return null;
    }

    /// <summary>The backend built into this package for the current operating system, when its runtime is present.</summary>
    internal static IWebViewBackend? BuiltInBackend()
    {
        if (OperatingSystem.IsWindows())
            return WindowsWebView2Backend.Instance.IsAvailable ? WindowsWebView2Backend.Instance : null;
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
            return AppleWKWebViewBackend.Instance.IsAvailable ? AppleWKWebViewBackend.Instance : null;
        if (OperatingSystem.IsLinux())
            return Linux.LinuxWpeBackend.Instance.IsAvailable ? Linux.LinuxWpeBackend.Instance : null;
        if (OperatingSystem.IsBrowser())
            return Browser.BrowserIframeBackend.Instance.IsAvailable ? Browser.BrowserIframeBackend.Instance : null;
#if ANDROID
        if (OperatingSystem.IsAndroid())
            return AndroidWebViewBackend.Instance.IsAvailable ? AndroidWebViewBackend.Instance : null;
#endif
        return null;
    }

    /// <summary>Whether <paramref name="backend"/> is one of the backends built into this package.</summary>
    internal static bool IsBuiltIn(IWebViewBackend backend) =>
        ReferenceEquals(backend, WindowsWebView2Backend.Instance) || ReferenceEquals(backend, AppleWKWebViewBackend.Instance) ||
        ReferenceEquals(backend, Linux.LinuxWpeBackend.Instance) || ReferenceEquals(backend, Browser.BrowserIframeBackend.Instance)
#if ANDROID
        || ReferenceEquals(backend, AndroidWebViewBackend.Instance)
#endif
        ;

    /// <summary>
    /// Probes the current operating system for native WebView runtime availability without loading permanent handles.
    /// </summary>
    /// <returns>A <see cref="WebViewEnvironmentInfo"/> describing the probed platform runtime.</returns>
    public static WebViewEnvironmentInfo DetectEnvironment()
    {
        if (OperatingSystem.IsWindows())
        {
            bool available = WindowsWebView2Backend.TryLocateRuntime(out _, out _, out string description);
            return new WebViewEnvironmentInfo(WebViewBackendKind.WebView2, available, description);
        }

        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
        {
            bool available = ProbeLibrary("/System/Library/Frameworks/WebKit.framework/WebKit");
            return new WebViewEnvironmentInfo(
                WebViewBackendKind.WKWebView,
                available,
                available
                    ? "Apple WKWebView (WebKit.framework)"
                    : "Apple WebKit.framework not found");
        }

        if (OperatingSystem.IsLinux())
            return new WebViewEnvironmentInfo(WebViewBackendKind.WpeWebKit, Linux.WpeNative.TryLoad(), Linux.WpeNative.Description);

        if (OperatingSystem.IsBrowser())
            return new WebViewEnvironmentInfo(WebViewBackendKind.BrowserIframe, true, "Browser HTML iframe");

#if ANDROID
        if (OperatingSystem.IsAndroid())
            return AndroidWebViewBackend.Describe();
#endif

        return new WebViewEnvironmentInfo(
            WebViewBackendKind.Auto,
            false,
            "No native WebView runtime detected for this operating system");
    }

    private static bool ProbeLibrary(string libraryPath)
    {
        if (!NativeLibrary.TryLoad(libraryPath, out nint handle))
            return false;
        NativeLibrary.Free(handle);
        return true;
    }
}
