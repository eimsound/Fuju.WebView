using System.Runtime.InteropServices;

namespace Fuju.WebView.Interop;

/// <summary>
/// Direct WebAssembly imports implemented by <c>js/fuju_webview.lib.js</c> for hosting an HTML <c>&lt;iframe&gt;</c>
/// overlay inside a Fuju browser window.
/// </summary>
internal static unsafe class BrowserWebView
{
    /// <summary>The native module name linked via <c>fuju_webview.a</c> and <c>js/fuju_webview.lib.js</c>.</summary>
    public const string Library = "fuju_webview";

    internal static class Callbacks
    {
        public const int Scratch = 0;
        public const int NavigationStarting = 1;
        public const int NavigationCompleted = 2;
        public const int TitleChanged = 3;
        public const int MessageReceived = 4;
        public const int ScriptResult = 5;
        public const int Count = 6;
    }

    [DllImport(Library)]
    public static extern void fuju_webview_init(void** callbacks, int count, char* scratch, int scratchChars);

    [DllImport(Library)]
    public static extern void fuju_webview_create(int id, int windowId, int enableJavaScript, int enableContextMenus);

    [DllImport(Library)]
    public static extern void fuju_webview_destroy(int id);

    [DllImport(Library)]
    public static extern void fuju_webview_navigate(int id, char* uri, int uriLength);

    [DllImport(Library)]
    public static extern void fuju_webview_navigate_html(int id, char* html, int htmlLength);

    [DllImport(Library)]
    public static extern void fuju_webview_go_back(int id);

    [DllImport(Library)]
    public static extern void fuju_webview_go_forward(int id);

    [DllImport(Library)]
    public static extern void fuju_webview_reload(int id);

    [DllImport(Library)]
    public static extern void fuju_webview_stop(int id);

    [DllImport(Library)]
    public static extern void fuju_webview_execute_script(int id, int requestId, char* script, int scriptLength);

    [DllImport(Library)]
    public static extern void fuju_webview_post_message(int id, char* message, int messageLength, int isJson);

    [DllImport(Library)]
    public static extern void fuju_webview_set_bounds(int id, double x, double y, double width, double height,
        double clipX, double clipY, double clipWidth, double clipHeight, double zoom);

    [DllImport(Library)]
    public static extern void fuju_webview_set_visible(int id, int visible);
}
