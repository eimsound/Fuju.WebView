using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Android.App;
using Android.Graphics;
using Android.Runtime;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using AndroidX.WebKit;
using NativeWebView = Android.Webkit.WebView;

// Web content comes from the network: an application that shows it may use it, in a release build too.
[assembly: UsesPermission(Android.Manifest.Permission.Internet)]

namespace Fuju.WebView;

/// <summary>
/// Built-in Android backend hosting the system WebView (<c>android.webkit.WebView</c>) as a view beside the window's Fuju
/// surface, in a clipping <c>FrameLayout</c> that covers the visible part of the viewport.
/// </summary>
/// <remarks>
/// <para>
/// <b>Hosting.</b> The views go into the activity's content layout, right after the Fuju surface. Like every embedded
/// native view, the page is drawn above everything Fuju draws in the window, its popups included. Touches on the page,
/// its text input and its own dialogs (alert, confirm, prompt) are the WebView's. A file input opens Android's
/// document picker. Only documents the user granted read access to go back to the page.
/// </para>
/// <para>
/// <b>Script bridge.</b> AndroidX WebKit adds the <see cref="WebViewBridge"/> script at document start and a web message
/// listener whose <see cref="WebViewBridge.AndroidObjectName"/> object it posts through, so a page talks to the host as on
/// the other systems. On a WebView too old for either feature the bridge is absent: the page's messages do not arrive.
/// </para>
/// <para>
/// <b>Limits.</b> The status code of a successful navigation is not known (it is zero); the
/// zoom factor is the document's CSS zoom; <see cref="WebViewOptions.UserDataFolder"/> is ignored, the profile being the
/// application's own; developer tools are enabled for every WebView of the process at once.
/// </para>
/// <para><b>Threading.</b> Everything happens on the main thread, which is the Fuju UI thread on Android.</para>
/// </remarks>
internal sealed class AndroidWebViewBackend : IWebViewBackend
{
    internal static AndroidWebViewBackend Instance { get; } = new();

    private AndroidWebViewBackend()
    {
    }

    public WebViewBackendKind Kind => WebViewBackendKind.AndroidWebView;

    public string Name => "Android WebView";

    public bool IsAvailable => OperatingSystem.IsAndroid() && NativeWebView.CurrentWebViewPackage is not null;

    internal static WebViewEnvironmentInfo Describe()
    {
        var package = NativeWebView.CurrentWebViewPackage;
        return package is null
            ? new WebViewEnvironmentInfo(WebViewBackendKind.AndroidWebView, false, "No Android System WebView installed")
            : new WebViewEnvironmentInfo(WebViewBackendKind.AndroidWebView, true, $"Android System WebView {package.VersionName}");
    }

    public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(callbacks);
        if (!IsAvailable)
            throw new PlatformNotSupportedException("No Android System WebView is installed.");

        View host = Java.Lang.Object.GetObject<View>(window.NativeHandle, JniHandleOwnership.DoNotTransfer)
            ?? throw new InvalidOperationException("The host window has no Android view.");
        if (host.Parent is not ViewGroup)
            throw new InvalidOperationException("The host window's view is in no layout.");
        return new AndroidWebViewInstance(host, options, callbacks);
    }

    /// <summary>
    /// Hands an exception thrown by application code inside a WebView callback to the UI thread's synchronization
    /// context, where it surfaces like an exception from an asynchronous event handler; it must not unwind into Java.
    /// </summary>
    internal static void Report(Exception exception)
    {
        ExceptionDispatchInfo info = ExceptionDispatchInfo.Capture(exception);
        if (SynchronizationContext.Current is { } context)
            context.Post(static state => ((ExceptionDispatchInfo)state!).Throw(), info);
        else
            Debug.WriteLine(exception);
    }
}

internal sealed class AndroidWebViewInstance : IClippedWebViewInstance
{
    private readonly View _host;
    private readonly WebViewOptions _options;
    private readonly IWebViewCallbacks _callbacks;
    private readonly List<ScriptCallback> _pendingScripts = [];
    private FrameLayout? _clip;
    private NativeWebView? _webView;
    private string? _fileRequest;

    private Rect _viewportBounds;
    private Rect _visibleClipBounds;
    private float _scale = 1;
    private bool _visible = true;
    private double _zoomFactor = 1;

    private bool _expectingInlineHtml;
    private string? _lastHtml;
    private bool _userStopped;
    private bool _loading;
    private string? _error;
    private int _statusCode;
    private string _lastTitle = string.Empty;
    private bool _lastCanGoBack;
    private bool _lastCanGoForward;

    public AndroidWebViewInstance(View host, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        _host = host;
        _options = options;
        _callbacks = callbacks;
        _clip = new FrameLayout(host.Context!) { Visibility = ViewStates.Gone };
        _clip.SetClipChildren(true);
        var parent = (ViewGroup)host.Parent!;
        parent.AddView(_clip, parent.IndexOfChild(host) + 1, new FrameLayout.LayoutParams(0, 0));
        NativeWebView.SetWebContentsDebuggingEnabled(options.EnableDevTools);
        _webView = CreateWebView();
    }

    public WebViewBackendKind BackendKind => WebViewBackendKind.AndroidWebView;

    internal bool IsDisposed { get; private set; }

    private NativeWebView CreateWebView()
    {
        var webView = new NativeWebView(_host.Context!);
        WebSettings settings = webView.Settings;
        settings.JavaScriptEnabled = _options.EnableJavaScript;
        settings.DomStorageEnabled = true;
        settings.SetSupportZoom(true);
        settings.BuiltInZoomControls = true;
        settings.DisplayZoomControls = false;
        settings.SetSupportMultipleWindows(true);
        if (!string.IsNullOrEmpty(_options.UserAgent))
            settings.UserAgentString = _options.UserAgent;
        if (!_options.EnableContextMenus)
        {
            webView.LongClickable = false;
            webView.SetOnLongClickListener(new SwallowLongClick());
            webView.HapticFeedbackEnabled = false;
        }

        webView.SetWebViewClient(new Client(this));
        webView.SetWebChromeClient(new Chrome(this));

        string[] everywhere = ["*"];
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript) && WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
        {
            WebViewCompat.AddWebMessageListener(webView, WebViewBridge.AndroidObjectName, everywhere, new MessageListener(this));
            WebViewCompat.AddDocumentStartJavaScript(webView, WebViewBridge.Script, everywhere);
        }

        _clip!.AddView(webView, new FrameLayout.LayoutParams(0, 0));
        return webView;
    }

    public void Navigate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (_webView is not { } webView)
            return;
        _expectingInlineHtml = false;
        _lastHtml = null;
        _userStopped = false;
        if (!Starting(uri))
            return;

        string target = uri.IsAbsoluteUri ? uri.AbsoluteUri : uri.OriginalString;
        if (uri.IsAbsoluteUri && uri.IsFile)
            webView.Settings.AllowFileAccess = true;
        webView.LoadUrl(target);
    }

    public void NavigateToString(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (_webView is not { } webView)
            return;
        _expectingInlineHtml = true;
        _lastHtml = html;
        _userStopped = false;
        if (!Starting(null))
            return;
        webView.LoadDataWithBaseURL(null, html, "text/html", "utf-8", null);
    }

    /// <summary>A navigation the application asked for is starting; false when the application cancelled it.</summary>
    private bool Starting(Uri? uri)
    {
        var args = new WebViewNavigationStartingEventArgs(uri, isRedirected: false);
        _callbacks.OnNavigationStarting(args);
        if (!args.Cancel)
            return true;
        _expectingInlineHtml = false;
        _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(uri, false, 0, "The navigation was cancelled."));
        return false;
    }

    public void GoBack() => _webView?.GoBack();

    public void GoForward() => _webView?.GoForward();

    public void Reload()
    {
        if (_webView is not { } webView)
            return;
        _userStopped = false;

        // An inline document has no URL to reload from; load it again instead.
        if (_lastHtml is { } html && IsBlank(webView.Url))
        {
            NavigateToString(html);
            return;
        }

        webView.Reload();
    }

    public void Stop()
    {
        if (_webView is not { } webView)
            return;
        _userStopped = true;
        webView.StopLoading();
    }

    public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (_webView is not { } webView)
            return Task.FromResult<string?>(null);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<string?>(cancellationToken);

        var callback = new ScriptCallback(this, cancellationToken);
        _pendingScripts.Add(callback);
        webView.EvaluateJavascript(script, callback);
        return callback.Task;
    }

    public void PostWebMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _webView?.EvaluateJavascript(WebViewBridge.PostMessageScript(message), null);
    }

    public void SetBounds(Rect logicalBounds, float scale) => SetClippedBounds(logicalBounds, logicalBounds, scale);

    public void SetClippedBounds(Rect viewportBounds, Rect visibleClipBounds, float scale)
    {
        _viewportBounds = viewportBounds;
        _visibleClipBounds = visibleClipBounds;
        _scale = scale > 0 ? scale : 1;
        ApplyGeometryAndVisibility();
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        ApplyGeometryAndVisibility();
    }

    public void SetZoomFactor(double zoomFactor)
    {
        if (!(zoomFactor > 0) || !double.IsFinite(zoomFactor))
            return;
        _zoomFactor = zoomFactor;
        ApplyZoom();
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;
        IsDisposed = true;
        for (int i = _pendingScripts.Count - 1; i >= 0; i--)
            _pendingScripts[i].Abandon();
        _pendingScripts.Clear();

        DestroyWebView();
        if (_clip is { } clip)
        {
            (clip.Parent as ViewGroup)?.RemoveView(clip);
            clip.Dispose();
            _clip = null;
        }
    }

    private void DestroyWebView()
    {
        if (_webView is not { } webView)
            return;
        _webView = null;
        FileChooserActivity.Cancel(_fileRequest);
        webView.StopLoading();
        webView.SetWebViewClient(new WebViewClient());
        webView.SetWebChromeClient(null);
        _clip?.RemoveView(webView);
        webView.Destroy();
        webView.Dispose();
    }

    // ---- Geometry ----

    private void ApplyGeometryAndVisibility()
    {
        if (_clip is not { } clip || _webView is not { } webView)
            return;

        float left = MathF.Max(_viewportBounds.X, _visibleClipBounds.X);
        float top = MathF.Max(_viewportBounds.Y, _visibleClipBounds.Y);
        float right = MathF.Min(_viewportBounds.Right, _visibleClipBounds.Right);
        float bottom = MathF.Min(_viewportBounds.Bottom, _visibleClipBounds.Bottom);
        if (!_visible || right - left <= 0 || bottom - top <= 0)
        {
            clip.Visibility = ViewStates.Gone;
            return;
        }

        // Pixels of the Fuju surface, whose top-left corner is where the host view is in the layout.
        int clipLeft = Px(left), clipTop = Px(top);
        var clipLayout = new FrameLayout.LayoutParams(Px(right) - clipLeft, Px(bottom) - clipTop)
        {
            LeftMargin = _host.Left + clipLeft,
            TopMargin = _host.Top + clipTop,
            Gravity = GravityFlags.Left | GravityFlags.Top,
        };
        clip.LayoutParameters = clipLayout;

        int viewLeft = Px(_viewportBounds.X), viewTop = Px(_viewportBounds.Y);
        webView.LayoutParameters = new FrameLayout.LayoutParams(Px(_viewportBounds.Right) - viewLeft, Px(_viewportBounds.Bottom) - viewTop);
        webView.TranslationX = viewLeft - clipLeft;
        webView.TranslationY = viewTop - clipTop;
        clip.Visibility = ViewStates.Visible;
    }

    // A view is laid out in whole pixels. Each edge goes to the nearest one, as Android's own dimensions and Compose's
    // AndroidView do, so that two areas that touch still do.
    private int Px(float logical) => (int)MathF.Round(logical * _scale);

    private void ApplyZoom()
    {
        if (_webView is not { } webView || IsBlank(webView.Url) && _lastHtml is null)
            return;
        string zoom = _zoomFactor.ToString("0.###", CultureInfo.InvariantCulture);
        webView.EvaluateJavascript($"document.documentElement&&(document.documentElement.style.zoom='{zoom}');", null);
    }

    // ---- Navigation ----

    private bool AllowNavigation(IWebResourceRequest request)
    {
        if (!request.IsForMainFrame)
            return true;
        var args = new WebViewNavigationStartingEventArgs(ToUri(request.Url?.ToString()), request.IsRedirect);
        _callbacks.OnNavigationStarting(args);
        if (!args.Cancel)
            return true;
        _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(args.Uri, false, 0, "The navigation was cancelled."));
        return false;
    }

    private void OnPageStarted()
    {
        FileChooserActivity.Cancel(_fileRequest);
        _loading = true;
        _error = null;
        _statusCode = 0;
    }

    private void OnPageFinished()
    {
        ReportHistory();
        ReportTitle(_webView?.Title);
        if (!_loading)
            return;
        _loading = false;

        Uri? current = ToUri(_webView?.Url);
        if (_expectingInlineHtml && IsBlank(_webView?.Url))
            current = null;
        _expectingInlineHtml = false;
        if (_zoomFactor != 1)
            ApplyZoom();

        if (_error is { } error)
            _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(current, false, _statusCode, error));
        else if (_userStopped)
            _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(current, false, _statusCode, "The navigation was stopped."));
        else
            _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(current, true, _statusCode, null));
        _userStopped = false;
    }

    private void OnRenderProcessGone()
    {
        // The page's process crashed or was killed under memory pressure: this WebView cannot be used again. A new one
        // takes its place and loads the page again.
        string? url = _webView?.Url;
        _loading = false;
        DestroyWebView();
        _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(ToUri(url), false, 0, "The web content process terminated."));
        if (IsDisposed)
            return;
        _webView = CreateWebView();
        ApplyGeometryAndVisibility();
        if (_lastHtml is { } html && IsBlank(url))
            NavigateToString(html);
        else if (!string.IsNullOrEmpty(url))
            _webView.LoadUrl(url);
    }

    private void OnNewWindowRequested(string? url)
    {
        var args = new WebViewNewWindowRequestedEventArgs(ToUri(url));
        _callbacks.OnNewWindowRequested(args);
        if (!args.Handled && !string.IsNullOrEmpty(url))
            _webView?.LoadUrl(url); // Unhandled: open it here rather than nowhere.
    }

    private void OnMessage(string? text, Android.Net.Uri? origin, bool isMainFrame)
    {
        if (!isMainFrame || text is null)
            return;
        _callbacks.OnMessageReceived(new WebViewMessageReceivedEventArgs(text, ToUri(_webView?.Url) ?? ToUri(origin?.ToString())));
    }

    private void ReportHistory()
    {
        if (_webView is not { } webView)
            return;
        bool back = webView.CanGoBack();
        bool forward = webView.CanGoForward();
        if (back == _lastCanGoBack && forward == _lastCanGoForward)
            return;
        _lastCanGoBack = back;
        _lastCanGoForward = forward;
        _callbacks.OnHistoryChanged(back, forward);
    }

    private void ReportTitle(string? title)
    {
        // Without a title of its own, the WebView reports the page's address as its title.
        string? url = _webView?.Url;
        if (title is null || title == url || IsBlank(title) || (url is not null && url.StartsWith("data:", StringComparison.Ordinal) && title.StartsWith("data:", StringComparison.Ordinal)))
            title = string.Empty;
        if (title == _lastTitle)
            return;
        _lastTitle = title;
        _callbacks.OnTitleChanged(title);
    }

    /// <summary>
    /// A page's <c>alert</c>, <c>confirm</c> or <c>prompt</c> as the system's alert dialog: the message under the page's
    /// origin, a text field for a prompt, OK and, but for an alert, Cancel. <paramref name="done"/> runs once.
    /// </summary>
    private bool ShowDialog(string? url, string? message, string? defaultText, bool cancellable, Action<bool, string?> done)
    {
        if (IsDisposed || _host.Context is not { } context)
            return false;

        bool answered = false;
        EditText? field = null;
        void Answer(bool accepted)
        {
            if (answered)
                return;
            answered = true;
            Guard(() => done(accepted, accepted ? field?.Text ?? defaultText : null));
        }

        var builder = new Android.App.AlertDialog.Builder(context).SetMessage(message ?? string.Empty)!;
        if (Origin(url) is { } origin)
            builder.SetTitle(origin);
        if (defaultText is not null)
        {
            field = new EditText(context) { Text = defaultText };
            field.SetSingleLine(true);
            field.SelectAll();
            var frame = new FrameLayout(context);
            int margin = (int)MathF.Round(20 * (context.Resources?.DisplayMetrics?.Density ?? 1));
            frame.AddView(field, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = margin, RightMargin = margin });
            builder.SetView(frame);
        }

        builder.SetPositiveButton(global::Android.Resource.String.Ok, (_, _) => Answer(true));
        if (cancellable)
            builder.SetNegativeButton(global::Android.Resource.String.Cancel, (_, _) => Answer(false));
        builder.SetOnDismissListener(new DismissListener(() => Answer(cancellable ? false : true)));
        builder.Show();
        return true;
    }

    /// <summary>The scheme, host and port a page's dialog names as its source; none for an inline document.</summary>
    private static string? Origin(string? url)
    {
        Uri? uri = ToUri(url);
        if (uri is null || string.IsNullOrEmpty(uri.Host))
            return null;
        return uri.IsDefaultPort ? $"{uri.Scheme}://{uri.Host}" : $"{uri.Scheme}://{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    private static Uri? ToUri(string? raw) =>
        !string.IsNullOrEmpty(raw) && Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) ? uri : null;

    private static bool IsBlank(string? url) => string.Equals(url, "about:blank", StringComparison.OrdinalIgnoreCase);

    // ---- Java callbacks ----

    private sealed class Client(AndroidWebViewInstance owner) : WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(NativeWebView? view, IWebResourceRequest? request)
        {
            try
            {
                return request is not null && !owner.IsDisposed && !owner.AllowNavigation(request);
            }
            catch (Exception e)
            {
                AndroidWebViewBackend.Report(e);
                return false;
            }
        }

        public override void OnPageStarted(NativeWebView? view, string? url, Bitmap? favicon)
        {
            if (view == owner._webView)
                Guard(owner.OnPageStarted);
        }

        public override void OnPageFinished(NativeWebView? view, string? url)
        {
            if (view == owner._webView)
                Guard(owner.OnPageFinished);
        }

        public override void OnReceivedError(NativeWebView? view, IWebResourceRequest? request, WebResourceError? error)
        {
            if (view == owner._webView && request?.IsForMainFrame == true)
                owner._error = error?.Description ?? "The page could not be loaded.";
        }

        public override void OnReceivedHttpError(NativeWebView? view, IWebResourceRequest? request, WebResourceResponse? errorResponse)
        {
            if (view == owner._webView && request?.IsForMainFrame == true && errorResponse is not null)
                owner._statusCode = errorResponse.StatusCode;
        }

        public override void DoUpdateVisitedHistory(NativeWebView? view, string? url, bool isReload)
        {
            if (view == owner._webView)
                Guard(owner.ReportHistory);
        }

        public override bool OnRenderProcessGone(NativeWebView? view, RenderProcessGoneDetail? detail)
        {
            if (view == owner._webView)
                Guard(owner.OnRenderProcessGone);
            return true;
        }
    }

    private sealed class Chrome(AndroidWebViewInstance owner) : WebChromeClient
    {
        public override bool OnShowFileChooser(NativeWebView? webView, IValueCallback? filePathCallback, FileChooserParams? fileChooserParams)
        {
            if (webView != owner._webView || webView?.Context is not Android.App.Activity activity || owner.IsDisposed ||
                filePathCallback is null || fileChooserParams is null ||
                fileChooserParams.Mode is not (ChromeFileChooserMode.Open or ChromeFileChooserMode.OpenMultiple))
                return false;

            FileChooserActivity.Cancel(owner._fileRequest);
            owner._fileRequest = FileChooserActivity.Choose(activity, filePathCallback, fileChooserParams);
            return true;
        }

        public override void OnReceivedTitle(NativeWebView? view, string? title)
        {
            if (view == owner._webView)
                Guard(() => owner.ReportTitle(title));
        }

        public override bool OnJsAlert(NativeWebView? view, string? url, string? message, JsResult? result) =>
            result is not null && view == owner._webView && owner.ShowDialog(url, message, null, cancellable: false, (accepted, _) => result.Confirm());

        public override bool OnJsConfirm(NativeWebView? view, string? url, string? message, JsResult? result) =>
            result is not null && view == owner._webView && owner.ShowDialog(url, message, null, cancellable: true, (accepted, _) =>
            {
                if (accepted)
                    result.Confirm();
                else
                    result.Cancel();
            });

        public override bool OnJsPrompt(NativeWebView? view, string? url, string? message, string? defaultValue, JsPromptResult? result) =>
            result is not null && view == owner._webView && owner.ShowDialog(url, message, defaultValue ?? string.Empty, cancellable: true, (accepted, text) =>
            {
                if (accepted)
                    result.Confirm(text);
                else
                    result.Cancel();
            });

        public override bool OnCreateWindow(NativeWebView? view, bool isDialog, bool isUserGesture, Android.OS.Message? resultMsg)
        {
            if (view is null || resultMsg?.Obj is not NativeWebView.WebViewTransport transport)
                return false;

            // The new window's first navigation names what the page opened; it goes to the host instead of a window.
            var probe = new NativeWebView(view.Context!);
            probe.SetWebViewClient(new NewWindowProbe(owner, probe));
            transport.WebView = probe;
            resultMsg.SendToTarget();
            return true;
        }
    }

    private sealed class NewWindowProbe(AndroidWebViewInstance owner, NativeWebView probe) : WebViewClient
    {
        private bool _done;

        public override bool ShouldOverrideUrlLoading(NativeWebView? view, IWebResourceRequest? request)
        {
            Take(request?.Url?.ToString());
            return true;
        }

        public override void OnPageStarted(NativeWebView? view, string? url, Bitmap? favicon) => Take(url);

        private void Take(string? url)
        {
            if (_done)
                return;
            _done = true;
            probe.StopLoading();
            probe.Post(probe.Destroy);
            Guard(() => owner.OnNewWindowRequested(url));
        }
    }

    private sealed class MessageListener(AndroidWebViewInstance owner) : Java.Lang.Object, WebViewCompat.IWebMessageListener
    {
        public void OnPostMessage(NativeWebView? view, WebMessageCompat? message, Android.Net.Uri? sourceOrigin, bool isMainFrame, JavaScriptReplyProxy? replyProxy)
        {
            if (view == owner._webView)
                Guard(() => owner.OnMessage(message?.Data, sourceOrigin, isMainFrame));
        }
    }

    private sealed class DismissListener(Action dismissed) : Java.Lang.Object, Android.Content.IDialogInterfaceOnDismissListener
    {
        public void OnDismiss(Android.Content.IDialogInterface? dialog) => dismissed();
    }

    private sealed class SwallowLongClick : Java.Lang.Object, View.IOnLongClickListener
    {
        public bool OnLongClick(View? v) => true;
    }

    /// <summary>Completes one script evaluation with the JSON text of its result, as WebView2's <c>ExecuteScript</c>.</summary>
    private sealed class ScriptCallback : Java.Lang.Object, IValueCallback
    {
        private readonly AndroidWebViewInstance _owner;
        private readonly TaskCompletionSource<string?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration _registration;

        public ScriptCallback(AndroidWebViewInstance owner, CancellationToken token)
        {
            _owner = owner;
            if (token.CanBeCanceled)
                _registration = token.Register(static state => ((ScriptCallback)state!).Cancel(), this);
        }

        public Task<string?> Task => _tcs.Task;

        public void OnReceiveValue(Java.Lang.Object? value) => Finish(value?.ToString() ?? "null");

        public void Abandon() => Finish(null);

        private void Cancel()
        {
            _owner._pendingScripts.Remove(this);
            _tcs.TrySetCanceled();
        }

        private void Finish(string? result)
        {
            _registration.Dispose();
            _owner._pendingScripts.Remove(this);
            _tcs.TrySetResult(result);
        }
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            AndroidWebViewBackend.Report(e);
        }
    }
}
