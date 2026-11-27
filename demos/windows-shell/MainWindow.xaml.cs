using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.System;

namespace YabWindowsTrial;

public sealed partial class MainWindow : Window
{
    private readonly string data = Environment.GetEnvironmentVariable("YAB_TRIAL_PROFILE")
        ?? throw new InvalidOperationException("Launch with run.ps1 to select a disposable profile.");
    private readonly string fixture = Environment.GetEnvironmentVariable("YAB_TRIAL_FIXTURE")
        ?? throw new InvalidOperationException("Launch with run.ps1 to start the local fixture.");
    private readonly Dictionary<Guid, WebView2> pages = new();
    private Session session = null!;
    private TrialSpace space = null!;
    private CoreWebView2Environment? engine;
    private bool changingTabs;
    private bool shuttingDown;
    private int privateCount;

    public MainWindow()
    {
        InitializeComponent();
        Directory.CreateDirectory(data);
        if (Enum.TryParse<ElementTheme>(Environment.GetEnvironmentVariable("YAB_TRIAL_THEME"), out var theme))
            Root.RequestedTheme = theme;
        Closed += OnClosed;
        AppWindow.Changed += (_, change) =>
        {
            if (engine is not null && (change.DidSizeChange || change.DidPositionChange || change.DidPresenterChange))
                Log($"window {AppWindow.Position.X},{AppWindow.Position.Y} {AppWindow.Size.Width}x{AppWindow.Size.Height} DPI={GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))} presenter={AppWindow.Presenter.Kind}");
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= OnLoaded;
        var path = Path.Combine(data, "session.json");
        session = File.Exists(path)
            ? JsonSerializer.Deserialize<Session>(File.ReadAllText(path))!
            : NewSession();
        Log($"startup theme={Root.ActualTheme} DPI={GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))}");
        engine = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(data, "webview"), new CoreWebView2EnvironmentOptions());
        if (shuttingDown)
            return;
        Log($"WebView2 {engine.BrowserVersionString}");
        await SwitchTo(session.Spaces.Single(item => item.Id == session.Active));
    }

    private Session NewSession()
    {
        var spaces = new List<TrialSpace>
        {
            new("work", "Work", "shared", false, [NewTab(), NewTab("second.html", "Second page")], null),
            new("shared", "Shared", "shared", false, [NewTab()], null),
            new("separate", "Separate", "independent", false, [NewTab()], null)
        };
        return new Session("work", spaces);
    }

    private TrialTab NewTab(string path = "index.html", string title = "Navigation fixture") =>
        new(Guid.NewGuid(), new Uri(new Uri(fixture), path).AbsoluteUri, title);

    private async Task SwitchTo(TrialSpace next)
    {
        space = next;
        if (!space.Private)
            session.Active = space.Id;
        Log($"space {space.Name} profile={space.Profile} private={space.Private} tabs={string.Join(",", space.Tabs.Select(tab => tab.Id))}");
        RebuildSpaceMenu();
        await ShowRow();
    }

    private void RebuildSpaceMenu()
    {
        SpaceButton.Content = space.Name;
        SpaceMenu.Items.Clear();
        foreach (var target in session.Spaces)
        {
            var item = new MenuFlyoutItem { Text = target.Name, IsEnabled = target != space };
            item.Click += async (_, _) => await SwitchTo(target);
            SpaceMenu.Items.Add(item);
        }
        SpaceMenu.Items.Add(new MenuFlyoutSeparator());
        var addPrivate = new MenuFlyoutItem { Text = "New private session" };
        addPrivate.Click += async (_, _) =>
        {
            var id = $"private-{Guid.NewGuid():N}";
            var next = new TrialSpace(id, $"Private {++privateCount}", id, true, [NewTab()], null);
            session.Spaces.Add(next);
            await SwitchTo(next);
        };
        SpaceMenu.Items.Add(addPrivate);
        var originating = session.Spaces.FirstOrDefault(item => item.Id == "work");
        if (originating is not null)
        {
            var remove = new MenuFlyoutItem { Text = "Remove Work" };
            remove.Click += async (_, _) =>
            {
                foreach (var tab in originating.Tabs)
                    ClosePage(tab);
                session.Spaces.Remove(originating);
                Log("removed Work; Shared still owns the shared website profile");
                await SwitchTo(session.Spaces.Single(item => item.Id == "shared"));
            };
            SpaceMenu.Items.Add(remove);
        }
    }

    private async Task ShowRow()
    {
        changingTabs = true;
        Tabs.TabItems.Clear();
        foreach (var tab in space.Tabs)
            Tabs.TabItems.Add(new TabViewItem { Header = tab.Title, Tag = tab });
        Tabs.SelectedItem = Tabs.TabItems.OfType<TabViewItem>()
            .FirstOrDefault(item => ((TrialTab)item.Tag).Id == space.Selected)
            ?? Tabs.TabItems.FirstOrDefault();
        changingTabs = false;
        await ShowSelection();
    }

    private async void SelectTab(object sender, SelectionChangedEventArgs args)
    {
        if (!changingTabs && engine is not null)
            await ShowSelection();
    }

    private async Task ShowSelection()
    {
        var tab = (Tabs.SelectedItem as TabViewItem)?.Tag as TrialTab;
        space.Selected = tab?.Id;
        foreach (var (id, view) in pages)
            view.Visibility = id == tab?.Id ? Visibility.Visible : Visibility.Collapsed;
        AddressBox.Text = tab?.Url ?? "";
        UpdateButtons(null);
        Save();
        if (tab is null)
            return;
        if (pages.TryGetValue(tab.Id, out var current))
        {
            UpdateButtons(current.CoreWebView2);
            return;
        }

        var owner = space;
        var page = new WebView2();
        pages.Add(tab.Id, page);
        PageSurface.Children.Add(page);
        var options = engine!.CreateCoreWebView2ControllerOptions();
        options.ProfileName = owner.Profile;
        options.IsInPrivateModeEnabled = owner.Private;
        await page.EnsureCoreWebView2Async(engine, options);
        if (shuttingDown || !pages.ContainsKey(tab.Id))
            return;
        var core = page.CoreWebView2;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Profile.PreferredColorScheme = Root.ActualTheme == ElementTheme.Dark
            ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
        core.NavigationStarting += (_, args) => Log($"start tab={tab.Id} nav={args.NavigationId} {args.Uri}");
        core.NavigationCompleted += (_, args) =>
        {
            if (shuttingDown || !pages.ContainsKey(tab.Id))
                return;
            Log($"complete tab={tab.Id} nav={args.NavigationId} success={args.IsSuccess} {core.Source}");
            RefreshTab(tab, core);
        };
        core.DocumentTitleChanged += (_, _) => RefreshTab(tab, core);
        core.HistoryChanged += (_, _) =>
        {
            if (space.Selected == tab.Id)
                UpdateButtons(core);
        };
        core.NewWindowRequested += async (_, args) =>
        {
            args.Handled = true;
            if (space == owner && space.Selected == tab.Id)
                await OpenTab(new TrialTab(Guid.NewGuid(), args.Uri, "New tab"));
        };
        Log($"page tab={tab.Id} profile={core.Profile.ProfileName} private={core.Profile.IsInPrivateModeEnabled}");
        core.Navigate(tab.Url);
    }

    private void RefreshTab(TrialTab tab, CoreWebView2 core)
    {
        if (shuttingDown || !pages.ContainsKey(tab.Id))
            return;
        tab.Url = core.Source;
        if (!string.IsNullOrEmpty(core.DocumentTitle))
            tab.Title = core.DocumentTitle;
        var item = Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(candidate => candidate.Tag == tab);
        if (item is not null)
            item.Header = tab.Title;
        if (space.Selected == tab.Id)
        {
            AddressBox.Text = tab.Url;
            UpdateButtons(core);
        }
        Save();
    }

    private async Task OpenTab(TrialTab tab)
    {
        space.Tabs.Add(tab);
        space.Selected = tab.Id;
        await ShowRow();
    }

    private async void AddTab(TabView sender, object args) => await OpenTab(NewTab());

    private async void CloseTab(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        var tab = (TrialTab)args.Tab.Tag;
        var index = space.Tabs.IndexOf(tab);
        ClosePage(tab);
        space.Tabs.Remove(tab);
        if (space.Selected == tab.Id)
            space.Selected = space.Tabs.Count == 0 ? null : space.Tabs[Math.Min(index, space.Tabs.Count - 1)].Id;
        if (space.Private && space.Tabs.Count == 0)
        {
            session.Spaces.Remove(space);
            await SwitchTo(session.Spaces.Single(item => item.Id == session.Active));
            return;
        }
        await ShowRow();
    }

    private void ClosePage(TrialTab tab)
    {
        if (pages.Remove(tab.Id, out var page))
        {
            var initialized = page.CoreWebView2 is not null;
            PageSurface.Children.Remove(page);
            if (initialized)
                page.Close();
        }
        Log($"closed tab={tab.Id}");
    }

    private CoreWebView2? CurrentPage => space?.Selected is Guid id && pages.TryGetValue(id, out var page) ? page.CoreWebView2 : null;

    private void UpdateButtons(CoreWebView2? core)
    {
        Back.IsEnabled = core?.CanGoBack == true;
        Forward.IsEnabled = core?.CanGoForward == true;
    }

    private void GoBack(object sender, RoutedEventArgs args) => CurrentPage?.GoBack();

    private void GoForward(object sender, RoutedEventArgs args) => CurrentPage?.GoForward();

    private void Suggest(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;
        var url = AddressBridge.Resolve(sender.Text);
        var offers = new List<AddressOffer>();
        if (url is not null)
        {
            offers.Add(new AddressOffer("Open address", url, null));
            var open = space?.Tabs.FirstOrDefault(tab => tab.Url == url && tab.Id != space.Selected);
            if (open is not null)
                offers.Add(new AddressOffer($"Switch to {open.Title}", open.Url, open.Id));
        }
        sender.ItemsSource = offers;
        sender.IsSuggestionListOpen = offers.Count > 0;
    }

    private void Go(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is AddressOffer { Tab: Guid tab })
        {
            Tabs.SelectedItem = Tabs.TabItems.OfType<TabViewItem>().Single(item => ((TrialTab)item.Tag).Id == tab);
            return;
        }
        var url = (args.ChosenSuggestion as AddressOffer)?.Url ?? AddressBridge.Resolve(args.QueryText);
        if (url is null)
        {
            Log($"address refused {args.QueryText}");
            return;
        }
        Log($"Swift resolved {args.QueryText} -> {url}");
        LogLoadedModules();
        CurrentPage?.Navigate(url);
        FocusPage();
    }

    private void FocusAddress(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = AddressBox.Focus(FocusState.Keyboard);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && AddressBox.IsSuggestionListOpen)
        {
            AddressBox.IsSuggestionListOpen = false;
            FocusPage();
            args.Handled = true;
        }
    }

    private void FocusPage()
    {
        if (space?.Selected is Guid id && pages.TryGetValue(id, out var page))
            page.Focus(FocusState.Programmatic);
    }

    private void Save()
    {
        if (shuttingDown)
            return;
        var snapshot = new Session(session.Active, session.Spaces.Where(item => !item.Private).ToList());
        var path = Path.Combine(data, "session.json");
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(snapshot));
        File.Move(path + ".new", path, overwrite: true);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        shuttingDown = true;
        foreach (var tab in session?.Spaces.SelectMany(item => item.Tabs) ?? Enumerable.Empty<TrialTab>())
            ClosePage(tab);
        Log("window closed");
    }

    private void Log(string message) =>
        File.AppendAllText(Path.Combine(data, "trial.log"), $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");

    private void LogLoadedModules()
    {
        using var process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
        {
            if (module.ModuleName.StartsWith("Swift", StringComparison.OrdinalIgnoreCase) ||
                module.ModuleName.StartsWith("Foundation", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(module.ModuleName, "YabAddress.dll", StringComparison.OrdinalIgnoreCase))
                Log($"loaded {module.FileName}");
        }
    }

    private sealed record AddressOffer(string Name, string Url, Guid? Tab)
    {
        public override string ToString() => $"{Name} {Url}";
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}

public sealed class Session(string active, List<TrialSpace> spaces)
{
    public string Active { get; set; } = active;
    public List<TrialSpace> Spaces { get; } = spaces;
}

public sealed class TrialSpace(string id, string name, string profile, bool @private, List<TrialTab> tabs, Guid? selected)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Profile { get; } = profile;
    public bool Private { get; } = @private;
    public List<TrialTab> Tabs { get; } = tabs;
    public Guid? Selected { get; set; } = selected;
}

public sealed class TrialTab(Guid id, string url, string title)
{
    public Guid Id { get; } = id;
    public string Url { get; set; } = url;
    public string Title { get; set; } = title;
}
