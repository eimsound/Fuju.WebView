using System.Runtime.InteropServices;
using System.Text;

namespace Fuju.WebView.Linux;

/// <summary>
/// WPE WebKit 2.x (WPEPlatform API) and the GLib functions it is driven with, resolved at run time with
/// <see cref="NativeLibrary"/> so that an application starts, and falls back, on systems without WPE. Nothing here is
/// linked: Native AOT executables need no DirectPInvoke entries for it.
/// </summary>
/// <remarks>
/// The engine is looked for beside the application first (<c>wpe/lib/</c>, where a bundled runtime goes) and then on
/// the system (<c>libWPEWebKit-2.0.so.1</c>). WPEPlatform became the stable embedding API in 2.54, the oldest version
/// accepted.
/// </remarks>
internal static unsafe class WpeNative
{
    internal const int RequiredMajor = 2;
    internal const int RequiredMinor = 54;

    private static readonly Lock s_gate = new();
    private static int s_state; // 0 not tried, 1 loaded, -1 failed.
    private static string s_description = "WPE WebKit not probed";

    // ---- GLib / GObject / GIO ----
    internal static delegate* unmanaged<nint, void> g_free;
    internal static delegate* unmanaged<nint, nint> g_object_ref;
    internal static delegate* unmanaged<nint, void> g_object_unref;
    internal static delegate* unmanaged<nuint, uint, byte**, GValue*, nint> g_object_new_with_properties;
    internal static delegate* unmanaged<GValue*, nuint, GValue*> g_value_init;
    internal static delegate* unmanaged<GValue*, nint, void> g_value_set_object;
    internal static delegate* unmanaged<GValue*, void> g_value_unset;
    internal static delegate* unmanaged<nuint, GTypeQuery*, void> g_type_query;
    internal static delegate* unmanaged<nuint, byte*, uint, void*, uint, void*, int, nuint> g_type_register_static_simple;
    internal static delegate* unmanaged<nuint> g_object_get_type;
    internal static delegate* unmanaged<nint, byte*, void*, nint, void*, int, nuint> g_signal_connect_data;
    internal static delegate* unmanaged<nint, nuint, void> g_signal_handler_disconnect;
    internal static delegate* unmanaged<byte*, nuint, int> g_signal_lookup;
    internal static delegate* unmanaged<nint, byte*, void> g_signal_emit_by_name_0;
    internal static delegate* unmanaged<nint, byte*, nint, void> g_signal_emit_by_name_ptr;
    internal static delegate* unmanaged<nint, nuint*, void*> g_bytes_get_data;
    internal static delegate* unmanaged<nint, void> g_bytes_unref;
    internal static delegate* unmanaged<nint, void> g_error_free;
    internal static delegate* unmanaged<nint> g_main_context_default;
    internal static delegate* unmanaged<nint, int> g_main_context_acquire;
    internal static delegate* unmanaged<nint, void> g_main_context_release;
    internal static delegate* unmanaged<nint, int*, int> g_main_context_prepare;
    internal static delegate* unmanaged<nint, int, int*, GPollFD*, int, int> g_main_context_query;
    internal static delegate* unmanaged<nint, int, GPollFD*, int, int> g_main_context_check;
    internal static delegate* unmanaged<nint, void> g_main_context_dispatch;
    internal static delegate* unmanaged<nint, void> g_main_context_wakeup;
    internal static delegate* unmanaged<nint> g_cancellable_new;
    internal static delegate* unmanaged<nint, void> g_cancellable_cancel;

    // ---- libc (for the GLib poll thread) ----
    internal static delegate* unmanaged<GPollFD*, nuint, int, int> poll;
    internal static delegate* unmanaged<uint, int, int> eventfd;
    internal static delegate* unmanaged<int, void*, nuint, nint> write;
    internal static delegate* unmanaged<int, int> close;

    // ---- WPEPlatform ----
    internal static delegate* unmanaged<nuint> wpe_display_get_type;
    internal static delegate* unmanaged<nuint> wpe_view_get_type;
    internal static delegate* unmanaged<nuint> wpe_toplevel_headless_get_type;
    internal static delegate* unmanaged<nint, void> wpe_display_set_primary;
    internal static delegate* unmanaged<nint, nint*, int> wpe_display_connect;
    internal static delegate* unmanaged<nint, nint> wpe_view_get_toplevel;
    internal static delegate* unmanaged<nint, nint, void> wpe_view_set_toplevel;
    internal static delegate* unmanaged<nint, void> wpe_view_map;
    internal static delegate* unmanaged<nint, int, void> wpe_view_set_visible;
    internal static delegate* unmanaged<nint, void> wpe_view_focus_in;
    internal static delegate* unmanaged<nint, void> wpe_view_focus_out;
    internal static delegate* unmanaged<nint, nint, void> wpe_view_buffer_rendered;
    internal static delegate* unmanaged<nint, nint, void> wpe_view_buffer_released;
    internal static delegate* unmanaged<nint, nint, void> wpe_view_event;
    internal static delegate* unmanaged<nint, int, int, int> wpe_toplevel_resize;
    internal static delegate* unmanaged<nint, double, void> wpe_toplevel_scale_changed;
    internal static delegate* unmanaged<nint, nint*, nint> wpe_buffer_import_to_pixels;
    internal static delegate* unmanaged<nint, int> wpe_buffer_get_width;
    internal static delegate* unmanaged<nint, int> wpe_buffer_get_height;
    internal static delegate* unmanaged<int, nint, int, uint, int, uint, double, double, uint, nint> wpe_event_pointer_button_new;
    internal static delegate* unmanaged<int, nint, int, uint, int, double, double, double, double, nint> wpe_event_pointer_move_new;
    internal static delegate* unmanaged<nint, int, uint, int, double, double, int, int, double, double, nint> wpe_event_scroll_new;
    internal static delegate* unmanaged<int, nint, int, uint, int, uint, uint, nint> wpe_event_keyboard_new;
    internal static delegate* unmanaged<nint, void> wpe_event_unref;
    internal static delegate* unmanaged<uint, uint> wpe_unicode_to_keyval;

    // ---- WebKit ----
    internal static delegate* unmanaged<uint> webkit_get_major_version;
    internal static delegate* unmanaged<uint> webkit_get_minor_version;
    internal static delegate* unmanaged<uint> webkit_get_micro_version;
    internal static delegate* unmanaged<nuint> webkit_web_view_get_type;
    internal static delegate* unmanaged<nuint> webkit_network_session_get_type;
    internal static delegate* unmanaged<nuint> webkit_user_content_manager_get_type;
    internal static delegate* unmanaged<byte*, byte*, nint> webkit_network_session_new;
    internal static delegate* unmanaged<nint> webkit_user_content_manager_new;
    internal static delegate* unmanaged<nint, byte*, byte*, int> webkit_user_content_manager_register_script_message_handler;
    internal static delegate* unmanaged<nint, byte*, byte*, void> webkit_user_content_manager_unregister_script_message_handler;
    internal static delegate* unmanaged<nint, nint, void> webkit_user_content_manager_add_script;
    internal static delegate* unmanaged<byte*, int, int, nint, nint, nint> webkit_user_script_new;
    internal static delegate* unmanaged<nint, void> webkit_user_script_unref;
    internal static delegate* unmanaged<nint, nint> webkit_web_view_get_wpe_view;
    internal static delegate* unmanaged<nint, nint> webkit_web_view_get_settings;
    internal static delegate* unmanaged<nint, int, void> webkit_settings_set_enable_javascript;
    internal static delegate* unmanaged<nint, int, void> webkit_settings_set_enable_developer_extras;
    internal static delegate* unmanaged<nint, byte*, void> webkit_settings_set_user_agent;
    internal static delegate* unmanaged<nint, byte*, void> webkit_web_view_load_uri;
    internal static delegate* unmanaged<nint, byte*, byte*, void> webkit_web_view_load_html;
    internal static delegate* unmanaged<nint, nint, void> webkit_web_view_load_request;
    internal static delegate* unmanaged<nint, void> webkit_web_view_go_back;
    internal static delegate* unmanaged<nint, void> webkit_web_view_go_forward;
    internal static delegate* unmanaged<nint, void> webkit_web_view_reload;
    internal static delegate* unmanaged<nint, void> webkit_web_view_stop_loading;
    internal static delegate* unmanaged<nint, int> webkit_web_view_can_go_back;
    internal static delegate* unmanaged<nint, int> webkit_web_view_can_go_forward;
    internal static delegate* unmanaged<nint, byte*> webkit_web_view_get_title;
    internal static delegate* unmanaged<nint, byte*> webkit_web_view_get_uri;
    internal static delegate* unmanaged<nint, double, void> webkit_web_view_set_zoom_level;
    internal static delegate* unmanaged<nint, nint> webkit_web_view_get_back_forward_list;
    internal static delegate* unmanaged<nint, byte*, nint, byte*, byte*, nint, void*, nint, void> webkit_web_view_evaluate_javascript;
    internal static delegate* unmanaged<nint, nint, nint*, nint> webkit_web_view_evaluate_javascript_finish;
    internal static delegate* unmanaged<nint, void> webkit_web_view_try_close;
    internal static delegate* unmanaged<nint, void> webkit_policy_decision_use;
    internal static delegate* unmanaged<nint, void> webkit_policy_decision_ignore;
    internal static delegate* unmanaged<nint, nint> webkit_navigation_policy_decision_get_navigation_action;
    internal static delegate* unmanaged<nint, nint> webkit_navigation_action_get_request;
    internal static delegate* unmanaged<nint, int> webkit_navigation_action_is_redirect;
    internal static delegate* unmanaged<nint, byte*> webkit_uri_request_get_uri;
    internal static delegate* unmanaged<nint, nint> webkit_response_policy_decision_get_response;
    internal static delegate* unmanaged<nint, int> webkit_response_policy_decision_is_main_frame_main_resource;
    internal static delegate* unmanaged<nint, uint> webkit_uri_response_get_status_code;
    internal static delegate* unmanaged<nint, int> jsc_value_is_string;
    internal static delegate* unmanaged<nint, int> jsc_value_is_undefined;
    internal static delegate* unmanaged<nint, byte*> jsc_value_to_string;
    internal static delegate* unmanaged<nint, uint, byte*> jsc_value_to_json;
    internal static delegate* unmanaged<nint, int> webkit_script_dialog_get_dialog_type;
    internal static delegate* unmanaged<nint, byte*> webkit_script_dialog_get_message;
    internal static delegate* unmanaged<nint, int, void> webkit_script_dialog_confirm_set_confirmed;
    internal static delegate* unmanaged<nint, byte*> webkit_script_dialog_prompt_get_default_text;
    internal static delegate* unmanaged<nint, byte*, void> webkit_script_dialog_prompt_set_text;
    internal static delegate* unmanaged<nint, nint> webkit_script_dialog_ref;
    internal static delegate* unmanaged<nint, void> webkit_script_dialog_unref;
    internal static delegate* unmanaged<nint, void> webkit_script_dialog_close;
    internal static delegate* unmanaged<nint, uint> webkit_option_menu_get_n_items;
    internal static delegate* unmanaged<nint, uint, nint> webkit_option_menu_get_item;
    internal static delegate* unmanaged<nint, byte*> webkit_option_menu_item_get_label;
    internal static delegate* unmanaged<nint, int> webkit_option_menu_item_is_enabled;
    internal static delegate* unmanaged<nint, int> webkit_option_menu_item_is_selected;
    internal static delegate* unmanaged<nint, int> webkit_option_menu_item_is_group_label;
    internal static delegate* unmanaged<nint, int> webkit_option_menu_item_is_group_child;
    internal static delegate* unmanaged<nint, uint, void> webkit_option_menu_activate_item;
    internal static delegate* unmanaged<nint, void> webkit_option_menu_close;
    internal static delegate* unmanaged<nint, int> webkit_file_chooser_request_get_select_multiple;
    internal static delegate* unmanaged<nint, byte**, void> webkit_file_chooser_request_select_files;
    internal static delegate* unmanaged<nint, void> webkit_file_chooser_request_cancel;
    internal static delegate* unmanaged<nint, int> webkit_hit_test_result_context_is_link;
    internal static delegate* unmanaged<nint, byte*> webkit_hit_test_result_get_link_uri;
    internal static delegate* unmanaged<nint, int> webkit_hit_test_result_context_is_editable;
    internal static delegate* unmanaged<nint, int> webkit_hit_test_result_context_is_selection;
    internal static delegate* unmanaged<nint, byte*, void> webkit_web_view_execute_editing_command;
    internal static delegate* unmanaged<nuint> wpe_clipboard_get_type;
    internal static delegate* unmanaged<nint> wpe_clipboard_content_new;
    internal static delegate* unmanaged<nint, byte*, void> wpe_clipboard_content_set_text;
    internal static delegate* unmanaged<nint, byte*> wpe_clipboard_content_get_text;
    internal static delegate* unmanaged<nint, void> wpe_clipboard_content_unref;
    internal static delegate* unmanaged<nint, nint, void> wpe_clipboard_set_content;
    internal static delegate* unmanaged<nuint> wpe_input_method_context_get_type;
    internal static delegate* unmanaged<nint, nint> wpe_input_method_context_get_view;
    internal static delegate* unmanaged<uint, uint, nint> wpe_input_method_underline_new;
    internal static delegate* unmanaged<nint, nint, nint> g_list_append;
    internal static delegate* unmanaged<byte*, byte*> g_strdup;

    /// <summary>A short description of what was found, for <see cref="WebViewEnvironmentInfo"/>.</summary>
    internal static string Description
    {
        get
        {
            TryLoad();
            return s_description;
        }
    }

    /// <summary>Loads WPE WebKit and resolves every function, once. Returns whether all of it is usable.</summary>
    internal static bool TryLoad()
    {
        lock (s_gate)
        {
            if (s_state != 0)
                return s_state > 0;
            s_state = -1;
            if (!OperatingSystem.IsLinux())
            {
                s_description = "WPE WebKit is only used on Linux";
                return false;
            }

            if (!NativeLibrary.TryLoad("libc.so.6", out nint libc))
            {
                s_description = "The C library (libc.so.6) could not be loaded";
                return false;
            }

            if (!TryOpenWebKit(libc, out nint webkit, out string? path))
            {
                s_description = "WPE WebKit 2.54 or later (libWPEWebKit-2.0.so.1) not found: install it, or reference Fuju.WebView.WPE";
                return false;
            }

            if (!NativeLibrary.TryLoad("libglib-2.0.so.0", out nint glib) ||
                !NativeLibrary.TryLoad("libgobject-2.0.so.0", out nint gobject) ||
                !NativeLibrary.TryLoad("libgio-2.0.so.0", out nint gio))
            {
                s_description = "GLib (libglib-2.0.so.0, libgobject-2.0.so.0, libgio-2.0.so.0) not found";
                return false;
            }

            try
            {
                Resolve(libc, glib, gobject, gio, webkit);
            }
            catch (EntryPointNotFoundException e)
            {
                s_description = "WPE WebKit at " + path + " lacks " + e.Message;
                return false;
            }

            uint major = webkit_get_major_version();
            uint minor = webkit_get_minor_version();
            uint micro = webkit_get_micro_version();
            string version = $"{major}.{minor}.{micro}";
            if (major != RequiredMajor || minor < RequiredMinor)
            {
                s_description = $"WPE WebKit {version} at {path} is older than {RequiredMajor}.{RequiredMinor}";
                return false;
            }

            s_description = $"WPE WebKit {version} ({path})";
            s_state = 1;
            return true;
        }
    }

    /// <summary>Where Fuju.WebView.WPE puts the runtime: <c>wpe/</c> beside the application.</summary>
    private static string BundledDirectory => Path.Combine(AppContext.BaseDirectory, "wpe");

    /// <summary>
    /// Opens the engine: the runtime bundled with the application (Fuju.WebView.WPE) if there is one, else the system's.
    /// </summary>
    private static bool TryOpenWebKit(nint libc, out nint handle, out string? path)
    {
        const string Name = "libWPEWebKit-2.0.so.1";
        string bundled = Path.Combine(BundledDirectory, "lib", Name);
        if (File.Exists(bundled))
        {
            PrepareBundledRuntime(libc);
            if (NativeLibrary.TryLoad(bundled, out handle))
            {
                path = bundled;
                return true;
            }
        }

        if (NativeLibrary.TryLoad(Name, out handle))
        {
            path = Name;
            return true;
        }

        handle = 0;
        path = null;
        return false;
    }

    /// <summary>
    /// Points WebKit at the bundled runtime's injected bundle and inspector resources, which it reads from these
    /// variables when they name a directory (the engine finds its helper processes beside itself on its own), and makes
    /// the helper processes executable where a copy lost the bit. The variables go into the process's own environment
    /// (<c>setenv</c>), which <see cref="Environment.SetEnvironmentVariable(string, string)"/> does not change on Unix.
    /// </summary>
    private static void PrepareBundledRuntime(nint libc)
    {
        if (!NativeLibrary.TryGetExport(libc, "setenv", out nint setenvAddress))
            return;
        var setenv = (delegate* unmanaged<byte*, byte*, int, int>)setenvAddress;
        string root = BundledDirectory;
        SetIfDirectory(setenv, "WEBKIT_INJECTED_BUNDLE_PATH", Path.Combine(root, "lib", "wpe-webkit-2.0", "injected-bundle"));
        SetIfDirectory(setenv, "WEBKIT_INSPECTOR_RESOURCES_PATH", Path.Combine(root, "share", "wpe-webkit-2.0"));

        string helpers = Path.Combine(root, "libexec", "wpe-webkit-2.0");
        if (!OperatingSystem.IsLinux() || !Directory.Exists(helpers))
            return;
        foreach (string helper in Directory.EnumerateFiles(helpers))
        {
            try
            {
                UnixFileMode mode = File.GetUnixFileMode(helper);
                const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if ((mode & UnixFileMode.UserExecute) == 0)
                    File.SetUnixFileMode(helper, mode | Execute);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A read-only installation keeps what it was installed with.
            }
        }
    }

    private static void SetIfDirectory(delegate* unmanaged<byte*, byte*, int, int> setenv, string name, string directory)
    {
        if (!Directory.Exists(directory))
            return;
        byte* key = Utf8(name);
        byte* value = Utf8(directory + "/");
        setenv(key, value, 0); // A value the user set wins.
        NativeMemory.Free(key);
        NativeMemory.Free(value);
    }

    private static void Resolve(nint libc, nint glib, nint gobject, nint gio, nint webkit)
    {
        poll = (delegate* unmanaged<GPollFD*, nuint, int, int>)Export(libc, "poll");
        eventfd = (delegate* unmanaged<uint, int, int>)Export(libc, "eventfd");
        write = (delegate* unmanaged<int, void*, nuint, nint>)Export(libc, "write");
        close = (delegate* unmanaged<int, int>)Export(libc, "close");
        g_free = (delegate* unmanaged<nint, void>)Export(glib, "g_free");
        g_bytes_get_data = (delegate* unmanaged<nint, nuint*, void*>)Export(glib, "g_bytes_get_data");
        g_bytes_unref = (delegate* unmanaged<nint, void>)Export(glib, "g_bytes_unref");
        g_error_free = (delegate* unmanaged<nint, void>)Export(glib, "g_error_free");
        g_main_context_default = (delegate* unmanaged<nint>)Export(glib, "g_main_context_default");
        g_main_context_acquire = (delegate* unmanaged<nint, int>)Export(glib, "g_main_context_acquire");
        g_main_context_release = (delegate* unmanaged<nint, void>)Export(glib, "g_main_context_release");
        g_main_context_prepare = (delegate* unmanaged<nint, int*, int>)Export(glib, "g_main_context_prepare");
        g_main_context_query = (delegate* unmanaged<nint, int, int*, GPollFD*, int, int>)Export(glib, "g_main_context_query");
        g_main_context_check = (delegate* unmanaged<nint, int, GPollFD*, int, int>)Export(glib, "g_main_context_check");
        g_main_context_dispatch = (delegate* unmanaged<nint, void>)Export(glib, "g_main_context_dispatch");
        g_main_context_wakeup = (delegate* unmanaged<nint, void>)Export(glib, "g_main_context_wakeup");

        g_object_ref = (delegate* unmanaged<nint, nint>)Export(gobject, "g_object_ref");
        g_object_unref = (delegate* unmanaged<nint, void>)Export(gobject, "g_object_unref");
        g_object_new_with_properties = (delegate* unmanaged<nuint, uint, byte**, GValue*, nint>)Export(gobject, "g_object_new_with_properties");
        g_value_init = (delegate* unmanaged<GValue*, nuint, GValue*>)Export(gobject, "g_value_init");
        g_value_set_object = (delegate* unmanaged<GValue*, nint, void>)Export(gobject, "g_value_set_object");
        g_value_unset = (delegate* unmanaged<GValue*, void>)Export(gobject, "g_value_unset");
        g_type_query = (delegate* unmanaged<nuint, GTypeQuery*, void>)Export(gobject, "g_type_query");
        g_type_register_static_simple = (delegate* unmanaged<nuint, byte*, uint, void*, uint, void*, int, nuint>)Export(gobject, "g_type_register_static_simple");
        g_object_get_type = (delegate* unmanaged<nuint>)Export(gobject, "g_object_get_type");
        g_signal_connect_data = (delegate* unmanaged<nint, byte*, void*, nint, void*, int, nuint>)Export(gobject, "g_signal_connect_data");
        g_signal_handler_disconnect = (delegate* unmanaged<nint, nuint, void>)Export(gobject, "g_signal_handler_disconnect");
        g_signal_lookup = (delegate* unmanaged<byte*, nuint, int>)Export(gobject, "g_signal_lookup");
        // g_signal_emit_by_name is variadic; on the Linux ABIs this targets (AAPCS64, System V x86-64) integer and
        // pointer arguments of a variadic call are passed exactly as for a fixed signature.
        nint emit = Export(gobject, "g_signal_emit_by_name");
        g_signal_emit_by_name_0 = (delegate* unmanaged<nint, byte*, void>)emit;
        g_signal_emit_by_name_ptr = (delegate* unmanaged<nint, byte*, nint, void>)emit;

        g_cancellable_new = (delegate* unmanaged<nint>)Export(gio, "g_cancellable_new");
        g_cancellable_cancel = (delegate* unmanaged<nint, void>)Export(gio, "g_cancellable_cancel");

        wpe_display_get_type = (delegate* unmanaged<nuint>)Export(webkit, "wpe_display_get_type");
        wpe_view_get_type = (delegate* unmanaged<nuint>)Export(webkit, "wpe_view_get_type");
        wpe_toplevel_headless_get_type = (delegate* unmanaged<nuint>)Export(webkit, "wpe_toplevel_headless_get_type");
        wpe_display_set_primary = (delegate* unmanaged<nint, void>)Export(webkit, "wpe_display_set_primary");
        wpe_display_connect = (delegate* unmanaged<nint, nint*, int>)Export(webkit, "wpe_display_connect");
        wpe_view_get_toplevel = (delegate* unmanaged<nint, nint>)Export(webkit, "wpe_view_get_toplevel");
        wpe_view_set_toplevel = (delegate* unmanaged<nint, nint, void>)Export(webkit, "wpe_view_set_toplevel");
        wpe_view_map = (delegate* unmanaged<nint, void>)Export(webkit, "wpe_view_map");
        wpe_view_set_visible = (delegate* unmanaged<nint, int, void>)Export(webkit, "wpe_view_set_visible");
        wpe_view_focus_in = (delegate* unmanaged<nint, void>)Export(webkit, "wpe_view_focus_in");
        wpe_view_focus_out = (delegate* unmanaged<nint, void>)Export(webkit, "wpe_view_focus_out");
        wpe_view_buffer_rendered = (delegate* unmanaged<nint, nint, void>)Export(webkit, "wpe_view_buffer_rendered");
        wpe_view_buffer_released = (delegate* unmanaged<nint, nint, void>)Export(webkit, "wpe_view_buffer_released");
        wpe_view_event = (delegate* unmanaged<nint, nint, void>)Export(webkit, "wpe_view_event");
        wpe_toplevel_resize = (delegate* unmanaged<nint, int, int, int>)Export(webkit, "wpe_toplevel_resize");
        wpe_toplevel_scale_changed = (delegate* unmanaged<nint, double, void>)Export(webkit, "wpe_toplevel_scale_changed");
        wpe_buffer_import_to_pixels = (delegate* unmanaged<nint, nint*, nint>)Export(webkit, "wpe_buffer_import_to_pixels");
        wpe_buffer_get_width = (delegate* unmanaged<nint, int>)Export(webkit, "wpe_buffer_get_width");
        wpe_buffer_get_height = (delegate* unmanaged<nint, int>)Export(webkit, "wpe_buffer_get_height");
        wpe_event_pointer_button_new = (delegate* unmanaged<int, nint, int, uint, int, uint, double, double, uint, nint>)Export(webkit, "wpe_event_pointer_button_new");
        wpe_event_pointer_move_new = (delegate* unmanaged<int, nint, int, uint, int, double, double, double, double, nint>)Export(webkit, "wpe_event_pointer_move_new");
        wpe_event_scroll_new = (delegate* unmanaged<nint, int, uint, int, double, double, int, int, double, double, nint>)Export(webkit, "wpe_event_scroll_new");
        wpe_event_keyboard_new = (delegate* unmanaged<int, nint, int, uint, int, uint, uint, nint>)Export(webkit, "wpe_event_keyboard_new");
        wpe_event_unref = (delegate* unmanaged<nint, void>)Export(webkit, "wpe_event_unref");
        wpe_unicode_to_keyval = (delegate* unmanaged<uint, uint>)Export(webkit, "wpe_unicode_to_keyval");

        webkit_get_major_version = (delegate* unmanaged<uint>)Export(webkit, "webkit_get_major_version");
        webkit_get_minor_version = (delegate* unmanaged<uint>)Export(webkit, "webkit_get_minor_version");
        webkit_get_micro_version = (delegate* unmanaged<uint>)Export(webkit, "webkit_get_micro_version");
        webkit_web_view_get_type = (delegate* unmanaged<nuint>)Export(webkit, "webkit_web_view_get_type");
        webkit_network_session_get_type = (delegate* unmanaged<nuint>)Export(webkit, "webkit_network_session_get_type");
        webkit_user_content_manager_get_type = (delegate* unmanaged<nuint>)Export(webkit, "webkit_user_content_manager_get_type");
        webkit_network_session_new = (delegate* unmanaged<byte*, byte*, nint>)Export(webkit, "webkit_network_session_new");
        webkit_user_content_manager_new = (delegate* unmanaged<nint>)Export(webkit, "webkit_user_content_manager_new");
        webkit_user_content_manager_register_script_message_handler = (delegate* unmanaged<nint, byte*, byte*, int>)Export(webkit, "webkit_user_content_manager_register_script_message_handler");
        webkit_user_content_manager_unregister_script_message_handler = (delegate* unmanaged<nint, byte*, byte*, void>)Export(webkit, "webkit_user_content_manager_unregister_script_message_handler");
        webkit_user_content_manager_add_script = (delegate* unmanaged<nint, nint, void>)Export(webkit, "webkit_user_content_manager_add_script");
        webkit_user_script_new = (delegate* unmanaged<byte*, int, int, nint, nint, nint>)Export(webkit, "webkit_user_script_new");
        webkit_user_script_unref = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_user_script_unref");
        webkit_web_view_get_wpe_view = (delegate* unmanaged<nint, nint>)Export(webkit, "webkit_web_view_get_wpe_view");
        webkit_web_view_get_settings = (delegate* unmanaged<nint, nint>)Export(webkit, "webkit_web_view_get_settings");
        webkit_settings_set_enable_javascript = (delegate* unmanaged<nint, int, void>)Export(webkit, "webkit_settings_set_enable_javascript");
        webkit_settings_set_enable_developer_extras = (delegate* unmanaged<nint, int, void>)Export(webkit, "webkit_settings_set_enable_developer_extras");
        webkit_settings_set_user_agent = (delegate* unmanaged<nint, byte*, void>)Export(webkit, "webkit_settings_set_user_agent");
        webkit_web_view_load_uri = (delegate* unmanaged<nint, byte*, void>)Export(webkit, "webkit_web_view_load_uri");
        webkit_web_view_load_html = (delegate* unmanaged<nint, byte*, byte*, void>)Export(webkit, "webkit_web_view_load_html");
        webkit_web_view_load_request = (delegate* unmanaged<nint, nint, void>)Export(webkit, "webkit_web_view_load_request");
        webkit_web_view_go_back = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_web_view_go_back");
        webkit_web_view_go_forward = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_web_view_go_forward");
        webkit_web_view_reload = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_web_view_reload");
        webkit_web_view_stop_loading = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_web_view_stop_loading");
        webkit_web_view_can_go_back = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_web_view_can_go_back");
        webkit_web_view_can_go_forward = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_web_view_can_go_forward");
        webkit_web_view_get_title = (delegate* unmanaged<nint, byte*>)Export(webkit, "webkit_web_view_get_title");
        webkit_web_view_get_uri = (delegate* unmanaged<nint, byte*>)Export(webkit, "webkit_web_view_get_uri");
        webkit_web_view_set_zoom_level = (delegate* unmanaged<nint, double, void>)Export(webkit, "webkit_web_view_set_zoom_level");
        webkit_web_view_get_back_forward_list = (delegate* unmanaged<nint, nint>)Export(webkit, "webkit_web_view_get_back_forward_list");
        webkit_web_view_evaluate_javascript = (delegate* unmanaged<nint, byte*, nint, byte*, byte*, nint, void*, nint, void>)Export(webkit, "webkit_web_view_evaluate_javascript");
        webkit_web_view_evaluate_javascript_finish = (delegate* unmanaged<nint, nint, nint*, nint>)Export(webkit, "webkit_web_view_evaluate_javascript_finish");
        webkit_web_view_try_close = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_web_view_try_close");
        webkit_policy_decision_use = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_policy_decision_use");
        webkit_policy_decision_ignore = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_policy_decision_ignore");
        webkit_navigation_policy_decision_get_navigation_action = (delegate* unmanaged<nint, nint>)Export(webkit, "webkit_navigation_policy_decision_get_navigation_action");
        webkit_navigation_action_get_request = (delegate* unmanaged<nint, nint>)Export(webkit, "webkit_navigation_action_get_request");
        webkit_navigation_action_is_redirect = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_navigation_action_is_redirect");
        webkit_uri_request_get_uri = (delegate* unmanaged<nint, byte*>)Export(webkit, "webkit_uri_request_get_uri");
        webkit_response_policy_decision_get_response = (delegate* unmanaged<nint, nint>)Export(webkit, "webkit_response_policy_decision_get_response");
        webkit_response_policy_decision_is_main_frame_main_resource = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_response_policy_decision_is_main_frame_main_resource");
        webkit_uri_response_get_status_code = (delegate* unmanaged<nint, uint>)Export(webkit, "webkit_uri_response_get_status_code");
        jsc_value_is_string = (delegate* unmanaged<nint, int>)Export(webkit, "jsc_value_is_string");
        jsc_value_is_undefined = (delegate* unmanaged<nint, int>)Export(webkit, "jsc_value_is_undefined");
        jsc_value_to_string = (delegate* unmanaged<nint, byte*>)Export(webkit, "jsc_value_to_string");
        jsc_value_to_json = (delegate* unmanaged<nint, uint, byte*>)Export(webkit, "jsc_value_to_json");
        webkit_script_dialog_get_dialog_type = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_script_dialog_get_dialog_type");
        webkit_script_dialog_get_message = (delegate* unmanaged<nint, byte*>)Export(webkit, "webkit_script_dialog_get_message");
        webkit_script_dialog_confirm_set_confirmed = (delegate* unmanaged<nint, int, void>)Export(webkit, "webkit_script_dialog_confirm_set_confirmed");
        webkit_script_dialog_prompt_get_default_text = (delegate* unmanaged<nint, byte*>)Export(webkit, "webkit_script_dialog_prompt_get_default_text");
        webkit_script_dialog_prompt_set_text = (delegate* unmanaged<nint, byte*, void>)Export(webkit, "webkit_script_dialog_prompt_set_text");
        webkit_script_dialog_ref = (delegate* unmanaged<nint, nint>)Export(webkit, "webkit_script_dialog_ref");
        webkit_script_dialog_unref = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_script_dialog_unref");
        webkit_script_dialog_close = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_script_dialog_close");
        webkit_option_menu_get_n_items = (delegate* unmanaged<nint, uint>)Export(webkit, "webkit_option_menu_get_n_items");
        webkit_option_menu_get_item = (delegate* unmanaged<nint, uint, nint>)Export(webkit, "webkit_option_menu_get_item");
        webkit_option_menu_item_get_label = (delegate* unmanaged<nint, byte*>)Export(webkit, "webkit_option_menu_item_get_label");
        webkit_option_menu_item_is_enabled = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_option_menu_item_is_enabled");
        webkit_option_menu_item_is_selected = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_option_menu_item_is_selected");
        webkit_option_menu_item_is_group_label = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_option_menu_item_is_group_label");
        webkit_option_menu_item_is_group_child = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_option_menu_item_is_group_child");
        webkit_option_menu_activate_item = (delegate* unmanaged<nint, uint, void>)Export(webkit, "webkit_option_menu_activate_item");
        webkit_option_menu_close = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_option_menu_close");
        webkit_file_chooser_request_get_select_multiple = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_file_chooser_request_get_select_multiple");
        webkit_file_chooser_request_select_files = (delegate* unmanaged<nint, byte**, void>)Export(webkit, "webkit_file_chooser_request_select_files");
        webkit_file_chooser_request_cancel = (delegate* unmanaged<nint, void>)Export(webkit, "webkit_file_chooser_request_cancel");
        webkit_hit_test_result_context_is_link = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_hit_test_result_context_is_link");
        webkit_hit_test_result_get_link_uri = (delegate* unmanaged<nint, byte*>)Export(webkit, "webkit_hit_test_result_get_link_uri");
        webkit_hit_test_result_context_is_editable = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_hit_test_result_context_is_editable");
        webkit_hit_test_result_context_is_selection = (delegate* unmanaged<nint, int>)Export(webkit, "webkit_hit_test_result_context_is_selection");
        webkit_web_view_execute_editing_command = (delegate* unmanaged<nint, byte*, void>)Export(webkit, "webkit_web_view_execute_editing_command");
        wpe_clipboard_get_type = (delegate* unmanaged<nuint>)Export(webkit, "wpe_clipboard_get_type");
        wpe_clipboard_content_new = (delegate* unmanaged<nint>)Export(webkit, "wpe_clipboard_content_new");
        wpe_clipboard_content_set_text = (delegate* unmanaged<nint, byte*, void>)Export(webkit, "wpe_clipboard_content_set_text");
        wpe_clipboard_content_get_text = (delegate* unmanaged<nint, byte*>)Export(webkit, "wpe_clipboard_content_get_text");
        wpe_clipboard_content_unref = (delegate* unmanaged<nint, void>)Export(webkit, "wpe_clipboard_content_unref");
        wpe_clipboard_set_content = (delegate* unmanaged<nint, nint, void>)Export(webkit, "wpe_clipboard_set_content");
        wpe_input_method_context_get_type = (delegate* unmanaged<nuint>)Export(webkit, "wpe_input_method_context_get_type");
        wpe_input_method_context_get_view = (delegate* unmanaged<nint, nint>)Export(webkit, "wpe_input_method_context_get_view");
        wpe_input_method_underline_new = (delegate* unmanaged<uint, uint, nint>)Export(webkit, "wpe_input_method_underline_new");
        g_list_append = (delegate* unmanaged<nint, nint, nint>)Export(glib, "g_list_append");
        g_strdup = (delegate* unmanaged<byte*, byte*>)Export(glib, "g_strdup");
    }

    private static nint Export(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out nint address)
            ? address
            : throw new EntryPointNotFoundException(name);

    // ---- Helpers ----

    /// <summary>A NUL-terminated UTF-8 copy of <paramref name="text"/> in native memory; free with <see cref="NativeMemory.Free"/>.</summary>
    internal static byte* Utf8(string text)
    {
        int count = Encoding.UTF8.GetByteCount(text);
        byte* buffer = (byte*)NativeMemory.Alloc((nuint)count + 1);
        Encoding.UTF8.GetBytes(text, new Span<byte>(buffer, count));
        buffer[count] = 0;
        return buffer;
    }

    internal static string? FromUtf8(byte* text) => text == null ? null : Marshal.PtrToStringUTF8((nint)text);

    /// <summary>Reads and frees a <c>char*</c> the callee allocated.</summary>
    internal static string? TakeUtf8(byte* text)
    {
        if (text == null)
            return null;
        string? result = Marshal.PtrToStringUTF8((nint)text);
        g_free((nint)text);
        return result;
    }

    /// <summary>The message of a <c>GError</c>, which is freed.</summary>
    internal static string TakeError(nint error)
    {
        if (error == 0)
            return "Unknown error";
        string message = FromUtf8(((GError*)error)->Message) ?? "Unknown error";
        g_error_free(error);
        return message;
    }

    /// <summary>Connects a signal handler. The handler is an <c>[UnmanagedCallersOnly]</c> function pointer.</summary>
    internal static nuint Connect(nint instance, string signal, void* handler, nint userData)
    {
        byte* name = Utf8(signal);
        try
        {
            return g_signal_connect_data(instance, name, handler, userData, null, 0);
        }
        finally
        {
            NativeMemory.Free(name);
        }
    }

    /// <summary>Creates a GObject of <paramref name="type"/> with object-valued construct properties.</summary>
    internal static nint NewObject(nuint type, ReadOnlySpan<(string Name, nuint Type, nint Value)> properties)
    {
        int n = properties.Length;
        byte** names = stackalloc byte*[Math.Max(n, 1)];
        GValue* values = stackalloc GValue[Math.Max(n, 1)];
        new Span<GValue>(values, Math.Max(n, 1)).Clear();
        try
        {
            for (int i = 0; i < n; i++)
            {
                names[i] = Utf8(properties[i].Name);
                g_value_init(&values[i], properties[i].Type);
                g_value_set_object(&values[i], properties[i].Value);
            }

            return g_object_new_with_properties(type, (uint)n, names, values);
        }
        finally
        {
            for (int i = 0; i < n; i++)
            {
                g_value_unset(&values[i]);
                NativeMemory.Free(names[i]);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GValue
    {
        public nuint Type;
        public long Data0;
        public long Data1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GTypeQuery
    {
        public nuint Type;
        public byte* TypeName;
        public uint ClassSize;
        public uint InstanceSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GPollFD
    {
        public int Fd;
        public ushort Events;
        public ushort Revents;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GError
    {
        public uint Domain;
        public int Code;
        public byte* Message;
    }
}
