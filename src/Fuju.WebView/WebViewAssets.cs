using System.Runtime.CompilerServices;

namespace Fuju.WebView;

/// <summary>
/// The text of what Fuju draws for a page where the system draws nothing (on Linux, its context menu and its script's
/// dialogs). It follows the interface language. An application changes one string by adding <c>Fuju.WebView.</c> and its
/// name to its own <c>FujuStrings</c> table, or all of them by setting <see cref="Current"/>.
/// </summary>
public sealed class WebViewStrings
{
    private static readonly Signal<WebViewStrings?> s_custom = new(null);

    // One table per resolved locale, so that reading the strings again gives the same instance.
    private static readonly ConditionalWeakTable<UiLocale, WebViewStrings> s_translated = [];
    private readonly WebViewText.Snapshot _text;

    /// <summary>A table of the application's own. The strings its initializer leaves out keep their English wording.</summary>
    public WebViewStrings()
    {
    }

    private WebViewStrings(UiLocale locale) => _text = WebViewText.For(locale);

    /// <summary>The English strings.</summary>
    public static WebViewStrings English => s_english;
    private static readonly WebViewStrings s_english = new();

    /// <summary>
    /// The strings in use: the translation for the subtree that reads them, following a change of language. Setting a
    /// table replaces them for every language, in what is already open too.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public static WebViewStrings Current
    {
        get => s_custom.Value ?? s_translated.GetValue(UiLocale.Current, static locale => new WebViewStrings(locale));
        set => s_custom.Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Goes back to the translations after a table was set.</summary>
    public static void UseLocale() => s_custom.Value = null;

    /// <summary>The page context menu's Back item, where Fuju draws the menu (<c>"Back"</c>).</summary>
    public string Back { get => field ?? _text.Back; init; }

    /// <summary>The page context menu's Forward item (<c>"Forward"</c>).</summary>
    public string Forward { get => field ?? _text.Forward; init; }

    /// <summary>The page context menu's Reload item (<c>"Reload"</c>).</summary>
    public string Reload { get => field ?? _text.Reload; init; }

    /// <summary>The page context menu's Cut item (<c>"Cut"</c>).</summary>
    public string Cut { get => field ?? _text.Cut; init; }

    /// <summary>The page context menu's Copy item (<c>"Copy"</c>).</summary>
    public string Copy { get => field ?? _text.Copy; init; }

    /// <summary>The page context menu's Paste item (<c>"Paste"</c>).</summary>
    public string Paste { get => field ?? _text.Paste; init; }

    /// <summary>The page context menu's Select All item (<c>"Select All"</c>).</summary>
    public string SelectAll { get => field ?? _text.SelectAll; init; }

    /// <summary>The page context menu's item opening a link (<c>"Open Link"</c>).</summary>
    public string OpenLink { get => field ?? _text.OpenLink; init; }

    /// <summary>The page context menu's item copying a link's address (<c>"Copy Link Address"</c>).</summary>
    public string CopyLink { get => field ?? _text.CopyLink; init; }

    /// <summary>The accept button of a page's <c>alert</c>, <c>confirm</c> and <c>prompt</c> dialogs (<c>"OK"</c>).</summary>
    public string DialogOk { get => field ?? _text.DialogOk; init; }

    /// <summary>The dismiss button of a page's <c>confirm</c> and <c>prompt</c> dialogs (<c>"Cancel"</c>).</summary>
    public string DialogCancel { get => field ?? _text.DialogCancel; init; }

    /// <summary>The question of a page's leave-page confirmation (<c>"Leave this page? Changes you made may not be saved."</c>).</summary>
    public string LeavePageQuestion { get => field ?? _text.LeavePageQuestion; init; }
}
