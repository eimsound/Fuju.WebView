using Fuju.Input;
using Fuju.Platform;

namespace Fuju.WebView.Linux;

/// <summary>
/// Fuju's key events in the terms WPE's keyboard events take: an X keysym for the logical key (what the page sees as
/// <c>key</c>) and an XKB keycode, the Linux evdev code plus 8, for the physical key (<c>code</c>).
/// </summary>
internal static class WpeKeys
{
    /// <summary>The keysym for <paramref name="key"/>, or 0 when it has none.</summary>
    internal static unsafe uint Keysym(Key key)
    {
        if (key.IsCharacter)
            return key.CodePoint > 0 ? WpeNative.wpe_unicode_to_keyval((uint)key.CodePoint) : 0;

        return key.Named switch
        {
            NamedKey.Enter => 0xff0d,
            NamedKey.Tab => 0xff09,
            NamedKey.Backspace => 0xff08,
            NamedKey.Escape => 0xff1b,
            NamedKey.Delete => 0xffff,
            NamedKey.Insert => 0xff63,
            NamedKey.Clear => 0xff0b,
            NamedKey.Home => 0xff50,
            NamedKey.ArrowLeft => 0xff51,
            NamedKey.ArrowUp => 0xff52,
            NamedKey.ArrowRight => 0xff53,
            NamedKey.ArrowDown => 0xff54,
            NamedKey.PageUp => 0xff55,
            NamedKey.PageDown => 0xff56,
            NamedKey.End => 0xff57,
            NamedKey.ContextMenu => 0xff67,
            NamedKey.Help => 0xff6a,
            NamedKey.Pause => 0xff13,
            NamedKey.PrintScreen => 0xff61,
            NamedKey.ScrollLock => 0xff14,
            NamedKey.NumLock => 0xff7f,
            NamedKey.CapsLock => 0xffe5,
            NamedKey.Shift => 0xffe1,
            NamedKey.Control => 0xffe3,
            NamedKey.Alt => 0xffe9,
            NamedKey.Meta => 0xffeb,
            NamedKey.AltGraph => 0xfe03,
            NamedKey.Compose => 0xff20,
            NamedKey.ModeChange => 0xff7e,
            NamedKey.Convert => 0xff23,
            NamedKey.NonConvert => 0xff22,
            NamedKey.KanaMode => 0xff2d,
            NamedKey.Eisu => 0xff30,
            NamedKey.HangulMode => 0xff31,
            NamedKey.HanjaMode => 0xff34,
            >= NamedKey.F1 and <= NamedKey.F24 => 0xffbe + (uint)(key.Named - NamedKey.F1),
            NamedKey.AudioVolumeDown => 0x1008ff11,
            NamedKey.AudioVolumeMute => 0x1008ff12,
            NamedKey.AudioVolumeUp => 0x1008ff13,
            NamedKey.MediaPlayPause => 0x1008ff14,
            NamedKey.MediaStop => 0x1008ff15,
            NamedKey.MediaTrackPrevious => 0x1008ff16,
            NamedKey.MediaTrackNext => 0x1008ff17,
            NamedKey.BrowserHome => 0x1008ff18,
            NamedKey.LaunchMail => 0x1008ff19,
            NamedKey.BrowserSearch => 0x1008ff1b,
            NamedKey.BrowserBack => 0x1008ff26,
            NamedKey.BrowserForward => 0x1008ff27,
            NamedKey.BrowserStop => 0x1008ff28,
            NamedKey.BrowserRefresh => 0x1008ff29,
            NamedKey.BrowserFavorites => 0x1008ff30,
            NamedKey.Eject => 0x1008ff2c,
            NamedKey.Power => 0x1008ff2a,
            NamedKey.Standby => 0x1008ff10,
            NamedKey.WakeUp => 0x1008ff2b,
            NamedKey.LaunchApplication1 => 0x1008ff40,
            NamedKey.LaunchApplication2 => 0x1008ff41,
            _ => 0,
        };
    }

    /// <summary>The XKB keycode (evdev code + 8) for <paramref name="code"/>, or 0 when it has none.</summary>
    internal static uint Keycode(KeyCode code)
    {
        uint evdev = code switch
        {
            KeyCode.Escape => 1,
            >= KeyCode.Digit1 and <= KeyCode.Digit9 => 2 + (uint)(code - KeyCode.Digit1),
            KeyCode.Digit0 => 11,
            KeyCode.Minus => 12,
            KeyCode.Equal => 13,
            KeyCode.Backspace => 14,
            KeyCode.Tab => 15,
            KeyCode.KeyQ => 16, KeyCode.KeyW => 17, KeyCode.KeyE => 18, KeyCode.KeyR => 19, KeyCode.KeyT => 20,
            KeyCode.KeyY => 21, KeyCode.KeyU => 22, KeyCode.KeyI => 23, KeyCode.KeyO => 24, KeyCode.KeyP => 25,
            KeyCode.BracketLeft => 26,
            KeyCode.BracketRight => 27,
            KeyCode.Enter => 28,
            KeyCode.ControlLeft => 29,
            KeyCode.KeyA => 30, KeyCode.KeyS => 31, KeyCode.KeyD => 32, KeyCode.KeyF => 33, KeyCode.KeyG => 34,
            KeyCode.KeyH => 35, KeyCode.KeyJ => 36, KeyCode.KeyK => 37, KeyCode.KeyL => 38,
            KeyCode.Semicolon => 39,
            KeyCode.Quote => 40,
            KeyCode.Backquote => 41,
            KeyCode.ShiftLeft => 42,
            KeyCode.Backslash => 43,
            KeyCode.KeyZ => 44, KeyCode.KeyX => 45, KeyCode.KeyC => 46, KeyCode.KeyV => 47, KeyCode.KeyB => 48,
            KeyCode.KeyN => 49, KeyCode.KeyM => 50,
            KeyCode.Comma => 51,
            KeyCode.Period => 52,
            KeyCode.Slash => 53,
            KeyCode.ShiftRight => 54,
            KeyCode.NumpadMultiply => 55,
            KeyCode.AltLeft => 56,
            KeyCode.Space => 57,
            KeyCode.CapsLock => 58,
            >= KeyCode.F1 and <= KeyCode.F10 => 59 + (uint)(code - KeyCode.F1),
            KeyCode.NumLock => 69,
            KeyCode.ScrollLock => 70,
            KeyCode.Numpad7 => 71, KeyCode.Numpad8 => 72, KeyCode.Numpad9 => 73,
            KeyCode.NumpadSubtract => 74,
            KeyCode.Numpad4 => 75, KeyCode.Numpad5 => 76, KeyCode.Numpad6 => 77,
            KeyCode.NumpadAdd => 78,
            KeyCode.Numpad1 => 79, KeyCode.Numpad2 => 80, KeyCode.Numpad3 => 81, KeyCode.Numpad0 => 82,
            KeyCode.NumpadDecimal => 83,
            KeyCode.IntlBackslash => 86,
            KeyCode.F11 => 87,
            KeyCode.F12 => 88,
            KeyCode.IntlRo => 89,
            KeyCode.KanaMode => 93,
            KeyCode.Convert => 92,
            KeyCode.NonConvert => 94,
            KeyCode.NumpadEnter => 96,
            KeyCode.ControlRight => 97,
            KeyCode.NumpadDivide => 98,
            KeyCode.PrintScreen => 99,
            KeyCode.AltRight => 100,
            KeyCode.Home => 102,
            KeyCode.ArrowUp => 103,
            KeyCode.PageUp => 104,
            KeyCode.ArrowLeft => 105,
            KeyCode.ArrowRight => 106,
            KeyCode.End => 107,
            KeyCode.ArrowDown => 108,
            KeyCode.PageDown => 109,
            KeyCode.Insert => 110,
            KeyCode.Delete => 111,
            KeyCode.AudioVolumeMute => 113,
            KeyCode.AudioVolumeDown => 114,
            KeyCode.AudioVolumeUp => 115,
            KeyCode.Power => 116,
            KeyCode.NumpadEqual => 117,
            KeyCode.Pause => 119,
            KeyCode.NumpadComma => 121,
            KeyCode.Lang1 => 122,
            KeyCode.Lang2 => 123,
            KeyCode.IntlYen => 124,
            KeyCode.MetaLeft => 125,
            KeyCode.MetaRight => 126,
            KeyCode.ContextMenu => 127,
            KeyCode.BrowserStop => 128,
            KeyCode.Help => 138,
            KeyCode.LaunchApp2 => 140,
            KeyCode.Sleep => 142,
            KeyCode.WakeUp => 143,
            KeyCode.LaunchMail => 155,
            KeyCode.BrowserFavorites => 156,
            KeyCode.LaunchApp1 => 157,
            KeyCode.BrowserBack => 158,
            KeyCode.BrowserForward => 159,
            KeyCode.Eject => 161,
            KeyCode.MediaTrackNext => 163,
            KeyCode.MediaPlayPause => 164,
            KeyCode.MediaTrackPrevious => 165,
            KeyCode.MediaStop => 166,
            KeyCode.BrowserHome => 172,
            KeyCode.BrowserRefresh => 173,
            >= KeyCode.F13 and <= KeyCode.F24 => 183 + (uint)(code - KeyCode.F13),
            KeyCode.BrowserSearch => 217,
            KeyCode.MediaSelect => 226,
            KeyCode.Fn => 464,
            _ => 0,
        };
        return evdev == 0 ? 0 : evdev + 8;
    }

    /// <summary>WPE's keyboard modifier flags for Fuju's.</summary>
    internal static int Modifiers(KeyModifiers modifiers)
    {
        int result = 0;
        if ((modifiers & KeyModifiers.Control) != 0)
            result |= 1 << 0;
        if ((modifiers & KeyModifiers.Shift) != 0)
            result |= 1 << 1;
        if ((modifiers & KeyModifiers.Alt) != 0)
            result |= 1 << 2;
        if ((modifiers & KeyModifiers.Meta) != 0)
            result |= 1 << 3;
        return result;
    }

    /// <summary>The CSS cursor names WebKit asks for, as Fuju cursor shapes.</summary>
    internal static CursorShape Cursor(string name) => name switch
    {
        "pointer" => CursorShape.PointingHand,
        "text" => CursorShape.Text,
        "vertical-text" => CursorShape.VerticalText,
        "crosshair" => CursorShape.Crosshair,
        "grab" => CursorShape.Grab,
        "grabbing" => CursorShape.Grabbing,
        "not-allowed" or "no-drop" => CursorShape.NotAllowed,
        "copy" => CursorShape.Copy,
        "alias" => CursorShape.Link,
        "context-menu" => CursorShape.ContextMenu,
        "help" => CursorShape.Help,
        "wait" => CursorShape.Wait,
        "progress" => CursorShape.Progress,
        "move" or "all-scroll" => CursorShape.Move,
        "ew-resize" or "e-resize" or "w-resize" => CursorShape.ResizeLeftRight,
        "ns-resize" or "n-resize" or "s-resize" => CursorShape.ResizeUpDown,
        "nwse-resize" or "nw-resize" or "se-resize" => CursorShape.ResizeTopLeftBottomRight,
        "nesw-resize" or "ne-resize" or "sw-resize" => CursorShape.ResizeTopRightBottomLeft,
        "col-resize" => CursorShape.ResizeColumn,
        "row-resize" => CursorShape.ResizeRow,
        "zoom-in" => CursorShape.ZoomIn,
        "zoom-out" => CursorShape.ZoomOut,
        "none" => CursorShape.Hidden,
        _ => CursorShape.Arrow,
    };
}
