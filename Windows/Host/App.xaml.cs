using Microsoft.UI.Xaml;

namespace YabWindows;

public partial class App : Application
{
    private MainWindow? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
#if YAB_FIXTURE
        if (BrowserFixture.Launch() is { } fixtureWindow)
        {
            window = fixtureWindow;
            return;
        }
#endif
        window = new MainWindow(PageEngine.WebView2, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yab Dev", "WebView2"),
            searchTemplate: Environment.GetEnvironmentVariable("YAB_WINDOWS_SEARCH_TEMPLATE"));
        window.Activate();
    }
}
