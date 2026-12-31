# Fuju.WebView

Web content in [Fuju](https://github.com/eimsound/Fuju) windows, on each system's own browser engine: a `WebPage`
navigated and scripted from C#, with what it does as state, and a node that shows it, with one script bridge on every
system. It works under Native AOT.

| System | Engine |
|---|---|
| Windows | WebView2 (the Evergreen runtime the system has) |
| macOS | WKWebView |
| Linux | WPE WebKit 2.54 or later, drawn by Fuju under Wayland and X11 |
| iOS | WKWebView |
| Android | The Android System WebView, with AndroidX WebKit for the script bridge |
| Browser | HTML `<iframe>` overlay (full bridge and scripting for same-origin and `NavigateToString`; cross-origin is display-only under same-origin policy) |

Where no engine is found the application still starts; `WebViewBackends.DetectEnvironment()` says whether one is
available and why not.

## Using it

Reference the package from a Fuju application:

```sh
dotnet add package Fuju.WebView --prerelease
```

```csharp
var page = new WebPage();
page.Navigate("https://example.com/");
return WebViewUI.WebView(page).Height(300);
```

On Linux, most distributions and the Flatpak runtimes have no WPE WebKit with the API Fuju.WebView needs. An
application that must show web content there also references `Fuju.WebView.WPE`, which carries the engine beside the
executable; Fuju.WebView loads it from there before looking on the system. Ubuntu refuses the sandbox for web content
to an application that brings no AppArmor profile:
[Fuju.WebView.WPE's README](https://github.com/eimsound/Fuju.WebView.WPE#the-sandbox) says what a package adds to keep it.

On Linux the system draws no context menu and no script dialogs for a page, so Fuju does. Their words come in the 40
languages of Fuju's controls and follow the language of the part of the interface the page is in. An application
rewords one with a message such as `Fuju.WebView.OpenLink` in its string table, or all of them by setting
`WebViewStrings.Current`, and `FujuControlLanguages` says which languages a trimmed publication keeps: see
[Fuju's localisation guide](https://github.com/eimsound/Fuju/blob/main/docs/guide/localisation.md).

On macOS, Windows, iOS and Android and in a browser the page's view covers the upright rectangle its area is drawn in,
through the scrolling and the transforms of what it is in: scaling the area gives the page more or less room, it does
not magnify the page (that is `ZoomFactor`), and a turned area is not a turned page. The view's edges are on the device
pixels nearest the area's. That view is above everything Fuju paints; while another part of the window is full screen
(`FullScreenArea`), the views behind it are hidden.

On iOS and Android the page is a system view above the window's content, as on macOS and Windows; Fuju's popups are
above it, and a touch on it closes them. A page's alert, confirm and prompt are the system's alerts. On Android the
package adds the internet permission to the application. An HTML file input opens the system document picker with
its accepted file types and supports multiple selection. Cancelling, navigating away or closing the view completes
a pending selection without files. The zoom factor is the document's CSS zoom and a successful navigation reports
no status code.

In a browser a page keeps no history: a frame's history is the whole tab's, so `CanGoBack` and `CanGoForward` stay
false and `GoBack` and `GoForward` do nothing. An application that wants back and forward keeps its own list of the
addresses `NavigationCompleted` reports and navigates to them again. When the user follows a link inside a page from
another origin, the browser does not say where it went: `NavigationCompleted` reports the address that was asked for.

## The sample

[`samples/WebView`](https://github.com/eimsound/Fuju.WebView/tree/main/samples/WebView) is an application with a
browser toolbar built from the page's state and an inline HTML document driven through the script bridge:

```sh
dotnet run --project samples/WebView
dotnet run --project samples/WebView -p:FujuWebViewWpe=true   # Linux, with the engine from Fuju.WebView.WPE
```

The repository builds against Fuju's packages on nuget.org, at the version of `Fuju.Sdk` in `global.json`.

Building the package needs the .NET `android` workload (`dotnet workload install android`) and the Android SDK for its
Android target; `-p:FujuWebViewAndroid=false` builds without them.

## Licence

Apache License 2.0: [LICENSE](https://github.com/eimsound/Fuju.WebView/blob/main/LICENSE) and
[NOTICE](https://github.com/eimsound/Fuju.WebView/blob/main/NOTICE).
