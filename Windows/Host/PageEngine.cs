using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace YabWindows;

internal interface IPageEngine
{
    ILivePage Create(BrowserSelection selection, Action<PageObservation> observe, Action focusAddress, Action pageFocused);
    void RetirePrivateSession(Guid id) { }
    Task ShutdownAsync() => Task.CompletedTask;
}

internal interface ILivePage : IDisposable
{
    FrameworkElement View { get; }
    Task InitializeAsync();
    void SetVisible(bool visible);
    void Navigate(string url);
    void Reload();
    void RestoreFocus();
#if YAB_FIXTURE
    string FixtureProfile { get; }
    string FixtureRuntime { get; }
    Task<string> ReadFixtureAsync(string script);
#endif
}

internal enum PageEngine { WebView2, Cef }

internal sealed class WebView2Engine(string dataRoot) : IPageEngine
{
    private Task<CoreWebView2Environment>? environment;

    public ILivePage Create(BrowserSelection selection, Action<PageObservation> observe, Action focusAddress, Action pageFocused)
    {
        environment ??= CoreWebView2Environment.CreateWithOptionsAsync(null, dataRoot, new()).AsTask();
        return new WebView2Page(environment, selection, observe, pageFocused);
    }
}

internal sealed class WebView2Page(
    Task<CoreWebView2Environment> environmentTask,
    BrowserSelection selection,
    Action<PageObservation> observe,
    Action pageFocused) : ILivePage
{
    private readonly WebView2 view = new();
    private bool closed;
    private ulong? document;

    public FrameworkElement View => view;

    public async Task InitializeAsync()
    {
        var environment = await environmentTask;
        if (closed)
            return;
        var options = environment.CreateCoreWebView2ControllerOptions();
        var privateSession = selection.PrivateSessionID;
        options.ProfileName = privateSession is Guid id ? $"private-{id:N}" : $"profile-{selection.ProfileID:N}";
        options.IsInPrivateModeEnabled = privateSession.HasValue;
        await view.EnsureCoreWebView2Async(environment, options);
        if (closed)
            return;

        var core = view.CoreWebView2;
        if (core.Profile.IsInPrivateModeEnabled != privateSession.HasValue ||
            !string.Equals(core.Profile.ProfileName, options.ProfileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("WebView2 did not create the requested profile.");
        view.GotFocus += (_, _) => pageFocused();
        view.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => pageFocused()), true);
        core.NavigationStarting += (_, args) =>
        {
            document = null;
            observe(new("started", selection.Surface, args.NavigationId, args.Uri));
        };
        core.NavigationCompleted += (_, args) =>
        {
            document = args.IsSuccess ? args.NavigationId : null;
            observe(new("completed", selection.Surface, args.NavigationId,
                        args.IsSuccess ? core.Source : null, args.IsSuccess ? core.DocumentTitle : null));
        };
        if (privateSession.HasValue)
        {
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (args.IsUserInitiated && document is ulong navigationID)
                    observe(new("openLink", selection.Surface, navigationID, args.Uri));
            };
        }
    }

    public void SetVisible(bool visible) => view.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public void Navigate(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var address) &&
            address.Scheme is "http" or "https" or "file" or "about" or "data")
            view.CoreWebView2.Navigate(url);
    }

    public void Reload() => view.CoreWebView2?.Reload();
    public void RestoreFocus() => view.Focus(FocusState.Programmatic);

#if YAB_FIXTURE
    public string FixtureProfile => view.CoreWebView2.Profile.ProfileName;
    public string FixtureRuntime =>
        $"WebView2 {view.CoreWebView2.Environment.BrowserVersionString}; WinUI WebView2 composition control; " +
        $"browser pid={view.CoreWebView2.BrowserProcessId}";
    public async Task<string> ReadFixtureAsync(string script) => await view.CoreWebView2.ExecuteScriptAsync(script);
#endif

    public void Dispose()
    {
        closed = true;
        view.Close();
    }
}
