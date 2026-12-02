namespace Fuju.WebView;

/// <summary>
/// The text of what Fuju draws for a page where the system draws nothing (on Linux, its context menu and its script's
/// dialogs). Replace <see cref="Current"/> with an instance of your own to translate it.
/// </summary>
public sealed class WebViewStrings
{
    private static readonly Signal<WebViewStrings> s_current = new(new());

    /// <summary>The default English strings.</summary>
    public static WebViewStrings English => s_english;
    private static readonly WebViewStrings s_english = new();

    /// <summary>The strings in use. Setting it changes what is shown from then on.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public static WebViewStrings Current
    {
        get => s_current.Value;
        set => s_current.Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The page context menu's Back item, where Fuju draws the menu (<c>"Back"</c>).</summary>
    public string Back { get; init; } = "Back";

    /// <summary>The page context menu's Forward item (<c>"Forward"</c>).</summary>
    public string Forward { get; init; } = "Forward";

    /// <summary>The page context menu's Reload item (<c>"Reload"</c>).</summary>
    public string Reload { get; init; } = "Reload";

    /// <summary>The page context menu's Cut item (<c>"Cut"</c>).</summary>
    public string Cut { get; init; } = "Cut";

    /// <summary>The page context menu's Copy item (<c>"Copy"</c>).</summary>
    public string Copy { get; init; } = "Copy";

    /// <summary>The page context menu's Paste item (<c>"Paste"</c>).</summary>
    public string Paste { get; init; } = "Paste";

    /// <summary>The page context menu's Select All item (<c>"Select All"</c>).</summary>
    public string SelectAll { get; init; } = "Select All";

    /// <summary>The page context menu's item opening a link (<c>"Open Link"</c>).</summary>
    public string OpenLink { get; init; } = "Open Link";

    /// <summary>The page context menu's item copying a link's address (<c>"Copy Link Address"</c>).</summary>
    public string CopyLink { get; init; } = "Copy Link Address";

    /// <summary>The accept button of a page's <c>alert</c>, <c>confirm</c> and <c>prompt</c> dialogs (<c>"OK"</c>).</summary>
    public string DialogOk { get; init; } = "OK";

    /// <summary>The dismiss button of a page's <c>confirm</c> and <c>prompt</c> dialogs (<c>"Cancel"</c>).</summary>
    public string DialogCancel { get; init; } = "Cancel";

    /// <summary>The question of a page's leave-page confirmation (<c>"Leave this page? Changes you made may not be saved."</c>).</summary>
    public string LeavePageQuestion { get; init; } = "Leave this page? Changes you made may not be saved.";
}
