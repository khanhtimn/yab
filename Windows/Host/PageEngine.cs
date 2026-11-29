using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace YabWindows;

internal interface IPageEngine
{
    ILivePage Create(BrowserSelection selection, Action<PageObservation> observe, Action focusAddress);
    Task ShutdownAsync() => Task.CompletedTask;
}

internal interface ILivePage : IDisposable
{
    FrameworkElement View { get; }
    Task InitializeAsync();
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

    public ILivePage Create(BrowserSelection selection, Action<PageObservation> observe, Action focusAddress)
    {
        environment ??= CoreWebView2Environment.CreateWithOptionsAsync(null, dataRoot, new()).AsTask();
        return new WebView2Page(environment, selection, observe);
    }
}

internal sealed class WebView2Page(
    Task<CoreWebView2Environment> environmentTask,
    BrowserSelection selection,
    Action<PageObservation> observe) : ILivePage
{
    private readonly WebView2 view = new();
    private bool closed;

    public FrameworkElement View => view;

    public async Task InitializeAsync()
    {
        var environment = await environmentTask;
        if (closed)
            return;
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.ProfileName = $"profile-{selection.ProfileID:N}";
        await view.EnsureCoreWebView2Async(environment, options);
        if (closed)
            return;

        var core = view.CoreWebView2;
        core.NavigationStarting += (_, args) =>
            observe(new("started", selection.Surface, args.NavigationId));
        core.NavigationCompleted += (_, args) =>
            observe(new("completed", selection.Surface, args.NavigationId,
                        args.IsSuccess ? core.Source : null, args.IsSuccess ? core.DocumentTitle : null));
    }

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
