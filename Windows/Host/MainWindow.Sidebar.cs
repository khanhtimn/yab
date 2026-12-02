using Microsoft.UI.Xaml;

namespace YabWindows;

public sealed partial class MainWindow
{
    private void OnToggleSidebarClicked(object sender, RoutedEventArgs args)
    {
        var show = AddressButton.Visibility == Visibility.Collapsed;
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.Width = new GridLength(show ? 216 : 50);
        AddressButton.Visibility = visibility;
        NavigationButtons.Visibility = visibility;
        SpaceControls.Visibility = IsPrivateOnly ? Visibility.Collapsed : visibility;
        SidebarTabs.Visibility = visibility;
        PrivateBadgeLabel.Text = show ? "Private" : "🔒";
        UpdateUndoMove();
    }

    private void RefreshNavigationButtons()
    {
        if (closed)
            return;
        BackButton.IsEnabled = AddressButton.IsEnabled && page?.CanGoBack == true;
        ForwardButton.IsEnabled = AddressButton.IsEnabled && page?.CanGoForward == true;
        var selected = ActiveRow?.Tabs.FirstOrDefault(tab => tab.Surface == surface);
        ReloadButton.IsEnabled = AddressButton.IsEnabled &&
            (selected?.RendererFailed == true || selected?.Url is not null && page is not null);
    }

    private void OnBackClicked(object sender, RoutedEventArgs args) => page?.GoBack();
    private void OnForwardClicked(object sender, RoutedEventArgs args) => page?.GoForward();
    private void OnReloadClicked(object sender, RoutedEventArgs args) => RunExactCommand("refresh");
}
