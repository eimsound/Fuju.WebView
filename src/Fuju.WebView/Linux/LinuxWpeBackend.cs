using System.Runtime.InteropServices;
using System.Text;
using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using static Fuju.WebView.Linux.WpeNative;

namespace Fuju.WebView.Linux;

/// <summary>
/// Built-in Linux backend on WPE WebKit 2.54 or later (the WPEPlatform API), rendering off screen: Fuju implements the
/// WPE display and view (<see cref="WpeClasses"/>), WebKit renders each frame into shared memory, and the
/// <see cref="WebViewNode"/> showing the page draws it as part of its scene and forwards input. Nothing is placed over the window, so it
/// works the same under Wayland and X11, and Fuju's own popups and overlays draw above the page.
/// </summary>
/// <remarks>
/// The library is loaded at run time (<see cref="WpeNative"/>), from <c>wpe/lib</c> beside the application or from the
/// system. Every WebKit call and callback happens on the UI thread, which drives GLib's main context
/// (<see cref="WpeMainLoop"/>).
/// </remarks>
internal sealed class LinuxWpeBackend : IWebViewBackend
{
    internal static LinuxWpeBackend Instance { get; } = new();

    private LinuxWpeBackend()
    {
    }

    public WebViewBackendKind Kind => WebViewBackendKind.WpeWebKit;

    public string Name => "WPE WebKit";

    public bool IsAvailable => OperatingSystem.IsLinux() && WpeNative.TryLoad();

    public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(callbacks);
        if (!IsAvailable)
            throw new PlatformNotSupportedException(WpeNative.Description);
        return new WpeWebViewInstance(window, options, callbacks);
    }
}

/// <summary>One WebKit web view on Fuju's WPE display.</summary>
internal sealed unsafe partial class WpeWebViewInstance : ICompositedWebViewInstance, IWpeViewOwner
{
    // WebKitLoadEvent.
    private const int LoadStarted = 0;
    private const int LoadRedirected = 1;
    private const int LoadCommitted = 2;
    private const int LoadFinished = 3;

    // WebKitPolicyDecisionType.
    private const int PolicyNewWindow = 1;
    private const int PolicyResponse = 2;

    // WPEEventType, WPEInputSource.
    private const int EventPointerDown = 1;
    private const int EventPointerUp = 2;
    private const int EventPointerMove = 3;
    private const int EventPointerEnter = 4;
    private const int EventPointerLeave = 5;
    private const int EventKeyDown = 7;
    private const int EventKeyUp = 8;
    private const int SourceMouse = 0;
    private const int SourceKeyboard = 2;

    /// <summary>The sign WPE's scroll deltas take relative to the W3C convention.</summary>
    private const double ScrollSign = -1;

    private readonly WebViewOptions _options;
    private readonly IWebViewCallbacks _callbacks;
    private readonly AppWindow _window;
    private GCHandle _self;
    private nint _webView;
    private nint _view;
    private nint _toplevel;
    private nint _contentManager;

    private ICompositedWebViewSurface? _surface;
    private nint _pendingBuffer;
    private Bitmap? _frame;
    private byte[] _pixels = [];

    private int _width;
    private int _height;
    private double _scale;
    private bool _visible = true;
    private int _heldButtons;
    private bool _pointerInside;
    private Point _lastPointer;

    private bool _editableFocused;
    private Rect _caret;
    private string _preedit = string.Empty;
    private int _preeditCaret;

    private bool _expectingInlineHtml;
    private string? _lastHtml;
    private bool _loadFailed;
    private bool _cancelledByHost;
    private int _statusCode;
    private string _lastTitle = string.Empty;
    private bool _lastCanGoBack;
    private bool _lastCanGoForward;

    internal WpeWebViewInstance(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        _options = options;
        _callbacks = callbacks;
        _window = window;
        WpeMainLoop.Retain(window);
        try
        {
            Create();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public WebViewBackendKind BackendKind => WebViewBackendKind.WpeWebKit;

    internal bool IsDisposed { get; private set; }

    public bool WantsTextInput => _editableFocused;

    public Rect CaretBounds => _caret;

    (string Text, int Caret) IWpeViewOwner.Preedit => (_preedit, _preeditCaret);

    void IWpeViewOwner.OnEditableFocus(bool focused) => _editableFocused = focused;

    void IWpeViewOwner.OnCaretArea(Rect area) => _caret = area;

    private void Create()
    {
        nint display = WpeClasses.Display;
        _self = GCHandle.Alloc(this);
        nint self = GCHandle.ToIntPtr(_self);

        _contentManager = webkit_user_content_manager_new();
        byte* handlerName = Utf8(WebViewBridge.HandlerName);
        try
        {
            webkit_user_content_manager_register_script_message_handler(_contentManager, handlerName, null);
        }
        finally
        {
            NativeMemory.Free(handlerName);
        }

        byte* source = Utf8(WebViewBridge.Script);
        try
        {
            const int InjectTopFrame = 1;
            const int InjectAtDocumentStart = 0;
            nint script = webkit_user_script_new(source, InjectTopFrame, InjectAtDocumentStart, 0, 0);
            webkit_user_content_manager_add_script(_contentManager, script);
            webkit_user_script_unref(script);
        }
        finally
        {
            NativeMemory.Free(source);
        }

        Connect(_contentManager, "script-message-received::" + WebViewBridge.HandlerName,
            (delegate* unmanaged<nint, nint, nint, void>)&OnScriptMessage, self);

        nint session = 0;
        if (!string.IsNullOrWhiteSpace(_options.UserDataFolder))
        {
            string data = Path.GetFullPath(_options.UserDataFolder);
            Directory.CreateDirectory(data);
            byte* dataDir = Utf8(data);
            byte* cacheDir = Utf8(Path.Combine(data, "cache"));
            try
            {
                session = webkit_network_session_new(dataDir, cacheDir);
            }
            finally
            {
                NativeMemory.Free(dataDir);
                NativeMemory.Free(cacheDir);
            }
        }

        try
        {
            _webView = session != 0
                ? NewObject(webkit_web_view_get_type(), [
                    ("display", wpe_display_get_type(), display),
                    ("user-content-manager", webkit_user_content_manager_get_type(), _contentManager),
                    ("network-session", webkit_network_session_get_type(), session)])
                : NewObject(webkit_web_view_get_type(), [
                    ("display", wpe_display_get_type(), display),
                    ("user-content-manager", webkit_user_content_manager_get_type(), _contentManager)]);
        }
        finally
        {
            if (session != 0)
                g_object_unref(session);
        }

        if (_webView == 0)
            throw new InvalidOperationException("WebKit could not create a web view.");

        _view = webkit_web_view_get_wpe_view(_webView);
        if (_view == 0)
            throw new InvalidOperationException("The WebKit web view has no WPE view.");
        WpeClasses.Attach(_view, this);

        _toplevel = wpe_view_get_toplevel(_view);
        if (_toplevel == 0)
        {
            nint toplevel = NewObject(wpe_toplevel_headless_get_type(), [("display", wpe_display_get_type(), display)]);
            wpe_view_set_toplevel(_view, toplevel);
            g_object_unref(toplevel);
            _toplevel = wpe_view_get_toplevel(_view);
        }

        nint settings = webkit_web_view_get_settings(_webView);
        webkit_settings_set_enable_javascript(settings, _options.EnableJavaScript ? 1 : 0);
        webkit_settings_set_enable_developer_extras(settings, _options.EnableDevTools ? 1 : 0);
        if (!string.IsNullOrEmpty(_options.UserAgent))
        {
            byte* agent = Utf8(_options.UserAgent);
            webkit_settings_set_user_agent(settings, agent);
            NativeMemory.Free(agent);
        }

        Connect(_webView, "load-changed", (delegate* unmanaged<nint, int, nint, void>)&OnLoadChanged, self);
        Connect(_webView, "load-failed", (delegate* unmanaged<nint, int, byte*, nint, nint, int>)&OnLoadFailed, self);
        Connect(_webView, "decide-policy", (delegate* unmanaged<nint, nint, int, nint, int>)&OnDecidePolicy, self);
        Connect(_webView, "notify::title", (delegate* unmanaged<nint, nint, nint, void>)&OnTitleNotify, self);
        Connect(webkit_web_view_get_back_forward_list(_webView), "changed",
            (delegate* unmanaged<nint, nint, nint, nint, void>)&OnBackForwardChanged, self);
        Connect(_webView, "web-process-terminated", (delegate* unmanaged<nint, int, nint, void>)&OnWebProcessTerminated, self);

        ConnectUi(self);
        wpe_view_set_visible(_view, 1);
        wpe_view_map(_view);
    }

    // ---- IWebViewInstance ----

    public void Navigate(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (IsDisposed)
            return;
        _expectingInlineHtml = false;
        _lastHtml = null;
        byte* text = Utf8(uri.IsAbsoluteUri ? uri.AbsoluteUri : uri.OriginalString);
        webkit_web_view_load_uri(_webView, text);
        NativeMemory.Free(text);
        WpeMainLoop.Wake();
    }

    public void NavigateToString(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (IsDisposed)
            return;
        _expectingInlineHtml = true;
        _lastHtml = html;
        byte* text = Utf8(html);
        webkit_web_view_load_html(_webView, text, null);
        NativeMemory.Free(text);
        WpeMainLoop.Wake();
    }

    public void GoBack()
    {
        if (!IsDisposed)
            webkit_web_view_go_back(_webView);
    }

    public void GoForward()
    {
        if (!IsDisposed)
            webkit_web_view_go_forward(_webView);
    }

    public void Reload()
    {
        if (IsDisposed)
            return;
        // An inline document has no URL to reload from: load it again instead.
        if (_lastHtml is { } html && IsBlank(CurrentUri()))
            NavigateToString(html);
        else
            webkit_web_view_reload(_webView);
    }

    public void Stop()
    {
        if (!IsDisposed)
            webkit_web_view_stop_loading(_webView);
    }

    public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (IsDisposed)
            return Task.FromResult<string?>(null);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<string?>(cancellationToken);

        var state = new ScriptState(cancellationToken);
        nint handle = GCHandle.ToIntPtr(GCHandle.Alloc(state));
        byte* text = Utf8(script);
        try
        {
            webkit_web_view_evaluate_javascript(_webView, text, -1, null, null, state.Cancellable,
                (delegate* unmanaged<nint, nint, nint, void>)&OnScriptFinished, handle);
        }
        finally
        {
            NativeMemory.Free(text);
        }

        WpeMainLoop.Wake();
        return state.Task;
    }

    public void PostWebMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (IsDisposed)
            return;
        byte* text = Utf8(WebViewBridge.PostMessageScript(message));
        webkit_web_view_evaluate_javascript(_webView, text, -1, null, null, 0, null, 0);
        NativeMemory.Free(text);
        WpeMainLoop.Wake();
    }

    public void SetBounds(Rect logicalBounds, float scale)
    {
        if (IsDisposed)
            return;
        // Whole already: the node asks for CompositedWebViewSurface.PageSize.
        int width = Math.Max(1, (int)MathF.Round(logicalBounds.Width));
        int height = Math.Max(1, (int)MathF.Round(logicalBounds.Height));
        double resolvedScale = scale > 0 && float.IsFinite(scale) ? scale : 1.0;
        if (!resolvedScale.Equals(_scale))
        {
            _scale = resolvedScale;
            wpe_toplevel_scale_changed(_toplevel, resolvedScale);
        }

        if (width != _width || height != _height)
        {
            _width = width;
            _height = height;
            wpe_toplevel_resize(_toplevel, width, height);
        }

        WpeMainLoop.Wake();
    }

    public void SetVisible(bool visible)
    {
        if (IsDisposed || visible == _visible)
            return;
        _visible = visible;
        wpe_view_set_visible(_view, visible ? 1 : 0);
    }

    public void SetZoomFactor(double zoomFactor)
    {
        if (!IsDisposed && zoomFactor > 0 && double.IsFinite(zoomFactor))
            webkit_web_view_set_zoom_level(_webView, zoomFactor);
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;
        IsDisposed = true;

        if (_view != 0)
        {
            WpeClasses.Detach(_view);
            if (_pendingBuffer != 0)
            {
                WpeClasses.FinishBuffer(_view, _pendingBuffer);
                _pendingBuffer = 0;
            }
        }

        if (_webView != 0)
        {
            webkit_web_view_stop_loading(_webView);
            g_object_unref(_webView);
            _webView = 0;
        }

        if (_contentManager != 0)
        {
            g_object_unref(_contentManager);
            _contentManager = 0;
        }

        _view = 0;
        _toplevel = 0;
        _frame?.Dispose();
        _frame = null;
        _surface = null;
        if (_self.IsAllocated)
            _self.Free();
        WpeMainLoop.Release();
    }

    // ---- Composition ----

    public void AttachSurface(ICompositedWebViewSurface? surface)
    {
        _surface = surface;
        surface?.InvalidateFrame();
    }

    void IWpeViewOwner.OnBuffer(nint buffer)
    {
        if (_pendingBuffer != 0)
            WpeClasses.FinishBuffer(_view, _pendingBuffer);
        _pendingBuffer = buffer;
        _surface?.InvalidateFrame();
    }

    void IWpeViewOwner.OnCursor(string name) => _surface?.SetCursor(WpeKeys.Cursor(name));

    public Bitmap? TakeFrame()
    {
        nint buffer = _pendingBuffer;
        if (buffer == 0 || IsDisposed)
            return _frame;
        _pendingBuffer = 0;
        try
        {
            CopyFrame(buffer);
        }
        finally
        {
            WpeClasses.FinishBuffer(_view, buffer);
        }

        return _frame;
    }

    private void CopyFrame(nint buffer)
    {
        nint error = 0;
        nint bytes = wpe_buffer_import_to_pixels(buffer, &error);
        if (bytes == 0)
        {
            _ = TakeError(error);
            return;
        }

        int width = wpe_buffer_get_width(buffer);
        int height = wpe_buffer_get_height(buffer);
        nuint size;
        byte* data = (byte*)g_bytes_get_data(bytes, &size);
        if (data == null || width <= 0 || height <= 0 || size < (nuint)(width * 4 * height))
            return;

        int stride = (int)(size / (nuint)height);
        int length = width * height * 4;
        if (_pixels.Length != length)
            _pixels = new byte[length];

        // WPE_PIXEL_FORMAT_ARGB8888 is a 32-bit little-endian value: B, G, R, A in memory, premultiplied (Skia's
        // N32). Fuju's bitmaps are premultiplied R, G, B, A.
        fixed (byte* destination = _pixels)
        {
            for (int y = 0; y < height; y++)
            {
                byte* from = data + (long)y * stride;
                byte* to = destination + (long)y * width * 4;
                for (int x = 0; x < width; x++, from += 4, to += 4)
                {
                    to[0] = from[2];
                    to[1] = from[1];
                    to[2] = from[0];
                    to[3] = from[3];
                }
            }
        }

        if (_frame is null || _frame.Width != width || _frame.Height != height)
        {
            _frame?.Dispose();
            _frame = new Bitmap(width, height, _pixels);
        }
        else
        {
            _frame.Update(_pixels);
        }
    }

    // ---- Input ----

    public void OnPointer(PointerEventKind kind, PointerButton button, Point position, int clickCount, KeyModifiers modifiers)
    {
        if (IsDisposed)
            return;
        uint time = (uint)Environment.TickCount;
        int buttonFlag = ButtonFlag(button);
        if (kind == PointerEventKind.Down)
            _heldButtons |= buttonFlag;
        else if (kind == PointerEventKind.Up)
            _heldButtons &= ~buttonFlag;
        int mods = WpeKeys.Modifiers(modifiers) | _heldButtons;

        if (kind == PointerEventKind.Leave || kind == PointerEventKind.Cancel)
        {
            if (_pointerInside)
            {
                _pointerInside = false;
                Dispatch(wpe_event_pointer_move_new(EventPointerLeave, _view, SourceMouse, time, mods, -1, -1, 0, 0));
            }

            return;
        }

        if (!_pointerInside)
        {
            _pointerInside = true;
            _lastPointer = position;
            Dispatch(wpe_event_pointer_move_new(EventPointerEnter, _view, SourceMouse, time, mods, position.X, position.Y, 0, 0));
        }

        switch (kind)
        {
            case PointerEventKind.Down:
                Dispatch(wpe_event_pointer_button_new(EventPointerDown, _view, SourceMouse, time, mods,
                    ButtonNumber(button), position.X, position.Y, (uint)Math.Max(1, clickCount)));
                break;
            case PointerEventKind.Up:
                Dispatch(wpe_event_pointer_button_new(EventPointerUp, _view, SourceMouse, time, mods,
                    ButtonNumber(button), position.X, position.Y, 0));
                break;
            default:
                Dispatch(wpe_event_pointer_move_new(EventPointerMove, _view, SourceMouse, time, mods,
                    position.X, position.Y, position.X - _lastPointer.X, position.Y - _lastPointer.Y));
                break;
        }

        _lastPointer = position;
    }

    public void OnScroll(float deltaX, float deltaY, bool precise, Point position, KeyModifiers modifiers)
    {
        if (IsDisposed)
            return;
        // Fuju's deltas are logical pixels with the W3C WheelEvent sign (positive: towards the end of the content), the
        // platform having already turned wheel notches into pixels; so they always reach WPE as precise deltas.
        Dispatch(wpe_event_scroll_new(_view, SourceMouse, (uint)Environment.TickCount,
            WpeKeys.Modifiers(modifiers) | _heldButtons, ScrollSign * deltaX, ScrollSign * deltaY, 1, 0, position.X, position.Y));
    }

    public bool OnKey(in KeyEvent keyEvent)
    {
        if (IsDisposed)
            return false;
        uint keysym = WpeKeys.Keysym(keyEvent.Key);
        uint keycode = WpeKeys.Keycode(keyEvent.Code);
        if (keysym == 0 && keycode == 0)
            return false;
        if (HandlePasteShortcut(keyEvent, keycode, keysym))
            return true;
        Dispatch(wpe_event_keyboard_new(keyEvent.Kind == KeyEventKind.Down ? EventKeyDown : EventKeyUp, _view,
            SourceKeyboard, (uint)Environment.TickCount, WpeKeys.Modifiers(keyEvent.Modifiers), keycode, keysym));
        return true; // The page has the keyboard: the key does not go on to Fuju's own handling (focus moves, shortcuts).
    }

    public void OnTextInput(ReadOnlySpan<char> text)
    {
        // Text that arrives without a key event the page has seen: an input method's commit. It goes to the page through
        // its input method context, as a composition's result (compositionend, then input), or, without a context, as key
        // presses of its characters.
        if (IsDisposed || text.IsEmpty)
            return;
        nint context = WpeClasses.InputMethodContext(_view);
        if (context != 0)
        {
            WpeClasses.EmitCommitted(context, text.ToString());
            WpeMainLoop.Wake();
            return;
        }

        foreach (Rune rune in text.EnumerateRunes())
        {
            uint keysym = wpe_unicode_to_keyval((uint)rune.Value);
            uint time = (uint)Environment.TickCount;
            Dispatch(wpe_event_keyboard_new(EventKeyDown, _view, SourceKeyboard, time, 0, 0, keysym));
            Dispatch(wpe_event_keyboard_new(EventKeyUp, _view, SourceKeyboard, time, 0, 0, keysym));
        }
    }

    public void OnComposition(ReadOnlySpan<char> text, int caret)
    {
        if (IsDisposed)
            return;
        nint context = WpeClasses.InputMethodContext(_view);
        if (context == 0)
            return;

        if (text.IsEmpty)
        {
            if (_preedit.Length == 0)
                return;
            _preedit = string.Empty;
            _preeditCaret = 0;
            WpeClasses.Emit(context, "preedit-changed");
            WpeClasses.Emit(context, "preedit-finished");
        }
        else
        {
            bool started = _preedit.Length == 0;
            _preedit = text.ToString();
            _preeditCaret = caret;
            if (started)
                WpeClasses.Emit(context, "preedit-started");
            WpeClasses.Emit(context, "preedit-changed");
        }

        WpeMainLoop.Wake();
    }

    public void OnFocusChanged(bool focused)
    {
        if (IsDisposed)
            return;
        if (focused)
        {
            WpeClasses.ClipboardWindow = _window;
            wpe_view_focus_in(_view);
            _ = SyncClipboardFromSystem(); // So that a paste from the page's own menu or a script finds it too.
        }
        else
        {
            wpe_view_focus_out(_view);
        }
    }

    private void Dispatch(nint wpeEvent)
    {
        if (wpeEvent == 0)
            return;
        wpe_view_event(_view, wpeEvent);
        wpe_event_unref(wpeEvent);
        WpeMainLoop.Wake();
    }

    private static int ButtonFlag(PointerButton button) => button switch
    {
        PointerButton.Primary => 1 << 8,
        PointerButton.Middle => 1 << 9,
        PointerButton.Secondary => 1 << 10,
        _ => 0,
    };

    private static uint ButtonNumber(PointerButton button) => button switch
    {
        PointerButton.Middle => 2,
        PointerButton.Secondary => 3,
        _ => 1,
    };

    // ---- WebKit signals ----

    private static WpeWebViewInstance? From(nint userData) =>
        GCHandle.FromIntPtr(userData).Target is WpeWebViewInstance { IsDisposed: false } instance ? instance : null;

    [UnmanagedCallersOnly]
    private static void OnLoadChanged(nint webView, int loadEvent, nint userData)
    {
        try
        {
            From(userData)?.LoadChanged(loadEvent);
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    private void LoadChanged(int loadEvent)
    {
        switch (loadEvent)
        {
            case LoadStarted:
            case LoadRedirected:
            {
                if (loadEvent == LoadStarted)
                {
                    _loadFailed = false;
                    _cancelledByHost = false;
                    _statusCode = 0;
                }

                Uri? uri = CurrentUri();
                if (_expectingInlineHtml && IsBlank(uri))
                    uri = null;
                var args = new WebViewNavigationStartingEventArgs(uri, loadEvent == LoadRedirected);
                _callbacks.OnNavigationStarting(args);
                if (args.Cancel)
                {
                    _cancelledByHost = true;
                    _expectingInlineHtml = false;
                    webkit_web_view_stop_loading(_webView);
                    _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(uri, false, 0, "The navigation was cancelled."));
                }

                break;
            }

            case LoadCommitted:
                ReportHistory();
                break;
            case LoadFinished:
                if (!_loadFailed)
                {
                    Uri? uri = CurrentUri();
                    if (_expectingInlineHtml && IsBlank(uri))
                        uri = null;
                    _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(uri, true, _statusCode, null));
                }

                _expectingInlineHtml = false;
                ReportHistory();
                ReportTitle();
                break;
        }
    }

    [UnmanagedCallersOnly]
    private static int OnLoadFailed(nint webView, int loadEvent, byte* failingUri, nint error, nint userData)
    {
        try
        {
            From(userData)?.LoadFailed(FromUtf8(failingUri), error);
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }

        return 0; // WebKit shows its own error page.
    }

    private void LoadFailed(string? failingUri, nint error)
    {
        _loadFailed = true;
        if (_cancelledByHost)
            return; // Already reported when the host cancelled.

        GError* gerror = (GError*)error;
        const int NetworkErrorCancelled = 302;
        const int PolicyFrameLoadInterrupted = 102;
        if (gerror != null && (gerror->Code == NetworkErrorCancelled || gerror->Code == PolicyFrameLoadInterrupted))
            return; // Replaced by another load, which reports itself, or turned into a download.

        string message = gerror != null ? FromUtf8(gerror->Message) ?? "The page could not be loaded." : "The page could not be loaded.";
        Uri? uri = failingUri is not null && Uri.TryCreate(failingUri, UriKind.Absolute, out Uri? parsed) ? parsed : null;
        _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(uri, false, _statusCode, message));
    }

    [UnmanagedCallersOnly]
    private static int OnDecidePolicy(nint webView, nint decision, int type, nint userData)
    {
        try
        {
            if (From(userData) is { } instance)
                return instance.DecidePolicy(decision, type) ? 1 : 0;
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }

        return 0;
    }

    private bool DecidePolicy(nint decision, int type)
    {
        if (type == PolicyResponse)
        {
            if (webkit_response_policy_decision_is_main_frame_main_resource(decision) != 0)
                _statusCode = (int)webkit_uri_response_get_status_code(webkit_response_policy_decision_get_response(decision));
            return false;
        }

        if (type != PolicyNewWindow)
            return false; // Navigations are reported from load-changed, which concerns the main frame only.

        nint action = webkit_navigation_policy_decision_get_navigation_action(decision);
        nint request = webkit_navigation_action_get_request(action);
        string? target = FromUtf8(webkit_uri_request_get_uri(request));
        var args = new WebViewNewWindowRequestedEventArgs(
            target is not null && Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) ? uri : null);
        _callbacks.OnNewWindowRequested(args);
        webkit_policy_decision_ignore(decision);
        if (!args.Handled && !IsDisposed)
            webkit_web_view_load_request(_webView, request); // Unhandled: open it here rather than nowhere.
        return true;
    }

    [UnmanagedCallersOnly]
    private static void OnTitleNotify(nint webView, nint paramSpec, nint userData)
    {
        try
        {
            From(userData)?.ReportTitle();
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnBackForwardChanged(nint list, nint added, nint removed, nint userData)
    {
        try
        {
            From(userData)?.ReportHistory();
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnWebProcessTerminated(nint webView, int reason, nint userData)
    {
        try
        {
            if (From(userData) is { } instance)
            {
                instance._callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(
                    instance.CurrentUri(), false, 0, "The web content process terminated."));
                instance.Reload();
            }
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnScriptMessage(nint manager, nint value, nint userData)
    {
        try
        {
            if (From(userData) is not { } instance)
                return;
            string text = jsc_value_is_string(value) != 0
                ? TakeUtf8(jsc_value_to_string(value)) ?? string.Empty
                : TakeUtf8(jsc_value_to_json(value, 0)) ?? "null";
            instance._callbacks.OnMessageReceived(new WebViewMessageReceivedEventArgs(text, instance.CurrentUri()));
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnScriptFinished(nint sourceObject, nint result, nint userData)
    {
        GCHandle handle = GCHandle.FromIntPtr(userData);
        var state = (ScriptState)handle.Target!;
        handle.Free();
        try
        {
            nint error = 0;
            nint value = webkit_web_view_evaluate_javascript_finish(sourceObject, result, &error);
            if (value == 0)
            {
                _ = TakeError(error);
                state.Complete("null"); // A script that threw, as WebView2 reports it.
                return;
            }

            string json = jsc_value_is_undefined(value) != 0
                ? "null"
                : TakeUtf8(jsc_value_to_json(value, 0)) ?? "{}"; // No JSON form (a DOM node, a function): "{}", as WebView2.
            g_object_unref(value);
            state.Complete(json);
        }
        catch (Exception e)
        {
            state.Complete(null);
            WpeErrors.Report(e);
        }
    }

    private void ReportTitle()
    {
        if (IsDisposed)
            return;
        string title = FromUtf8(webkit_web_view_get_title(_webView)) ?? string.Empty;
        if (title == _lastTitle)
            return;
        _lastTitle = title;
        _callbacks.OnTitleChanged(title);
    }

    private void ReportHistory()
    {
        if (IsDisposed)
            return;
        bool back = webkit_web_view_can_go_back(_webView) != 0;
        bool forward = webkit_web_view_can_go_forward(_webView) != 0;
        if (back == _lastCanGoBack && forward == _lastCanGoForward)
            return;
        _lastCanGoBack = back;
        _lastCanGoForward = forward;
        _callbacks.OnHistoryChanged(back, forward);
    }

    private Uri? CurrentUri()
    {
        string? raw = _webView != 0 ? FromUtf8(webkit_web_view_get_uri(_webView)) : null;
        return !string.IsNullOrEmpty(raw) && Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    private static bool IsBlank(Uri? uri) =>
        uri is not null && string.Equals(uri.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase);

    /// <summary>One pending script evaluation: its task and the cancellable WebKit was given.</summary>
    private sealed class ScriptState
    {
        private readonly TaskCompletionSource<string?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration _registration;

        internal ScriptState(CancellationToken token)
        {
            Cancellable = g_cancellable_new();
            if (token.CanBeCanceled)
            {
                _registration = token.Register(static state =>
                {
                    var self = (ScriptState)state!;
                    if (self._tcs.TrySetCanceled())
                        g_cancellable_cancel(self.Cancellable);
                }, this);
            }
        }

        internal nint Cancellable { get; }

        internal Task<string?> Task => _tcs.Task;

        internal void Complete(string? result)
        {
            _registration.Dispose();
            _tcs.TrySetResult(result);
            g_object_unref(Cancellable);
        }
    }
}
