using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace YabWindows;

public sealed partial class MainWindow : Window
{
    private readonly BrowserBridge browser;
    private readonly IPageEngine engine;
    private ILivePage? page;
    private PageSurface? surface;
    private bool closed;

    internal MainWindow(string dataRoot, SpaceMembership[]? spaces = null)
    {
        InitializeComponent();
        Directory.CreateDirectory(dataRoot);
        browser = new BrowserBridge(Guid.NewGuid(), spaces);
        engine = new WebView2Engine(dataRoot);
        Closed += (_, _) =>
        {
            closed = true;
            page?.Dispose();
            browser.Dispose();
        };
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
                Title = "Could not open WebView2",
                Content = error.Message,
                CloseButtonText = "Close",
            }.ShowAsync();
        }
    }

    private void OnAddressKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter)
            return;
        args.Handled = true;
        SubmitAddress(AddressBox.Text);
    }

    internal void SubmitAddress(string text)
    {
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
        var next = engine.Create(selection, Receive);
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
    internal FrameworkElement? PageView => page?.View;
    internal string AddressText => AddressBox.Text;
    internal Task SelectSpaceAsync(Guid spaceID) => ShowAsync(browser.SelectSpace(spaceID));
    internal Task ReplaceSurfaceAsync() => ShowAsync(browser.ReplaceSurface());
    internal BrowserUpdate DeliverDelayed(PageObservation observation) => Observe(observation);
#endif
}
