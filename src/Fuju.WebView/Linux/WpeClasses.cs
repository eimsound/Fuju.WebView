using System.Runtime.InteropServices;
using static Fuju.WebView.Linux.WpeNative;

namespace Fuju.WebView.Linux;

/// <summary>What a <see cref="WpeClasses"/> view reports to the instance that owns it.</summary>
internal interface IWpeViewOwner
{
    /// <summary>
    /// WebKit rendered a frame into <paramref name="buffer"/> (a reference the owner now holds). The owner calls
    /// <see cref="WpeClasses.FinishBuffer"/> once it has copied the pixels: WebKit produces no further frame until then.
    /// </summary>
    void OnBuffer(nint buffer);

    /// <summary>The page asks for the CSS cursor <paramref name="name"/>.</summary>
    void OnCursor(string name);

    /// <summary>An editable element of the page gained (<see langword="true"/>) or lost the focus.</summary>
    void OnEditableFocus(bool focused);

    /// <summary>The caret of the page's focused editable element moved, in view (surface) coordinates.</summary>
    void OnCaretArea(Rect area);

    /// <summary>The composition to show inline, and its caret in UTF-16 code units; empty when there is none.</summary>
    (string Text, int Caret) Preedit { get; }
}

/// <summary>
/// The WPEPlatform classes Fuju implements, registered with GObject at run time: a display (<c>FujuWpeDisplay</c>)
/// and a view (<c>FujuWpeView</c>). Toplevels are WPE's own headless ones.
/// </summary>
/// <remarks>
/// <para>
/// The display reports no DRM device, so WebKit renders into shared memory and every frame reaches
/// <c>render_buffer</c> as a <c>WPEBufferSHM</c> (<c>UIProcess/glib/WebProcessPoolGLib.cpp</c>); it is made the primary
/// display, so WebKit never connects one of its built-in platforms (Wayland, DRM) on its own.
/// </para>
/// <para>
/// Virtual functions are set in the class structures by slot: each class structure starts with its parent's
/// (<c>GObjectClass</c>, whose size is read from GObject) and continues with the function pointers in the order of
/// <c>WPEDisplay.h</c> and <c>WPEView.h</c> of WPE WebKit 2.54.
/// </para>
/// </remarks>
internal static unsafe class WpeClasses
{
    // WPEDisplayClass, after GObjectClass.
    private const int DisplayConnect = 0;
    private const int DisplayCreateView = 1;
    private const int DisplayGetClipboard = 4;
    private const int DisplayGetDrmDevice = 8;
    private const int DisplayCreateInputMethodContext = 10;
    private const int DisplayCreateToplevel = 11;

    // WPEViewClass, after GObjectClass.
    private const int ViewRenderBuffer = 1;
    private const int ViewSetCursorFromName = 4;
    private const int ViewCanBeMapped = 7;

    // WPEInputMethodContextClass, after GObjectClass.
    private const int ImGetPreeditString = 0;
    private const int ImFocusIn = 2;
    private const int ImFocusOut = 3;
    private const int ImSetCursorArea = 4;

    // WPEClipboardClass, after GObjectClass.
    private const int ClipboardChanged = 1;

    private static int s_objectClassSlots;
    private static nuint s_displayType;
    private static nuint s_viewType;
    private static nuint s_clipboardType;
    private static nuint s_inputMethodType;
    private static readonly Dictionary<nint, nint> s_inputMethods = [];
    private static nint s_parentClipboardChanged;
    private static nint s_display;
    private static nint s_clipboard;
    private static bool s_settingClipboard;
    private static readonly Dictionary<nint, IWpeViewOwner> s_owners = [];

    /// <summary>The one connected display every Fuju web view uses, created on first use. UI thread only.</summary>
    internal static nint Display
    {
        get
        {
            if (s_display != 0)
                return s_display;

            Register();
            nint display = NewObject(s_displayType, []);
            nint error = 0;
            if (display == 0 || wpe_display_connect(display, &error) == 0)
                throw new InvalidOperationException("The WPE display could not connect: " + TakeError(error));
            wpe_display_set_primary(display);
            s_display = display; // Kept for the life of the process, as WebKit keeps the primary display.
            return display;
        }
    }

    /// <summary>
    /// The window whose clipboard text copied in a page goes to: that of the web view that last had the focus. WPE has
    /// one clipboard per display, and Fuju's clipboard is reached through a window.
    /// </summary>
    internal static AppWindow? ClipboardWindow { get; set; }

    /// <summary>
    /// Puts the system clipboard's text into WebKit's clipboard, so that a paste in a page, which WebKit reads
    /// synchronously, finds it. Fuju's clipboard is read asynchronously, so this is done ahead of time: when a web view
    /// takes the focus and before a paste shortcut reaches the page.
    /// </summary>
    internal static void SetClipboardText(string text)
    {
        nint clipboard = Clipboard;
        nint content = wpe_clipboard_content_new();
        byte* utf8 = Utf8(text);
        s_settingClipboard = true;
        try
        {
            wpe_clipboard_content_set_text(content, utf8);
            wpe_clipboard_set_content(clipboard, content);
        }
        finally
        {
            s_settingClipboard = false;
            NativeMemory.Free(utf8);
            wpe_clipboard_content_unref(content);
        }
    }

    private static nint Clipboard
    {
        get
        {
            if (s_clipboard == 0)
                s_clipboard = NewObject(s_clipboardType, [("display", wpe_display_get_type(), Display)]);
            return s_clipboard;
        }
    }

    /// <summary>Routes the view's frames and cursor requests to <paramref name="owner"/> until <see cref="Detach"/>.</summary>
    internal static void Attach(nint view, IWpeViewOwner owner) => s_owners[view] = owner;

    internal static void Detach(nint view)
    {
        s_owners.Remove(view);
        s_inputMethods.Remove(view);
    }

    /// <summary>
    /// The input method context WebKit created for <paramref name="view"/>, through which composition and committed text
    /// reach the page; 0 if there is none.
    /// </summary>
    internal static nint InputMethodContext(nint view) => s_inputMethods.GetValueOrDefault(view);

    /// <summary>Emits a signal without arguments (<c>preedit-started</c>, <c>preedit-changed</c>, <c>preedit-finished</c>).</summary>
    internal static void Emit(nint instance, string signal)
    {
        byte* name = Utf8(signal);
        g_signal_emit_by_name_0(instance, name);
        NativeMemory.Free(name);
    }

    /// <summary>Emits <c>committed</c> with <paramref name="text"/>.</summary>
    internal static void EmitCommitted(nint context, string text)
    {
        byte* name = Utf8("committed");
        byte* utf8 = Utf8(text);
        g_signal_emit_by_name_ptr(context, name, (nint)utf8);
        NativeMemory.Free(utf8);
        NativeMemory.Free(name);
    }

    /// <summary>Tells WebKit that a buffer from <see cref="IWpeViewOwner.OnBuffer"/> was shown and is no longer used.</summary>
    internal static void FinishBuffer(nint view, nint buffer)
    {
        wpe_view_buffer_rendered(view, buffer);
        wpe_view_buffer_released(view, buffer);
        g_object_unref(buffer);
    }

    private static void Register()
    {
        if (s_displayType != 0)
            return;

        GTypeQuery objectQuery;
        g_type_query(g_object_get_type(), &objectQuery);
        s_objectClassSlots = (int)(objectQuery.ClassSize / (uint)sizeof(nint));

        s_displayType = RegisterSubclass(wpe_display_get_type(), "FujuWpeDisplay",
            (delegate* unmanaged<nint, nint, void>)&DisplayClassInit);
        s_viewType = RegisterSubclass(wpe_view_get_type(), "FujuWpeView",
            (delegate* unmanaged<nint, nint, void>)&ViewClassInit);
        s_clipboardType = RegisterSubclass(wpe_clipboard_get_type(), "FujuWpeClipboard",
            (delegate* unmanaged<nint, nint, void>)&ClipboardClassInit);
        s_inputMethodType = RegisterSubclass(wpe_input_method_context_get_type(), "FujuWpeInputMethodContext",
            (delegate* unmanaged<nint, nint, void>)&InputMethodClassInit);
    }

    private static nuint RegisterSubclass(nuint parent, string name, delegate* unmanaged<nint, nint, void> classInit)
    {
        GTypeQuery query;
        g_type_query(parent, &query);
        if (query.Type == 0)
            throw new InvalidOperationException("GObject has no type for " + name + "'s parent.");
        byte* typeName = Utf8(name);
        try
        {
            nuint type = g_type_register_static_simple(parent, typeName, query.ClassSize, classInit, query.InstanceSize, null, 0);
            return type != 0 ? type : throw new InvalidOperationException("GObject could not register " + name + ".");
        }
        finally
        {
            NativeMemory.Free(typeName);
        }
    }

    [UnmanagedCallersOnly]
    private static void DisplayClassInit(nint klass, nint data)
    {
        nint* slots = (nint*)klass + s_objectClassSlots;
        slots[DisplayConnect] = (nint)(delegate* unmanaged<nint, nint*, int>)&DisplayConnectImpl;
        slots[DisplayCreateView] = (nint)(delegate* unmanaged<nint, nint>)&DisplayCreateViewImpl;
        slots[DisplayGetDrmDevice] = (nint)(delegate* unmanaged<nint, nint>)&DisplayGetDrmDeviceImpl;
        slots[DisplayCreateToplevel] = (nint)(delegate* unmanaged<nint, uint, nint>)&DisplayCreateToplevelImpl;
        slots[DisplayGetClipboard] = (nint)(delegate* unmanaged<nint, nint>)&DisplayGetClipboardImpl;
        slots[DisplayCreateInputMethodContext] = (nint)(delegate* unmanaged<nint, nint, nint>)&DisplayCreateInputMethodContextImpl;
    }

    [UnmanagedCallersOnly]
    private static void InputMethodClassInit(nint klass, nint data)
    {
        nint* slots = (nint*)klass + s_objectClassSlots;
        slots[ImGetPreeditString] = (nint)(delegate* unmanaged<nint, byte**, nint*, uint*, void>)&ImGetPreeditStringImpl;
        slots[ImFocusIn] = (nint)(delegate* unmanaged<nint, void>)&ImFocusInImpl;
        slots[ImFocusOut] = (nint)(delegate* unmanaged<nint, void>)&ImFocusOutImpl;
        slots[ImSetCursorArea] = (nint)(delegate* unmanaged<nint, int, int, int, int, void>)&ImSetCursorAreaImpl;
    }

    [UnmanagedCallersOnly]
    private static nint DisplayCreateInputMethodContextImpl(nint display, nint view)
    {
        nint context = NewObject(s_inputMethodType, [("view", wpe_view_get_type(), view)]);
        s_inputMethods[view] = context; // WebKit owns the context; it lives as long as the view.
        return context;
    }

    private static IWpeViewOwner? OwnerOfContext(nint context) =>
        s_owners.GetValueOrDefault(wpe_input_method_context_get_view(context));

    [UnmanagedCallersOnly]
    private static void ImGetPreeditStringImpl(nint context, byte** text, nint* underlines, uint* cursorOffset)
    {
        (string preedit, int caret) = OwnerOfContext(context)?.Preedit ?? (string.Empty, 0);
        if (text != null)
        {
            byte* utf8 = Utf8(preedit);
            *text = g_strdup(utf8); // Freed by WebKit with g_free.
            NativeMemory.Free(utf8);
        }

        if (underlines != null)
            *underlines = preedit.Length > 0 ? g_list_append(0, wpe_input_method_underline_new(0, (uint)preedit.Length)) : 0;
        if (cursorOffset != null)
            *cursorOffset = (uint)Math.Clamp(caret, 0, preedit.Length);
    }

    [UnmanagedCallersOnly]
    private static void ImFocusInImpl(nint context)
    {
        try
        {
            OwnerOfContext(context)?.OnEditableFocus(true);
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ImFocusOutImpl(nint context)
    {
        try
        {
            OwnerOfContext(context)?.OnEditableFocus(false);
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ImSetCursorAreaImpl(nint context, int x, int y, int width, int height)
    {
        try
        {
            OwnerOfContext(context)?.OnCaretArea(new Rect(x, y, width, height));
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ClipboardClassInit(nint klass, nint data)
    {
        nint* slots = (nint*)klass + s_objectClassSlots;
        s_parentClipboardChanged = slots[ClipboardChanged]; // WPEClipboard's own, which an override must call.
        slots[ClipboardChanged] = (nint)(delegate* unmanaged<nint, nint, int, nint, void>)&ClipboardChangedImpl;
    }

    [UnmanagedCallersOnly]
    private static nint DisplayGetClipboardImpl(nint display) => Clipboard;

    [UnmanagedCallersOnly]
    private static void ClipboardChangedImpl(nint clipboard, nint formats, int isLocal, nint content)
    {
        ((delegate* unmanaged<nint, nint, int, nint, void>)s_parentClipboardChanged)(clipboard, formats, isLocal, content);
        try
        {
            // Text the page copied or cut (local content not set by Fuju itself) goes to the system clipboard.
            if (isLocal != 0 && !s_settingClipboard && content != 0 &&
                FromUtf8(wpe_clipboard_content_get_text(content)) is { } text &&
                ClipboardWindow?.Clipboard is { } system)
            {
                _ = system.SetTextAsync(text).AsTask();
            }
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void ViewClassInit(nint klass, nint data)
    {
        nint* slots = (nint*)klass + s_objectClassSlots;
        slots[ViewRenderBuffer] = (nint)(delegate* unmanaged<nint, nint, nint, uint, nint*, int>)&ViewRenderBufferImpl;
        slots[ViewSetCursorFromName] = (nint)(delegate* unmanaged<nint, byte*, void>)&ViewSetCursorFromNameImpl;
        slots[ViewCanBeMapped] = (nint)(delegate* unmanaged<nint, int>)&ViewCanBeMappedImpl;
    }

    [UnmanagedCallersOnly]
    private static int DisplayConnectImpl(nint display, nint* error) => 1;

    [UnmanagedCallersOnly]
    private static nint DisplayCreateViewImpl(nint display) =>
        NewObject(s_viewType, [("display", wpe_display_get_type(), display)]);

    [UnmanagedCallersOnly]
    private static nint DisplayGetDrmDeviceImpl(nint display) => 0; // No DRM device: shared-memory frames only.

    [UnmanagedCallersOnly]
    private static nint DisplayCreateToplevelImpl(nint display, uint maxViews) =>
        NewObject(wpe_toplevel_headless_get_type(), [("display", wpe_display_get_type(), display)]);

    [UnmanagedCallersOnly]
    private static int ViewRenderBufferImpl(nint view, nint buffer, nint damageRects, uint damageCount, nint* error)
    {
        try
        {
            g_object_ref(buffer);
            if (s_owners.TryGetValue(view, out IWpeViewOwner? owner))
                owner.OnBuffer(buffer);
            else
                FinishBuffer(view, buffer); // No one draws this view (any more): keep WebKit's frames flowing.
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }

        return 1;
    }

    [UnmanagedCallersOnly]
    private static void ViewSetCursorFromNameImpl(nint view, byte* name)
    {
        try
        {
            if (s_owners.TryGetValue(view, out IWpeViewOwner? owner))
                owner.OnCursor(FromUtf8(name) ?? "default");
        }
        catch (Exception e)
        {
            WpeErrors.Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static int ViewCanBeMappedImpl(nint view) => 1;
}

/// <summary>Where exceptions caught at a GLib callback boundary go: they must not unwind into native frames.</summary>
internal static class WpeErrors
{
    /// <summary>
    /// Rethrows the exception on the UI thread once the native callback has returned, where it ends the event loop as an
    /// exception from an event handler does (or reaches <see cref="App.OnUnhandledException"/>).
    /// </summary>
    internal static void Report(Exception exception)
    {
        var info = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
        WpeMainLoop.Post(info.Throw);
    }
}
