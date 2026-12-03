using Fuju.WebView.Browser;

namespace Fuju.WebView.Tests;

[TestClass]
public sealed class BrowserIframeTests
{
    [TestMethod]
    public void GoingBackOrForwardLeavesTheApplicationsPageAlone()
    {
        // A frame's history walks the whole tab's, so asking the browser for it could take the application's page away:
        // in a browser the application keeps its own list of addresses and these do nothing, without calling the page.
        var instance = new BrowserIframeInstance(1, callbacks: null!);

        instance.GoBack();
        instance.GoForward();
    }
}
