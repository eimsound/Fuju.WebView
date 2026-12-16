using System.Globalization;
using Fuju;
using Fuju.Input;
using Fuju.Theming;
using Fuju.WebView;
using static Fuju.UI;

namespace WebViewSample;

/// <summary>A page with a toolbar the application builds from the page's state, then an inline document and the script bridge.</summary>
sealed partial class WebViewDemo : Component
{
    protected override Node Build()
    {
        WebViewEnvironmentInfo env = WebViewBackends.DetectEnvironment();
        string availability = env.IsRuntimeAvailable ? "available" : "not available";
        return ScrollView(
            Column(
                    Text($"Browser engine: {env.RuntimeDescription} ({availability})").Wrap()
                        .Color(FluentColors.TextFillColorSecondary),
                    Text("A toolbar of the application's own").FontSize(20),
                    new Browser(),
                    Text("Inline HTML and the script bridge").FontSize(20),
                    new HtmlAndScriptBridge())
                .Padding(24)
                .Gap(16)
                .AlignItems(Align.Stretch));
    }
}

/// <summary>A web view and the controls an application gives it: back, forward, reload or stop, an address, zoom.</summary>
sealed partial class Browser : Component
{
    [State] public partial string Address { get; set; } = "https://example.com/";

    protected override Node Build()
    {
        var page = new WebPage();
        page.Navigate(Address);
        Effect.Start(() => Address = page.Uri?.ToString() ?? string.Empty);

        return Column(
                Row(
                    SubtleButton("Back", page.GoBack).Enabled(() => page.CanGoBack),
                    SubtleButton("Forward", page.GoForward).Enabled(() => page.CanGoForward),
                    SubtleButton("Reload", page.Reload).Visible(() => !page.IsLoading),
                    SubtleButton("Stop", page.Stop).Visible(() => page.IsLoading),
                    TextField(() => Address, v => Address = v)
                        .Placeholder("Enter an address")
                        .Grow()
                        .OnKeyDown(e =>
                        {
                            if (e.Key == Key.Enter && e.Modifiers == KeyModifiers.None && Address.Length > 0)
                            {
                                page.Navigate(Address);
                                e.Handled = true;
                            }
                        }),
                    SubtleButton("−", () => page.ZoomFactor = Math.Max(0.5, page.ZoomFactor - 0.25)),
                    Text(() => string.Create(CultureInfo.InvariantCulture, $"{page.ZoomFactor * 100:0}%")),
                    SubtleButton("+", () => page.ZoomFactor = Math.Min(3.0, page.ZoomFactor + 0.25)))
                    .Gap(4)
                    .AlignItems(Align.Center),
                ProgressBar().Visible(() => page.IsLoading),
                WebViewUI.WebView(page).Height(380),
                Text(() => $"{(string.IsNullOrEmpty(page.Title) ? "Untitled" : page.Title)} · {page.Backend}")
                    .Wrap()
                    .Color(FluentColors.TextFillColorSecondary))
            .Gap(8)
            .AlignItems(Align.Stretch);
    }
}

sealed partial class HtmlAndScriptBridge : Component
{
    private const string InitialHtml =
        """
        <!doctype html>
        <html><head><title>Inline document</title></head><body><h2>Fuju WebView</h2><p>Inline document ready.</p>
        <label>Choose documents <input type="file" multiple accept="text/plain,application/pdf"
            onchange="document.querySelector('output').textContent = Array.from(this.files, file => file.name).join(', ')"></label>
        <output></output>
        <script>window.chrome.webview.addEventListener('message', e => window.chrome.webview.postMessage('pong: ' + JSON.stringify(e.data)));</script>
        </body></html>
        """;

    private const string AlternateHtml =
        """
        <!doctype html>
        <html><head><title>Updated document</title></head><body><h2>Updated markup</h2><p>Loaded with NavigateToString.</p></body></html>
        """;

    [State] public partial string BridgeStatus { get; set; } = "Loaded the initial inline HTML";

    protected override Node Build()
    {
        var page = new WebPage();
        page.NavigateToString(InitialHtml);
        page.MessageReceived += e => BridgeStatus = "The page answered: " + e.Message;

        return Column(
                WebViewUI.WebView(page).Height(300),
                Wrap(
                    Button("Load other HTML", () =>
                    {
                        page.NavigateToString(AlternateHtml);
                        BridgeStatus = "Loaded the other inline HTML";
                    }),
                    Button("Post a message", () =>
                    {
                        page.PostWebMessage("{\"type\":\"ping\",\"source\":\"sample\"}");
                        BridgeStatus = "Posted a web message";
                    }),
                    Button("Evaluate document.title", async () =>
                    {
                        string? result = await page.ExecuteScriptAsync("document.title");
                        BridgeStatus = result is null ? "No browser engine to run the script" : "Script result: " + result;
                    }))
                    .Gap(8, 8),
                Text(() => BridgeStatus).Wrap().Color(FluentColors.TextFillColorSecondary))
            .Gap(12)
            .AlignItems(Align.Stretch);
    }
}

[Main]
sealed class WebViewApp : App
{
    protected override Window MainWindow() => Window("WebView", new Size(900, 820), () => new WebViewDemo());
}
