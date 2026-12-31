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
        Assert.Contains("""(" {\"ok\":true}",true)""", WebViewBridge.PostMessageScript(" {\"ok\":true}"));
        Assert.Contains("""("[1,2]",true)""", WebViewBridge.PostMessageScript("[1,2]"));
        Assert.Contains("""("line1\n\"line2\"\u2028\u2029\\end",false)""",
            WebViewBridge.PostMessageScript("line1\n\"line2\"\u2028\u2029\\end"));
    }

    [TestMethod]
    public void ScriptDialogResolvesOnEnterAndCancelsOnEscape()
    {
        using var ui = UITest.Mount(() => Column(Text("Host")));
        Node hostNode = ui.FindByText("Host");

        var value = new Signal<string>("initial");
        Task<bool> confirm = ScriptDialog.Show(hostNode, "Prompt", static () => "Enter name:", value, cancellable: true);
        ui.RunUntilIdle();
        ui.FindByText("Enter name:");

        ui.Press(Key.Escape);
        Assert.IsFalse(ui.Await(confirm));
        Assert.IsNull(ui.TryFind(n => n is TextNode { Content: "Enter name:" }));

        Task<bool> accept = ScriptDialog.Show(hostNode, null, static () => "Confirm action", null, cancellable: false);
        ui.RunUntilIdle();
        ui.FindByText("Confirm action");

        ui.Press(Key.Enter);
        Assert.IsTrue(ui.Await(accept));
        Assert.IsNull(ui.TryFind(n => n is TextNode { Content: "Confirm action" }));
    }
}
