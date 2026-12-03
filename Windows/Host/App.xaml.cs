using Microsoft.UI.Xaml;

namespace YabWindows;

public partial class App : Application
{
    private readonly List<MainWindow> windows = [];
    private BrowserBridge.Session? session;
    private readonly string dataRoot = GetDataRoot();
    private readonly string? searchTemplate = Environment.GetEnvironmentVariable("YAB_WINDOWS_SEARCH_TEMPLATE");
    private WebView2Engine? pageEngine;
    private WebView2Engine PageEngine => pageEngine ??= new(Path.Combine(dataRoot, "WebView2"));

    public App() => InitializeComponent();

    private static string GetDataRoot()
    {
#if DEBUG
        // A normal dev build can run against disposable browser data.
        if (Environment.GetEnvironmentVariable("YAB_WINDOWS_DEV_DATA_ROOT") is { Length: > 0 } directory)
        {
            if (!Path.IsPathFullyQualified(directory))
                throw new ArgumentException("YAB_WINDOWS_DEV_DATA_ROOT requires an absolute path.");
            return Path.GetFullPath(directory);
        }
#endif
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yab Dev");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
#if YAB_MEDIA_TRIAL
        windows.Add(BrowserMediaTrial.Launch());
#elif YAB_CEF_STORE_TRIAL
        windows.Add(CefStoreTrial.Launch());
#else
#if YAB_FIXTURE
        if (BrowserSessionFixture.Launch() is { } sessionWindows)
        {
            windows.AddRange(sessionWindows);
            return;
        }
        if (BrowserFixture.Launch() is { } fixtureWindow)
        {
            windows.Add(fixtureWindow);
            return;
        }
#endif
        RestoreRegularWindows();
#endif
    }

    private void RestoreRegularWindows()
    {
        session = BrowserBridge.Session.Open(Path.Combine(dataRoot, "windows-session.json"), searchTemplate: searchTemplate);
        foreach (var id in session.WindowIDs)
            OpenWindow(id);
    }

    private void OpenNewWindow(Guid? sourceWindowID = null)
    {
        if (session is null)
            RestoreRegularWindows();
        else
            OpenWindow(Guid.NewGuid(), sourceWindowID);
    }

    private void OpenWindow(Guid id, Guid? sourceWindowID = null)
    {
        if (session is not { } current)
            return;
        var window = new MainWindow(PageEngine, current.ForWindow(id, sourceWindowID),
            openWindow: () => OpenNewWindow(id), openPrivateWindow: OpenPrivateWindow);
        windows.Add(window);
        window.Closed += (_, _) =>
        {
            windows.Remove(window);
            if (!windows.Any(item => !item.IsPrivateOnly))
            {
                current.Dispose();
                session = null;
            }
            else
                current.CloseWindow(id);
        };
        window.Activate();
    }

    private void OpenPrivateWindow()
    {
        var window = CreatePrivateWindow(PageEngine, searchTemplate, () => OpenNewWindow(), OpenPrivateWindow);
        windows.Add(window);
        window.Closed += (_, _) => windows.Remove(window);
        window.Activate();
    }

    internal static MainWindow CreatePrivateWindow(WebView2Engine engine, string? searchTemplate = null,
                                                   Action? openWindow = null, Action? openPrivateWindow = null)
    {
        var browser = new BrowserBridge(Guid.NewGuid(), spaces: null, searchTemplate, privateOnly: true);
        return new MainWindow(engine, browser, openWindow: openWindow,
            openPrivateWindow: openPrivateWindow, privateOnly: true);
    }
}
