using System.Runtime.InteropServices;
using static Fuju.WebView.Linux.WpeNative;

namespace Fuju.WebView.Linux;

/// <summary>
/// Drives GLib's default main context, on which WebKit runs its IPC, timers and callbacks, from Fuju's UI thread.
/// </summary>
/// <remarks>
/// <para>
/// GLib's own loop cannot run: the UI thread sleeps in Fuju's <c>poll</c>. So the context is driven by hand, in the
/// documented order (<c>g_main_context_prepare</c>, <c>query</c>, poll, <c>check</c>, <c>dispatch</c>): the UI thread
/// prepares and queries, a background thread only waits in <c>poll</c> on the descriptors GLib asked for, and the UI
/// thread then checks and dispatches. Every GLib source, and so every WebKit callback, runs on the UI thread, which owns
/// the context (<c>g_main_context_acquire</c>) for as long as a web view exists.
/// </para>
/// <para>
/// A wake-up of the context (another thread adding a source, <c>g_main_context_wakeup</c>) makes GLib's own wake-up
/// descriptor readable, which is among those polled. A second eventfd stops the poll thread.
/// </para>
/// </remarks>
internal static unsafe class WpeMainLoop
{
    private const short PollIn = 1;

    private static int s_users;
    private static nint s_context;
    private static Action<Action>? s_post;
    private static Thread? s_thread;
    private static volatile bool s_running;
    private static int s_stopFd = -1;

    // Written by the UI thread before the poll thread is released, read by it after; and the reverse for the results.
    private static GPollFD* s_fds;
    private static int s_capacity;
    private static int s_count;
    private static int s_timeout;
    private static int s_priority;
    private static readonly SemaphoreSlim s_pollRequested = new(0);
    private static readonly Action s_onPolled = CheckAndDispatch;

    /// <summary>
    /// Starts driving the context, or counts another user. Called on the UI thread, with the window of the web view: its
    /// <see cref="AppWindow.Post"/> carries the work to the UI thread, independently of any component's scope.
    /// </summary>
    internal static void Retain(AppWindow window)
    {
        if (s_users++ > 0)
            return;

        s_post = window.Post;
        s_context = g_main_context_default();
        if (g_main_context_acquire(s_context) == 0)
            throw new InvalidOperationException("GLib's default main context is owned by another thread.");

        while (s_pollRequested.Wait(0))
        {
            // A stop leaves the release that woke the old poll thread behind; the new thread must not consume it.
        }

        s_capacity = 32;
        s_fds = (GPollFD*)NativeMemory.Alloc((nuint)(s_capacity + 1), (nuint)sizeof(GPollFD));
        s_stopFd = eventfd(0, 0x80000 /* EFD_CLOEXEC */);
        s_running = true;
        s_thread = new Thread(PollThread) { IsBackground = true, Name = "Fuju WPE GLib poll" };
        s_thread.Start();
        PrepareAndPoll();
    }

    /// <summary>Stops driving the context once its last user is gone. Called on the UI thread.</summary>
    internal static void Release()
    {
        if (--s_users > 0)
            return;

        s_running = false;
        ulong one = 1;
        write(s_stopFd, &one, sizeof(ulong));
        s_pollRequested.Release();
        s_thread?.Join();
        s_thread = null;
        close(s_stopFd);
        s_stopFd = -1;
        g_main_context_release(s_context);
        NativeMemory.Free(s_fds);
        s_fds = null;
        s_post = null;
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread later, outside any scope (nothing if the loop is stopped).</summary>
    internal static void Post(Action action) => s_post?.Invoke(action);

    /// <summary>Asks the poll to return so that work queued on the context from the UI thread runs promptly.</summary>
    internal static void Wake()
    {
        if (s_running)
            g_main_context_wakeup(s_context);
    }

    private static void PrepareAndPoll()
    {
        if (!s_running)
            return;

        int priority;
        g_main_context_prepare(s_context, &priority);
        int timeout;
        int count = g_main_context_query(s_context, priority, &timeout, s_fds, s_capacity);
        if (count > s_capacity)
        {
            s_capacity = count + 16;
            NativeMemory.Free(s_fds);
            s_fds = (GPollFD*)NativeMemory.Alloc((nuint)(s_capacity + 1), (nuint)sizeof(GPollFD));
            count = g_main_context_query(s_context, priority, &timeout, s_fds, s_capacity);
        }

        s_count = count;
        s_timeout = timeout;
        s_priority = priority;
        s_pollRequested.Release();
    }

    private static void CheckAndDispatch()
    {
        if (!s_running)
            return;
        if (g_main_context_check(s_context, s_priority, s_fds, s_count) != 0)
            g_main_context_dispatch(s_context);
        PrepareAndPoll();
    }

    private static void PollThread()
    {
        while (true)
        {
            s_pollRequested.Wait();
            if (!s_running)
                return;

            int count = s_count;
            s_fds[count] = new GPollFD { Fd = s_stopFd, Events = (ushort)PollIn };
            for (int i = 0; i <= count; i++)
                s_fds[i].Revents = 0;
            // An interrupted poll (EINTR) returns early; the UI thread then checks, finds nothing ready, and polls again.
            _ = poll(s_fds, (nuint)(count + 1), s_timeout);

            if (!s_running)
                return;
            s_post!(s_onPolled);
        }
    }
}
