using System.Runtime.InteropServices;
using Fuju.Input;
using Fuju.Platform;
using static Fuju.UI;
using static Fuju.WebView.Linux.WpeNative;

namespace Fuju.WebView.Linux;

/// <summary>
/// What WPE leaves to the embedder, drawn by Fuju: script dialogs, <c>&lt;select&gt;</c> menus, file choosers, the
/// context menu, and the clipboard shared with the system.
/// </summary>
/// <remarks>
/// This part is not an unsafe context: the asynchronous methods await dialogs, and the native calls they make are in
/// the small synchronous <see langword="unsafe"/> methods around them.
/// </remarks>
internal sealed partial class WpeWebViewInstance
{
    // WebKitScriptDialogType.
    private const int DialogAlert = 0;
    private const int DialogConfirm = 1;
    private const int DialogPrompt = 2;

    private bool _pasteKeyHeld;
    private string? _lastSyncedClipboard;

    private unsafe void ConnectUi(nint self)
    {
        Connect(_webView, "script-dialog", (delegate* unmanaged<nint, nint, nint, int>)&OnScriptDialog, self);
        Connect(_webView, "show-option-menu", (delegate* unmanaged<nint, nint, WebKitRectangle*, nint, int>)&OnShowOptionMenu, self);
        Connect(_webView, "run-file-chooser", (delegate* unmanaged<nint, nint, nint, int>)&OnRunFileChooser, self);
        Connect(_webView, "context-menu", (delegate* unmanaged<nint, nint, nint, nint, int>)&OnContextMenu, self);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WebKitRectangle
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    // ---- Script dialogs ----

    [UnmanagedCallersOnly]
    private static unsafe int OnScriptDialog(nint webView, nint dialog, nint userData)
    {
        try
        {
            if (From(userData) is { } instance && instance._surface?.Node is { } node)
            {
                webkit_script_dialog_ref(dialog);
                _ = instance.RunScriptDialog(node, dialog);
                return 1;
            }
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }

        return 0;
    }

    private async Task RunScriptDialog(Node node, nint dialog)
    {
        try
        {
            (int type, string? message, string defaultText) = ReadScriptDialog(dialog);
            var text = new Signal<string>(defaultText);
            bool accepted = await ScriptDialog.Show(
                node,
                CurrentUri() is { Host.Length: > 0 } uri ? uri.Host : null,
                message is null ? static () => WebViewStrings.Current.LeavePageQuestion : () => message,
                type == DialogPrompt ? text : null,
                cancellable: type != DialogAlert);
            AnswerScriptDialog(dialog, type, accepted, text.Peek());
        }
        finally
        {
            CloseScriptDialog(dialog);
        }
    }

    // The message is null for the leave-page question, whose words are Fuju's own.
    private static unsafe (int Type, string? Message, string DefaultText) ReadScriptDialog(nint dialog)
    {
        int type = webkit_script_dialog_get_dialog_type(dialog);
        string? message = type is DialogAlert or DialogConfirm or DialogPrompt
            ? FromUtf8(webkit_script_dialog_get_message(dialog)) ?? string.Empty
            : null;
        string defaultText = type == DialogPrompt ? FromUtf8(webkit_script_dialog_prompt_get_default_text(dialog)) ?? string.Empty : string.Empty;
        return (type, message, defaultText);
    }

    private static unsafe void AnswerScriptDialog(nint dialog, int type, bool accepted, string text)
    {
        if (type == DialogPrompt)
        {
            if (accepted)
            {
                byte* utf8 = Utf8(text);
                webkit_script_dialog_prompt_set_text(dialog, utf8);
                NativeMemory.Free(utf8);
            }
        }
        else if (type != DialogAlert)
        {
            webkit_script_dialog_confirm_set_confirmed(dialog, accepted ? 1 : 0);
        }
    }

    private static unsafe void CloseScriptDialog(nint dialog)
    {
        webkit_script_dialog_close(dialog);
        webkit_script_dialog_unref(dialog);
        WpeMainLoop.Wake();
    }

    // ---- <select> ----

    [UnmanagedCallersOnly]
    private static unsafe int OnShowOptionMenu(nint webView, nint menu, WebKitRectangle* rectangle, nint userData)
    {
        try
        {
            if (From(userData) is { _surface: { } surface } instance)
            {
                instance.ShowOptionMenu(surface, menu, *rectangle);
                return 1;
            }
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }

        return 0;
    }

    private unsafe void ShowOptionMenu(ICompositedWebViewSurface surface, nint menu, WebKitRectangle rectangle)
    {
        g_object_ref(menu);
        uint count = webkit_option_menu_get_n_items(menu);
        var entries = new List<MenuEntry>((int)count);
        int selected = -1;
        int chosen = -1;
        for (uint i = 0; i < count; i++)
        {
            nint item = webkit_option_menu_get_item(menu, i);
            string label = FromUtf8(webkit_option_menu_item_get_label(item)) ?? string.Empty;
            if (webkit_option_menu_item_is_group_label(item) != 0)
            {
                entries.Add(MenuFlyoutItem(label, static () => { }, isEnabled: static () => false));
                continue;
            }

            int index = (int)i;
            bool enabled = webkit_option_menu_item_is_enabled(item) != 0;
            if (webkit_option_menu_item_is_selected(item) != 0)
                selected = index;
            entries.Add(RadioMenuFlyoutItem(
                webkit_option_menu_item_is_group_child(item) != 0 ? "    " + label : label,
                () => selected == index,
                () => chosen = index,
                isEnabled: enabled ? null : static () => false));
        }

        surface.ShowMenu([.. entries], new Point(rectangle.X, rectangle.Y + rectangle.Height),
            () => CloseOptionMenu(menu, IsDisposed ? -1 : chosen));
    }

    private static unsafe void CloseOptionMenu(nint menu, int chosen)
    {
        if (chosen >= 0)
            webkit_option_menu_activate_item(menu, (uint)chosen);
        webkit_option_menu_close(menu);
        g_object_unref(menu);
        WpeMainLoop.Wake();
    }

    // ---- <input type=file> ----

    [UnmanagedCallersOnly]
    private static unsafe int OnRunFileChooser(nint webView, nint request, nint userData)
    {
        try
        {
            if (From(userData) is { } instance)
            {
                g_object_ref(request);
                _ = instance.ChooseFiles(request);
                return 1;
            }
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }

        return 0;
    }

    private async Task ChooseFiles(nint request)
    {
        var paths = new List<string>();
        try
        {
            var options = new FilePickerOptions { Owner = _window };
            FileItem[] files = IsMultipleChoice(request)
                ? await FilePicker.PickFiles(options)
                : await FilePicker.PickFile(options) is { } one ? [one] : [];
            foreach (FileItem file in files)
            {
                if (file.LocalPath is { } path)
                    paths.Add(path);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            FinishFileChooser(request, paths);
        }
    }

    private static unsafe bool IsMultipleChoice(nint request) => webkit_file_chooser_request_get_select_multiple(request) != 0;

    private static unsafe void FinishFileChooser(nint request, List<string> paths)
    {
        if (paths.Count == 0)
        {
            webkit_file_chooser_request_cancel(request);
        }
        else
        {
            byte** array = stackalloc byte*[paths.Count + 1];
            for (int i = 0; i < paths.Count; i++)
                array[i] = Utf8(paths[i]);
            array[paths.Count] = null;
            webkit_file_chooser_request_select_files(request, array);
            for (int i = 0; i < paths.Count; i++)
                NativeMemory.Free(array[i]);
        }

        g_object_unref(request);
        WpeMainLoop.Wake();
    }

    // ---- Context menu ----

    [UnmanagedCallersOnly]
    private static unsafe int OnContextMenu(nint webView, nint contextMenu, nint hitTest, nint userData)
    {
        try
        {
            if (From(userData) is { } instance)
                return instance.ShowContextMenu(hitTest) ? 1 : 0;
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }

        return 1;
    }

    private unsafe bool ShowContextMenu(nint hitTest)
    {
        if (!_options.EnableContextMenus || _surface is not { } surface)
            return true; // No menu (WPE has none of its own to fall back on).

        var entries = new List<MenuEntry>();
        if (webkit_hit_test_result_context_is_link(hitTest) != 0 &&
            FromUtf8(webkit_hit_test_result_get_link_uri(hitTest)) is { } link)
        {
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.OpenLink, () =>
            {
                if (Uri.TryCreate(link, UriKind.Absolute, out Uri? uri))
                    Navigate(uri);
            }));
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.CopyLink, () => _ = _window.Clipboard?.SetTextAsync(link).AsTask()));
        }

        if (webkit_hit_test_result_context_is_editable(hitTest) != 0)
        {
            if (entries.Count > 0)
                entries.Add(MenuFlyoutSeparator());
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.Cut, () => EditingCommand("Cut")));
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.Copy, () => EditingCommand("Copy")));
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.Paste, () => _ = PasteFromSystem()));
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.SelectAll, () => EditingCommand("SelectAll")));
        }
        else if (webkit_hit_test_result_context_is_selection(hitTest) != 0)
        {
            if (entries.Count > 0)
                entries.Add(MenuFlyoutSeparator());
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.Copy, () => EditingCommand("Copy")));
        }

        if (entries.Count == 0)
        {
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.Back, GoBack, isEnabled: () => _lastCanGoBack));
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.Forward, GoForward, isEnabled: () => _lastCanGoForward));
            entries.Add(MenuFlyoutItem(static () => WebViewStrings.Current.Reload, Reload));
        }

        surface.ShowMenu([.. entries], _lastPointer, static () => { });
        return true;
    }

    private unsafe void EditingCommand(string command)
    {
        if (IsDisposed)
            return;
        byte* utf8 = Utf8(command);
        webkit_web_view_execute_editing_command(_webView, utf8);
        NativeMemory.Free(utf8);
        WpeMainLoop.Wake();
    }

    // ---- Clipboard ----

    /// <summary>Copies the system clipboard's text into WebKit's, ahead of a paste.</summary>
    private async Task SyncClipboardFromSystem()
    {
        if (_window.Clipboard is not { } clipboard)
            return;
        string? text = await clipboard.GetTextAsync();
        if (IsDisposed || text is null || text == _lastSyncedClipboard)
            return;
        _lastSyncedClipboard = text;
        WpeClasses.SetClipboardText(text);
    }

    private async Task PasteFromSystem()
    {
        await SyncClipboardFromSystem();
        EditingCommand("Paste");
    }

    /// <summary>
    /// The paste shortcut: the system clipboard is read first (asynchronously), then the key goes to the page, whose
    /// paste reads WebKit's clipboard synchronously. Returns whether the key was taken here.
    /// </summary>
    private bool HandlePasteShortcut(in KeyEvent keyEvent, uint keycode, uint keysym)
    {
        bool isPaste = (keyEvent.Key.IsCharacter && (keyEvent.Key.CodePoint is 'v' or 'V') &&
                        (keyEvent.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == KeyModifiers.Control) ||
                       (keyEvent.Key.Named == NamedKey.Insert && keyEvent.Modifiers == KeyModifiers.Shift);
        if (!isPaste)
            return false;
        if (keyEvent.Kind == KeyEventKind.Up)
            return _pasteKeyHeld; // The release was sent with the press, once the clipboard was read.

        _pasteKeyHeld = true;
        int modifiers = WpeKeys.Modifiers(keyEvent.Modifiers);
        _ = DeliverPasteKey(keycode, keysym, modifiers);
        return true;
    }

    private async Task DeliverPasteKey(uint keycode, uint keysym, int modifiers)
    {
        try
        {
            await SyncClipboardFromSystem();
        }
        finally
        {
            _pasteKeyHeld = false;
            if (!IsDisposed)
                DispatchKeyPress(keycode, keysym, modifiers);
        }
    }

    private unsafe void DispatchKeyPress(uint keycode, uint keysym, int modifiers)
    {
        uint time = (uint)Environment.TickCount;
        Dispatch(wpe_event_keyboard_new(EventKeyDown, _view, SourceKeyboard, time, modifiers, keycode, keysym));
        Dispatch(wpe_event_keyboard_new(EventKeyUp, _view, SourceKeyboard, time, modifiers, keycode, keysym));
    }
}
