using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace YabWindows;

internal sealed class CefEngine(string dataRoot, AppWindow appWindow, nint window, DispatcherQueue dispatcher, string? fixtureOrigin) : IPageEngine
{
    private bool initialized;

    public ILivePage Create(BrowserSelection selection, Action<PageObservation> observe, Action focusAddress,
                            Action pageFocused, Action historyChanged)
    {
#if YAB_CEF_SANDBOX
        const string subprocess = "";
#if YAB_CEF_STORE_TRIAL
        if (fixtureOrigin is not null)
            throw new InvalidOperationException("Run loopback verification with the ordinary CEF fixture build.");
        const string authority = "";
#else
        var authority = fixtureOrigin is null ? "" : new Uri(fixtureOrigin).GetLeftPart(UriPartial.Authority);
#endif
#else
        if (!Uri.TryCreate(fixtureOrigin, UriKind.Absolute, out var origin) ||
            origin.Scheme != "http" || origin.Host != "127.0.0.1" || origin.UserInfo.Length != 0)
            throw new InvalidOperationException("The CEF development host requires a trusted loopback HTTP fixture origin.");
        var authority = origin.GetLeftPart(UriPartial.Authority);
#endif

        if (!initialized)
        {
#if !YAB_CEF_SANDBOX
            var subprocess = Path.Combine(AppContext.BaseDirectory, "YabCefProcess.exe");
            if (!File.Exists(subprocess))
                throw new InvalidOperationException("Run the CEF trial with Windows/verify.ps1 -Engine cef.");
#endif
#if YAB_MEDIA_TRIAL && YAB_CEF_SANDBOX
            var mode = fixtureOrigin is null ? CefNative.Mode.MediaService : CefNative.Mode.MediaProbe;
#else
            const CefNative.Mode mode = CefNative.Mode.Default;
#endif
            if (CefNative.Initialize(dataRoot, subprocess, mode) == 0)
                throw new InvalidOperationException($"CEF initialization failed. See {Path.Combine(dataRoot, "cef.log")}.");
            initialized = true;
        }

        var path = selection.PrivateSessionID is null ? Path.Combine(dataRoot, $"profile-{selection.ProfileID:N}") : "";
        return new CefPage(appWindow, window, path, authority, dispatcher,
                           selection, observe, focusAddress, pageFocused, historyChanged);
    }

    public void RetirePrivateSession(Guid id)
    {
        if (initialized)
            CefNative.RetirePrivateSession(id.ToString("N"));
    }

    public async Task ShutdownAsync()
    {
        if (!initialized)
            return;
        var deadline = Environment.TickCount64 + 5000;
        int pending;
        while ((pending = CefNative.PendingPages()) > 0 && Environment.TickCount64 < deadline)
            await Task.Delay(10);
        if (pending == 0)
            CefNative.Shutdown();
        else
        {
            File.WriteAllText(Path.Combine(dataRoot, "shutdown-failure.txt"), pending < 0
                ? "CEF could not schedule page shutdown."
                : $"CEF shutdown timed out with {pending} page slots still open.");
            Environment.ExitCode = 1;
        }
        initialized = false;
    }
}

internal sealed class CefPage(
    AppWindow appWindow, nint window, string profile, string origin, DispatcherQueue dispatcher, BrowserSelection selection,
    Action<PageObservation> observe, Action focusAddress, Action pageFocused, Action historyChanged) : ILivePage
{
    private static readonly ConcurrentDictionary<ulong, CefPage> Pages = new();
    private static ulong nextID;
    private readonly ulong id = ++nextID;
    private readonly DispatcherQueue ui = dispatcher;
    private readonly Grid view = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private XamlRoot? xamlRoot;
    private nint handle;
    private bool disposed;
    private bool visible;
    private ulong nextInspection;
    private readonly Dictionary<ulong, TaskCompletionSource<bool>> inspections = new();
#if YAB_FIXTURE
    private int nextScript;
    private readonly Dictionary<int, TaskCompletionSource<string>> scripts = new();
    public string FixtureProfile { get; private set; } = "";
    public string FixtureRuntime { get; private set; } = "";
#endif

    public FrameworkElement View => view;
    public bool CanGoBack { get; private set; }
    public bool CanGoForward { get; private set; }

    public unsafe Task InitializeAsync()
    {
        if (profile.Length > 0)
            Directory.CreateDirectory(profile);
        Pages.TryAdd(id, this);
        handle = CefNative.Create(id, window, profile, selection.PrivateSessionID?.ToString("N") ?? "", origin, &OnNativeEvent);
        if (handle == 0)
            throw new InvalidOperationException("CEF could not create a Chrome-style browser.");
        xamlRoot = view.XamlRoot ?? throw new InvalidOperationException("Attach the CEF page before initializing it.");
        xamlRoot.Changed += OnRootChanged;
        view.SizeChanged += OnSizeChanged;
        appWindow.Changed += OnWindowChanged;
        Resize();
        return ready.Task;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => Resize();
    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Resize();
    private void OnWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange || args.DidVisibilityChange || args.DidPresenterChange)
            Resize();
    }

    private void Resize()
    {
        if (handle == 0 || xamlRoot is null)
            return;
        if (!visible)
        {
            CefNative.Resize(handle, 0, 0, 0, 0);
            return;
        }
        var point = view.TransformToVisual(null).TransformPoint(new(0, 0));
        var scale = xamlRoot.RasterizationScale;
        CefNative.Resize(handle, (int)Math.Round(point.X * scale), (int)Math.Round(point.Y * scale),
                         (int)Math.Round(view.ActualWidth * scale), (int)Math.Round(view.ActualHeight * scale));
    }

    [UnmanagedCallersOnly]
    private static void OnNativeEvent(ulong pageID, CefNative.Event kind, ulong value, nint first, nint second)
    {
        if (!Pages.TryGetValue(pageID, out var page))
            return;
        var text = Marshal.PtrToStringUni(first);
        var detail = Marshal.PtrToStringUni(second);
        // Leave the engine's callback stack before applying effects to WinUI or Swift.
        page.ui.TryEnqueue(() => page.Receive(kind, value, text, detail));
    }

    private void Receive(CefNative.Event kind, ulong value, string? text, string? detail)
    {
        if (disposed)
            return;
        switch (kind)
        {
            case CefNative.Event.Ready:
#if YAB_FIXTURE
                FixtureProfile = detail!;
#if YAB_MEDIA_TRIAL && YAB_CEF_SANDBOX
                const string settings = "CEF bootstrap broker; stock media and GPU settings";
#elif YAB_CEF_SANDBOX
                const string settings = "CEF bootstrap broker; GPU and DirectComposition disabled";
#else
                const string settings = "sandbox, GPU, and DirectComposition disabled";
#endif
                FixtureRuntime = $"CEF {text}; windowed Chrome-style child HWND in a page slot owned by the WinUI HWND; " +
                                 $"{settings}; browser id={value}, host pid={Environment.ProcessId}";
#endif
                ready.TrySetResult();
                break;
            case CefNative.Event.Failed:
                ready.TrySetException(new InvalidOperationException(text));
                break;
            case CefNative.Event.Closed:
                ready.TrySetException(new InvalidOperationException("The CEF browser closed during initialization."));
                break;
            case CefNative.Event.Started:
                observe(new("started", selection.Surface, value, text));
                break;
            case CefNative.Event.Completed:
                observe(new("completed", selection.Surface, value, string.IsNullOrEmpty(text) ? null : text, detail));
                break;
            case CefNative.Event.RendererFailed:
                CanGoBack = CanGoForward = false;
                observe(new("rendererFailed", selection.Surface, 0, FailureReason: text));
                break;
            case CefNative.Event.HistoryChanged:
                CanGoBack = (value & 1) != 0;
                CanGoForward = (value & 2) != 0;
                historyChanged();
                break;
            case CefNative.Event.DevToolsResult:
                if (inspections.Remove(value, out var inspection))
                    inspection.TrySetResult(text == "opened");
                break;
            case CefNative.Event.FocusAddress:
                focusAddress();
                break;
            case CefNative.Event.PageFocused:
                pageFocused();
                break;
            case CefNative.Event.OpenLink:
                observe(new("openLink", selection.Surface, value, text));
                break;
#if YAB_FIXTURE
            case CefNative.Event.Script:
            case CefNative.Event.ScriptFailed:
                if (scripts.Remove((int)value, out var script))
                {
                    if (kind == CefNative.Event.Script)
                        script.SetResult(text!);
                    else
                        script.SetException(new InvalidOperationException(text));
                }
                break;
#endif
        }
    }

    public void Navigate(string url)
    {
        if (handle != 0)
            CefNative.Navigate(handle, url);
    }

    public void SetVisible(bool show)
    {
        visible = show;
        view.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Resize();
    }

    public void RestoreFocus()
    {
        if (handle != 0)
            CefNative.Focus(handle);
    }

    public void Reload()
    {
        if (handle != 0)
            CefNative.Reload(handle);
    }

    public void GoBack()
    {
        if (handle != 0 && CanGoBack)
            CefNative.GoHistory(handle, -1);
    }

    public void GoForward()
    {
        if (handle != 0 && CanGoForward)
            CefNative.GoHistory(handle, 1);
    }

    public void SetSelectedForInspection(bool selected)
    {
        if (handle != 0)
            CefNative.SetSelectedForInspection(handle, selected ? 1 : 0);
    }

    public bool CanOpenDevTools(ulong navigationID) => !disposed && handle != 0;

    public Task<bool> OpenDevToolsAsync(ulong navigationID)
    {
        var request = ++nextInspection;
        if (handle == 0 || CefNative.OpenDevTools(handle, request, navigationID) == 0)
            return Task.FromResult(false);
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        inspections.Add(request, result);
        return result.Task;
    }

#if YAB_FIXTURE
    public Task<string> ReadFixtureAsync(string script)
    {
        var id = ++nextScript;
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        scripts.Add(id, result);
        if (CefNative.Evaluate(handle, id, script) == 0)
        {
            scripts.Remove(id);
            throw new InvalidOperationException("CEF refused the fixture's DevTools evaluation.");
        }
        return result.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public void FailFixtureRenderer(PageDocument expected, string fixtureOrigin)
    {
        if (expected.Surface != selection.Surface || fixtureOrigin != origin || handle == 0 ||
            CefNative.FailFixtureRenderer(handle, expected.NavigationID) == 0)
            throw new InvalidOperationException("CEF refused the loopback fixture renderer failure request.");
    }
#endif

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Pages.TryRemove(id, out _);
        ready.TrySetCanceled();
        if (xamlRoot is not null)
            xamlRoot.Changed -= OnRootChanged;
        view.SizeChanged -= OnSizeChanged;
        appWindow.Changed -= OnWindowChanged;
        foreach (var inspection in inspections.Values)
            inspection.TrySetResult(false);
        inspections.Clear();
#if YAB_FIXTURE
        foreach (var script in scripts.Values)
            script.TrySetCanceled();
        scripts.Clear();
#endif
        if (handle != 0)
            CefNative.Close(handle);
        handle = 0;
    }
}

internal static partial class CefNative
{
    private const string Library = "YabCef";
    internal enum Event
    {
        Ready, Failed, Closed, Started, Completed, FocusAddress, Script, ScriptFailed, PageFocused, OpenLink,
        RendererFailed, DevToolsResult, HistoryChanged
    }

    [LibraryImport(Library, EntryPoint = "yab_cef_initialize", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int Initialize(string dataRoot, string processPath, Mode mode);
    internal enum Mode { Default, MediaProbe, MediaService }
#if YAB_CEF_SANDBOX
    [LibraryImport(Library, EntryPoint = "yab_cef_store_bootstrap_ready")]
    internal static partial int StoreBootstrapReady();
#endif
    [LibraryImport(Library, EntryPoint = "yab_cef_pending_pages")]
    internal static partial int PendingPages();
    [LibraryImport(Library, EntryPoint = "yab_cef_shutdown")]
    internal static partial void Shutdown();
    [LibraryImport(Library, EntryPoint = "yab_cef_create", StringMarshalling = StringMarshalling.Utf16)]
    internal static unsafe partial nint Create(ulong id, nint window, string profile, string privateSession, string origin,
        delegate* unmanaged<ulong, Event, ulong, nint, nint, void> callback);
    [LibraryImport(Library, EntryPoint = "yab_cef_retire_private_session", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial void RetirePrivateSession(string id);
    [LibraryImport(Library, EntryPoint = "yab_cef_close")]
    internal static partial void Close(nint page);
    [LibraryImport(Library, EntryPoint = "yab_cef_resize")]
    internal static partial void Resize(nint page, int x, int y, int width, int height);
    [LibraryImport(Library, EntryPoint = "yab_cef_navigate", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial void Navigate(nint page, string url);
    [LibraryImport(Library, EntryPoint = "yab_cef_focus")]
    internal static partial void Focus(nint page);
    [LibraryImport(Library, EntryPoint = "yab_cef_reload")]
    internal static partial void Reload(nint page);
    [LibraryImport(Library, EntryPoint = "yab_cef_go_history")]
    internal static partial void GoHistory(nint page, int direction);
    [LibraryImport(Library, EntryPoint = "yab_cef_set_selected_for_inspection")]
    internal static partial void SetSelectedForInspection(nint page, int selected);
    [LibraryImport(Library, EntryPoint = "yab_cef_open_devtools")]
    internal static partial int OpenDevTools(nint page, ulong request, ulong document);
#if YAB_FIXTURE
    [LibraryImport(Library, EntryPoint = "yab_cef_fail_fixture_renderer")]
    internal static partial int FailFixtureRenderer(nint page, ulong document);
    [LibraryImport(Library, EntryPoint = "yab_cef_evaluate", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int Evaluate(nint page, int id, string script);
#endif
}
