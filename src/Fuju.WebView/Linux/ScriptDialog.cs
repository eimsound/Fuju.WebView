using Fuju.Accessibility;
using Fuju.Input;
using Fuju.Styling;
using Fuju.Theming;

namespace Fuju.WebView.Linux;

/// <summary>
/// A page's <c>alert</c>, <c>confirm</c>, <c>prompt</c> and leave-page question, shown over the window's content until
/// it is answered: a message, a text box for a prompt, OK and, but for an alert, Cancel. Made of the core's parts on the
/// design's popup surface. <c>Enter</c> accepts, <c>Escape</c> cancels.
/// </summary>
internal static class ScriptDialog
{
    private static Style? s_scrim;
    private static Style? s_accept;
    private static Style? s_cancel;

    /// <summary>Behind the dialog, over the window: black at 30%.</summary>
    private static readonly ColorToken ScrimColor = ColorToken.Define(
        Color.Rgba(0, 0, 0, 77), Color.Rgba(0, 0, 0, 77), HighContrastRole.Window); // Ours: dims the page, keeps it legible.

    private static Style Scrim => s_scrim ??= new Style().Background(ScrimColor);

    private static Style Accept => s_accept ??= new Style()
        .Background(ThemeColors.Accent)
        .Foreground(ThemeColors.OnAccent)
        .CornerRadius(ThemeMetrics.CornerRadius)
        .Hover(static s => s.Opacity(0.9f)) // Ours: a hint of the pointer on the accent fill.
        .Pressed(static s => s.Opacity(0.8f))
        .FocusVisible(static s => s.FocusVisual());

    private static Style Cancel => s_cancel ??= new Style()
        .Border(1, ThemeColors.SurfaceBorder)
        .CornerRadius(ThemeMetrics.CornerRadius)
        .BackgroundInsideBorder()
        .Hover(static s => s.Background(ThemeColors.HoverFill))
        .Pressed(static s => s.Background(ThemeColors.PressedFill))
        .FocusVisible(static s => s.FocusVisual());

    /// <summary>Shows the dialog in <paramref name="over"/>'s window; the task ends with whether it was accepted.</summary>
    /// <param name="over">A mounted node of the window.</param>
    /// <param name="title">The heading, or <see langword="null"/>.</param>
    /// <param name="message">The message, read again when the language changes.</param>
    /// <param name="text">The prompt's text, read and written by its text box; <see langword="null"/> for no text box.</param>
    /// <param name="cancellable">Whether there is a cancel button.</param>
    /// <remarks>Its buttons are in the language of <paramref name="over"/>.</remarks>
    public static Task<bool> Show(Node over, string? title, Func<string> message, Signal<string>? text, bool cancellable)
    {
        WindowHost host = (over.WindowHost ?? throw new InvalidOperationException("The node is in no window.")).TopLevel;
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = new Scope(host.RootScope);
        Node? previousFocus = host.FocusedNode ?? host.LastFocused;
        StackLayout root = null!;
        Node? first = null;

        void Close(bool accepted)
        {
            if (result.Task.IsCompleted)
                return;
            host.RemoveOverlay(root);
            scope.Dispose();
            if (previousFocus is { IsMounted: true } previous && host.FocusedNode is null)
                previous.Focus();
            result.SetResult(accepted);
        }

        root = scope.Run(() =>
        {
            var card = new ColumnLayout();
            if (!string.IsNullOrEmpty(title))
                card.Add(UI.Text(title).FontWeight(600).Wrap());
            card.Add(UI.Text(message).Wrap());
            if (text is not null)
            {
                TextEditorNode field = UI.TextField(() => text.Value, v => text.Value = v);
                card.Add(field);
                first = field;
            }

            StackLayout accept = DialogButton(static () => WebViewStrings.Current.DialogOk, Accept, () => Close(true));
            first ??= accept;
            RowLayout buttons = UI.Row(UI.Spacer());
            if (cancellable)
                buttons.Add(DialogButton(static () => WebViewStrings.Current.DialogCancel, Cancel, () => Close(false)));
            buttons.Add(accept);
            card.Add(buttons.Gap(8));

            return UI.Stack(
                    card.Gap(12)
                        .AlignItems(Align.Stretch)
                        .Padding(24)
                        .MinWidth(320)
                        .MaxWidth(440)
                        .Style(AppTheme.Design.Popups.Surface)
                        .Role(SemanticRole.AlertDialog)
                        .AccessibleName(() => title ?? message())
                        .AlignSelf(Align.Center, Align.Center))
                .Style(Scrim)
                .AlignItems(Align.Stretch)
                .Provide(UiLocale.Key, () => over.IsMounted ? UiLocale.At(over) : UiLocale.System)
                .OnKeyDown(e =>
                {
                    if (e.Modifiers != KeyModifiers.None || e.IsRepeat)
                        return;
                    if (e.Key.Named == NamedKey.Escape)
                        Close(false);
                    else if (e.Key.Named == NamedKey.Enter)
                        Close(true);
                    else
                        return;
                    e.Handled = true;
                });
        });

        if (host.Root is { } content)
            root.Direction(content.ResolvedDirection);
        host.ShowOverlay(root, modal: true);
        first?.Focus();
        return result.Task;
    }

    private static StackLayout DialogButton(Func<string> label, Style style, Action onClick) =>
        UI.Stack(UI.Text(label))
            .AlignItems(Align.Center)
            .MinWidth(96)
            .Padding(12, 5)
            .Style(style)
            .Clickable(onClick);
}
