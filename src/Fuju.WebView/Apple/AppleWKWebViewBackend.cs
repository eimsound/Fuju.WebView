using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Fuju.WebView;

/// <summary>
/// Built-in macOS and iOS backend hosting Apple <c>WKWebView</c> as a native subview of the window's Fuju content view,
/// through the Objective-C runtime only (no bindings, no native helper library), so it works unchanged under Native AOT.
/// </summary>
/// <remarks>
/// <para>
/// <b>Hosting.</b> Each instance adds a flipped clip view (<c>FujuWebViewClipView</c>) to the Fuju content view and the
/// <c>WKWebView</c> (<c>FujuWKWebView</c>) inside it. The clip view covers the visible part of the viewport and clips
/// the web view to it, so a WebView inside a scroller is cut off at the scroller's edges as it scrolls. Like every
/// embedded native view, it is drawn above everything Fuju draws in the window; popups are separate windows (on iOS,
/// views added above it) and appear above it.
/// </para>
/// <para>
/// <b>Script bridge.</b> A user script (<see cref="WebViewBridge"/>) installs <c>window.chrome.webview</c> (<c>postMessage</c>,
/// <c>addEventListener('message', …)</c>, <c>removeEventListener</c>) in the top-level document, the same surface
/// WebView2 offers, so one page talks to the host the same way on Windows and macOS. Strings posted by the page arrive
/// as they are; any other value arrives as its JSON text. A host message that is a JSON object or array reaches the page
/// as the parsed value, anything else as a string.
/// </para>
/// <para>
/// <b>Threading.</b> AppKit, UIKit and WebKit are used on the main thread only, which is the Fuju UI thread on macOS and
/// iOS; every delegate callback arrives there too.
/// </para>
/// <para>
/// <b>iOS.</b> The same classes, in a clip <c>UIView</c> below Fuju's popups; a page's alert, confirm and prompt are
/// UIKit alerts, and its file inputs, selects and context menus are WebKit's own.
/// </para>
/// </remarks>
internal sealed unsafe partial class AppleWKWebViewBackend : IWebViewBackend
{
    internal static AppleWKWebViewBackend Instance { get; } = new();

    private const string WebKitPath = "/System/Library/Frameworks/WebKit.framework/WebKit";

    private static readonly Lock s_availabilityGate = new();
    private static int s_available = -1;

    private AppleWKWebViewBackend()
    {
    }

    public WebViewBackendKind Kind => WebViewBackendKind.WKWebView;

    public string Name => "WKWebView";

    public bool IsAvailable
    {
        get
        {
            if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS())
                return false;
            lock (s_availabilityGate)
            {
                if (s_available < 0)
                    s_available = NativeLibrary.TryLoad(WebKitPath, out _) ? 1 : 0;
                return s_available == 1;
            }
        }
    }

    public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS())
            throw new PlatformNotSupportedException("WKWebView hosting is only supported on macOS and iOS.");

        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(callbacks);

        nint nativeWindow = window.NativeHandle;
        if (nativeWindow == 0)
            throw new InvalidOperationException("Host window has no native window.");
        if (!IsAvailable)
            throw new PlatformNotSupportedException("WebKit.framework could not be loaded.");

        return new WKWebViewInstance(nativeWindow, options, callbacks);
    }

    // ---- Objective-C runtime --------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint
    {
        public double X;
        public double Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGSize
    {
        public double Width;
        public double Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect
    {
        public CGPoint Origin;
        public CGSize Size;

        public CGRect(double x, double y, double width, double height)
        {
            Origin = new CGPoint { X = x, Y = y };
            Size = new CGSize { Width = width, Height = height };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSRange
    {
        public nuint Location;
        public nuint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjCSuper
    {
        public nint Receiver;
        public nint SuperClass;
    }

    /// <summary>The leading fields of every Objective-C block (Block ABI): the invoke function is at offset 16.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BlockHeader
    {
        public void* Isa;
        public int Flags;
        public int Reserved;
        public void* Invoke;
    }

    private static class Rt
    {
        private static readonly nint s_objc = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
        private static readonly nint s_system = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");

        internal static readonly void* Send = (void*)NativeLibrary.GetExport(s_objc, "objc_msgSend");
        internal static readonly void* SendSuper = (void*)NativeLibrary.GetExport(s_objc, "objc_msgSendSuper");

        private static readonly delegate* unmanaged<byte*, nint> s_getClass =
            (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(s_objc, "objc_getClass");
        private static readonly delegate* unmanaged<byte*, nint> s_registerName =
            (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(s_objc, "sel_registerName");
        private static readonly delegate* unmanaged<byte*, nint> s_getProtocol =
            (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(s_objc, "objc_getProtocol");
        private static readonly delegate* unmanaged<nint, byte*, nuint, nint> s_allocateClassPair =
            (delegate* unmanaged<nint, byte*, nuint, nint>)NativeLibrary.GetExport(s_objc, "objc_allocateClassPair");
        private static readonly delegate* unmanaged<nint, void> s_registerClassPair =
            (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(s_objc, "objc_registerClassPair");
        private static readonly delegate* unmanaged<nint, nint, void*, byte*, byte> s_addMethod =
            (delegate* unmanaged<nint, nint, void*, byte*, byte>)NativeLibrary.GetExport(s_objc, "class_addMethod");
        private static readonly delegate* unmanaged<nint, nint, byte> s_addProtocol =
            (delegate* unmanaged<nint, nint, byte>)NativeLibrary.GetExport(s_objc, "class_addProtocol");
        private static readonly delegate* unmanaged<nint, void> s_release =
            (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(s_objc, "objc_release");
        private static readonly delegate* unmanaged<nint, nint> s_retain =
            (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(s_objc, "objc_retain");

        internal static readonly delegate* unmanaged<void*, void*> BlockCopy =
            (delegate* unmanaged<void*, void*>)NativeLibrary.GetExport(s_system, "_Block_copy");
        internal static readonly delegate* unmanaged<void*, void> BlockRelease =
            (delegate* unmanaged<void*, void>)NativeLibrary.GetExport(s_system, "_Block_release");
        internal static readonly void* StackBlockClass = (void*)NativeLibrary.GetExport(s_system, "_NSConcreteStackBlock");

        internal static nint Class(string name) => WithUtf8(name, s_getClass);

        internal static nint Sel(string name) => WithUtf8(name, s_registerName);

        internal static nint Protocol(string name) => WithUtf8(name, s_getProtocol);

        internal static void Release(nint obj)
        {
            if (obj != 0)
                s_release(obj);
        }

        internal static nint Retain(nint obj) => obj == 0 ? 0 : s_retain(obj);

        internal static nint DefineClass(nint superclass, string name)
        {
            int count = Encoding.UTF8.GetByteCount(name);
            byte* buffer = stackalloc byte[count + 1];
            Encoding.UTF8.GetBytes(name, new Span<byte>(buffer, count));
            buffer[count] = 0;
            return s_allocateClassPair(superclass, buffer, 0);
        }

        internal static void AddMethod(nint cls, string selector, void* imp, string types)
        {
            int count = Encoding.UTF8.GetByteCount(types);
            byte* buffer = stackalloc byte[count + 1];
            Encoding.UTF8.GetBytes(types, new Span<byte>(buffer, count));
            buffer[count] = 0;
            _ = s_addMethod(cls, Sel(selector), imp, buffer);
        }

        internal static void AddProtocol(nint cls, string protocol)
        {
            nint p = Protocol(protocol);
            if (p != 0)
                _ = s_addProtocol(cls, p);
        }

        internal static void RegisterClass(nint cls) => s_registerClassPair(cls);

        private static nint WithUtf8(string text, delegate* unmanaged<byte*, nint> fn)
        {
            int count = Encoding.UTF8.GetByteCount(text);
            byte* buffer = stackalloc byte[count + 1];
            Encoding.UTF8.GetBytes(text, new Span<byte>(buffer, count));
            buffer[count] = 0;
            return fn(buffer);
        }
    }

    /// <summary>Typed <c>objc_msgSend</c> entry points: every call must use the method's exact C signature.</summary>
    private static class M
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel) =>
            ((delegate* unmanaged<nint, nint, nint>)Rt.Send)(self, sel);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, nint a) =>
            ((delegate* unmanaged<nint, nint, nint, nint>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, nint a, nint b) =>
            ((delegate* unmanaged<nint, nint, nint, nint, nint>)Rt.Send)(self, sel, a, b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, byte a) =>
            ((delegate* unmanaged<nint, nint, byte, nint>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, nuint a) =>
            ((delegate* unmanaged<nint, nint, nuint, nint>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, CGRect a, nint b) =>
            ((delegate* unmanaged<nint, nint, CGRect, nint, nint>)Rt.Send)(self, sel, a, b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, CGRect a) =>
            ((delegate* unmanaged<nint, nint, CGRect, nint>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, char* a, nuint b) =>
            ((delegate* unmanaged<nint, nint, char*, nuint, nint>)Rt.Send)(self, sel, a, b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, byte* a) =>
            ((delegate* unmanaged<nint, nint, byte*, nint>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, nint a, nint b, byte c) =>
            ((delegate* unmanaged<nint, nint, nint, nint, byte, nint>)Rt.Send)(self, sel, a, b, c);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, nint a, nuint b, nint* c) =>
            ((delegate* unmanaged<nint, nint, nint, nuint, nint*, nint>)Rt.Send)(self, sel, a, b, c);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, nint a, nint b, nint c) =>
            ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)Rt.Send)(self, sel, a, b, c);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, nint a, byte b, nint c) =>
            ((delegate* unmanaged<nint, nint, nint, byte, nint, void>)Rt.Send)(self, sel, a, b, c);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, byte a, nint b) =>
            ((delegate* unmanaged<nint, nint, byte, nint, void>)Rt.Send)(self, sel, a, b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Id(nint self, nint sel, nint a, nuint b) =>
            ((delegate* unmanaged<nint, nint, nint, nuint, nint>)Rt.Send)(self, sel, a, b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel) =>
            ((delegate* unmanaged<nint, nint, void>)Rt.Send)(self, sel);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, nint a) =>
            ((delegate* unmanaged<nint, nint, nint, void>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, nint a, nint b) =>
            ((delegate* unmanaged<nint, nint, nint, nint, void>)Rt.Send)(self, sel, a, b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, nint a, void* b) =>
            ((delegate* unmanaged<nint, nint, nint, void*, void>)Rt.Send)(self, sel, a, b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, nint a, nint b, nuint c, nint d) =>
            ((delegate* unmanaged<nint, nint, nint, nint, nuint, nint, void>)Rt.Send)(self, sel, a, b, c, d);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, byte a) =>
            ((delegate* unmanaged<nint, nint, byte, void>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, double a) =>
            ((delegate* unmanaged<nint, nint, double, void>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Void(nint self, nint sel, CGRect a) =>
            ((delegate* unmanaged<nint, nint, CGRect, void>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static byte Bool(nint self, nint sel) =>
            ((delegate* unmanaged<nint, nint, byte>)Rt.Send)(self, sel);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static byte Bool(nint self, nint sel, nint a) =>
            ((delegate* unmanaged<nint, nint, nint, byte>)Rt.Send)(self, sel, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nint Long(nint self, nint sel) =>
            ((delegate* unmanaged<nint, nint, nint>)Rt.Send)(self, sel);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static nuint ULong(nint self, nint sel) =>
            ((delegate* unmanaged<nint, nint, nuint>)Rt.Send)(self, sel);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void SuperVoid(nint self, nint superclass, nint sel, nint a, nint b)
        {
            ObjCSuper super = new() { Receiver = self, SuperClass = superclass };
            ((delegate* unmanaged<ObjCSuper*, nint, nint, nint, void>)Rt.SendSuper)(&super, sel, a, b);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void SuperVoid(nint self, nint superclass, nint sel, nint a)
        {
            ObjCSuper super = new() { Receiver = self, SuperClass = superclass };
            ((delegate* unmanaged<ObjCSuper*, nint, nint, void>)Rt.SendSuper)(&super, sel, a);
        }
    }

    private static class Sel
    {
        internal static readonly nint Alloc = Rt.Sel("alloc");
        internal static readonly nint Init = Rt.Sel("init");
        internal static readonly nint New = Rt.Sel("new");
        internal static readonly nint Release = Rt.Sel("release");
        internal static readonly nint RespondsToSelector = Rt.Sel("respondsToSelector:");
        internal static readonly nint IsKindOfClass = Rt.Sel("isKindOfClass:");

        internal static readonly nint InitWithCharactersLength = Rt.Sel("initWithCharacters:length:");
        internal static readonly nint Utf8String = Rt.Sel("UTF8String");
        internal static readonly nint Length = Rt.Sel("length");
        internal static readonly nint GetCharactersRange = Rt.Sel("getCharacters:range:");
        internal static readonly nint InitWithDataEncoding = Rt.Sel("initWithData:encoding:");
        internal static readonly nint UrlWithString = Rt.Sel("URLWithString:");
        internal static readonly nint FileUrlWithPath = Rt.Sel("fileURLWithPath:");
        internal static readonly nint FileUrlWithPathIsDirectory = Rt.Sel("fileURLWithPath:isDirectory:");
        internal static readonly nint AbsoluteString = Rt.Sel("absoluteString");
        internal static readonly nint RequestWithUrl = Rt.Sel("requestWithURL:");
        internal static readonly nint Url = Rt.Sel("URL");
        internal static readonly nint Request = Rt.Sel("request");
        internal static readonly nint LocalizedDescription = Rt.Sel("localizedDescription");
        internal static readonly nint Code = Rt.Sel("code");
        internal static readonly nint Domain = Rt.Sel("domain");
        internal static readonly nint IsValidJsonObject = Rt.Sel("isValidJSONObject:");
        internal static readonly nint DataWithJsonObjectOptionsError = Rt.Sel("dataWithJSONObject:options:error:");
        internal static readonly nint Description = Rt.Sel("description");
        internal static readonly nint StatusCode = Rt.Sel("statusCode");
        internal static readonly nint InitWithUuidBytes = Rt.Sel("initWithUUIDBytes:");
        internal static readonly nint Count = Rt.Sel("count");
        internal static readonly nint ObjectAtIndex = Rt.Sel("objectAtIndex:");

        internal static readonly nint ContentView = Rt.Sel("contentView");
        internal static readonly nint Subviews = Rt.Sel("subviews");
        internal static readonly nint AddSubview = Rt.Sel("addSubview:");
        internal static readonly nint RemoveFromSuperview = Rt.Sel("removeFromSuperview");
        internal static readonly nint InitWithFrame = Rt.Sel("initWithFrame:");
        internal static readonly nint SetFrame = Rt.Sel("setFrame:");
        internal static readonly nint SetHidden = Rt.Sel("setHidden:");
        internal static readonly nint SetWantsLayer = Rt.Sel("setWantsLayer:");
        internal static readonly nint Layer = Rt.Sel("layer");
        internal static readonly nint SetMasksToBounds = Rt.Sel("setMasksToBounds:");
        internal static readonly nint SetClipsToBounds = Rt.Sel("setClipsToBounds:");
        internal static readonly nint Window = Rt.Sel("window");
        internal static readonly nint FirstResponder = Rt.Sel("firstResponder");
        internal static readonly nint MakeFirstResponder = Rt.Sel("makeFirstResponder:");
        internal static readonly nint IsDescendantOf = Rt.Sel("isDescendantOf:");
        internal static readonly nint RemoveAllItems = Rt.Sel("removeAllItems");

        internal static readonly nint InitWithFrameConfiguration = Rt.Sel("initWithFrame:configuration:");
        internal static readonly nint Configuration = Rt.Sel("configuration");
        internal static readonly nint UserContentController = Rt.Sel("userContentController");
        internal static readonly nint AddScriptMessageHandlerName = Rt.Sel("addScriptMessageHandler:name:");
        internal static readonly nint RemoveScriptMessageHandlerForName = Rt.Sel("removeScriptMessageHandlerForName:");
        internal static readonly nint AddUserScript = Rt.Sel("addUserScript:");
        internal static readonly nint RemoveAllUserScripts = Rt.Sel("removeAllUserScripts");
        internal static readonly nint InitWithSourceInjectionTimeForMainFrameOnly = Rt.Sel("initWithSource:injectionTime:forMainFrameOnly:");
        internal static readonly nint Preferences = Rt.Sel("preferences");
        internal static readonly nint DefaultWebpagePreferences = Rt.Sel("defaultWebpagePreferences");
        internal static readonly nint SetAllowsContentJavaScript = Rt.Sel("setAllowsContentJavaScript:");
        internal static readonly nint SetJavaScriptEnabled = Rt.Sel("setJavaScriptEnabled:");
        internal static readonly nint SetValueForKey = Rt.Sel("setValue:forKey:");
        internal static readonly nint NumberWithBool = Rt.Sel("numberWithBool:");
        internal static readonly nint SetWebsiteDataStore = Rt.Sel("setWebsiteDataStore:");
        internal static readonly nint DataStoreForIdentifier = Rt.Sel("dataStoreForIdentifier:");
        internal static readonly nint SetNavigationDelegate = Rt.Sel("setNavigationDelegate:");
        internal static readonly nint SetUiDelegate = Rt.Sel("setUIDelegate:");
        internal static readonly nint SetCustomUserAgent = Rt.Sel("setCustomUserAgent:");
        internal static readonly nint SetInspectable = Rt.Sel("setInspectable:");
        internal static readonly nint SetAllowsBackForwardNavigationGestures = Rt.Sel("setAllowsBackForwardNavigationGestures:");
        internal static readonly nint SetAllowsMagnification = Rt.Sel("setAllowsMagnification:");
        internal static readonly nint SetPageZoom = Rt.Sel("setPageZoom:");
        internal static readonly nint LoadRequest = Rt.Sel("loadRequest:");
        internal static readonly nint LoadFileUrlAllowingReadAccessToUrl = Rt.Sel("loadFileURL:allowingReadAccessToURL:");
        internal static readonly nint LoadHtmlStringBaseUrl = Rt.Sel("loadHTMLString:baseURL:");
        internal static readonly nint GoBack = Rt.Sel("goBack");
        internal static readonly nint GoForward = Rt.Sel("goForward");
        internal static readonly nint Reload = Rt.Sel("reload");
        internal static readonly nint StopLoading = Rt.Sel("stopLoading");
        internal static readonly nint CanGoBack = Rt.Sel("canGoBack");
        internal static readonly nint CanGoForward = Rt.Sel("canGoForward");
        internal static readonly nint Title = Rt.Sel("title");
        internal static readonly nint EvaluateJavaScriptCompletionHandler = Rt.Sel("evaluateJavaScript:completionHandler:");
        internal static readonly nint AddObserverForKeyPathOptionsContext = Rt.Sel("addObserver:forKeyPath:options:context:");
        internal static readonly nint RemoveObserverForKeyPath = Rt.Sel("removeObserver:forKeyPath:");

        internal static readonly nint TargetFrame = Rt.Sel("targetFrame");
        internal static readonly nint IsMainFrame = Rt.Sel("isMainFrame");
        internal static readonly nint NavigationType = Rt.Sel("navigationType");
        internal static readonly nint IsForMainFrame = Rt.Sel("isForMainFrame");
        internal static readonly nint Response = Rt.Sel("response");
        internal static readonly nint Body = Rt.Sel("body");
        internal static readonly nint FrameInfo = Rt.Sel("frameInfo");
        internal static readonly nint SecurityOrigin = Rt.Sel("securityOrigin");
        internal static readonly nint AllowsMultipleSelection = Rt.Sel("allowsMultipleSelection");
        internal static readonly nint AllowsDirectories = Rt.Sel("allowsDirectories");

        internal static readonly nint SetMessageText = Rt.Sel("setMessageText:");
        internal static readonly nint SetInformativeText = Rt.Sel("setInformativeText:");
        internal static readonly nint AddButtonWithTitle = Rt.Sel("addButtonWithTitle:");
        internal static readonly nint RunModal = Rt.Sel("runModal");
        internal static readonly nint SetAccessoryView = Rt.Sel("setAccessoryView:");
        internal static readonly nint SetStringValue = Rt.Sel("setStringValue:");
        internal static readonly nint StringValue = Rt.Sel("stringValue");
        internal static readonly nint OpenPanel = Rt.Sel("openPanel");
        internal static readonly nint SetCanChooseFiles = Rt.Sel("setCanChooseFiles:");
        internal static readonly nint SetCanChooseDirectories = Rt.Sel("setCanChooseDirectories:");
        internal static readonly nint SetAllowsMultipleSelection = Rt.Sel("setAllowsMultipleSelection:");
        internal static readonly nint Urls = Rt.Sel("URLs");

        internal static readonly nint RootViewController = Rt.Sel("rootViewController");
        internal static readonly nint View = Rt.Sel("view");
        internal static readonly nint InsertSubviewAtIndex = Rt.Sel("insertSubview:atIndex:");
        internal static readonly nint PresentedViewController = Rt.Sel("presentedViewController");
        internal static readonly nint PresentViewControllerAnimatedCompletion = Rt.Sel("presentViewController:animated:completion:");
        internal static readonly nint DismissViewControllerAnimatedCompletion = Rt.Sel("dismissViewControllerAnimated:completion:");
        internal static readonly nint AlertControllerWithTitleMessagePreferredStyle = Rt.Sel("alertControllerWithTitle:message:preferredStyle:");
        internal static readonly nint ActionWithTitleStyleHandler = Rt.Sel("actionWithTitle:style:handler:");
        internal static readonly nint AddAction = Rt.Sel("addAction:");
        internal static readonly nint AddTextFieldWithConfigurationHandler = Rt.Sel("addTextFieldWithConfigurationHandler:");
        internal static readonly nint TextFields = Rt.Sel("textFields");
        internal static readonly nint Text = Rt.Sel("text");
        internal static readonly nint SetText = Rt.Sel("setText:");
    }

    // ---- Classes defined at run time -----------------------------------------------------------------

    private static readonly Lock s_classGate = new();
    private static bool s_classesRegistered;
    private static nint s_webViewClass;
    private static nint s_webViewSuperclass;
    private static nint s_clipViewClass;
    private static nint s_clipViewSuperclass;
    private static nint s_delegateClass;

    /// <summary>Live instances by their delegate object and by their web view, for the callbacks to find their owner.</summary>
    private static readonly Dictionary<nint, WKWebViewInstance> s_byDelegate = [];
    private static readonly Dictionary<nint, WKWebViewInstance> s_byWebView = [];

    private static void EnsureClasses()
    {
        lock (s_classGate)
        {
            if (s_classesRegistered)
                return;

            NativeLibrary.Load(WebKitPath);

            // The web view: on macOS a WKWebView that can drop its context menu.
            bool ios = OperatingSystem.IsIOS();
            s_webViewSuperclass = Rt.Class("WKWebView");
            nint webView = ios ? 0 : Rt.DefineClass(s_webViewSuperclass, "FujuWKWebView");
            if (webView != 0)
            {
                Rt.AddMethod(webView, "willOpenMenu:withEvent:", (delegate* unmanaged<nint, nint, nint, nint, void>)&WebViewWillOpenMenu, "v@:@@");
                Rt.RegisterClass(webView);
                s_webViewClass = webView;
            }
            else
            {
                s_webViewClass = ios ? s_webViewSuperclass : Rt.Class("FujuWKWebView");
            }

            // The clip view: a clipping view; on macOS a flipped NSView whose key events stop here instead of reaching
            // the Fuju view, on iOS a UIView.
            s_clipViewSuperclass = Rt.Class(ios ? "UIView" : "NSView");
            nint clip = Rt.DefineClass(s_clipViewSuperclass, "FujuWebViewClipView");
            if (clip != 0)
            {
                if (!ios)
                {
                    Rt.AddMethod(clip, "isFlipped", (delegate* unmanaged<nint, nint, byte>)&ClipIsFlipped, "B@:");
                    Rt.AddMethod(clip, "keyDown:", (delegate* unmanaged<nint, nint, nint, void>)&ClipSwallowEvent, "v@:@");
                    Rt.AddMethod(clip, "keyUp:", (delegate* unmanaged<nint, nint, nint, void>)&ClipSwallowEvent, "v@:@");
                }

                Rt.RegisterClass(clip);
                s_clipViewClass = clip;
            }
            else
            {
                s_clipViewClass = Rt.Class("FujuWebViewClipView");
            }

            // The delegate: navigation, UI, script messages and key-value observation for one web view.
            nint del = Rt.DefineClass(Rt.Class("NSObject"), "FujuWKWebViewDelegate");
            if (del != 0)
            {
                Rt.AddProtocol(del, "WKNavigationDelegate");
                Rt.AddProtocol(del, "WKUIDelegate");
                Rt.AddProtocol(del, "WKScriptMessageHandler");
                Rt.AddMethod(del, "webView:decidePolicyForNavigationAction:decisionHandler:",
                    (delegate* unmanaged<nint, nint, nint, nint, BlockHeader*, void>)&DecidePolicyForNavigationAction, "v@:@@@?");
                Rt.AddMethod(del, "webView:decidePolicyForNavigationResponse:decisionHandler:",
                    (delegate* unmanaged<nint, nint, nint, nint, BlockHeader*, void>)&DecidePolicyForNavigationResponse, "v@:@@@?");
                Rt.AddMethod(del, "webView:didStartProvisionalNavigation:",
                    (delegate* unmanaged<nint, nint, nint, nint, void>)&DidStartProvisionalNavigation, "v@:@@");
                Rt.AddMethod(del, "webView:didCommitNavigation:",
                    (delegate* unmanaged<nint, nint, nint, nint, void>)&DidCommitNavigation, "v@:@@");
                Rt.AddMethod(del, "webView:didFinishNavigation:",
                    (delegate* unmanaged<nint, nint, nint, nint, void>)&DidFinishNavigation, "v@:@@");
                Rt.AddMethod(del, "webView:didFailNavigation:withError:",
                    (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DidFailNavigation, "v@:@@@");
                Rt.AddMethod(del, "webView:didFailProvisionalNavigation:withError:",
                    (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DidFailNavigation, "v@:@@@");
                Rt.AddMethod(del, "webViewWebContentProcessDidTerminate:",
                    (delegate* unmanaged<nint, nint, nint, void>)&WebContentProcessDidTerminate, "v@:@");
                Rt.AddMethod(del, "webView:createWebViewWithConfiguration:forNavigationAction:windowFeatures:",
                    (delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)&CreateWebView, "@@:@@@@");
                if (ios)
                {
                    Rt.AddMethod(del, "webView:runJavaScriptAlertPanelWithMessage:initiatedByFrame:completionHandler:",
                        (delegate* unmanaged<nint, nint, nint, nint, nint, BlockHeader*, void>)&RunAlertController, "v@:@@@@?");
                    Rt.AddMethod(del, "webView:runJavaScriptConfirmPanelWithMessage:initiatedByFrame:completionHandler:",
                        (delegate* unmanaged<nint, nint, nint, nint, nint, BlockHeader*, void>)&RunConfirmController, "v@:@@@@?");
                    Rt.AddMethod(del, "webView:runJavaScriptTextInputPanelWithPrompt:defaultText:initiatedByFrame:completionHandler:",
                        (delegate* unmanaged<nint, nint, nint, nint, nint, nint, BlockHeader*, void>)&RunTextInputController, "v@:@@@@@?");
                }
                else
                {
                    Rt.AddMethod(del, "webView:runJavaScriptAlertPanelWithMessage:initiatedByFrame:completionHandler:",
                        (delegate* unmanaged<nint, nint, nint, nint, nint, BlockHeader*, void>)&RunAlertPanel, "v@:@@@@?");
                    Rt.AddMethod(del, "webView:runJavaScriptConfirmPanelWithMessage:initiatedByFrame:completionHandler:",
                        (delegate* unmanaged<nint, nint, nint, nint, nint, BlockHeader*, void>)&RunConfirmPanel, "v@:@@@@?");
                    Rt.AddMethod(del, "webView:runJavaScriptTextInputPanelWithPrompt:defaultText:initiatedByFrame:completionHandler:",
                        (delegate* unmanaged<nint, nint, nint, nint, nint, nint, BlockHeader*, void>)&RunTextInputPanel, "v@:@@@@@?");
                    Rt.AddMethod(del, "webView:runOpenPanelWithParameters:initiatedByFrame:completionHandler:",
                        (delegate* unmanaged<nint, nint, nint, nint, nint, BlockHeader*, void>)&RunOpenPanel, "v@:@@@@?");
                }

                Rt.AddMethod(del, "userContentController:didReceiveScriptMessage:",
                    (delegate* unmanaged<nint, nint, nint, nint, void>)&DidReceiveScriptMessage, "v@:@@");
                Rt.AddMethod(del, "observeValueForKeyPath:ofObject:change:context:",
                    (delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&ObserveValue, "v@:@@@^v");
                Rt.RegisterClass(del);
                s_delegateClass = del;
            }
            else
            {
                s_delegateClass = Rt.Class("FujuWKWebViewDelegate");
            }

            s_classesRegistered = true;
        }
    }

    private static WKWebViewInstance? ByDelegate(nint self) =>
        s_byDelegate.TryGetValue(self, out WKWebViewInstance? instance) && !instance.IsDisposed ? instance : null;

    // Calls a block received from WebKit. Each block type has its own invoke signature.
    private static void InvokeBlock(BlockHeader* block) =>
        ((delegate* unmanaged<BlockHeader*, void>)block->Invoke)(block);

    private static void InvokeBlock(BlockHeader* block, nint argument) =>
        ((delegate* unmanaged<BlockHeader*, nint, void>)block->Invoke)(block, argument);

    private static void InvokeBlock(BlockHeader* block, byte argument) =>
        ((delegate* unmanaged<BlockHeader*, byte, void>)block->Invoke)(block, argument);

    /// <summary>
    /// Hands an exception thrown by application code inside a WebKit callback to the UI thread's synchronization
    /// context, where it surfaces like an exception from an asynchronous event handler; it must not unwind into WebKit.
    /// </summary>
    private static void Report(Exception exception)
    {
        ExceptionDispatchInfo info = ExceptionDispatchInfo.Capture(exception);
        if (SynchronizationContext.Current is { } context)
            context.Post(static state => ((ExceptionDispatchInfo)state!).Throw(), info);
        else
            Debug.WriteLine(exception);
    }

    [UnmanagedCallersOnly]
    private static void WebViewWillOpenMenu(nint self, nint cmd, nint menu, nint ev)
    {
        try
        {
            if (s_byWebView.TryGetValue(self, out WKWebViewInstance? instance) && !instance.ContextMenusEnabled)
            {
                M.Void(menu, Sel.RemoveAllItems);
                return;
            }

            M.SuperVoid(self, s_webViewSuperclass, cmd, menu, ev);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static byte ClipIsFlipped(nint self, nint cmd) => 1;

    [UnmanagedCallersOnly]
    private static void ClipSwallowEvent(nint self, nint cmd, nint ev)
    {
        // A key the page did not handle comes back up the responder chain. It belongs to the page, not to whatever
        // Fuju control had the focus before the page took it, so it stops here.
    }

    [UnmanagedCallersOnly]
    private static void DecidePolicyForNavigationAction(nint self, nint cmd, nint webView, nint action, BlockHeader* decisionHandler)
    {
        const nint WKNavigationActionPolicyCancel = 0;
        const nint WKNavigationActionPolicyAllow = 1;
        nint policy = WKNavigationActionPolicyAllow;
        try
        {
            if (ByDelegate(self) is { } instance && !instance.AllowNavigation(action))
                policy = WKNavigationActionPolicyCancel;
        }
        catch (Exception e)
        {
            Report(e);
        }
        finally
        {
            InvokeBlock(decisionHandler, policy);
        }
    }

    [UnmanagedCallersOnly]
    private static void DecidePolicyForNavigationResponse(nint self, nint cmd, nint webView, nint response, BlockHeader* decisionHandler)
    {
        const nint WKNavigationResponsePolicyAllow = 1;
        try
        {
            ByDelegate(self)?.OnNavigationResponse(response);
        }
        catch (Exception e)
        {
            Report(e);
        }
        finally
        {
            InvokeBlock(decisionHandler, WKNavigationResponsePolicyAllow);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidStartProvisionalNavigation(nint self, nint cmd, nint webView, nint navigation)
    {
        try
        {
            ByDelegate(self)?.OnProvisionalStarted();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidCommitNavigation(nint self, nint cmd, nint webView, nint navigation)
    {
        try
        {
            ByDelegate(self)?.OnCommitted();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidFinishNavigation(nint self, nint cmd, nint webView, nint navigation)
    {
        try
        {
            ByDelegate(self)?.OnFinished(error: 0);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidFailNavigation(nint self, nint cmd, nint webView, nint navigation, nint error)
    {
        try
        {
            ByDelegate(self)?.OnFinished(error);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void WebContentProcessDidTerminate(nint self, nint cmd, nint webView)
    {
        try
        {
            ByDelegate(self)?.OnContentProcessTerminated();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static nint CreateWebView(nint self, nint cmd, nint webView, nint configuration, nint action, nint features)
    {
        try
        {
            ByDelegate(self)?.OnNewWindowRequested(action);
        }
        catch (Exception e)
        {
            Report(e);
        }

        return 0; // The request is handled by the host or loaded in this web view; WebKit never gets a new one.
    }

    [UnmanagedCallersOnly]
    private static void RunAlertPanel(nint self, nint cmd, nint webView, nint message, nint frame, BlockHeader* completion)
    {
        try
        {
            if (ByDelegate(self) is not null)
                Dialogs.Alert(ToManagedString(message) ?? string.Empty, FrameOriginText(frame));
        }
        catch (Exception e)
        {
            Report(e);
        }
        finally
        {
            InvokeBlock(completion);
        }
    }

    [UnmanagedCallersOnly]
    private static void RunConfirmPanel(nint self, nint cmd, nint webView, nint message, nint frame, BlockHeader* completion)
    {
        bool result = false;
        try
        {
            if (ByDelegate(self) is not null)
                result = Dialogs.Confirm(ToManagedString(message) ?? string.Empty, FrameOriginText(frame));
        }
        catch (Exception e)
        {
            Report(e);
        }
        finally
        {
            InvokeBlock(completion, result ? (byte)1 : (byte)0);
        }
    }

    [UnmanagedCallersOnly]
    private static void RunTextInputPanel(nint self, nint cmd, nint webView, nint prompt, nint defaultText, nint frame, BlockHeader* completion)
    {
        nint result = 0;
        try
        {
            if (ByDelegate(self) is not null)
            {
                string? text = Dialogs.Prompt(ToManagedString(prompt) ?? string.Empty, ToManagedString(defaultText), FrameOriginText(frame));
                if (text is not null)
                    result = NewString(text);
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
        finally
        {
            InvokeBlock(completion, result);
            Rt.Release(result);
        }
    }

    [UnmanagedCallersOnly]
    private static void RunOpenPanel(nint self, nint cmd, nint webView, nint parameters, nint frame, BlockHeader* completion)
    {
        nint urls = 0;
        try
        {
            if (ByDelegate(self) is not null)
                urls = Dialogs.OpenFiles(parameters);
        }
        catch (Exception e)
        {
            Report(e);
        }
        finally
        {
            InvokeBlock(completion, urls);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidReceiveScriptMessage(nint self, nint cmd, nint controller, nint message)
    {
        try
        {
            ByDelegate(self)?.OnScriptMessage(message);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ObserveValue(nint self, nint cmd, nint keyPath, nint obj, nint change, nint context)
    {
        try
        {
            ByDelegate(self)?.OnObservedValueChanged(ToManagedString(keyPath));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    // ---- Script completion blocks --------------------------------------------------------------------

    /// <summary>A heap block of type <c>void (^)(id, NSError *)</c> that completes one script evaluation.</summary>
    private static class ScriptBlocks
    {
        private const int HasCopyDispose = 1 << 25;
        private const int HasSignature = 1 << 30;

        [StructLayout(LayoutKind.Sequential)]
        private struct Literal
        {
            public void* Isa;
            public int Flags;
            public int Reserved;
            public void* Invoke;
            public Descriptor* Descriptor;
            public nint Handle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Descriptor
        {
            public nuint Reserved;
            public nuint Size;
            public void* Copy;
            public void* Dispose;
            public byte* Signature;
        }

        private static Descriptor* s_descriptor;

        internal static void* Create(ScriptCompletion state)
        {
            if (s_descriptor == null)
            {
                ReadOnlySpan<byte> signature = "v24@?0@8@16"u8;
                var descriptor = (Descriptor*)NativeMemory.Alloc((nuint)sizeof(Descriptor));
                descriptor->Reserved = 0;
                descriptor->Size = (nuint)sizeof(Literal);
                descriptor->Copy = (delegate* unmanaged<Literal*, Literal*, void>)&Copy;
                descriptor->Dispose = (delegate* unmanaged<Literal*, void>)&Dispose;
                byte* text = (byte*)NativeMemory.Alloc((nuint)signature.Length + 1);
                signature.CopyTo(new Span<byte>(text, signature.Length));
                text[signature.Length] = 0;
                descriptor->Signature = text;
                s_descriptor = descriptor;
            }

            Literal* literal = (Literal*)NativeMemory.Alloc((nuint)sizeof(Literal));
            literal->Isa = Rt.StackBlockClass;
            literal->Flags = HasCopyDispose | HasSignature;
            literal->Reserved = 0;
            literal->Invoke = (delegate* unmanaged<Literal*, nint, nint, void>)&Invoke;
            literal->Descriptor = s_descriptor;
            literal->Handle = GCHandle.ToIntPtr(GCHandle.Alloc(state));
            void* heap = Rt.BlockCopy(literal);
            NativeMemory.Free(literal); // The handle now belongs to the heap block, which frees it when it is disposed.
            return heap;
        }

        [UnmanagedCallersOnly]
        private static void Copy(Literal* destination, Literal* source)
        {
        }

        [UnmanagedCallersOnly]
        private static void Dispose(Literal* block)
        {
            nint handle = block->Handle;
            block->Handle = 0;
            if (handle != 0)
                GCHandle.FromIntPtr(handle).Free();
        }

        [UnmanagedCallersOnly]
        private static void Invoke(Literal* block, nint result, nint error)
        {
            try
            {
                if (block->Handle != 0 && GCHandle.FromIntPtr(block->Handle).Target is ScriptCompletion completion)
                    completion.Complete(result, error);
            }
            catch (Exception e)
            {
                Report(e);
            }
        }
    }

    private sealed class ScriptCompletion(TaskCompletionSource<string?> tcs, CancellationToken token)
    {
        private CancellationTokenRegistration _registration = token.CanBeCanceled
            ? token.Register(static state => ((TaskCompletionSource<string?>)state!).TrySetCanceled(), tcs)
            : default;

        internal void Complete(nint result, nint error)
        {
            _registration.Dispose();
            if (error != 0)
            {
                // WKErrorJavaScriptResultTypeIsUnsupported: the value exists but has no JSON form here (a DOM node,
                // a function); WebView2 reports such values as an empty object.
                const nint WKErrorJavaScriptResultTypeIsUnsupported = 5;
                tcs.TrySetResult(M.Long(error, Sel.Code) == WKErrorJavaScriptResultTypeIsUnsupported ? "{}" : "null");
                return;
            }

            tcs.TrySetResult(ToJson(result));
        }

        internal void Abandon()
        {
            _registration.Dispose();
            tcs.TrySetResult(null);
        }
    }

    // ---- Foundation helpers --------------------------------------------------------------------------

    private static nint NewString(string text)
    {
        fixed (char* chars = text)
            return M.Id(M.Id(Rt.Class("NSString"), Sel.Alloc), Sel.InitWithCharactersLength, chars, (nuint)text.Length);
    }

    private static string? ToManagedString(nint nsString)
    {
        if (nsString == 0)
            return null;
        nuint length = M.ULong(nsString, Sel.Length);
        if (length == 0)
            return string.Empty;
        string result = new('\0', checked((int)length));
        fixed (char* chars = result)
        {
            NSRange range = new() { Location = 0, Length = length };
            ((delegate* unmanaged<nint, nint, char*, NSRange, void>)Rt.Send)(nsString, Sel.GetCharactersRange, chars, range);
        }

        return result;
    }

    private static bool IsKind(nint obj, string className) =>
        obj != 0 && M.Bool(obj, Sel.IsKindOfClass, Rt.Class(className)) != 0;

    private static bool Responds(nint obj, nint selector) =>
        obj != 0 && M.Bool(obj, Sel.RespondsToSelector, selector) != 0;

    /// <summary>The JSON text of a value WebKit returned from script, as WebView2's <c>ExecuteScript</c> reports it.</summary>
    private static string ToJson(nint value)
    {
        if (value == 0 || IsKind(value, "NSNull"))
            return "null";

        nint serialization = Rt.Class("NSJSONSerialization");
        bool collection = IsKind(value, "NSArray") || IsKind(value, "NSDictionary");
        if (!collection && IsKind(value, "NSString"))
            return WebViewBridge.QuoteJson(ToManagedString(value) ?? string.Empty);

        if (collection ? M.Bool(serialization, Sel.IsValidJsonObject, value) != 0 : IsKind(value, "NSNumber"))
        {
            const nuint NSJSONWritingFragmentsAllowed = 1 << 2;
            const nuint NSJSONWritingWithoutEscapingSlashes = 1 << 3;
            nint error = 0;
            nint data = M.Id(serialization, Sel.DataWithJsonObjectOptionsError, value,
                NSJSONWritingFragmentsAllowed | NSJSONWritingWithoutEscapingSlashes, &error);
            if (data != 0)
            {
                const nuint NSUTF8StringEncoding = 4;
                nint text = M.Id(M.Id(Rt.Class("NSString"), Sel.Alloc), Sel.InitWithDataEncoding, data, NSUTF8StringEncoding);
                try
                {
                    if (ToManagedString(text) is { } json)
                        return json;
                }
                finally
                {
                    Rt.Release(text);
                }
            }
        }

        // A date or another value without a JSON form: its description, as a string.
        return WebViewBridge.QuoteJson(ToManagedString(M.Id(value, Sel.Description)) ?? string.Empty);
    }

    private static Uri? ToUri(nint nsUrl)
    {
        if (nsUrl == 0)
            return null;
        string? raw = ToManagedString(M.Id(nsUrl, Sel.AbsoluteString));
        return !string.IsNullOrEmpty(raw) && Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    private static string? FrameOriginText(nint frame)
    {
        if (frame == 0)
            return null;
        Uri? uri = ToUri(M.Id(M.Id(frame, Sel.Request), Sel.Url));
        if (uri is null || !uri.IsAbsoluteUri || string.IsNullOrEmpty(uri.Host))
            return null;
        return uri.IsDefaultPort ? $"{uri.Scheme}://{uri.Host}" : $"{uri.Scheme}://{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    // ---- Panels for page dialogs ---------------------------------------------------------------------

    private static class Dialogs
    {
        private const nint NSAlertFirstButtonReturn = 1000;
        private const nint NSModalResponseOK = 1;

        internal static void Alert(string message, string? origin)
        {
            nint alert = NewAlert(message, origin);
            try
            {
                AddButton(alert, "OK");
                _ = M.Long(alert, Sel.RunModal);
            }
            finally
            {
                Rt.Release(alert);
            }
        }

        internal static bool Confirm(string message, string? origin)
        {
            nint alert = NewAlert(message, origin);
            try
            {
                AddButton(alert, "OK");
                AddButton(alert, "Cancel");
                return M.Long(alert, Sel.RunModal) == NSAlertFirstButtonReturn;
            }
            finally
            {
                Rt.Release(alert);
            }
        }

        internal static string? Prompt(string message, string? defaultText, string? origin)
        {
            nint alert = NewAlert(message, origin);
            nint field = M.Id(M.Id(Rt.Class("NSTextField"), Sel.Alloc), Sel.InitWithFrame, new CGRect(0, 0, 260, 24));
            try
            {
                if (!string.IsNullOrEmpty(defaultText))
                {
                    nint value = NewString(defaultText);
                    M.Void(field, Sel.SetStringValue, value);
                    Rt.Release(value);
                }

                M.Void(alert, Sel.SetAccessoryView, field);
                AddButton(alert, "OK");
                AddButton(alert, "Cancel");
                M.Void(M.Id(alert, Sel.Window), Rt.Sel("setInitialFirstResponder:"), field);
                return M.Long(alert, Sel.RunModal) == NSAlertFirstButtonReturn
                    ? ToManagedString(M.Id(field, Sel.StringValue)) ?? string.Empty
                    : null;
            }
            finally
            {
                Rt.Release(field);
                Rt.Release(alert);
            }
        }

        /// <summary>Runs an open panel for a file input; the URLs chosen (autoreleased by the panel), or nil.</summary>
        internal static nint OpenFiles(nint parameters)
        {
            nint panel = M.Id(Rt.Class("NSOpenPanel"), Sel.OpenPanel);
            bool directories = Responds(parameters, Sel.AllowsDirectories) && M.Bool(parameters, Sel.AllowsDirectories) != 0;
            M.Void(panel, Sel.SetCanChooseFiles, (byte)1);
            M.Void(panel, Sel.SetCanChooseDirectories, directories ? (byte)1 : (byte)0);
            M.Void(panel, Sel.SetAllowsMultipleSelection, M.Bool(parameters, Sel.AllowsMultipleSelection));
            return M.Long(panel, Sel.RunModal) == NSModalResponseOK ? M.Id(panel, Sel.Urls) : 0;
        }

        private static nint NewAlert(string message, string? origin)
        {
            nint alert = M.Id(M.Id(Rt.Class("NSAlert"), Sel.Alloc), Sel.Init);
            nint title = NewString(origin ?? message);
            M.Void(alert, Sel.SetMessageText, title);
            Rt.Release(title);
            if (origin is not null)
            {
                nint text = NewString(message);
                M.Void(alert, Sel.SetInformativeText, text);
                Rt.Release(text);
            }

            return alert;
        }

        private static void AddButton(nint alert, string title)
        {
            nint text = NewString(title);
            _ = M.Id(alert, Sel.AddButtonWithTitle, text);
            Rt.Release(text);
        }
    }

    // ---- The instance --------------------------------------------------------------------------------

    private static readonly string[] s_observedKeyPaths = ["title", "canGoBack", "canGoForward"];

    private sealed partial class WKWebViewInstance : IClippedWebViewInstance
    {
        private readonly WebViewOptions _options;
        private readonly IWebViewCallbacks _callbacks;
        private readonly List<ScriptCompletion> _pendingScripts = [];

        private nint _hostView;
        private nint _clipView;
        private nint _webView;
        private nint _delegate;
        private nint _contentController;
        private bool _observing;

        private Rect _viewportBounds;
        private Rect _visibleClipBounds;
        private float _scale = 1;
        private bool _visible = true;

        private bool _expectingInlineHtml;
        private string? _lastHtml;
        private bool _provisionalInFlight;
        private bool _userStopped;
        private int _statusCode;
        private string _lastTitle = string.Empty;
        private bool _lastCanGoBack;
        private bool _lastCanGoForward;

        public WKWebViewInstance(nint nativeWindow, WebViewOptions options, IWebViewCallbacks callbacks)
        {
            _options = options;
            _callbacks = callbacks;
            EnsureClasses();

            // macOS: the Fuju view in the NSWindow. iOS: the Fuju view, the root view controller's of the UIWindow.
            _hostView = OperatingSystem.IsIOS()
                ? M.Id(M.Id(nativeWindow, Sel.RootViewController), Sel.View)
                : FindFujuView(M.Id(nativeWindow, Sel.ContentView));
            if (_hostView == 0)
                throw new InvalidOperationException("The host window has no content view.");

            nint configuration = M.Id(M.Id(Rt.Class("WKWebViewConfiguration"), Sel.Alloc), Sel.Init);
            try
            {
                ConfigureDataStore(configuration, options.UserDataFolder);
                ConfigureScripting(configuration, options.EnableJavaScript);

                _delegate = M.Id(M.Id(s_delegateClass, Sel.Alloc), Sel.Init);
                _contentController = Rt.Retain(M.Id(configuration, Sel.UserContentController));
                nint handlerName = NewString(WebViewBridge.HandlerName);
                M.Void(_contentController, Sel.AddScriptMessageHandlerName, _delegate, handlerName);
                Rt.Release(handlerName);

                nint source = NewString(WebViewBridge.Script);
                const nint WKUserScriptInjectionTimeAtDocumentStart = 0;
                nint userScript = M.Id(M.Id(Rt.Class("WKUserScript"), Sel.Alloc), Sel.InitWithSourceInjectionTimeForMainFrameOnly,
                    source, WKUserScriptInjectionTimeAtDocumentStart, (byte)1);
                M.Void(_contentController, Sel.AddUserScript, userScript);
                Rt.Release(userScript);
                Rt.Release(source);

                _clipView = M.Id(M.Id(s_clipViewClass, Sel.Alloc), Sel.InitWithFrame, new CGRect(0, 0, 0, 0));
                if (Responds(_clipView, Sel.SetWantsLayer))
                    M.Void(_clipView, Sel.SetWantsLayer, (byte)1);
                if (Responds(_clipView, Sel.SetClipsToBounds))
                    M.Void(_clipView, Sel.SetClipsToBounds, (byte)1);
                M.Void(M.Id(_clipView, Sel.Layer), Sel.SetMasksToBounds, (byte)1);
                M.Void(_clipView, Sel.SetHidden, (byte)1);

                _webView = M.Id(M.Id(s_webViewClass, Sel.Alloc), Sel.InitWithFrameConfiguration, new CGRect(0, 0, 0, 0), configuration);
                if (_webView == 0)
                    throw new InvalidOperationException("WebKit could not create a WKWebView.");
            }
            catch
            {
                Rt.Release(configuration);
                Teardown();
                throw;
            }

            Rt.Release(configuration);
            s_byDelegate[_delegate] = this;
            s_byWebView[_webView] = this;

            M.Void(_webView, Sel.SetNavigationDelegate, _delegate);
            M.Void(_webView, Sel.SetUiDelegate, _delegate);
            M.Void(_webView, Sel.SetAllowsBackForwardNavigationGestures, (byte)1);
            if (Responds(_webView, Sel.SetAllowsMagnification))
                M.Void(_webView, Sel.SetAllowsMagnification, (byte)1);
            if (!string.IsNullOrEmpty(options.UserAgent))
            {
                nint agent = NewString(options.UserAgent);
                M.Void(_webView, Sel.SetCustomUserAgent, agent);
                Rt.Release(agent);
            }

            ConfigureDevTools(options.EnableDevTools);

            for (int i = 0; i < s_observedKeyPaths.Length; i++)
            {
                nint keyPath = NewString(s_observedKeyPaths[i]);
                const nuint NSKeyValueObservingOptionNew = 1;
                M.Void(_webView, Sel.AddObserverForKeyPathOptionsContext, _delegate, keyPath, NSKeyValueObservingOptionNew, 0);
                Rt.Release(keyPath);
            }

            _observing = true;

            M.Void(_clipView, Sel.AddSubview, _webView);
            if (OperatingSystem.IsIOS())
                M.Void(_hostView, Sel.InsertSubviewAtIndex, _clipView, (nint)0); // Below the popups, which are views above it.
            else
                M.Void(_hostView, Sel.AddSubview, _clipView);
        }

        public WebViewBackendKind BackendKind => WebViewBackendKind.WKWebView;

        internal bool IsDisposed { get; private set; }

        internal bool ContextMenusEnabled => _options.EnableContextMenus;

        public void Navigate(Uri uri)
        {
            ArgumentNullException.ThrowIfNull(uri);
            if (IsDisposed)
                return;

            _expectingInlineHtml = false;
            _lastHtml = null;
            _userStopped = false;

            if (uri.IsAbsoluteUri && uri.IsFile)
            {
                string path = uri.LocalPath;
                string access = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
                nint pathString = NewString(path);
                nint accessString = NewString(access);
                nint fileUrl = M.Id(Rt.Class("NSURL"), Sel.FileUrlWithPath, pathString);
                nint accessUrl = M.Id(Rt.Class("NSURL"), Sel.FileUrlWithPath, accessString);
                _ = M.Id(_webView, Sel.LoadFileUrlAllowingReadAccessToUrl, fileUrl, accessUrl);
                Rt.Release(pathString);
                Rt.Release(accessString);
                return;
            }

            string target = uri.IsAbsoluteUri ? uri.AbsoluteUri : uri.OriginalString;
            nint text = NewString(target);
            nint url = M.Id(Rt.Class("NSURL"), Sel.UrlWithString, text);
            Rt.Release(text);
            if (url == 0)
            {
                _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(uri, false, 0, $"'{target}' is not a URL WebKit accepts."));
                return;
            }

            nint request = M.Id(Rt.Class("NSURLRequest"), Sel.RequestWithUrl, url);
            _ = M.Id(_webView, Sel.LoadRequest, request);
        }

        public void NavigateToString(string html)
        {
            ArgumentNullException.ThrowIfNull(html);
            if (IsDisposed)
                return;

            _expectingInlineHtml = true;
            _lastHtml = html;
            _userStopped = false;
            nint text = NewString(html);
            _ = M.Id(_webView, Sel.LoadHtmlStringBaseUrl, text, 0);
            Rt.Release(text);
        }

        public void GoBack()
        {
            if (!IsDisposed)
                _ = M.Id(_webView, Sel.GoBack);
        }

        public void GoForward()
        {
            if (!IsDisposed)
                _ = M.Id(_webView, Sel.GoForward);
        }

        public void Reload()
        {
            if (IsDisposed)
                return;

            _userStopped = false;
            // An inline document has no URL to reload from; WebKit would show an empty page. Load it again instead.
            if (_lastHtml is { } html && IsBlank(ToUri(M.Id(_webView, Sel.Url))))
            {
                NavigateToString(html);
                return;
            }

            _ = M.Id(_webView, Sel.Reload);
        }

        public void Stop()
        {
            if (IsDisposed)
                return;
            _userStopped = true;
            M.Void(_webView, Sel.StopLoading);
        }

        public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(script);
            if (IsDisposed)
                return Task.FromResult<string?>(null);
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<string?>(cancellationToken);

            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new ScriptCompletion(tcs, cancellationToken);
            _pendingScripts.Add(completion);
            _ = tcs.Task.ContinueWith(
                static (_, state) =>
                {
                    var (owner, done) = ((WKWebViewInstance, ScriptCompletion))state!;
                    owner._pendingScripts.Remove(done);
                },
                (this, completion),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            nint source = NewString(script);
            void* block = ScriptBlocks.Create(completion);
            try
            {
                M.Void(_webView, Sel.EvaluateJavaScriptCompletionHandler, source, block);
            }
            finally
            {
                Rt.BlockRelease(block); // WebKit keeps its own copy until it calls it.
                Rt.Release(source);
            }

            return tcs.Task;
        }

        public void PostWebMessage(string message)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (IsDisposed)
                return;

            nint source = NewString(WebViewBridge.PostMessageScript(message));
            M.Void(_webView, Sel.EvaluateJavaScriptCompletionHandler, source, (void*)null);
            Rt.Release(source);
        }

        public void SetBounds(Rect logicalBounds, float scale) =>
            SetClippedBounds(logicalBounds, logicalBounds, scale);

        public void SetClippedBounds(Rect viewportBounds, Rect visibleClipBounds, float scale)
        {
            if (IsDisposed)
                return;
            _viewportBounds = viewportBounds;
            _visibleClipBounds = visibleClipBounds;
            _scale = scale > 0 && float.IsFinite(scale) ? scale : 1;
            ApplyGeometryAndVisibility();
        }

        public void SetVisible(bool visible)
        {
            if (IsDisposed)
                return;
            _visible = visible;
            ApplyGeometryAndVisibility();
        }

        public void SetZoomFactor(double zoomFactor)
        {
            if (IsDisposed || !(zoomFactor > 0) || !double.IsFinite(zoomFactor))
                return;
            if (Responds(_webView, Sel.SetPageZoom))
                M.Void(_webView, Sel.SetPageZoom, zoomFactor);
        }

        public void Dispose()
        {
            if (IsDisposed)
                return;
            IsDisposed = true;

            for (int i = _pendingScripts.Count - 1; i >= 0; i--)
                _pendingScripts[i].Abandon();
            _pendingScripts.Clear();

            Teardown();
        }

        private void Teardown()
        {
            IsDisposed = true;
            CloseAlerts();
            if (_webView != 0)
            {
                GiveKeyboardBack();
                if (_observing)
                {
                    for (int i = 0; i < s_observedKeyPaths.Length; i++)
                    {
                        nint keyPath = NewString(s_observedKeyPaths[i]);
                        M.Void(_webView, Sel.RemoveObserverForKeyPath, _delegate, keyPath);
                        Rt.Release(keyPath);
                    }

                    _observing = false;
                }

                M.Void(_webView, Sel.StopLoading);
                M.Void(_webView, Sel.SetNavigationDelegate, (nint)0); // nint: a bare 0 would pick the byte overload.
                M.Void(_webView, Sel.SetUiDelegate, (nint)0);
                M.Void(_webView, Sel.RemoveFromSuperview);
                s_byWebView.Remove(_webView);
                Rt.Release(_webView);
                _webView = 0;
            }

            if (_contentController != 0)
            {
                nint handlerName = NewString(WebViewBridge.HandlerName);
                M.Void(_contentController, Sel.RemoveScriptMessageHandlerForName, handlerName);
                Rt.Release(handlerName);
                M.Void(_contentController, Sel.RemoveAllUserScripts);
                Rt.Release(_contentController);
                _contentController = 0;
            }

            if (_clipView != 0)
            {
                M.Void(_clipView, Sel.RemoveFromSuperview);
                Rt.Release(_clipView);
                _clipView = 0;
            }

            if (_delegate != 0)
            {
                s_byDelegate.Remove(_delegate);
                Rt.Release(_delegate);
                _delegate = 0;
            }

            _hostView = 0;
        }

        /// <summary>The page loses the keyboard with its view: the Fuju view has it then, rather than nothing.</summary>
        private void GiveKeyboardBack()
        {
            nint window = OperatingSystem.IsMacOS() ? M.Id(_webView, Sel.Window) : 0;
            if (window == 0)
                return;
            nint responder = M.Id(window, Sel.FirstResponder);
            if (responder != 0 && IsKind(responder, "NSView") && M.Bool(responder, Sel.IsDescendantOf, _webView) != 0)
                _ = M.Bool(window, Sel.MakeFirstResponder, _hostView);
        }

        // ---- Geometry ----

        /// <summary>
        /// An edge at the nearest device pixel, as <c>-[NSView backingAlignedRect:options:]</c> with
        /// <c>NSAlignAllEdgesNearest</c> puts it. A view may stand between two pixels, but WebKit has drawn the page in whole
        /// ones by then, and Core Animation would blur its text to move it by a fraction.
        /// </summary>
        private float Align(float edge) => MathF.Round(edge * _scale) / _scale;

        private Rect Align(Rect bounds)
        {
            float left = Align(bounds.X), top = Align(bounds.Y);
            return new Rect(left, top, Align(bounds.Right) - left, Align(bounds.Bottom) - top);
        }

        private void ApplyGeometryAndVisibility()
        {
            if (_clipView == 0)
                return;

            Rect viewport = Align(_viewportBounds), clip = Align(_visibleClipBounds);
            float left = MathF.Max(viewport.X, clip.X);
            float top = MathF.Max(viewport.Y, clip.Y);
            float right = MathF.Min(viewport.Right, clip.Right);
            float bottom = MathF.Min(viewport.Bottom, clip.Bottom);
            float width = right - left;
            float height = bottom - top;

            if (!_visible || width <= 0 || height <= 0)
            {
                GiveKeyboardBack();
                M.Void(_clipView, Sel.SetHidden, (byte)1);
                return;
            }

            M.Void(_clipView, Sel.SetFrame, new CGRect(left, top, width, height));
            M.Void(_webView, Sel.SetFrame, new CGRect(
                viewport.X - left,
                viewport.Y - top,
                viewport.Width,
                viewport.Height));
            M.Void(_clipView, Sel.SetHidden, (byte)0);
        }

        // ---- Navigation ----

        internal bool AllowNavigation(nint action)
        {
            nint frame = M.Id(action, Sel.TargetFrame);
            if (frame == 0 || M.Bool(frame, Sel.IsMainFrame) == 0)
                return true; // Subframes and new-window requests are not navigations of this view.

            Uri? uri = ToUri(M.Id(M.Id(action, Sel.Request), Sel.Url));
            if (_expectingInlineHtml && IsBlank(uri))
                uri = null;

            const nint WKNavigationTypeOther = -1;
            bool redirected = _provisionalInFlight && M.Long(action, Sel.NavigationType) == WKNavigationTypeOther;
            var args = new WebViewNavigationStartingEventArgs(uri, redirected);
            _callbacks.OnNavigationStarting(args);
            if (!args.Cancel)
                return true;

            _expectingInlineHtml = false;
            _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(uri, false, 0, "The navigation was cancelled."));
            return false;
        }

        internal void OnNavigationResponse(nint response)
        {
            if (M.Bool(response, Sel.IsForMainFrame) == 0)
                return;
            nint urlResponse = M.Id(response, Sel.Response);
            _statusCode = IsKind(urlResponse, "NSHTTPURLResponse") ? (int)M.Long(urlResponse, Sel.StatusCode) : 0;
        }

        internal void OnProvisionalStarted()
        {
            _provisionalInFlight = true;
            _statusCode = 0;
        }

        internal void OnCommitted()
        {
            _provisionalInFlight = false;
            ReportHistory();
        }

        internal void OnFinished(nint error)
        {
            _provisionalInFlight = false;
            Uri? current = ToUri(M.Id(_webView, Sel.Url));
            if (_expectingInlineHtml && IsBlank(current))
                current = null;
            _expectingInlineHtml = false;

            if (error == 0)
            {
                _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(current, true, _statusCode, null));
            }
            else
            {
                // NSURLErrorCancelled: the load was replaced by another one, which reports its own completion, or
                // stopped by Stop (which the node has already accounted for). WebKitErrorFrameLoadInterruptedByPolicyChange:
                // the response was turned into a download or cancelled by policy, also not a failure of this view.
                long code = M.Long(error, Sel.Code);
                string domain = ToManagedString(M.Id(error, Sel.Domain)) ?? string.Empty;
                bool cancelled = (code == -999 && domain == "NSURLErrorDomain") || (code == 102 && domain == "WebKitErrorDomain");
                if (cancelled && !_userStopped)
                {
                    ReportHistory();
                    return;
                }

                string message = ToManagedString(M.Id(error, Sel.LocalizedDescription)) ?? "The page could not be loaded.";
                _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(current, false, _statusCode, message));
            }

            _userStopped = false;
            ReportHistory();
            ReportTitle();
        }

        internal void OnContentProcessTerminated()
        {
            // The page's process crashed or was killed under memory pressure: the view is blank until reloaded.
            _provisionalInFlight = false;
            _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(
                ToUri(M.Id(_webView, Sel.Url)), false, 0, "The web content process terminated."));
            Reload();
        }

        internal void OnNewWindowRequested(nint action)
        {
            nint request = M.Id(action, Sel.Request);
            var args = new WebViewNewWindowRequestedEventArgs(ToUri(M.Id(request, Sel.Url)));
            _callbacks.OnNewWindowRequested(args);
            if (!args.Handled && request != 0 && !IsDisposed)
                _ = M.Id(_webView, Sel.LoadRequest, request); // Unhandled: open it here rather than nowhere.
        }

        internal void OnScriptMessage(nint message)
        {
            nint frame = M.Id(message, Sel.FrameInfo);
            if (frame != 0 && M.Bool(frame, Sel.IsMainFrame) == 0)
                return;

            nint body = M.Id(message, Sel.Body);
            string text = IsKind(body, "NSString") ? ToManagedString(body) ?? string.Empty : ToJson(body);
            Uri? source = frame != 0 ? ToUri(M.Id(M.Id(frame, Sel.Request), Sel.Url)) : null;
            source ??= ToUri(M.Id(_webView, Sel.Url));
            _callbacks.OnMessageReceived(new WebViewMessageReceivedEventArgs(text, source));
        }

        internal void OnObservedValueChanged(string? keyPath)
        {
            if (keyPath == "title")
                ReportTitle();
            else
                ReportHistory();
        }

        private void ReportHistory()
        {
            if (_webView == 0)
                return;
            bool back = M.Bool(_webView, Sel.CanGoBack) != 0;
            bool forward = M.Bool(_webView, Sel.CanGoForward) != 0;
            if (back == _lastCanGoBack && forward == _lastCanGoForward)
                return;
            _lastCanGoBack = back;
            _lastCanGoForward = forward;
            _callbacks.OnHistoryChanged(back, forward);
        }

        private void ReportTitle()
        {
            if (_webView == 0)
                return;
            string title = ToManagedString(M.Id(_webView, Sel.Title)) ?? string.Empty;
            if (title == _lastTitle)
                return;
            _lastTitle = title;
            _callbacks.OnTitleChanged(title);
        }

        // ---- Configuration ----

        private static void ConfigureScripting(nint configuration, bool enabled)
        {
            nint pagePreferences = M.Id(configuration, Sel.DefaultWebpagePreferences);
            if (Responds(pagePreferences, Sel.SetAllowsContentJavaScript))
                M.Void(pagePreferences, Sel.SetAllowsContentJavaScript, enabled ? (byte)1 : (byte)0);
            else
                M.Void(M.Id(configuration, Sel.Preferences), Sel.SetJavaScriptEnabled, enabled ? (byte)1 : (byte)0);
        }

        /// <summary>
        /// A <see cref="WebViewOptions.UserDataFolder"/> selects a persistent data store of its own (macOS 14 and later):
        /// WebKit names stores by UUID rather than by folder, so the folder's full path is hashed to one. Without one,
        /// or on earlier systems, the application's default store is used.
        /// </summary>
        private static void ConfigureDataStore(nint configuration, string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                return;
            nint storeClass = Rt.Class("WKWebsiteDataStore");
            if (!Responds(storeClass, Sel.DataStoreForIdentifier))
                return;

            string key = Path.GetFullPath(folder);
            Span<byte> bytes = stackalloc byte[16];
            ulong a = 14695981039346656037UL;
            ulong b = 1099511628211UL ^ 0x9E3779B97F4A7C15UL;
            foreach (char c in key)
            {
                a = (a ^ c) * 1099511628211UL;
                b = (b ^ c) * 0x100000001B3UL + 0x9E3779B97F4A7C15UL;
            }

            BitConverter.TryWriteBytes(bytes, a);
            BitConverter.TryWriteBytes(bytes[8..], b);
            bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50); // A name-based UUID.
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            nint uuid;
            fixed (byte* p = bytes)
                uuid = M.Id(M.Id(Rt.Class("NSUUID"), Sel.Alloc), Sel.InitWithUuidBytes, p);
            nint store = M.Id(storeClass, Sel.DataStoreForIdentifier, uuid);
            Rt.Release(uuid);
            if (store != 0)
                M.Void(configuration, Sel.SetWebsiteDataStore, store);
        }

        private void ConfigureDevTools(bool enabled)
        {
            // Inspect Element in the context menu, and Safari's Develop menu for the page (macOS 13.3 and iOS 16.4 and
            // later; the key exists on macOS only).
            if (Responds(_webView, Sel.SetInspectable))
                M.Void(_webView, Sel.SetInspectable, enabled ? (byte)1 : (byte)0);
            if (!OperatingSystem.IsMacOS())
                return;

            nint preferences = M.Id(M.Id(_webView, Sel.Configuration), Sel.Preferences);
            nint value = M.Id(Rt.Class("NSNumber"), Sel.NumberWithBool, enabled ? (byte)1 : (byte)0);
            nint key = NewString("developerExtrasEnabled");
            try
            {
                M.Void(preferences, Sel.SetValueForKey, value, key);
            }
            finally
            {
                Rt.Release(key);
            }
        }

        /// <summary>The Fuju content view (<c>FujuView</c>), wherever the window's backdrop has placed it.</summary>
        private static nint FindFujuView(nint contentView)
        {
            if (contentView == 0)
                return 0;
            nint fujuView = Rt.Class("FujuView");
            return fujuView != 0 && Find(contentView, fujuView, 0) is var found and not 0 ? found : contentView;

            static nint Find(nint view, nint cls, int depth)
            {
                if (M.Bool(view, Sel.IsKindOfClass, cls) != 0)
                    return view;
                if (depth > 4)
                    return 0;
                nint subviews = M.Id(view, Sel.Subviews);
                nuint count = M.ULong(subviews, Sel.Count);
                for (nuint i = 0; i < count; i++)
                {
                    nint found = Find(M.Id(subviews, Sel.ObjectAtIndex, i), cls, depth + 1);
                    if (found != 0)
                        return found;
                }

                return 0;
            }
        }

        private static bool IsBlank(Uri? uri) =>
            uri is not null && uri.IsAbsoluteUri && string.Equals(uri.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase);
    }
}
