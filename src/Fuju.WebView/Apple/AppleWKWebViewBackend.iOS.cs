using System.Runtime.InteropServices;

namespace Fuju.WebView;

/// <summary>On iOS, a page's <c>alert</c>, <c>confirm</c> and <c>prompt</c>: UIKit alerts, answered asynchronously.</summary>
internal sealed unsafe partial class AppleWKWebViewBackend
{
    [UnmanagedCallersOnly]
    private static void RunAlertController(nint self, nint cmd, nint webView, nint message, nint frame, BlockHeader* completion)
    {
        nint handler = (nint)Rt.BlockCopy(completion);
        Present(self, message, frame, defaultText: null, cancellable: false, (_, _) =>
        {
            InvokeBlock((BlockHeader*)handler);
            Rt.BlockRelease((void*)handler);
        });
    }

    [UnmanagedCallersOnly]
    private static void RunConfirmController(nint self, nint cmd, nint webView, nint message, nint frame, BlockHeader* completion)
    {
        nint handler = (nint)Rt.BlockCopy(completion);
        Present(self, message, frame, defaultText: null, cancellable: true, (accepted, _) =>
        {
            InvokeBlock((BlockHeader*)handler, accepted ? (byte)1 : (byte)0);
            Rt.BlockRelease((void*)handler);
        });
    }

    [UnmanagedCallersOnly]
    private static void RunTextInputController(nint self, nint cmd, nint webView, nint prompt, nint defaultText, nint frame, BlockHeader* completion)
    {
        nint handler = (nint)Rt.BlockCopy(completion);
        Present(self, prompt, frame, ToManagedString(defaultText) ?? string.Empty, cancellable: true, (accepted, text) =>
        {
            nint result = accepted ? NewString(text ?? string.Empty) : 0;
            InvokeBlock((BlockHeader*)handler, result);
            Rt.Release(result);
            Rt.BlockRelease((void*)handler);
        });
    }

    /// <summary>Shows the alert for the instance <paramref name="self"/> delegates for, or answers at once without one.</summary>
    private static void Present(nint self, nint message, nint frame, string? defaultText, bool cancellable, Action<bool, string?> done)
    {
        try
        {
            if (ByDelegate(self) is { } instance && instance.PresentAlert(ToManagedString(message) ?? string.Empty, FrameOriginText(frame), defaultText, cancellable, done))
                return;
        }
        catch (Exception e)
        {
            Report(e);
        }

        done(false, null);
    }

    private sealed partial class WKWebViewInstance
    {
        /// <summary>The alerts on screen by their controller, each with the action that answers it as cancelled.</summary>
        private readonly Dictionary<nint, Action> _alerts = [];

        /// <summary>
        /// Presents a UIKit alert over the window: the page's message under its origin, a text field for a prompt, OK
        /// and, but for an alert, Cancel. <paramref name="done"/> runs once, with whether it was accepted and the text.
        /// </summary>
        /// <returns>Whether the alert is shown; <see langword="false"/> when the window has nothing to present it from.</returns>
        internal bool PresentAlert(string message, string? origin, string? defaultText, bool cancellable, Action<bool, string?> done)
        {
            nint presenter = TopController();
            if (presenter == 0)
                return false;

            const nint UIAlertControllerStyleAlert = 1;
            nint title = origin is null ? 0 : NewString(origin);
            nint text = NewString(message);
            nint controller = Rt.Retain(M.Id(Rt.Class("UIAlertController"), Sel.AlertControllerWithTitleMessagePreferredStyle, title, text, UIAlertControllerStyleAlert));
            Rt.Release(title);
            Rt.Release(text);

            bool answered = false;
            void Answer(bool accepted)
            {
                if (answered)
                    return;
                answered = true;
                string? value = null;
                if (accepted && defaultText is not null)
                {
                    nint fields = M.Id(controller, Sel.TextFields);
                    if (fields != 0 && M.ULong(fields, Sel.Count) > 0)
                        value = ToManagedString(M.Id(M.Id(fields, Sel.ObjectAtIndex, (nuint)0), Sel.Text));
                }

                _alerts.Remove(controller);
                Rt.Release(controller);
                done(accepted, value ?? (accepted ? defaultText : null));
            }

            if (defaultText is not null)
            {
                M.Void(controller, Sel.AddTextFieldWithConfigurationHandler, (nint)0);
                nint fields = M.Id(controller, Sel.TextFields);
                if (fields != 0 && M.ULong(fields, Sel.Count) > 0)
                {
                    nint initial = NewString(defaultText);
                    M.Void(M.Id(fields, Sel.ObjectAtIndex, (nuint)0), Sel.SetText, initial);
                    Rt.Release(initial);
                }
            }

            const nint UIAlertActionStyleDefault = 0;
            const nint UIAlertActionStyleCancel = 1;
            AddAction(controller, "OK", UIAlertActionStyleDefault, () => Answer(true));
            if (cancellable)
                AddAction(controller, "Cancel", UIAlertActionStyleCancel, () => Answer(false));

            _alerts[controller] = () => Answer(false);
            M.Void(presenter, Sel.PresentViewControllerAnimatedCompletion, controller, (byte)1, 0);
            return true;
        }

        /// <summary>The web view is going: its alerts close, answered as cancelled.</summary>
        private void CloseAlerts()
        {
            foreach (nint controller in _alerts.Keys.ToArray())
            {
                Action cancel = _alerts[controller];
                M.Void(controller, Sel.DismissViewControllerAnimatedCompletion, (byte)0, 0);
                cancel();
            }
        }

        /// <summary>The view controller at the top of the window's presentations, which presents the next one.</summary>
        private nint TopController()
        {
            nint window = _hostView == 0 ? 0 : M.Id(_hostView, Sel.Window);
            nint controller = window == 0 ? 0 : M.Id(window, Sel.RootViewController);
            for (nint presented; controller != 0 && (presented = M.Id(controller, Sel.PresentedViewController)) != 0;)
                controller = presented;
            return controller;
        }

        private static void AddAction(nint controller, string title, nint style, Action pressed)
        {
            nint text = NewString(title);
            void* block = ActionBlocks.Create(_ => pressed());
            try
            {
                M.Void(controller, Sel.AddAction, M.Id(Rt.Class("UIAlertAction"), Sel.ActionWithTitleStyleHandler, text, style, (nint)block));
            }
            finally
            {
                Rt.BlockRelease(block); // The action keeps its own copy.
                Rt.Release(text);
            }
        }
    }

    /// <summary>A heap block of type <c>void (^)(id)</c> that runs a managed action with its argument.</summary>
    private static class ActionBlocks
    {
        private const int HasCopyDispose = 1 << 25;
        private const int HasSignature = 1 << 30;

        [StructLayout(LayoutKind.Sequential)]
        private struct Literal
        {
            public void* Isa;
            public int Flags;
            public int Reserved;
            public void* Invoke;
            public Descriptor* Descriptor;
            public nint Handle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Descriptor
        {
            public nuint Reserved;
            public nuint Size;
            public void* Copy;
            public void* Dispose;
            public byte* Signature;
        }

        private static Descriptor* s_descriptor;

        internal static void* Create(Action<nint> action)
        {
            if (s_descriptor == null)
            {
                ReadOnlySpan<byte> signature = "v16@?0@8"u8;
                var descriptor = (Descriptor*)NativeMemory.Alloc((nuint)sizeof(Descriptor));
                descriptor->Reserved = 0;
                descriptor->Size = (nuint)sizeof(Literal);
                descriptor->Copy = (delegate* unmanaged<Literal*, Literal*, void>)&Copy;
                descriptor->Dispose = (delegate* unmanaged<Literal*, void>)&Dispose;
                byte* text = (byte*)NativeMemory.Alloc((nuint)signature.Length + 1);
                signature.CopyTo(new Span<byte>(text, signature.Length));
                text[signature.Length] = 0;
                descriptor->Signature = text;
                s_descriptor = descriptor;
            }

            Literal* literal = (Literal*)NativeMemory.Alloc((nuint)sizeof(Literal));
            literal->Isa = Rt.StackBlockClass;
            literal->Flags = HasCopyDispose | HasSignature;
            literal->Reserved = 0;
            literal->Invoke = (delegate* unmanaged<Literal*, nint, void>)&Invoke;
            literal->Descriptor = s_descriptor;
            literal->Handle = GCHandle.ToIntPtr(GCHandle.Alloc(action));
            void* heap = Rt.BlockCopy(literal);
            NativeMemory.Free(literal); // The handle now belongs to the heap block, which frees it when it is disposed.
            return heap;
        }

        [UnmanagedCallersOnly]
        private static void Copy(Literal* destination, Literal* source)
        {
        }

        [UnmanagedCallersOnly]
        private static void Dispose(Literal* block)
        {
            nint handle = block->Handle;
            block->Handle = 0;
            if (handle != 0)
                GCHandle.FromIntPtr(handle).Free();
        }

        [UnmanagedCallersOnly]
        private static void Invoke(Literal* block, nint argument)
        {
            try
            {
                if (block->Handle != 0 && GCHandle.FromIntPtr(block->Handle).Target is Action<nint> action)
                    action(argument);
            }
            catch (Exception e)
            {
                Report(e);
            }
        }
    }
}
