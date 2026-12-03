using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace YabWindows;

public sealed partial class MainWindow
{
    private readonly Dictionary<PageSurface, StackPanel> recoveryPanes = [];

    private bool CanInspect(BrowserSelection selection) =>
        !closed && !presenting && AddressBox.IsEnabled && selection.Document is { } document &&
        selection.Surface == surface && page?.CanOpenDevTools(document.NavigationID) == true;

    private void RenderRendererState()
    {
        if (closed || presented is not { } snapshot || ActiveRow is not { } row)
            return;
        RefreshNavigationButtons();

        var failed = row.Tabs.Where(tab => tab.RendererFailed && snapshot.VisibleSurfaces.Contains(tab.Surface))
            .Select(tab => tab.Surface).ToHashSet();
        foreach (var key in recoveryPanes.Keys.Where(key => !failed.Contains(key)).ToArray())
        {
            PagePanel.Children.Remove(recoveryPanes[key]);
            recoveryPanes.Remove(key);
        }
        foreach (var key in failed)
        {
            if (pages.TryGetValue(key, out var failedPage))
                failedPage.SetVisible(false);
            if (!recoveryPanes.TryGetValue(key, out var pane))
            {
                pane = MakeRecoveryPane(key);
                recoveryPanes.Add(key, pane);
                PagePanel.Children.Add(pane);
            }
            Grid.SetColumn(pane, Array.IndexOf(snapshot.VisibleSurfaces, key));
            Grid.SetColumnSpan(pane, snapshot.VisibleSurfaces.Length == 1 ? 2 : 1);
        }
        if (OfferPopup.IsOpen && !presenting)
            RefreshOffers();
    }

    private StackPanel MakeRecoveryPane(PageSurface expected)
    {
        var pane = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
        };
        Canvas.SetZIndex(pane, 1);
        pane.Children.Add(new TextBlock
        {
            Text = "This page stopped working",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        });
        var reload = new Button
        {
            Content = "Reload Page",
            HorizontalAlignment = HorizontalAlignment.Center,
            Style = (Style)Root.Resources["RecoverPageButtonStyle"],
        };
        AutomationProperties.SetAutomationId(reload, $"RecoverPage-{expected.TabID:D}");
        reload.Click += async (_, _) => await RecoverFromControlAsync(expected);
        pane.Children.Add(reload);
        return pane;
    }

    private async Task RecoverFromControlAsync(PageSurface expected)
    {
        if (closed || presenting || !recoveryPanes.ContainsKey(expected))
            return;
        SelectFocusedPane(expected);
        await RunRendererControlAsync(() => RecoverRendererAsync(expected));
    }

    private Task InspectFromControlAsync(PageDocument expected) =>
        RunRendererControlAsync(() => OpenDevToolsAsync(expected));

    private async Task RunRendererControlAsync(Func<Task<bool>> run)
    {
        if (closed || presenting)
            return;
        try
        {
            await run();
        }
        catch (Exception) when (closed) { }
        catch (Exception error)
        {
            await new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = "Could not open the page",
                Content = error.Message,
                CloseButtonText = "Close",
            }.ShowAsync();
        }
    }
}
