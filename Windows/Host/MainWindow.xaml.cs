using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;

namespace YabWindows;

public sealed partial class MainWindow : Window
{
    private readonly BrowserBridge browser;
    private readonly IPageEngine engine;
    private readonly Action? openWindow;
    private readonly Action? openPrivateWindow;
    private readonly WebViewAddressShortcut? webViewAddressShortcut;
    private readonly Dictionary<PageSurface, ILivePage> pages = new();
    private readonly Dictionary<PageSurface, string> pendingNavigations = new();
    private readonly Queue<PageObservation> pendingLinks = new();
    private HashSet<Guid> privateSessions = [];
    private ILivePage? page;
    private ILivePage? inspectionPage;
    private PageSurface? surface;
    private BrowserSnapshot? presented;
    private bool presenting;
    private bool closed;
    private bool sessionRefreshPending;

    internal MainWindow(WebView2Engine engine, BrowserBridge browser, Action? openWindow = null,
                        Action? openPrivateWindow = null, bool privateOnly = false)
        : this(browser, _ => engine, openWindow, openPrivateWindow, privateOnly) { }

#if YAB_FIXTURE
    internal MainWindow(PageEngine candidate, string dataRoot, SpaceMembership[]? spaces = null,
                        string? fixtureOrigin = null, string? searchTemplate = null, bool enableBrowserExtensions = false)
        : this(candidate, dataRoot, new BrowserBridge(Guid.NewGuid(), spaces, searchTemplate), fixtureOrigin,
               enableBrowserExtensions: enableBrowserExtensions) { }

    internal MainWindow(PageEngine candidate, string dataRoot, BrowserBridge browser, string? fixtureOrigin = null,
                        Action? openWindow = null, Action? openPrivateWindow = null, bool privateOnly = false,
                        bool enableBrowserExtensions = false)
        : this(browser, window => window.CreateFixtureEngine(candidate, dataRoot, fixtureOrigin, enableBrowserExtensions),
               openWindow, openPrivateWindow, privateOnly) { }

    private IPageEngine CreateFixtureEngine(PageEngine candidate, string dataRoot, string? fixtureOrigin,
                                            bool enableBrowserExtensions)
    {
        Directory.CreateDirectory(dataRoot);
#if YAB_MEDIA_TRIAL
        var allowFixtureAutoplay = fixtureOrigin is not null;
#else
        const bool allowFixtureAutoplay = false;
#endif
        return candidate switch
        {
            PageEngine.WebView2 => new WebView2Engine(dataRoot, enableBrowserExtensions, allowFixtureAutoplay),
            PageEngine.Cef => new CefEngine(dataRoot, AppWindow, WinRT.Interop.WindowNative.GetWindowHandle(this),
                                            DispatcherQueue, fixtureOrigin),
            _ => throw new ArgumentOutOfRangeException(nameof(candidate)),
        };
    }
#endif

    private MainWindow(BrowserBridge browser, Func<MainWindow, IPageEngine> createEngine,
                       Action? openWindow, Action? openPrivateWindow, bool privateOnly)
    {
        InitializeComponent();
        engine = createEngine(this);
        this.browser = browser;
        this.openWindow = openWindow;
        this.openPrivateWindow = openPrivateWindow;
        IsPrivateOnly = privateOnly;
        NewWindowMenuItem.IsEnabled = openWindow is not null;
        NewPrivateWindowMenuItem.IsEnabled = openPrivateWindow is not null;
        if (privateOnly)
        {
            Title = "Yab Dev (Private)";
            SpaceControls.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(NewTabButton, "New Private Tab");
            NewTabLabel.Text = "New Private Tab";
        }
#if YAB_FIXTURE
        if (engine is CefEngine)
            AppWindow.Closing += OnCefWindowClosing;
#endif
        InitializeAddressField();
        if (engine is WebView2Engine)
            webViewAddressShortcut = new(WinRT.Interop.WindowNative.GetWindowHandle(this), QueueWebViewAddress);
        RendererStateChanged += RenderRendererState;
        browser.Changed += OnOtherWindowChanged;
        Closed += (_, _) =>
        {
            closed = true;
            webViewAddressShortcut?.Dispose();
            DisposePages();
            browser.Changed -= OnOtherWindowChanged;
            browser.Dispose();
        };
    }

    private void OnOtherWindowChanged()
    {
        if (closed || sessionRefreshPending)
            return;
        sessionRefreshPending = true;
        DispatcherQueue.TryEnqueue(RefreshSession);
    }

    private async void RefreshSession()
    {
        if (closed || presenting)
            return;
        sessionRefreshPending = false;
        if (Root.IsLoaded)
            await RunWindowCommand(browser.ReadUpdate);
    }

#if YAB_FIXTURE
    private async void OnCefWindowClosing(Microsoft.UI.Windowing.AppWindow sender,
                                          Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        if (closed)
            return;
        closed = true;
        AddressBox.IsEnabled = false;
        DisposePages();
        try
        {
            await engine.ShutdownAsync();
        }
        finally
        {
            AppWindow.Closing -= OnCefWindowClosing;
            Close();
        }
    }
#endif

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= OnLoaded;
        try
        {
            await ShowAsync(browser.ReadUpdate());
            if (IsPrivateOnly && !closed)
                OpenAddress();
        }
        catch (Exception) when (closed) { }
        catch (Exception error)
        {
            await new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = engine is WebView2Engine ? "Could not open WebView2" : "Could not open CEF",
                Content = error.Message,
                CloseButtonText = "Close",
            }.ShowAsync();
        }
    }

    internal async void SubmitAddress(string text)
    {
#if YAB_CEF_STORE_TRIAL
        if (CefStoreTrial.TryNavigateExtensions(page, text))
            return;
#endif
        await RunWindowCommand(() => browser.Submit(text));
    }

    private async Task ShowAsync(BrowserUpdate update)
    {
        if (closed || !update.Accepted)
            return;
        var selection = update.Selection;
        var snapshot = update.Snapshot;
        var visible = snapshot.VisibleSurfaces;
        var retained = snapshot.Rows.SelectMany(row => row.Tabs).Select(tab => tab.Surface).ToHashSet();
        var retainedPrivateSessions = snapshot.Rows.SelectMany(row => row.Tabs)
            .Select(tab => tab.PrivateSessionID).OfType<Guid>().ToHashSet();
        var retiredPrivateSessions = privateSessions.Except(retainedPrivateSessions).ToArray();
        privateSessions.UnionWith(retainedPrivateSessions);
        foreach (var navigation in update.Navigations)
        {
            pendingNavigations[navigation.Surface] = navigation.Url;
        }
        foreach (var retired in pendingNavigations.Keys.Where(key => !retained.Contains(key)).ToArray())
            pendingNavigations.Remove(retired);
        presenting = true;
        SelectInspectionPage(null);
        if (surface != selection.Surface)
            SetCommittedAddress(selection.Url);
        surface = selection.Surface;
        presented = snapshot;
        page = pages.GetValueOrDefault(selection.Surface);
        var activeRow = snapshot.Rows.Single(row => row.ID == snapshot.ActiveSpaceID);
        var split = visible.Length == 2 ? activeRow.Splits.Single(pair => pair.Contains(selection.Surface.TabID)) : null;
        FirstPane.Width = new GridLength(split?.Share ?? 1, GridUnitType.Star);
        SecondPane.Width = split is null ? new GridLength(0) : new GridLength(1 - split.Share, GridUnitType.Star);
        foreach (var (key, live) in pages)
        {
            if (!visible.Contains(key))
                live.SetVisible(false);
        }
        for (var index = 0; index < visible.Length; index++)
        {
            if (pages.TryGetValue(visible[index], out var live))
                PlacePage(live, index, visible.Length);
        }

        if (visible.Any(key => !pages.ContainsKey(key)))
            SetControlsEnabled(false);
        RenderSpaceAndTabs(snapshot);
        try
        {
            for (var index = 0; index < visible.Length; index++)
            {
                if (closed)
                    return;
                var key = visible[index];
                string? restoredAddress = null;
                if (!pages.TryGetValue(key, out var live))
                {
                    var tab = activeRow.Tabs.Single(tab => tab.Surface == key);
                    if ((tab.Privacy == BrowserTabPrivacy.Private) != tab.PrivateSessionID.HasValue)
                        throw new InvalidOperationException("A tab has inconsistent private session membership.");
                    live = await OpenPageAsync(selection with
                    {
                        Surface = key, Url = tab.Url, Title = tab.Title, PrivateSessionID = tab.PrivateSessionID,
                    }, index, visible.Length);
                    restoredAddress = tab.Url;
                }
                if (closed)
                    return;
                if (key == surface)
                    page = live;
                if (pendingNavigations.Remove(key, out var address))
                {
                    if (key == surface)
                        SetCommittedAddress(address);
                    live.Navigate(address);
                }
                else if (restoredAddress is not null)
                {
                    live.Navigate(restoredAddress);
                }
            }
        }
        finally
        {
            presenting = false;
            if (!closed)
            {
                // An incoming view can keep the website session alive before its predecessor closes.
                foreach (var retired in pages.Keys.Where(key => !retained.Contains(key)).ToArray())
                    RetirePage(retired);
                foreach (var id in retiredPrivateSessions)
                    engine.RetirePrivateSession(id);
                privateSessions = retainedPrivateSessions;
                SetControlsEnabled(true);
                SelectInspectionPage(page);
                RendererStateChanged?.Invoke();
                if (sessionRefreshPending)
                    DispatcherQueue.TryEnqueue(RefreshSession);
                if (pendingLinks.Count > 0)
                    DispatcherQueue.TryEnqueue(ShowNextLink);
            }
        }
    }

    private void PlacePage(ILivePage live, int index, int count)
    {
        Grid.SetColumn(live.View, index);
        Grid.SetColumnSpan(live.View, count == 1 ? 2 : 1);
        live.SetVisible(true);
    }

    private async Task<ILivePage> OpenPageAsync(BrowserSelection selection, int index, int count)
    {
        var key = selection.Surface;
        var live = engine.Create(selection, Receive, () => FocusAddressFromPage(key), () => SelectFocusedPane(key),
            () => { if (key == surface) RefreshNavigationButtons(); });
        pages.Add(key, live);
        PagePanel.Children.Add(live.View);
        PlacePage(live, index, count);
        try
        {
            await live.InitializeAsync();
        }
        catch
        {
            RetirePage(key);
            throw;
        }
        return live;
    }

    private void SelectFocusedPane(PageSurface key)
    {
        if (closed || presenting || key == surface || presented?.VisibleSurfaces.Contains(key) != true)
            return;
        var update = browser.FocusSurface(key);
        if (!update.Accepted)
            return;
        surface = key;
        page = pages.GetValueOrDefault(key);
        SelectInspectionPage(page);
        presented = update.Snapshot;
        SetCommittedAddress(update.Selection.Url);
        RenderSpaceAndTabs(update.Snapshot);
        RendererStateChanged?.Invoke();
    }

    private void FocusAddressFromPage(PageSurface key)
    {
        if (closed || presenting || presented?.VisibleSurfaces.Contains(key) != true)
            return;
        SelectFocusedPane(key);
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        OpenAddress();
    }

    private void RetirePage(PageSurface key)
    {
        if (!pages.Remove(key, out var live))
            return;
        live.Dispose();
        if (!closed)
            PagePanel.Children.Remove(live.View);
    }

    private void DisposePages()
    {
        SelectInspectionPage(null);
        foreach (var live in pages.Values)
            live.Dispose();
        pages.Clear();
        foreach (var id in privateSessions)
            engine.RetirePrivateSession(id);
        privateSessions.Clear();
        pendingNavigations.Clear();
        pendingLinks.Clear();
        page = null;
    }

    private void Receive(PageObservation observation)
    {
        if (closed)
            return;
#if YAB_FIXTURE
        if (HoldObservation?.Invoke(observation) == true)
            return;
#endif
        if (observation.Kind == "openLink")
        {
            pendingLinks.Enqueue(observation);
            if (!presenting)
                DispatcherQueue.TryEnqueue(ShowNextLink);
            return;
        }
        Observe(observation);
    }

    private async void ShowNextLink()
    {
        if (closed || presenting)
            return;
        while (!closed && !presenting && pendingLinks.TryDequeue(out var link))
            await RunWindowCommand(() => browser.Observe(link));
    }

    private BrowserUpdate Observe(PageObservation observation)
    {
        var update = browser.Observe(observation);
        if (!update.Accepted)
            return update;

        presented = update.Snapshot;
        if (observation.Kind == "completed" && observation.Url is not null)
        {
            if (observation.Surface == surface && !editingAddress)
                SetCommittedAddress(update.Selection.Url);
            RenderSpaceAndTabs(update.Snapshot);
        }
        RendererStateChanged?.Invoke();
        return update;
    }

    internal event Action? RendererStateChanged;
    internal BrowserSelection CurrentSelection => browser.ReadUpdate().Selection;

    private void SelectInspectionPage(ILivePage? selected)
    {
        if (inspectionPage == selected)
            return;
        inspectionPage?.SetSelectedForInspection(false);
        inspectionPage = selected;
        selected?.SetSelectedForInspection(true);
    }

    internal async Task<bool> RecoverRendererAsync(PageSurface expected)
    {
        if (closed || presenting)
            return false;
        var update = browser.RecoverRenderer(expected);
        if (!update.Accepted)
            return false;
        try
        {
            await ShowAsync(update);
        }
        catch
        {
            if (!closed)
                Observe(new("rendererFailed", update.Selection.Surface, 0));
            throw;
        }
        return !closed;
    }

    internal Task<bool> OpenDevToolsAsync(PageDocument expected)
    {
        if (closed || presenting || surface != expected.Surface || page is not { } current ||
            !current.CanOpenDevTools(expected.NavigationID) || !browser.InspectDocument(expected).Accepted)
            return Task.FromResult(false);
        return current.OpenDevToolsAsync(expected.NavigationID);
    }

#if YAB_FIXTURE
    internal bool FixtureOffersDevTools =>
        QueryField("developer tools")?.Offers.Any(offer => offer.Label == "Developer Tools") == true;
    internal Task RunFixtureCommand(Func<BrowserBridge, BrowserUpdate> command) => RunWindowCommand(() => command(browser));
    internal Func<PageObservation, bool>? HoldObservation { get; set; }
    internal BrowserSelection Selection => browser.ReadUpdate().Selection;
    internal BrowserSnapshot Snapshot => browser.ReadUpdate().Snapshot;
    internal ILivePage? PageFor(PageSurface key) => pages.GetValueOrDefault(key);
    internal bool AddressReady => Root.IsLoaded && !presenting && AddressBox.IsEnabled;
    internal ILivePage? Page => page;
    internal string AddressText => AddressBox.Text;
    internal bool AddressFocused => AddressBox.FocusState != FocusState.Unfocused;
    internal Task SelectSpaceAsync(Guid spaceID) => ShowAsync(browser.SelectSpace(spaceID));
    internal Task ReplaceSurfaceAsync() => ShowAsync(browser.ReplaceSurface());
    internal BrowserUpdate DeliverDelayed(PageObservation observation) => Observe(observation);
#endif

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
