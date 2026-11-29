using Microsoft.UI.Xaml;

namespace YabWindows;

public partial class App : Application
{
    private readonly List<MainWindow> windows = [];
    private BrowserBridge.Session? session;
    private string? websiteDataRoot;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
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
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yab Dev");
        websiteDataRoot = Path.Combine(root, "WebView2");
        session = BrowserBridge.Session.Open(Path.Combine(root, "windows-session.json"),
            searchTemplate: Environment.GetEnvironmentVariable("YAB_WINDOWS_SEARCH_TEMPLATE"));
        foreach (var id in session.WindowIDs)
            OpenWindow(id);
    }

    private void OpenWindow(Guid id, Guid? sourceWindowID = null)
    {
        if (session is not { } current || websiteDataRoot is not { } root)
            return;
        var window = new MainWindow(PageEngine.WebView2, root, current.ForWindow(id, sourceWindowID),
            openWindow: () => OpenWindow(Guid.NewGuid(), id));
        windows.Add(window);
        window.Closed += (_, _) =>
        {
            windows.Remove(window);
            if (windows.Count == 0)
            {
                current.Dispose();
                session = null;
            }
            else
                current.CloseWindow(id);
        };
        window.Activate();
    }
}
