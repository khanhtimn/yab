using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;

namespace YabWindows;

public sealed partial class MainWindow
{
    internal bool IsPrivateOnly { get; }

    private void RenderPrivateIndicator(BrowserTab? selected)
    {
        var isPrivate = IsPrivateOnly || selected?.Privacy == BrowserTabPrivacy.Private;
        PrivateBadge.Visibility = isPrivate ? Visibility.Visible : Visibility.Collapsed;
        AddressBox.PlaceholderText = isPrivate ? "Enter a web address" : "";
        AutomationProperties.SetName(AddressBox, isPrivate ? "Private address" : "Address");
    }

    private async Task NewPrivateTabAsync(PageSurface? source = null)
    {
        await RunWindowCommand(() => source is null ? browser.NewPrivateTab() : browser.OpenRelatedPrivateTab(source));
        if (!closed)
            AddressBox.Focus(FocusState.Programmatic);
    }

    private async Task CloseTabAsync(Guid id)
    {
        await RunWindowCommand(() => browser.CloseTab(id));
        if (!closed && IsPrivateOnly && ActiveRow?.Tabs.Length == 0)
            Close();
    }

    private async void OnNewPrivateTabClicked(object sender, RoutedEventArgs args) => await NewPrivateTabAsync();
    private void OnNewPrivateWindowClicked(object sender, RoutedEventArgs args) => openPrivateWindow?.Invoke();
}
