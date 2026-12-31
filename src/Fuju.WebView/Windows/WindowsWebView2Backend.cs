using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Fuju.WebView;

internal interface IClippedWebViewInstance : IWebViewInstance
{
    void SetClippedBounds(Rect viewportBounds, Rect visibleClipBounds, float scale);
}

/// <summary>
/// Built-in Windows Microsoft Edge WebView2 backend using direct COM vtable calls and loader-free
/// runtime discovery so standalone Native AOT executables work without requiring <c>WebView2Loader.dll</c>.
/// </summary>
internal sealed unsafe partial class WindowsWebView2Backend : IWebViewBackend
{
    internal static WindowsWebView2Backend Instance { get; } = new();

    private static readonly Lock s_runtimeGate = new();
    private static nint s_runtimeModule;
    private static delegate* unmanaged[Stdcall]<char*, char*, void*, void*, int> s_createWithLoader;
    private static delegate* unmanaged[Stdcall]<byte, int, char*, void*, void*, int> s_createInternal;

    private WindowsWebView2Backend()
    {
    }

    public WebViewBackendKind Kind => WebViewBackendKind.WebView2;

    public string Name => "WebView2";

    public bool IsAvailable => OperatingSystem.IsWindows() && TryLocateRuntime(out _, out _, out _);

    public IWebViewInstance Create(AppWindow window, WebViewOptions options, IWebViewCallbacks callbacks)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Microsoft Edge WebView2 is only supported on Windows.");

        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(callbacks);

        nint parentHwnd = window.NativeHandle;
        if (parentHwnd == 0)
            throw new InvalidOperationException("Host window has no native HWND.");

        return new WebView2Instance(parentHwnd, options, callbacks);
    }

    internal static bool TryLocateRuntime(out string? dllPath, out bool isLoaderDll, out string description)
    {
        dllPath = null;
        isLoaderDll = false;
        description = "Microsoft Edge WebView2 runtime not found";

        if (!OperatingSystem.IsWindows())
            return false;

        string? arch = GetArchitectureFolder();
        if (arch is null)
            return false;

        if (TryProbeLoader("WebView2Loader.dll"))
        {
            dllPath = "WebView2Loader.dll";
            isLoaderDll = true;
            description = "Microsoft Edge WebView2 (WebView2Loader.dll)";
            return true;
        }

        string baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(baseDir))
        {
            string localLoader = Path.Combine(baseDir, "WebView2Loader.dll");
            if (File.Exists(localLoader) && TryProbeLoader(localLoader))
            {
                dllPath = localLoader;
                isLoaderDll = true;
                description = "Microsoft Edge WebView2 (WebView2Loader.dll)";
                return true;
            }

            string ridLoader = Path.Combine(baseDir, "runtimes", "win-" + arch, "native", "WebView2Loader.dll");
            if (File.Exists(ridLoader) && TryProbeLoader(ridLoader))
            {
                dllPath = ridLoader;
                isLoaderDll = true;
                description = "Microsoft Edge WebView2 (WebView2Loader.dll)";
                return true;
            }
        }

        if (TryFindEvergreenRuntime(arch, out string? embeddedPath, out string? version))
        {
            dllPath = embeddedPath;
            isLoaderDll = false;
            description = string.IsNullOrEmpty(version)
                ? "Microsoft Edge WebView2 Runtime"
                : $"Microsoft Edge WebView2 Runtime ({version})";
            return true;
        }

        return false;
    }

    private static bool TryProbeLoader(string path)
    {
        if (!NativeLibrary.TryLoad(path, out nint handle))
            return false;

        try
        {
            return NativeLibrary.TryGetExport(handle, "CreateCoreWebView2EnvironmentWithOptions", out _);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static bool TryFindEvergreenRuntime(string arch, out string? dllPath, out string? version)
    {
        // Check ClientState EBWebView path first (matches official WebView2Loader discovery).
        const string ClientStateKey = @"SOFTWARE\Microsoft\EdgeUpdate\ClientState\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        const string ClientsKey = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

        foreach (nint root in (ReadOnlySpan<nint>)[Constants.HKEY_LOCAL_MACHINE, Constants.HKEY_CURRENT_USER])
        {
            if (TryReadRegistryString(root, ClientStateKey, "EBWebView", out string? ebDir) && !string.IsNullOrWhiteSpace(ebDir))
            {
                string trimmed = ebDir.TrimEnd('\\', '/');
                string candidate = Path.Combine(trimmed, "EBWebView", arch, "EmbeddedBrowserWebView.dll");
                if (File.Exists(candidate))
                {
                    dllPath = candidate;
                    version = Path.GetFileName(trimmed);
                    return true;
                }

                string directCandidate = Path.Combine(trimmed, arch, "EmbeddedBrowserWebView.dll");
                if (File.Exists(directCandidate))
                {
                    dllPath = directCandidate;
                    version = Path.GetFileName(trimmed);
                    return true;
                }
            }
        }

        foreach (nint root in (ReadOnlySpan<nint>)[Constants.HKEY_LOCAL_MACHINE, Constants.HKEY_CURRENT_USER])
        {
            if (TryReadRegistryString(root, ClientsKey, "pv", out string? pv)
                && !string.IsNullOrWhiteSpace(pv)
                && !string.Equals(pv, "0.0.0.0", StringComparison.Ordinal))
            {
                if (TryFindVersionInStandardRoots("Microsoft", "EdgeWebView", pv, arch, out dllPath))
                {
                    version = pv;
                    return true;
                }
            }
        }

        // Filesystem fallback across EdgeWebView and Edge stable installation folders.
        if (TryScanApplicationFolder("EdgeWebView", arch, out dllPath, out version))
            return true;

        if (TryScanApplicationFolder("Edge", arch, out dllPath, out version))
            return true;

        dllPath = null;
        version = null;
        return false;
    }

    private static bool TryFindVersionInStandardRoots(string vendor, string product, string version, string arch, out string? dllPath)
    {
        foreach (string root in EnumerateProgramRoots())
        {
            string candidate = Path.Combine(root, vendor, product, "Application", version, "EBWebView", arch, "EmbeddedBrowserWebView.dll");
            if (File.Exists(candidate))
            {
                dllPath = candidate;
                return true;
            }
        }

        dllPath = null;
        return false;
    }

    private static bool TryScanApplicationFolder(string product, string arch, out string? dllPath, out string? version)
    {
        Version? bestVersion = null;
        string? bestPath = null;
        string? bestVersionText = null;

        foreach (string root in EnumerateProgramRoots())
        {
            string appDir = Path.Combine(root, "Microsoft", product, "Application");
            if (!Directory.Exists(appDir))
                continue;

            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(appDir))
                {
                    string name = Path.GetFileName(subDir);
                    if (!Version.TryParse(name, out Version? parsed))
                        continue;

                    string candidate = Path.Combine(subDir, "EBWebView", arch, "EmbeddedBrowserWebView.dll");
                    if (!File.Exists(candidate))
                        continue;

                    if (bestVersion is null || parsed > bestVersion)
                    {
                        bestVersion = parsed;
                        bestPath = candidate;
                        bestVersionText = name;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        dllPath = bestPath;
        version = bestVersionText;
        return bestPath is not null;
    }

    private static string[] EnumerateProgramRoots()
    {
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return [pf86, pf, local];
    }

    private static bool TryReadRegistryString(nint rootKey, string subKey, string valueName, out string? result)
    {
        foreach (uint wowFlag in (ReadOnlySpan<uint>)[Constants.KEY_WOW64_32KEY, 0u])
        {
            nint hKey = 0;
            int openStatus;
            fixed (char* subKeyPtr = subKey)
                openStatus = Native.RegOpenKeyExW(rootKey, subKeyPtr, 0, Constants.KEY_READ | wowFlag, &hKey);
            if (openStatus != 0 || hKey == 0)
                continue;

            try
            {
                uint type = 0;
                uint byteCount = 0;
                int queryStatus;
                fixed (char* valuePtr = valueName)
                    queryStatus = Native.RegQueryValueExW(hKey, valuePtr, null, &type, null, &byteCount);

                if (queryStatus == 0 && (type == Constants.REG_SZ || type == Constants.REG_EXPAND_SZ) && byteCount >= 2 && byteCount <= 32768)
                {
                    int charCount = (int)((byteCount + 1) / 2);
                    char[] buffer = new char[charCount];
                    uint actualBytes = byteCount;
                    fixed (char* bufferPtr = buffer)
                    {
                        fixed (char* valuePtr = valueName)
                            queryStatus = Native.RegQueryValueExW(hKey, valuePtr, null, &type, bufferPtr, &actualBytes);
                        if (queryStatus == 0 && actualBytes >= 2)
                        {
                            int actualChars = (int)(actualBytes / 2);
                            string raw = new string(bufferPtr, 0, actualChars).TrimEnd('\0');
                            result = type == Constants.REG_EXPAND_SZ ? Environment.ExpandEnvironmentVariables(raw) : raw;
                            return true;
                        }
                    }
                }
            }
            finally
            {
                _ = Native.RegCloseKey(hKey);
            }
        }

        result = null;
        return false;
    }

    private static string? GetArchitectureFolder() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => null,
    };

    private static void EnsureEnvironmentEntryPoint(out bool useLoader)
    {
        lock (s_runtimeGate)
        {
            if (s_createWithLoader != null)
            {
                useLoader = true;
                return;
            }

            if (s_createInternal != null)
            {
                useLoader = false;
                return;
            }

            if (!TryLocateRuntime(out string? dllPath, out bool isLoaderDll, out _) || string.IsNullOrEmpty(dllPath))
                throw new InvalidOperationException("Microsoft Edge WebView2 Runtime was not found.");

            nint module = NativeLibrary.Load(dllPath);
            if (isLoaderDll)
            {
                nint export = NativeLibrary.GetExport(module, "CreateCoreWebView2EnvironmentWithOptions");
                s_createWithLoader = (delegate* unmanaged[Stdcall]<char*, char*, void*, void*, int>)export;
                s_runtimeModule = module;
                useLoader = true;
            }
            else
            {
                nint export = NativeLibrary.GetExport(module, "CreateWebViewEnvironmentWithOptionsInternal");
                s_createInternal = (delegate* unmanaged[Stdcall]<byte, int, char*, void*, void*, int>)export;
                s_runtimeModule = module;
                useLoader = false;
            }
        }
    }

    private static partial class Native
    {
        [LibraryImport("kernel32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial nint GetModuleHandleW(char* moduleName);

        [LibraryImport("user32", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial nint CreateWindowExW(
            uint exStyle,
            char* className,
            char* windowName,
            uint style,
            int x,
            int y,
            int width,
            int height,
            nint parent,
            nint menu,
            nint instance,
            void* param);

        [LibraryImport("user32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int DestroyWindow(nint window);

        [LibraryImport("user32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int ShowWindow(nint window, int command);

        [LibraryImport("user32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

        [LibraryImport("advapi32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int RegOpenKeyExW(nint key, char* subKey, uint options, uint desired, nint* result);

        [LibraryImport("advapi32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int RegQueryValueExW(nint key, char* valueName, uint* reserved, uint* type, void* data, uint* dataLength);

        [LibraryImport("advapi32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int RegCloseKey(nint key);

        [LibraryImport("ole32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int CoInitializeEx(void* reserved, uint coInit);

        [LibraryImport("ole32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial void CoUninitialize();

        [LibraryImport("ole32")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial void CoTaskMemFree(void* pv);
    }

    private static class ComIds
    {
        internal static readonly Guid IUnknown = new(0x00000000, 0x0000, 0x0000, 0xc0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);
        internal static readonly Guid IID_ICoreWebView2Settings2 = new(0xee9a0f68, 0xf46c, 0x4e32, 0xac, 0x23, 0xef, 0x8c, 0xac, 0x22, 0x4d, 0x2a);
        internal static readonly Guid IID_CreateEnvironmentCompletedHandler = new(0x4e8a3389, 0xc9d8, 0x4bd2, 0xb6, 0xb5, 0x12, 0x4f, 0xee, 0x6c, 0xc1, 0x4d);
        internal static readonly Guid IID_CreateControllerCompletedHandler = new(0x6c4819f3, 0xc9b7, 0x4260, 0x81, 0x27, 0xc9, 0xf5, 0xbd, 0xe7, 0xf6, 0x8c);
        internal static readonly Guid IID_ExecuteScriptCompletedHandler = new(0x49511172, 0xcc67, 0x4bca, 0x99, 0x23, 0x13, 0x71, 0x12, 0xf4, 0xc4, 0xcc);
        internal static readonly Guid IID_NavigationStartingEventHandler = new(0x9adbe429, 0xf36d, 0x432b, 0x9d, 0xdc, 0xf8, 0x88, 0x1f, 0xbd, 0x76, 0xe3);
        internal static readonly Guid IID_NavigationCompletedEventHandler = new(0xd33a35bf, 0x1c49, 0x4f98, 0x93, 0xab, 0x00, 0x6e, 0x05, 0x33, 0xfe, 0x1c);
        internal static readonly Guid IID_HistoryChangedEventHandler = new(0xc79a420c, 0xefd9, 0x4058, 0x92, 0x95, 0x3e, 0x8b, 0x4b, 0xca, 0xb6, 0x45);
        internal static readonly Guid IID_DocumentTitleChangedEventHandler = new(0xf5f2b923, 0x953e, 0x4042, 0x9f, 0x95, 0xf3, 0xa1, 0x18, 0xe1, 0xaf, 0xd4);
        internal static readonly Guid IID_WebMessageReceivedEventHandler = new(0x57213f19, 0x00e6, 0x49fa, 0x8e, 0x07, 0x89, 0x8e, 0xa0, 0x1e, 0xcb, 0xd2);
        internal static readonly Guid IID_NewWindowRequestedEventHandler = new(0xd4c185fe, 0xc81c, 0x4989, 0x97, 0xaf, 0x2d, 0x3f, 0xa7, 0xab, 0x56, 0x51);
    }

    private static class Constants
    {
        internal const nint HKEY_CURRENT_USER = -2147483647;
        internal const nint HKEY_LOCAL_MACHINE = -2147483646;
        internal const uint KEY_READ = 0x00020019;
        internal const uint KEY_WOW64_32KEY = 0x00000200;
        internal const uint REG_SZ = 1;
        internal const uint REG_EXPAND_SZ = 2;

        internal const uint COINIT_APARTMENTTHREADED = 2;
        internal const int E_NOINTERFACE = unchecked((int)0x80004002);
        internal const int E_POINTER = unchecked((int)0x80004003);

        internal const uint WS_CHILD = 0x40000000;
        internal const uint WS_CLIPCHILDREN = 0x02000000;
        internal const uint WS_CLIPSIBLINGS = 0x04000000;
        internal const int SW_HIDE = 0;
        internal const uint SWP_NOZORDER = 0x0004;
        internal const uint SWP_NOACTIVATE = 0x0010;
        internal const uint SWP_SHOWWINDOW = 0x0040;
    }

    // Verified against Microsoft.Web.WebView2 1.0.2903.40 WebView2.h.
    private static class ComSlots
    {
        internal const int IUnknown_QueryInterface = 0;
        internal const int IUnknown_AddRef = 1;
        internal const int IUnknown_Release = 2;

        internal const int ICoreWebView2Environment_CreateCoreWebView2Controller = 3;

        internal const int ICoreWebView2Controller_put_IsVisible = 4;
        internal const int ICoreWebView2Controller_put_Bounds = 6;
        internal const int ICoreWebView2Controller_put_ZoomFactor = 8;
        internal const int ICoreWebView2Controller_Close = 24;
        internal const int ICoreWebView2Controller_get_CoreWebView2 = 25;

        internal const int ICoreWebView2_get_Settings = 3;
        internal const int ICoreWebView2_get_Source = 4;
        internal const int ICoreWebView2_Navigate = 5;
        internal const int ICoreWebView2_NavigateToString = 6;
        internal const int ICoreWebView2_add_NavigationStarting = 7;
        internal const int ICoreWebView2_remove_NavigationStarting = 8;
        internal const int ICoreWebView2_add_HistoryChanged = 13;
        internal const int ICoreWebView2_remove_HistoryChanged = 14;
        internal const int ICoreWebView2_add_NavigationCompleted = 15;
        internal const int ICoreWebView2_remove_NavigationCompleted = 16;
        internal const int ICoreWebView2_ExecuteScript = 29;
        internal const int ICoreWebView2_Reload = 31;
        internal const int ICoreWebView2_PostWebMessageAsJson = 32;
        internal const int ICoreWebView2_PostWebMessageAsString = 33;
        internal const int ICoreWebView2_add_WebMessageReceived = 34;
        internal const int ICoreWebView2_remove_WebMessageReceived = 35;
        internal const int ICoreWebView2_get_CanGoBack = 38;
        internal const int ICoreWebView2_get_CanGoForward = 39;
        internal const int ICoreWebView2_GoBack = 40;
        internal const int ICoreWebView2_GoForward = 41;
        internal const int ICoreWebView2_Stop = 43;
        internal const int ICoreWebView2_add_NewWindowRequested = 44;
        internal const int ICoreWebView2_remove_NewWindowRequested = 45;
        internal const int ICoreWebView2_add_DocumentTitleChanged = 46;
        internal const int ICoreWebView2_remove_DocumentTitleChanged = 47;
        internal const int ICoreWebView2_get_DocumentTitle = 48;

        internal const int ICoreWebView2Settings_put_IsScriptEnabled = 4;
        internal const int ICoreWebView2Settings_put_IsWebMessageEnabled = 6;
        internal const int ICoreWebView2Settings_put_AreDevToolsEnabled = 12;
        internal const int ICoreWebView2Settings_put_AreDefaultContextMenusEnabled = 14;
        internal const int ICoreWebView2Settings2_put_UserAgent = 22;

        internal const int NavStartingArgs_get_Uri = 3;
        internal const int NavStartingArgs_get_IsRedirected = 5;
        internal const int NavStartingArgs_put_Cancel = 8;

        internal const int NavCompletedArgs_get_IsSuccess = 3;
        internal const int NavCompletedArgs_get_WebErrorStatus = 4;

        internal const int WebMessageArgs_get_Source = 3;
        internal const int WebMessageArgs_get_WebMessageAsJson = 4;
        internal const int WebMessageArgs_TryGetWebMessageAsString = 5;

        internal const int NewWindowArgs_get_Uri = 3;
        internal const int NewWindowArgs_put_Handled = 6;
    }

    private enum HandlerKind
    {
        EnvironmentCompleted = 1,
        ControllerCompleted = 2,
        ExecuteScriptCompleted = 3,
        NavigationStarting = 4,
        NavigationCompleted = 5,
        HistoryChanged = 6,
        DocumentTitleChanged = 7,
        WebMessageReceived = 8,
        NewWindowRequested = 9,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComHandlerObject
    {
        public void** Vtbl;
        public int RefCount;
        public Guid Iid;
        public nint TargetHandle;
        public int Kind;
    }

    private sealed class SessionBridge(WebView2Instance instance)
    {
        public volatile WebView2Instance? Instance = instance;
    }

    private sealed class ScriptCallbackState(TaskCompletionSource<string?> tcs, CancellationTokenRegistration registration)
    {
        public TaskCompletionSource<string?> Tcs { get; } = tcs;
        public CancellationTokenRegistration Registration { get; } = registration;
    }

    private static readonly void** s_hrPtrVtbl = AllocateVtbl((void*)(delegate* unmanaged[Stdcall]<void*, int, void*, int>)&InvokeHrPtr);
    private static readonly void** s_eventVtbl = AllocateVtbl((void*)(delegate* unmanaged[Stdcall]<void*, void*, void*, int>)&InvokeEvent);

    private static void** AllocateVtbl(void* invoke)
    {
        void** vtbl = (void**)NativeMemory.Alloc((nuint)(4 * sizeof(nint)));
        vtbl[0] = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)&HandlerQueryInterface;
        vtbl[1] = (delegate* unmanaged[Stdcall]<void*, uint>)&HandlerAddRef;
        vtbl[2] = (delegate* unmanaged[Stdcall]<void*, uint>)&HandlerRelease;
        vtbl[3] = invoke;
        return vtbl;
    }

    private static ComHandlerObject* CreateHandler(void** vtbl, in Guid iid, object target, HandlerKind kind)
    {
        var obj = (ComHandlerObject*)NativeMemory.AllocZeroed((nuint)sizeof(ComHandlerObject));
        obj->Vtbl = vtbl;
        obj->RefCount = 1;
        obj->Iid = iid;
        obj->TargetHandle = GCHandle.ToIntPtr(GCHandle.Alloc(target));
        obj->Kind = (int)kind;
        return obj;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int HandlerQueryInterface(void* thisPtr, Guid* riid, void** ppv)
    {
        if (ppv == null)
            return Constants.E_POINTER;

        ComHandlerObject* obj = (ComHandlerObject*)thisPtr;
        if (riid != null && (*riid == ComIds.IUnknown || *riid == obj->Iid))
        {
            _ = Interlocked.Increment(ref obj->RefCount);
            *ppv = thisPtr;
            return 0;
        }

        *ppv = null;
        return Constants.E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint HandlerAddRef(void* thisPtr)
    {
        ComHandlerObject* obj = (ComHandlerObject*)thisPtr;
        return (uint)Interlocked.Increment(ref obj->RefCount);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint HandlerRelease(void* thisPtr)
    {
        ComHandlerObject* obj = (ComHandlerObject*)thisPtr;
        int remaining = Interlocked.Decrement(ref obj->RefCount);
        if (remaining == 0)
        {
            if (obj->TargetHandle != 0)
            {
                GCHandle.FromIntPtr(obj->TargetHandle).Free();
                obj->TargetHandle = 0;
            }
            NativeMemory.Free(obj);
        }

        return (uint)remaining;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int InvokeHrPtr(void* thisPtr, int hr, void* ptr)
    {
        ComHandlerObject* obj = (ComHandlerObject*)thisPtr;
        if (obj->TargetHandle == 0)
            return 0;

        GCHandle handle = GCHandle.FromIntPtr(obj->TargetHandle);
        switch ((HandlerKind)obj->Kind)
        {
            case HandlerKind.EnvironmentCompleted:
                if (handle.Target is SessionBridge envBridge && envBridge.Instance is { } envInst)
                    envInst.OnEnvironmentCreated(hr, ptr);
                break;

            case HandlerKind.ControllerCompleted:
                if (handle.Target is SessionBridge ctrlBridge && ctrlBridge.Instance is { } ctrlInst)
                    ctrlInst.OnControllerCreated(hr, ptr);
                else if (hr >= 0 && ptr != null)
                    ControllerClose(ptr);
                break;

            case HandlerKind.ExecuteScriptCompleted:
                if (handle.Target is ScriptCallbackState scriptState)
                {
                    scriptState.Registration.Dispose();
                    if (hr >= 0)
                    {
                        string json = ptr != null ? new string((char*)ptr) : "null";
                        scriptState.Tcs.TrySetResult(json);
                    }
                    else
                    {
                        scriptState.Tcs.TrySetResult(null);
                    }
                }
                break;
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int InvokeEvent(void* thisPtr, void* sender, void* args)
    {
        ComHandlerObject* obj = (ComHandlerObject*)thisPtr;
        if (obj->TargetHandle == 0)
            return 0;

        GCHandle handle = GCHandle.FromIntPtr(obj->TargetHandle);
        if (handle.Target is not SessionBridge bridge || bridge.Instance is not { } instance)
            return 0;

        instance.OnWebViewEvent((HandlerKind)obj->Kind, sender, args);
        return 0;
    }

    private sealed class WebView2Instance : IClippedWebViewInstance
    {
        private readonly WebViewOptions _options;
        private readonly IWebViewCallbacks _callbacks;
        private readonly SessionBridge _bridge;
        private readonly bool _coInitialized;

        private nint _hostHwnd;
        private void* _environment;
        private void* _controller;
        private void* _webview;

        private long _navStartingToken;
        private long _navCompletedToken;
        private long _historyChangedToken;
        private long _titleChangedToken;
        private long _webMessageToken;
        private long _newWindowToken;

        private Rect _viewportBounds;
        private Rect _visibleClipBounds;
        private float _scale = 1f;
        private bool _visible = true;
        private double _zoomFactor = 1.0;

        private Uri? _pendingUri;
        private string? _pendingHtml;
        private bool _pendingReload;
        private bool _expectingInlineHtmlNavigation;
        private List<string>? _pendingMessages;
        private List<(string Script, TaskCompletionSource<string?> Tcs, CancellationToken Token)>? _pendingScripts;
        private bool _disposed;

        public WebView2Instance(nint parentHwnd, WebViewOptions options, IWebViewCallbacks callbacks)
        {
            _options = options;
            _callbacks = callbacks;
            _bridge = new SessionBridge(this);

            int coHr = Native.CoInitializeEx(null, Constants.COINIT_APARTMENTTHREADED);
            if (coHr is 0 or 1)
                _coInitialized = true;

            EnsureEnvironmentEntryPoint(out bool useLoader);

            nint module = Native.GetModuleHandleW(null);
            fixed (char* className = "STATIC")
            fixed (char* title = "")
            {
                _hostHwnd = Native.CreateWindowExW(
                    0,
                    className,
                    title,
                    Constants.WS_CHILD | Constants.WS_CLIPCHILDREN | Constants.WS_CLIPSIBLINGS,
                    0,
                    0,
                    0,
                    0,
                    parentHwnd,
                    0,
                    module,
                    null);
            }

            if (_hostHwnd == 0)
            {
                CleanupOnError();
                throw new InvalidOperationException(
                    "CreateWindowExW failed for WebView2 host (" + Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture) + ").");
            }

            string userDataFolder = ResolveUserDataFolder(options.UserDataFolder);
            Directory.CreateDirectory(userDataFolder);

            ComHandlerObject* envHandler = CreateHandler(
                s_hrPtrVtbl,
                ComIds.IID_CreateEnvironmentCompletedHandler,
                _bridge,
                HandlerKind.EnvironmentCompleted);

            try
            {
                int hr;
                fixed (char* userDataPtr = userDataFolder)
                {
                    hr = useLoader
                        ? s_createWithLoader(null, userDataPtr, null, envHandler)
                        : s_createInternal(1, 0, userDataPtr, null, envHandler);
                }

                if (hr < 0)
                    Marshal.ThrowExceptionForHR(hr);
            }
            catch
            {
                CleanupOnError();
                throw;
            }
            finally
            {
                ComRelease(envHandler);
            }
        }

        public WebViewBackendKind BackendKind => WebViewBackendKind.WebView2;

        public void Navigate(Uri uri)
        {
            ArgumentNullException.ThrowIfNull(uri);
            if (_disposed)
                return;

            _pendingUri = uri;
            _pendingHtml = null;
            _pendingReload = false;
            _expectingInlineHtmlNavigation = false;

            if (_webview != null)
            {
                string target = uri.IsAbsoluteUri ? uri.AbsoluteUri : uri.OriginalString;
                fixed (char* ptr = target)
                    _ = WebViewNavigate(_webview, ptr);
            }
        }

        public void NavigateToString(string html)
        {
            ArgumentNullException.ThrowIfNull(html);
            if (_disposed)
                return;

            _pendingUri = null;
            _pendingHtml = html;
            _pendingReload = false;
            _expectingInlineHtmlNavigation = true;

            if (_webview != null)
            {
                fixed (char* ptr = html)
                    _ = WebViewNavigateToString(_webview, ptr);
            }
        }

        public void GoBack()
        {
            if (!_disposed && _webview != null)
                _ = WebViewGoBack(_webview);
        }

        public void GoForward()
        {
            if (!_disposed && _webview != null)
                _ = WebViewGoForward(_webview);
        }

        public void Reload()
        {
            if (_disposed)
                return;

            if (_webview != null)
                _ = WebViewReload(_webview);
            else
                _pendingReload = true;
        }

        public void Stop()
        {
            if (!_disposed && _webview != null)
                _ = WebViewStop(_webview);
        }

        public Task<string?> ExecuteScriptAsync(string script, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(script);
            if (_disposed)
                return Task.FromResult<string?>(null);
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<string?>(cancellationToken);

            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_webview != null)
            {
                ExecuteScriptCore(script, tcs, cancellationToken);
            }
            else
            {
                _pendingScripts ??= [];
                _pendingScripts.Add((script, tcs, cancellationToken));
                if (cancellationToken.CanBeCanceled)
                {
                    cancellationToken.Register(static state =>
                    {
                        var pair = (TaskCompletionSource<string?>)state!;
                        pair.TrySetCanceled();
                    }, tcs);
                }
            }

            return tcs.Task;
        }

        public void PostWebMessage(string message)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (_disposed)
                return;

            if (_webview != null)
                PostWebMessageCore(message);
            else
                (_pendingMessages ??= []).Add(message);
        }

        public void SetBounds(Rect logicalBounds, float scale) =>
            SetClippedBounds(logicalBounds, logicalBounds, scale);

        public void SetClippedBounds(Rect viewportBounds, Rect visibleClipBounds, float scale)
        {
            if (_disposed)
                return;

            _viewportBounds = viewportBounds;
            _visibleClipBounds = visibleClipBounds;
            _scale = scale > 0 && float.IsFinite(scale) ? scale : 1f;
            ApplyGeometryAndVisibility();
        }

        public void SetVisible(bool visible)
        {
            if (_disposed)
                return;

            _visible = visible;
            ApplyGeometryAndVisibility();
        }

        public void SetZoomFactor(double zoomFactor)
        {
            if (_disposed || !(zoomFactor > 0) || !double.IsFinite(zoomFactor))
                return;

            _zoomFactor = zoomFactor;
            if (_controller != null)
                _ = ControllerPutZoomFactor(_controller, zoomFactor);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _bridge.Instance = null;

            if (_pendingScripts is not null)
            {
                for (int i = 0; i < _pendingScripts.Count; i++)
                    _pendingScripts[i].Tcs.TrySetResult(null);
                _pendingScripts.Clear();
            }

            _pendingMessages?.Clear();

            if (_webview != null)
            {
                UnsubscribeEvents(_webview);
                ReleaseCom(ref _webview);
            }

            if (_controller != null)
            {
                _ = ControllerClose(_controller);
                ReleaseCom(ref _controller);
            }

            ReleaseCom(ref _environment);

            if (_hostHwnd != 0)
            {
                _ = Native.DestroyWindow(_hostHwnd);
                _hostHwnd = 0;
            }

            if (_coInitialized)
                Native.CoUninitialize();
        }

        private void CleanupOnError()
        {
            _disposed = true;
            _bridge.Instance = null;
            if (_hostHwnd != 0)
            {
                _ = Native.DestroyWindow(_hostHwnd);
                _hostHwnd = 0;
            }

            if (_coInitialized)
                Native.CoUninitialize();
        }

        internal void OnEnvironmentCreated(int hr, void* env)
        {
            if (_disposed || hr < 0 || env == null || _hostHwnd == 0)
                return;

            ComAddRef(env);
            _environment = env;

            ComHandlerObject* ctrlHandler = CreateHandler(
                s_hrPtrVtbl,
                ComIds.IID_CreateControllerCompletedHandler,
                _bridge,
                HandlerKind.ControllerCompleted);

            try
            {
                int ctrlHr = EnvCreateController(env, _hostHwnd, ctrlHandler);
                if (ctrlHr < 0)
                    ReleaseCom(ref _environment);
            }
            finally
            {
                ComRelease(ctrlHandler);
            }
        }

        internal void OnControllerCreated(int hr, void* controller)
        {
            if (controller == null || hr < 0)
                return;

            if (_disposed || _hostHwnd == 0)
            {
                _ = ControllerClose(controller);
                return;
            }

            ComAddRef(controller);
            _controller = controller;

            void* webview = null;
            if (ControllerGetCoreWebView2(controller, &webview) < 0 || webview == null)
            {
                _ = ControllerClose(controller);
                ReleaseCom(ref _controller);
                return;
            }

            _webview = webview;
            ApplySettings(webview);
            SubscribeEvents(webview);

            if (!_zoomFactor.Equals(1.0))
                _ = ControllerPutZoomFactor(controller, _zoomFactor);

            ApplyGeometryAndVisibility();
            FlushPendingOperations();
        }

        internal void OnWebViewEvent(HandlerKind kind, void* sender, void* args)
        {
            if (_disposed || _webview == null)
                return;

            switch (kind)
            {
                case HandlerKind.NavigationStarting when args != null:
                    HandleNavigationStarting(args);
                    break;
                case HandlerKind.NavigationCompleted when args != null:
                    HandleNavigationCompleted(args);
                    break;
                case HandlerKind.HistoryChanged:
                    HandleHistoryChanged();
                    break;
                case HandlerKind.DocumentTitleChanged:
                    HandleTitleChanged();
                    break;
                case HandlerKind.WebMessageReceived when args != null:
                    HandleWebMessageReceived(args);
                    break;
                case HandlerKind.NewWindowRequested when args != null:
                    HandleNewWindowRequested(args);
                    break;
            }
        }

        private void ApplySettings(void* webview)
        {
            void* settings = null;
            if (WebViewGetSettings(webview, &settings) < 0 || settings == null)
                return;

            try
            {
                _ = SettingsPutIsScriptEnabled(settings, _options.EnableJavaScript ? 1 : 0);
                _ = SettingsPutIsWebMessageEnabled(settings, 1);
                _ = SettingsPutAreDevToolsEnabled(settings, _options.EnableDevTools ? 1 : 0);
                _ = SettingsPutAreDefaultContextMenusEnabled(settings, _options.EnableContextMenus ? 1 : 0);

                if (!string.IsNullOrEmpty(_options.UserAgent))
                {
                    Guid settings2Iid = ComIds.IID_ICoreWebView2Settings2;
                    void* settings2 = null;
                    if (ComQueryInterface(settings, &settings2Iid, &settings2) >= 0 && settings2 != null)
                    {
                        try
                        {
                            fixed (char* ua = _options.UserAgent)
                                _ = Settings2PutUserAgent(settings2, ua);
                        }
                        finally
                        {
                            ComRelease(settings2);
                        }
                    }
                }
            }
            finally
            {
                ComRelease(settings);
            }
        }

        private void SubscribeEvents(void* webview)
        {
            RegisterEvent(webview, ComSlots.ICoreWebView2_add_NavigationStarting, ComIds.IID_NavigationStartingEventHandler, HandlerKind.NavigationStarting, out _navStartingToken);
            RegisterEvent(webview, ComSlots.ICoreWebView2_add_NavigationCompleted, ComIds.IID_NavigationCompletedEventHandler, HandlerKind.NavigationCompleted, out _navCompletedToken);
            RegisterEvent(webview, ComSlots.ICoreWebView2_add_HistoryChanged, ComIds.IID_HistoryChangedEventHandler, HandlerKind.HistoryChanged, out _historyChangedToken);
            RegisterEvent(webview, ComSlots.ICoreWebView2_add_DocumentTitleChanged, ComIds.IID_DocumentTitleChangedEventHandler, HandlerKind.DocumentTitleChanged, out _titleChangedToken);
            RegisterEvent(webview, ComSlots.ICoreWebView2_add_WebMessageReceived, ComIds.IID_WebMessageReceivedEventHandler, HandlerKind.WebMessageReceived, out _webMessageToken);
            RegisterEvent(webview, ComSlots.ICoreWebView2_add_NewWindowRequested, ComIds.IID_NewWindowRequestedEventHandler, HandlerKind.NewWindowRequested, out _newWindowToken);
        }

        private void RegisterEvent(void* webview, int addSlot, in Guid handlerIid, HandlerKind kind, out long token)
        {
            token = 0;
            ComHandlerObject* handler = CreateHandler(s_eventVtbl, handlerIid, _bridge, kind);
            try
            {
                long reg = 0;
                int hr = ((delegate* unmanaged[Stdcall]<void*, void*, long*, int>)Vtbl(webview)[addSlot])(webview, handler, &reg);
                if (hr >= 0)
                    token = reg;
            }
            finally
            {
                ComRelease(handler);
            }
        }

        private void UnsubscribeEvents(void* webview)
        {
            RemoveEvent(webview, ComSlots.ICoreWebView2_remove_NavigationStarting, ref _navStartingToken);
            RemoveEvent(webview, ComSlots.ICoreWebView2_remove_NavigationCompleted, ref _navCompletedToken);
            RemoveEvent(webview, ComSlots.ICoreWebView2_remove_HistoryChanged, ref _historyChangedToken);
            RemoveEvent(webview, ComSlots.ICoreWebView2_remove_DocumentTitleChanged, ref _titleChangedToken);
            RemoveEvent(webview, ComSlots.ICoreWebView2_remove_WebMessageReceived, ref _webMessageToken);
            RemoveEvent(webview, ComSlots.ICoreWebView2_remove_NewWindowRequested, ref _newWindowToken);
        }

        private static void RemoveEvent(void* webview, int removeSlot, ref long token)
        {
            long value = token;
            if (value == 0)
                return;
            token = 0;
            _ = ((delegate* unmanaged[Stdcall]<void*, long, int>)Vtbl(webview)[removeSlot])(webview, value);
        }

        private void FlushPendingOperations()
        {
            if (_pendingUri is { } uri)
            {
                _pendingUri = null;
                _expectingInlineHtmlNavigation = false;
                string target = uri.IsAbsoluteUri ? uri.AbsoluteUri : uri.OriginalString;
                fixed (char* ptr = target)
                    _ = WebViewNavigate(_webview, ptr);
            }
            else if (_pendingHtml is { } html)
            {
                _pendingHtml = null;
                _expectingInlineHtmlNavigation = true;
                fixed (char* ptr = html)
                    _ = WebViewNavigateToString(_webview, ptr);
            }
            else if (_pendingReload)
            {
                _pendingReload = false;
                _ = WebViewReload(_webview);
            }

            if (_pendingMessages is { Count: > 0 } messages)
            {
                for (int i = 0; i < messages.Count; i++)
                    PostWebMessageCore(messages[i]);
                messages.Clear();
            }

            if (_pendingScripts is { Count: > 0 } scripts)
            {
                for (int i = 0; i < scripts.Count; i++)
                {
                    (string script, TaskCompletionSource<string?> tcs, CancellationToken token) = scripts[i];
                    if (token.IsCancellationRequested)
                        tcs.TrySetCanceled(token);
                    else
                        ExecuteScriptCore(script, tcs, token);
                }
                scripts.Clear();
            }
        }

        private void ExecuteScriptCore(string script, TaskCompletionSource<string?> tcs, CancellationToken cancellationToken)
        {
            CancellationTokenRegistration registration = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(static state => ((TaskCompletionSource<string?>)state!).TrySetCanceled(), tcs)
                : default;

            var state = new ScriptCallbackState(tcs, registration);
            ComHandlerObject* handler = CreateHandler(
                s_hrPtrVtbl,
                ComIds.IID_ExecuteScriptCompletedHandler,
                state,
                HandlerKind.ExecuteScriptCompleted);

            try
            {
                int hr;
                fixed (char* ptr = script)
                    hr = WebViewExecuteScript(_webview, ptr, handler);
                if (hr < 0)
                {
                    registration.Dispose();
                    tcs.TrySetResult(null);
                }
            }
            finally
            {
                ComRelease(handler);
            }
        }

        private void PostWebMessageCore(string message)
        {
            ReadOnlySpan<char> trimmed = message.AsSpan().TrimStart();
            if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
            {
                fixed (char* jsonPtr = message)
                {
                    if (WebViewPostWebMessageAsJson(_webview, jsonPtr) >= 0)
                        return;
                }
            }

            fixed (char* strPtr = message)
                _ = WebViewPostWebMessageAsString(_webview, strPtr);
        }

        private void ApplyGeometryAndVisibility()
        {
            if (_hostHwnd == 0)
                return;

            // A window is placed in whole pixels. Each edge goes to the nearest one, as WPF's HwndHost puts it, so that two
            // areas that touch still do, and the page, which is above the window's content, covers no pixel beside it.
            float s = _scale;
            int vpLeft = (int)MathF.Round(_viewportBounds.X * s);
            int vpTop = (int)MathF.Round(_viewportBounds.Y * s);
            int vpRight = (int)MathF.Round(_viewportBounds.Right * s);
            int vpBottom = (int)MathF.Round(_viewportBounds.Bottom * s);

            int clipLeft = (int)MathF.Round(_visibleClipBounds.X * s);
            int clipTop = (int)MathF.Round(_visibleClipBounds.Y * s);
            int clipRight = (int)MathF.Round(_visibleClipBounds.Right * s);
            int clipBottom = (int)MathF.Round(_visibleClipBounds.Bottom * s);

            int hostLeft = Math.Max(vpLeft, clipLeft);
            int hostTop = Math.Max(vpTop, clipTop);
            int hostRight = Math.Min(vpRight, clipRight);
            int hostBottom = Math.Min(vpBottom, clipBottom);
            int hostWidth = hostRight - hostLeft;
            int hostHeight = hostBottom - hostTop;

            if (!_visible || hostWidth <= 0 || hostHeight <= 0)
            {
                _ = Native.ShowWindow(_hostHwnd, Constants.SW_HIDE);
                if (_controller != null)
                    _ = ControllerPutIsVisible(_controller, 0);
                return;
            }

            _ = Native.SetWindowPos(
                _hostHwnd,
                0,
                hostLeft,
                hostTop,
                hostWidth,
                hostHeight,
                Constants.SWP_NOZORDER | Constants.SWP_NOACTIVATE | Constants.SWP_SHOWWINDOW);

            if (_controller != null)
            {
                RECT controllerBounds = new()
                {
                    Left = vpLeft - hostLeft,
                    Top = vpTop - hostTop,
                    Right = vpRight - hostLeft,
                    Bottom = vpBottom - hostTop,
                };
                _ = ControllerPutBounds(_controller, controllerBounds);
                _ = ControllerPutIsVisible(_controller, 1);
            }
        }

        private void HandleNavigationStarting(void* args)
        {
            string? rawUri = ReadCoTaskMemString(args, ComSlots.NavStartingArgs_get_Uri);
            Uri? uri = TryParseUri(rawUri);
            if (_expectingInlineHtmlNavigation && IsAboutBlank(uri))
                uri = null;

            int redirected = 0;
            _ = ((delegate* unmanaged[Stdcall]<void*, int*, int>)Vtbl(args)[ComSlots.NavStartingArgs_get_IsRedirected])(args, &redirected);

            var eventArgs = new WebViewNavigationStartingEventArgs(uri, redirected != 0);
            _callbacks.OnNavigationStarting(eventArgs);
            if (eventArgs.Cancel)
            {
                _expectingInlineHtmlNavigation = false;
                _ = ((delegate* unmanaged[Stdcall]<void*, int, int>)Vtbl(args)[ComSlots.NavStartingArgs_put_Cancel])(args, 1);
            }
        }

        private void HandleNavigationCompleted(void* args)
        {
            int isSuccess = 0;
            int webError = 0;
            _ = ((delegate* unmanaged[Stdcall]<void*, int*, int>)Vtbl(args)[ComSlots.NavCompletedArgs_get_IsSuccess])(args, &isSuccess);
            _ = ((delegate* unmanaged[Stdcall]<void*, int*, int>)Vtbl(args)[ComSlots.NavCompletedArgs_get_WebErrorStatus])(args, &webError);

            Uri? current = TryParseUri(ReadCoTaskMemString(_webview, ComSlots.ICoreWebView2_get_Source));
            if (_expectingInlineHtmlNavigation)
                _expectingInlineHtmlNavigation = false;

            string? error = isSuccess == 0
                ? $"WebView2 navigation failed (WebErrorStatus {webError.ToString(CultureInfo.InvariantCulture)})."
                : null;
            _callbacks.OnNavigationCompleted(new WebViewNavigationCompletedEventArgs(current, isSuccess != 0, 0, error));
        }

        private void HandleHistoryChanged()
        {
            int canBack = 0;
            int canForward = 0;
            _ = ((delegate* unmanaged[Stdcall]<void*, int*, int>)Vtbl(_webview)[ComSlots.ICoreWebView2_get_CanGoBack])(_webview, &canBack);
            _ = ((delegate* unmanaged[Stdcall]<void*, int*, int>)Vtbl(_webview)[ComSlots.ICoreWebView2_get_CanGoForward])(_webview, &canForward);
            _callbacks.OnHistoryChanged(canBack != 0, canForward != 0);
        }

        private void HandleTitleChanged()
        {
            string? title = ReadCoTaskMemString(_webview, ComSlots.ICoreWebView2_get_DocumentTitle);
            _callbacks.OnTitleChanged(title ?? string.Empty);
        }

        private void HandleWebMessageReceived(void* args)
        {
            string? message = ReadCoTaskMemString(args, ComSlots.WebMessageArgs_TryGetWebMessageAsString)
                ?? ReadCoTaskMemString(args, ComSlots.WebMessageArgs_get_WebMessageAsJson);
            if (message is null)
                return;

            Uri? source = TryParseUri(ReadCoTaskMemString(args, ComSlots.WebMessageArgs_get_Source));
            _callbacks.OnMessageReceived(new WebViewMessageReceivedEventArgs(message, source));
        }

        private void HandleNewWindowRequested(void* args)
        {
            Uri? uri = TryParseUri(ReadCoTaskMemString(args, ComSlots.NewWindowArgs_get_Uri));
            var eventArgs = new WebViewNewWindowRequestedEventArgs(uri);
            _callbacks.OnNewWindowRequested(eventArgs);
            if (eventArgs.Handled)
                _ = ((delegate* unmanaged[Stdcall]<void*, int, int>)Vtbl(args)[ComSlots.NewWindowArgs_put_Handled])(args, 1);
        }

        private static string? ReadCoTaskMemString(void* com, int getSlot)
        {
            char* ptr = null;
            int hr = ((delegate* unmanaged[Stdcall]<void*, char**, int>)Vtbl(com)[getSlot])(com, &ptr);
            if (hr < 0 || ptr == null)
                return null;

            try
            {
                return new string(ptr);
            }
            finally
            {
                Native.CoTaskMemFree(ptr);
            }
        }

        private static Uri? TryParseUri(string? raw) =>
            !string.IsNullOrEmpty(raw) && Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) ? uri : null;

        private static bool IsAboutBlank(Uri? uri) =>
            uri is not null && uri.IsAbsoluteUri && string.Equals(uri.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The folder WebView2 keeps its profile in: the one the options name, else <c>WebView2</c> in the application's
        /// folder of local application data, <c>%LOCALAPPDATA%\&lt;id&gt;\WebView2</c>, named by the identifier
        /// Fuju.Windows gives the application (its <c>ApplicationIdentity</c>, by the same rule as here): the one the
        /// build passes as <c>Fuju.Windows.ApplicationId</c>, else the program's name.
        /// </summary>
        private static string ResolveUserDataFolder(string? configured)
        {
            if (!string.IsNullOrWhiteSpace(configured))
                return Path.GetFullPath(configured);

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
                localAppData = Path.GetTempPath();
            return Path.Combine(localAppData, ApplicationId(), "WebView2");
        }

        /// <summary>The application's identifier, as Fuju.Windows' <c>ApplicationIdentity.For</c> works it out.</summary>
        private static string ApplicationId()
        {
            string? configured = AppContext.GetData("Fuju.Windows.ApplicationId") as string;
            string name;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                name = configured.Trim();
            }
            else
            {
                string[] arguments = Environment.GetCommandLineArgs();
                string program = arguments.Length > 0 && !string.IsNullOrEmpty(arguments[0]) ? arguments[0] : Environment.ProcessPath ?? "";
                name = Path.GetFileNameWithoutExtension(program);
            }

            if (name.Length == 0)
                name = "Application";
            var id = new StringBuilder(name.Length);
            foreach (char c in name)
                id.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-');
            if (id.Length > 128)
                id.Length = 128;
            if (id[0] == '.')
                id[0] = '-';
            return id.ToString();
        }

        private static void** Vtbl(void* com) => *(void***)com;

        private static int ComQueryInterface(void* com, Guid* iid, void** result) =>
            ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Vtbl(com)[ComSlots.IUnknown_QueryInterface])(com, iid, result);

        private static void ComAddRef(void* com) =>
            _ = ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(com)[ComSlots.IUnknown_AddRef])(com);

        private static void ComRelease(void* com)
        {
            if (com != null)
                _ = ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(com)[ComSlots.IUnknown_Release])(com);
        }

        private static void ReleaseCom(ref void* com)
        {
            void* ptr = com;
            if (ptr != null)
            {
                com = null;
                ComRelease(ptr);
            }
        }

        private static int EnvCreateController(void* env, nint parentWindow, void* handler) =>
            ((delegate* unmanaged[Stdcall]<void*, nint, void*, int>)Vtbl(env)[ComSlots.ICoreWebView2Environment_CreateCoreWebView2Controller])(env, parentWindow, handler);

        private static int ControllerPutIsVisible(void* controller, int isVisible) =>
            ((delegate* unmanaged[Stdcall]<void*, int, int>)Vtbl(controller)[ComSlots.ICoreWebView2Controller_put_IsVisible])(controller, isVisible);

        private static int ControllerPutBounds(void* controller, RECT bounds) =>
            ((delegate* unmanaged[Stdcall]<void*, RECT, int>)Vtbl(controller)[ComSlots.ICoreWebView2Controller_put_Bounds])(controller, bounds);

        private static int ControllerPutZoomFactor(void* controller, double zoomFactor) =>
            ((delegate* unmanaged[Stdcall]<void*, double, int>)Vtbl(controller)[ComSlots.ICoreWebView2Controller_put_ZoomFactor])(controller, zoomFactor);

        private static int ControllerGetCoreWebView2(void* controller, void** webview) =>
            ((delegate* unmanaged[Stdcall]<void*, void**, int>)Vtbl(controller)[ComSlots.ICoreWebView2Controller_get_CoreWebView2])(controller, webview);

        private static int WebViewGetSettings(void* webview, void** settings) =>
            ((delegate* unmanaged[Stdcall]<void*, void**, int>)Vtbl(webview)[ComSlots.ICoreWebView2_get_Settings])(webview, settings);

        private static int WebViewNavigate(void* webview, char* uri) =>
            ((delegate* unmanaged[Stdcall]<void*, char*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_Navigate])(webview, uri);

        private static int WebViewNavigateToString(void* webview, char* html) =>
            ((delegate* unmanaged[Stdcall]<void*, char*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_NavigateToString])(webview, html);

        private static int WebViewExecuteScript(void* webview, char* script, void* handler) =>
            ((delegate* unmanaged[Stdcall]<void*, char*, void*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_ExecuteScript])(webview, script, handler);

        private static int WebViewReload(void* webview) =>
            ((delegate* unmanaged[Stdcall]<void*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_Reload])(webview);

        private static int WebViewPostWebMessageAsJson(void* webview, char* json) =>
            ((delegate* unmanaged[Stdcall]<void*, char*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_PostWebMessageAsJson])(webview, json);

        private static int WebViewPostWebMessageAsString(void* webview, char* str) =>
            ((delegate* unmanaged[Stdcall]<void*, char*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_PostWebMessageAsString])(webview, str);

        private static int WebViewGoBack(void* webview) =>
            ((delegate* unmanaged[Stdcall]<void*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_GoBack])(webview);

        private static int WebViewGoForward(void* webview) =>
            ((delegate* unmanaged[Stdcall]<void*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_GoForward])(webview);

        private static int WebViewStop(void* webview) =>
            ((delegate* unmanaged[Stdcall]<void*, int>)Vtbl(webview)[ComSlots.ICoreWebView2_Stop])(webview);

        private static int SettingsPutIsScriptEnabled(void* settings, int enabled) =>
            ((delegate* unmanaged[Stdcall]<void*, int, int>)Vtbl(settings)[ComSlots.ICoreWebView2Settings_put_IsScriptEnabled])(settings, enabled);

        private static int SettingsPutIsWebMessageEnabled(void* settings, int enabled) =>
            ((delegate* unmanaged[Stdcall]<void*, int, int>)Vtbl(settings)[ComSlots.ICoreWebView2Settings_put_IsWebMessageEnabled])(settings, enabled);

        private static int SettingsPutAreDevToolsEnabled(void* settings, int enabled) =>
            ((delegate* unmanaged[Stdcall]<void*, int, int>)Vtbl(settings)[ComSlots.ICoreWebView2Settings_put_AreDevToolsEnabled])(settings, enabled);

        private static int SettingsPutAreDefaultContextMenusEnabled(void* settings, int enabled) =>
            ((delegate* unmanaged[Stdcall]<void*, int, int>)Vtbl(settings)[ComSlots.ICoreWebView2Settings_put_AreDefaultContextMenusEnabled])(settings, enabled);

        private static int Settings2PutUserAgent(void* settings2, char* userAgent) =>
            ((delegate* unmanaged[Stdcall]<void*, char*, int>)Vtbl(settings2)[ComSlots.ICoreWebView2Settings2_put_UserAgent])(settings2, userAgent);
    }

    private static int ControllerClose(void* controller) =>
        ((delegate* unmanaged[Stdcall]<void*, int>)((*(void***)controller)[ComSlots.ICoreWebView2Controller_Close]))(controller);
}
