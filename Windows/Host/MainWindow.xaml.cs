using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices;
using Windows.System;

namespace YabWindows;

public sealed partial class MainWindow : Window
{
    private readonly BrowserBridge browser;
    private readonly IPageEngine engine;
    private ILivePage? page;
    private PageSurface? surface;
    private bool closed;

    internal MainWindow(PageEngine candidate, string dataRoot, SpaceMembership[]? spaces = null, string? fixtureOrigin = null)
    {
        InitializeComponent();
        Directory.CreateDirectory(dataRoot);
        browser = new BrowserBridge(Guid.NewGuid(), spaces);
        engine = candidate switch
        {
            PageEngine.WebView2 => new WebView2Engine(dataRoot),
#if YAB_FIXTURE
            PageEngine.Cef => new CefEngine(dataRoot, AppWindow, WinRT.Interop.WindowNative.GetWindowHandle(this),
                                            DispatcherQueue, fixtureOrigin),
#endif
            _ => throw new ArgumentOutOfRangeException(nameof(candidate)),
        };
        if (candidate == PageEngine.Cef)
            AppWindow.Closing += OnCefWindowClosing;
        Closed += (_, _) =>
        {
            closed = true;
            page?.Dispose();
            browser.Dispose();
        };
    }

    private async void OnCefWindowClosing(Microsoft.UI.Windowing.AppWindow sender,
                                          Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        if (closed)
            return;
        closed = true;
        AddressBox.IsEnabled = false;
        page?.Dispose();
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

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= OnLoaded;
        try
        {
            await ShowAsync(browser.ReadUpdate());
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

    private void OnAddressKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (closed)
            return;
        if (args.Key == VirtualKey.Escape && page is not null)
        {
            args.Handled = true;
            page.RestoreFocus();
            return;
        }
        if (args.Key != VirtualKey.Enter)
            return;
        args.Handled = true;
        SubmitAddress(AddressBox.Text);
    }

    internal void SubmitAddress(string text)
    {
        if (closed)
            return;
        var update = browser.Submit(text);
        if (update.NavigateTo is { } url)
            page?.Navigate(url);
    }

    private async Task ShowAsync(BrowserUpdate update)
    {
        var selection = update.Selection;
        if (selection.Surface == surface)
            return;

        AddressBox.IsEnabled = false;
        AddressBox.Text = selection.Url ?? "";

        var previous = page;
        var next = engine.Create(selection, Receive, () =>
        {
            if (closed || surface != selection.Surface)
                return;
            SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (AddressBox.Focus(FocusState.Programmatic))
                AddressBox.SelectAll();
        });
        surface = selection.Surface;
        page = next;
        PagePanel.Children.Add(next.View);
        try
        {
            // Keep the browser process alive across the handoff so session cookies survive.
            await next.InitializeAsync();
        }
        finally
        {
            if (previous is not null)
            {
                previous.Dispose();
                if (!closed)
                    PagePanel.Children.Remove(previous.View);
            }
        }
        if (!closed && page == next)
        {
            AddressBox.IsEnabled = true;
            if (update.NavigateTo is { } url)
                next.Navigate(url);
        }
    }

    private void Receive(PageObservation observation)
    {
        if (closed)
            return;
#if YAB_FIXTURE
        if (HoldObservation?.Invoke(observation) == true)
            return;
#endif
        Observe(observation);
    }

    private BrowserUpdate Observe(PageObservation observation)
    {
        var update = browser.Observe(observation);
        if (update.Accepted && observation.Kind == "completed" && observation.Url is not null)
            AddressBox.Text = update.Selection.Url ?? "";
        return update;
    }

#if YAB_FIXTURE
    internal Func<PageObservation, bool>? HoldObservation { get; set; }
    internal BrowserSelection Selection => browser.ReadUpdate().Selection;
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
