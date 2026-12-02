using System.Globalization;
using System.Text;

namespace Fuju.WebView;

/// <summary>
/// The page side of the script bridge shared by the WebKit backends (WKWebView, WPE WebKit) and Android's WebView:
/// <c>window.chrome.webview</c>, the surface WebView2 offers, built on a <c>window.webkit.messageHandlers.fuju</c> script
/// message handler (on Android the <see cref="AndroidObjectName"/> object of a web message listener), so that one page
/// talks to the host the same way on every system.
/// </summary>
internal static class WebViewBridge
{
    /// <summary>The name of the script message handler the bridge posts through.</summary>
    internal const string HandlerName = "fuju";

    /// <summary>The name of the object Android's web message listener puts in the page, which the bridge posts through.</summary>
    internal const string AndroidObjectName = "__fujuHost";

    /// <summary>
    /// The user script installing the bridge at document start in the top-level document. Strings posted by the page
    /// arrive as they are, any other value as its JSON text.
    /// </summary>
    internal const string Script =
        """
        (function () {
          if (window.top !== window) return;
          var handler = (window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.fuju) || window.__fujuHost;
          if (!handler) return;
          var target = new EventTarget();
          var bridge = {
            postMessage: function (message) {
              handler.postMessage(typeof message === 'string' ? message : JSON.stringify(message));
            },
            addEventListener: function (type, listener, options) { target.addEventListener(type, listener, options); },
            removeEventListener: function (type, listener, options) { target.removeEventListener(type, listener, options); }
          };
          Object.defineProperty(bridge, '__fujuDispatch', {
            value: function (data, isJson) {
              if (isJson) { try { data = JSON.parse(data); } catch (e) { } }
              target.dispatchEvent(new MessageEvent('message', { data: data, origin: location.origin, source: window }));
            }
          });
          window.chrome = window.chrome || {};
          try {
            Object.defineProperty(window.chrome, 'webview', { value: bridge, configurable: false, enumerable: true });
          } catch (e) { window.chrome.webview = bridge; }
        })();
        """;

    /// <summary>
    /// The script delivering a host message to the page: a JSON object or array arrives parsed (as with WebView2's
    /// <c>PostWebMessageAsJson</c>), anything else as a string.
    /// </summary>
    internal static string PostMessageScript(string message)
    {
        ReadOnlySpan<char> trimmed = message.AsSpan().TrimStart();
        bool json = trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '[');
        return "(function(){var w=window.chrome&&window.chrome.webview;if(w&&w.__fujuDispatch)w.__fujuDispatch("
            + QuoteJson(message) + (json ? ",true" : ",false") + ");})();";
    }

    /// <summary>A JSON (and JavaScript) string literal for <paramref name="text"/>.</summary>
    internal static string QuoteJson(string text)
    {
        var builder = new StringBuilder(text.Length + 2);
        builder.Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(c);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
