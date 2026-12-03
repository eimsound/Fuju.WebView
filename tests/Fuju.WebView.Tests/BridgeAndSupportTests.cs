using Fuju.Input;
using Fuju.Platform;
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
    public void WebViewStringsValidateAndPreserveEnglishDefaults()
    {
        WebViewStrings original = WebViewStrings.Current;
        try
        {
            Assert.AreEqual("OK", WebViewStrings.English.DialogOk);
            Assert.AreEqual("Cancel", WebViewStrings.English.DialogCancel);
            Assert.ThrowsExactly<ArgumentNullException>(() => WebViewStrings.Current = null!);

            var custom = new WebViewStrings { DialogOk = "Ja", DialogCancel = "Nein" };
            WebViewStrings.Current = custom;
            Assert.AreSame(custom, WebViewStrings.Current);
        }
        finally
        {
            WebViewStrings.Current = original;
        }
    }

    [TestMethod]
    public void WpeKeysMapNamedKeysymsAndEvdevKeycodesConsistently()
    {
        Assert.AreEqual(0xff0du, WpeKeys.Keysym(Key.Enter));
        Assert.AreEqual(0xff1bu, WpeKeys.Keysym(Key.Escape));
        Assert.AreEqual(0xffbeu, WpeKeys.Keysym(NamedKey.F1));
        Assert.AreEqual(0xffc9u, WpeKeys.Keysym(NamedKey.F12));
        Assert.AreEqual(0x1008ff14u, WpeKeys.Keysym(NamedKey.MediaPlayPause));
        Assert.AreEqual(0u, WpeKeys.Keysym(NamedKey.Unidentified));

        Assert.AreEqual(1u + 8u, WpeKeys.Keycode(KeyCode.Escape));
        Assert.AreEqual(28u + 8u, WpeKeys.Keycode(KeyCode.Enter));
        Assert.AreEqual(30u + 8u, WpeKeys.Keycode(KeyCode.KeyA));
        Assert.AreEqual(59u + 8u, WpeKeys.Keycode(KeyCode.F1));
        Assert.AreEqual(183u + 8u, WpeKeys.Keycode(KeyCode.F13));
        Assert.AreEqual(0u, WpeKeys.Keycode(default));

        int allMods = WpeKeys.Modifiers(KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);
        Assert.AreEqual(0b1111, allMods);
        Assert.AreEqual(CursorShape.PointingHand, WpeKeys.Cursor("pointer"));
        Assert.AreEqual(CursorShape.Arrow, WpeKeys.Cursor("unknown-cursor"));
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
