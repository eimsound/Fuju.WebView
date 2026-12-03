using Fuju.Input;
using Fuju.Testing;
using Fuju.WebView.Linux;
using static Fuju.UI;

namespace Fuju.WebView.Tests;

[TestClass]
public sealed class BridgeAndSupportTests
{
    [TestMethod]
    public void PostMessageScriptDistinguishesJsonObjectsFromStringsAndEscapesSpecialChars()
    {
        string jsonCall = WebViewBridge.PostMessageScript(" {\"ok\":true}");
        Assert.Contains(",true);", jsonCall);
        Assert.Contains("\\\"ok\\\":true", jsonCall);

        string arrayCall = WebViewBridge.PostMessageScript("[1,2]");
        Assert.Contains(",true);", arrayCall);

        string textCall = WebViewBridge.PostMessageScript("line1\n\"line2\"\u2028\u2029\\end");
        Assert.Contains(",false);", textCall);
        Assert.Contains("\\n", textCall);
        Assert.Contains("\\u2028", textCall);
        Assert.Contains("\\u2029", textCall);
        Assert.Contains("\\\\end", textCall);
    }

    [TestMethod]
    public void ScriptDialogResolvesOnEnterAndCancelsOnEscape()
    {
        using var ui = UITest.Mount(() => Column(Text("Host")));
        Node hostNode = ui.FindByText("Host");

        var value = new Signal<string>("initial");
        Task<bool> confirm = ScriptDialog.Show(hostNode, "Prompt", "Enter name:", value, "Yes", "No");
        ui.RunUntilIdle();
        ui.FindByText("Enter name:");

        ui.Press(Key.Escape);
        Assert.IsFalse(ui.Await(confirm));
        Assert.IsNull(ui.TryFind(n => n is TextNode { Content: "Enter name:" }));

        Task<bool> accept = ScriptDialog.Show(hostNode, null, "Confirm action", null, "Approve", "Abort");
        ui.RunUntilIdle();
        ui.FindByText("Confirm action");

        ui.Press(Key.Enter);
        Assert.IsTrue(ui.Await(accept));
        Assert.IsNull(ui.TryFind(n => n is TextNode { Content: "Confirm action" }));
    }
}
