using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace YabWindows;

internal interface IPageEngine
{
    ILivePage Create(BrowserSelection selection, Action<PageObservation> observe, Action focusAddress,
                     Action pageFocused, Action historyChanged);
    void RetirePrivateSession(Guid id) { }
    Task ShutdownAsync() => Task.CompletedTask;
}

internal interface ILivePage : IDisposable
{
    FrameworkElement View { get; }
    Task InitializeAsync();
    void SetVisible(bool visible);
    void Navigate(string url);
    bool CanGoBack { get; }
    bool CanGoForward { get; }
    void GoBack();
    void GoForward();
    void Reload();
    void RestoreFocus();
    void SetSelectedForInspection(bool selected) { }
    Task<bool> OpenDevToolsAsync(ulong navigationID);
#if YAB_FIXTURE
    string FixtureProfile { get; }
    string FixtureRuntime { get; }
    Task<string> ReadFixtureAsync(string script);
    void FailFixtureRenderer(PageDocument expected, string origin);
#endif
}

internal enum PageEngine { WebView2, Cef }

internal sealed class WebView2Engine(string dataRoot, bool enableBrowserExtensions, bool allowFixtureAutoplay = false) : IPageEngine
{
    private Task<CoreWebView2Environment>? environment;
#if YAB_FIXTURE
    internal Func<Guid, Task<CoreWebView2Environment>>? FixtureTemporaryProfile { get; set; }
#endif

    public ILivePage Create(BrowserSelection selection, Action<PageObservation> observe, Action focusAddress,
                            Action pageFocused, Action historyChanged)
    {
#if YAB_FIXTURE
        if (selection.PrivateSessionID is Guid privateSession && FixtureTemporaryProfile is { } temporary)
            return new WebView2Page(temporary(privateSession), selection, observe, pageFocused, historyChanged,
                temporaryPrivateProfile: true);
#endif
        if (environment is null)
        {
            var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = enableBrowserExtensions };
            if (allowFixtureAutoplay)
                options.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
            environment = CoreWebView2Environment.CreateWithOptionsAsync(null, dataRoot, options).AsTask();
        }
        return new WebView2Page(environment, selection, observe, pageFocused, historyChanged);
    }
}

internal sealed class WebView2Page(
    Task<CoreWebView2Environment> environmentTask,
    BrowserSelection selection,
    Action<PageObservation> observe,
    Action pageFocused, Action historyChanged, bool temporaryPrivateProfile = false) : ILivePage
{
    private readonly WebView2 view = new();
    private bool closed;
    private bool rendererFailed;
    private ulong? latestNavigation;
    private ulong? document;

    public FrameworkElement View => view;
    public bool CanGoBack => !closed && !rendererFailed && view.CoreWebView2?.CanGoBack == true;
    public bool CanGoForward => !closed && !rendererFailed && view.CoreWebView2?.CanGoForward == true;

    public async Task InitializeAsync()
    {
        var environment = await environmentTask;
        if (closed)
            return;
        var options = environment.CreateCoreWebView2ControllerOptions();
        var privateSession = selection.PrivateSessionID;
        options.ProfileName = privateSession is Guid id ? $"private-{id:N}" : $"profile-{selection.ProfileID:N}";
        var useInPrivate = privateSession.HasValue && !temporaryPrivateProfile;
        options.IsInPrivateModeEnabled = useInPrivate;
        await view.EnsureCoreWebView2Async(environment, options);
        if (closed)
            return;

        var core = view.CoreWebView2;
        if (core.Profile.IsInPrivateModeEnabled != useInPrivate ||
            !string.Equals(core.Profile.ProfileName, options.ProfileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("WebView2 did not create the requested profile.");
        view.GotFocus += (_, _) => pageFocused();
        core.HistoryChanged += (_, _) => historyChanged();
        view.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => pageFocused()), true);
        core.NavigationStarting += (_, args) =>
        {
            if (closed || rendererFailed)
            {
                args.Cancel = true;
                return;
            }
            if (latestNavigation is ulong latest && args.NavigationId < latest)
                return;
            latestNavigation = args.NavigationId;
            document = null;
            observe(new("started", selection.Surface, args.NavigationId, args.Uri));
        };
        core.NavigationCompleted += (_, args) =>
        {
            if (closed || rendererFailed || latestNavigation != args.NavigationId)
                return;
            document = args.IsSuccess ? args.NavigationId : null;
            observe(new("completed", selection.Surface, args.NavigationId,
                        args.IsSuccess ? core.Source : null, args.IsSuccess ? core.DocumentTitle : null));
        };
        core.ProcessFailed += (_, args) =>
        {
            if (closed || rendererFailed || args.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited)
                return;
            rendererFailed = true;
            document = null;
            observe(new("rendererFailed", selection.Surface, 0,
                        FailureReason: $"{args.ProcessFailedKind}, reason={args.Reason}, exit={args.ExitCode}"));
        };
        if (privateSession.HasValue)
        {
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (!closed && args.IsUserInitiated && document is ulong navigationID)
                    observe(new("openLink", selection.Surface, navigationID, args.Uri));
            };
        }
    }

    public void SetVisible(bool visible) => view.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public void Navigate(string url)
    {
        if (!rendererFailed && Uri.TryCreate(url, UriKind.Absolute, out var address) &&
            address.Scheme is "http" or "https" or "file" or "about" or "data")
        {
            document = null;
            view.CoreWebView2.Navigate(url);
        }
    }

    public void Reload()
    {
        if (!rendererFailed)
        {
            document = null;
            view.CoreWebView2?.Reload();
        }
    }

    public void GoBack()
    {
        if (CanGoBack)
        {
            document = null;
            view.CoreWebView2.GoBack();
        }
    }

    public void GoForward()
    {
        if (CanGoForward)
        {
            document = null;
            view.CoreWebView2.GoForward();
        }
    }

    public void RestoreFocus() => view.Focus(FocusState.Programmatic);

    public Task<bool> OpenDevToolsAsync(ulong navigationID)
    {
        if (closed || rendererFailed || document != navigationID || view.CoreWebView2 is not { } core ||
            !core.Settings.AreDevToolsEnabled)
            return Task.FromResult(false);
        core.OpenDevToolsWindow();
        return Task.FromResult(true);
    }

#if YAB_FIXTURE
    internal CoreWebView2 FixtureExtensionCore => view.CoreWebView2;
    internal CoreWebView2Profile FixtureExtensionProfile => view.CoreWebView2.Profile;
#if YAB_MEDIA_TRIAL
    internal bool FixturePlayingAudio => view.CoreWebView2.IsDocumentPlayingAudio;
#endif
    public string FixtureProfile => view.CoreWebView2.Profile.ProfileName;
    public string FixtureRuntime =>
        $"WebView2 {view.CoreWebView2.Environment.BrowserVersionString}; WinUI WebView2 composition control; " +
        $"browser pid={view.CoreWebView2.BrowserProcessId}, main frame id={view.CoreWebView2.FrameId}";
    public async Task<string> ReadFixtureAsync(string script) => await view.CoreWebView2.ExecuteScriptAsync(script);

    public void FailFixtureRenderer(PageDocument expected, string origin)
    {
        var core = view.CoreWebView2;
        if (closed || rendererFailed || expected.Surface != selection.Surface || document != expected.NavigationID ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var address) || address.Scheme != "http" ||
            address.Host != "127.0.0.1" || address.GetLeftPart(UriPartial.Authority) != origin)
            throw new InvalidOperationException("The WebView2 renderer must belong to the committed loopback fixture.");
        _ = ObserveFixtureCrashRequestAsync(core);
    }

    private static async Task ObserveFixtureCrashRequestAsync(CoreWebView2 core)
    {
        try { await core.CallDevToolsProtocolMethodAsync("Page.crash", "{}"); }
        catch (System.Runtime.InteropServices.COMException) { /* The fixture waits for ProcessFailed. */ }
    }
#endif

    public void Dispose()
    {
        closed = true;
        view.Close();
    }
}
