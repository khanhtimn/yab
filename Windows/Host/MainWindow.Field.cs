using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace YabWindows;

public sealed class FieldRow
{
    internal FieldRow(BrowserOfferContext context, BrowserOffer offer, string title, string? annotation)
    {
        Context = context;
        Offer = offer;
        Title = title;
        Annotation = annotation;
    }

    internal BrowserOfferContext Context { get; }
    internal BrowserOffer Offer { get; }
    public string Title { get; }
    public string? Annotation { get; }
    public string Glyph => Offer.Kind switch
    {
        "command" when Offer.Command?.ID == "fullScreen" => "\uE740",
        "command" => "\uE756",
        "history" => "\uE81C",
        "search" => "\uE721",
        _ => "\uE774",
    };
}

public sealed partial class MainWindow
{
    private string committedAddress = "";
    private bool editingAddress;
    private bool composingAddress;
    private bool wasMaximized;
    private FieldRow[] fieldRows = [];

    private void InitializeAddressField()
    {
        AddressBox.TextCompositionStarted += (_, _) =>
        {
            composingAddress = true;
            ClearOfferRows();
        };
        AddressBox.TextCompositionEnded += (_, _) =>
        {
            composingAddress = false;
            DispatcherQueue.TryEnqueue(() =>
            {
                DismissUnfocusedAddress();
                RefreshOffers();
            });
        };
        AddressBox.LosingFocus += (_, args) =>
        {
            if (OfferPopup.IsOpen && !IsOfferTarget(args.NewFocusedElement as DependencyObject))
                DispatcherQueue.TryEnqueue(DismissUnfocusedAddress);
        };
        OfferPopup.Opened += (_, _) => FocusAddressEditor();
        Root.SizeChanged += (_, _) => { if (OfferPopup.IsOpen) PositionAddress(); };
        PagePanel.SizeChanged += (_, _) => { if (OfferPopup.IsOpen) PositionAddress(); };
        var addressShortcut = new KeyboardAccelerator { Key = VirtualKey.L, Modifiers = VirtualKeyModifiers.Control };
        addressShortcut.Invoked += (_, args) => args.Handled = OpenAddress();
        Root.KeyboardAccelerators.Add(addressShortcut);
        AddFieldShortcut(VirtualKey.R, VirtualKeyModifiers.Control, "refresh");
        AddFieldShortcut(VirtualKey.F11, VirtualKeyModifiers.None, "full screen");
        AddFieldShortcut(VirtualKey.T, VirtualKeyModifiers.Control, "new tab");
        AddFieldShortcut(VirtualKey.N, VirtualKeyModifiers.Control, "new window");
        AddFieldShortcut(VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "new private window");
        AddFieldShortcut(VirtualKey.W, VirtualKeyModifiers.Control, "close tab");
        AddFieldShortcut(VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "developer tools");
    }

    private void AddFieldShortcut(VirtualKey key, VirtualKeyModifiers modifiers, string command)
    {
        Root.KeyboardAccelerators.Add(CreateFieldShortcut(key, modifiers, command));
        CommandPanel.KeyboardAccelerators.Add(CreateFieldShortcut(key, modifiers, command));
    }

    private KeyboardAccelerator CreateFieldShortcut(VirtualKey key, VirtualKeyModifiers modifiers, string command)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            if (!closed && !presenting && !composingAddress && RunExactCommand(command))
                args.Handled = true;
        };
        return accelerator;
    }

    private void SetCommittedAddress(string? url)
    {
        CloseOffers();
        editingAddress = false;
        committedAddress = url ?? "";
        AddressBox.Text = committedAddress;
        var label = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.Authority : url;
        AddressLabel.Text = label ?? "Search or enter address";
        AutomationProperties.SetHelpText(AddressButton, committedAddress);
        ToolTipService.SetToolTip(AddressButton, url);
    }

    private void OnAddressTextChanged(object sender, TextChangedEventArgs args)
    {
        if (closed || !OfferPopup.IsOpen || !AddressBox.IsEnabled)
            return;
        if (AddressBox.Text == committedAddress)
        {
            editingAddress = false;
            ClearOfferRows();
            return;
        }
        editingAddress = true;
        RefreshOffers();
    }

    private void DismissUnfocusedAddress()
    {
        if (!closed && OfferPopup.IsOpen && !composingAddress && Root.XamlRoot is { } root &&
            !IsOfferTarget(FocusManager.GetFocusedElement(root) as DependencyObject))
            SetCommittedAddress(committedAddress);
    }

    private bool IsOfferTarget(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element == CommandPanel)
                return true;
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnOpenAddressClicked(object sender, RoutedEventArgs args) => OpenAddress();

    private bool QueueWebViewAddress()
    {
        if (closed || presenting || !AddressBox.IsEnabled || Root.XamlRoot is not { } root ||
            FocusManager.GetFocusedElement(root) is not WebView2 view)
            return false;
        foreach (var (key, live) in pages)
        {
            if (live.View == view && presented?.VisibleSurfaces.Contains(key) == true)
                return DispatcherQueue.TryEnqueue(() => FocusAddressFromPage(key));
        }
        return false;
    }

    private bool OpenAddress()
    {
        if (closed || presenting || !AddressBox.IsEnabled)
            return false;
        if (OfferPopup.IsOpen)
            FocusAddressEditor();
        else
        {
            PositionAddress();
            OfferPopup.IsOpen = true;
        }
        return true;
    }

    private void FocusAddressEditor()
    {
        if (OfferPopup.IsOpen && AddressBox.Focus(FocusState.Programmatic))
            AddressBox.SelectAll();
    }

    private void PositionAddress()
    {
        var pageLeft = Sidebar.ActualWidth;
        var pageWidth = Root.ActualWidth - pageLeft;
        CommandPanel.Width = Math.Clamp(Root.ActualWidth - 40, 180, 490);
        var outerWidth = CommandPanel.Width + 16;
        OfferPopup.HorizontalOffset = Math.Clamp(pageLeft + (pageWidth - outerWidth) / 2,
            8, Math.Max(8, Root.ActualWidth - outerWidth - 8));
        OfferPopup.VerticalOffset = Math.Clamp(Root.ActualHeight * 0.15, 14, 112);
        OfferList.MaxHeight = Math.Max(0, Math.Min(280, Root.ActualHeight - OfferPopup.VerticalOffset - 62));
    }

    private void RefreshOffers()
    {
        if (closed || !OfferPopup.IsOpen || !editingAddress || composingAddress || !AddressBox.IsEnabled)
            return;
        var selected = OfferList.SelectedItem as FieldRow;
        fieldRows = ReadFieldRows(AddressBox.Text);
        if (fieldRows.Length == 0)
        {
            ClearOfferRows();
            return;
        }
        OfferList.ItemsSource = fieldRows;
        OfferList.SelectedIndex = selected is not null && selected.Context.Text == AddressBox.Text
            ? Array.FindIndex(fieldRows, row => row.Offer == selected.Offer) : -1;
        OfferList.Visibility = Visibility.Visible;
    }

    private void CloseOffers()
    {
        OfferPopup.IsOpen = false;
        composingAddress = false;
        ClearOfferRows();
    }

    private void ClearOfferRows()
    {
        OfferList.Visibility = Visibility.Collapsed;
        OfferList.ItemsSource = null;
        fieldRows = [];
    }

    private BrowserCapabilities FieldCapabilities(BrowserSelection selection) =>
        new(AddressBox.IsEnabled && (selection.RendererFailed || page is not null && selection.Url is not null),
            AddressBox.IsEnabled,
            AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen,
            openWindow is not null,
            openPrivateWindow is not null,
            CanInspect(selection));

    private BrowserFieldOffers? QueryField(string text)
    {
        var selection = browser.ReadUpdate().Selection;
        return browser.Offers(text, selection.Surface, FieldCapabilities(selection)).Field;
    }

    private FieldRow[] ReadFieldRows(string text)
    {
        if (QueryField(text) is not { } field)
            return [];
        return field.Offers.Select(offer => new FieldRow(field.Context, offer,
            offer.Kind == "search" ? $"Search for “{field.Context.Text.Trim()}”" : offer.Label,
            offer.Kind switch
            {
                "command" => offer.Command?.Shortcut is { Length: > 0 } shortcut ? shortcut : null,
                "history" => "History",
                "search" => offer.Label == "www.google.com" ? "Google" : offer.Label,
                _ => null,
            })).ToArray();
    }

    private void ActivateFieldRow(FieldRow? row)
    {
        if (row is not null)
        {
            if (row.Context.Text == AddressBox.Text)
                ActivateOffer(row.Context, row.Offer);
            else
                RefreshOffers();
            return;
        }

        var text = AddressBox.Text;
#if YAB_CEF_STORE_TRIAL
        if (CefStoreTrial.TryNavigateExtensions(page, text))
        {
            CloseOffers();
            return;
        }
#endif
        if (!RunExactCommand(text))
            ApplyFieldUpdate(browser.Submit(text));
    }

    private bool RunExactCommand(string text)
    {
        if (QueryField(text) is not { } field ||
            field.Offers.FirstOrDefault(offer => offer.Command?.ExactMatch == true) is not { } command)
            return false;
        ActivateOffer(field.Context, command);
        return true;
    }

    private void ActivateOffer(BrowserOfferContext context, BrowserOffer offer)
    {
        var selection = browser.ReadUpdate().Selection;
        var update = browser.ActivateOffer(context.Text, selection.Surface, FieldCapabilities(selection), context, offer);
        if (update.Accepted)
            ApplyFieldUpdate(update);
        else
            RefreshOffers();
    }

    private async void ApplyFieldUpdate(BrowserUpdate update)
    {
        if (update.CommandEffect is { } command && command.Surface == surface)
            SetCommittedAddress(update.Selection.Url);
        switch (update.CommandEffect)
        {
            case { ID: "reload" } effect when effect.Surface == surface:
                if (update.Selection.RendererFailed)
                    await RecoverFromControlAsync(effect.Surface);
                else
                    page?.Reload();
                break;
            case { ID: "developerTools", Document: PageDocument document } when document.Surface == surface:
                await InspectFromControlAsync(document);
                break;
            case { ID: "fullScreen", IsFullScreen: bool enter } effect when effect.Surface == surface:
                SetFullScreen(enter);
                break;
            case { ID: "newTab" } effect when effect.Surface == surface:
                await NewTabAsync();
                break;
            case { ID: "newSpace" } effect when effect.Surface == surface:
                await NewSpaceAsync();
                break;
            case { ID: "deleteSpace" } effect when effect.Surface == surface:
                await DeleteSpaceAsync();
                break;
            case { ID: "moveToSpace" } effect when effect.Surface == surface:
                ShowTabMenu(effect.Surface.TabID, moves: true);
                break;
            case { ID: "splitWith" } effect when effect.Surface == surface:
                ShowTabMenu(effect.Surface.TabID, moves: false);
                break;
            case { ID: "closeSplit" } effect when effect.Surface == surface:
                await RunWindowCommand(() => browser.UnsplitTab(effect.Surface.TabID));
                break;
            case { ID: "undoMove" } effect when effect.Surface == surface:
                await RunWindowCommand(browser.UndoMove);
                break;
            case { ID: "newWindow" } effect when effect.Surface == surface:
                openWindow?.Invoke();
                break;
            case { ID: "newPrivateWindow" } effect when effect.Surface == surface:
                openPrivateWindow?.Invoke();
                break;
            case { ID: "newPrivateTab" } effect when effect.Surface == surface:
                await NewPrivateTabAsync();
                break;
            case { ID: "newRelatedPrivateTab" } effect when effect.Surface == surface:
                await NewPrivateTabAsync(effect.Surface);
                break;
            case { ID: "closeTab" } effect when effect.Surface == surface:
                await CloseTabAsync(effect.Surface.TabID);
                break;
            case { ID: "pinTab" or "unpinTab" or "keepTab" or "unkeepTab" } effect when effect.Surface == surface:
                await SetTabPlacementAsync(effect.Surface.TabID, effect.ID);
                break;
            case { ID: "newFolder" } effect when effect.Surface == surface:
                await EditFolderAsync();
                break;
            case { ID: "newFolderWithTab" } effect when effect.Surface == surface:
                await EditFolderAsync(tabID: effect.Surface.TabID);
                break;
            case { ID: "moveToFolder" or "removeFromFolder" } effect when effect.Surface == surface:
                ShowMoveToFolder(effect.Surface.TabID, remove: effect.ID == "removeFromFolder");
                break;
            case { ID: "newFolderInside" } effect when effect.Surface == surface:
                ShowFolderChoices(folder => EditFolderAsync(parentID: folder.ID));
                break;
            case { ID: "renameFolder" } effect when effect.Surface == surface:
                ShowFolderChoices(folder => EditFolderAsync(existing: folder));
                break;
            case { ID: "removeFolder" } effect when effect.Surface == surface:
                ShowFolderChoices(folder => RunWindowCommand(() => browser.RemoveFolder(folder.ID)));
                break;
        }
        if (update.Navigations.Length != 0)
            await RunWindowCommand(() => update);
    }

    private void OnAddressKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (closed || composingAddress)
            return;
        switch (args.Key)
        {
            case VirtualKey.Escape:
                args.Handled = true;
                SetCommittedAddress(browser.ReadUpdate().Selection.Url);
                page?.RestoreFocus();
                break;
            case VirtualKey.Enter:
                args.Handled = true;
                ActivateFieldRow(OfferPopup.IsOpen ? OfferList.SelectedItem as FieldRow : null);
                break;
            case VirtualKey.Down:
            case VirtualKey.Up:
                if (!OfferPopup.IsOpen || fieldRows.Length == 0)
                    return;
                var step = args.Key == VirtualKey.Down ? 1 : -1;
                var current = OfferList.SelectedIndex;
                OfferList.SelectedIndex = current < 0 && step < 0
                    ? fieldRows.Length - 1
                    : Math.Clamp(current + step, 0, fieldRows.Length - 1);
                OfferList.ScrollIntoView(OfferList.SelectedItem);
                if (OfferList.SelectedItem is FieldRow selected)
                {
                    var announcement = selected.Annotation is { Length: > 0 } annotation
                        ? $"{selected.Title}, {annotation}" : selected.Title;
                    FrameworkElementAutomationPeer.CreatePeerForElement(AddressBox)?.RaiseNotificationEvent(
                        AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent,
                        announcement, "AddressOffer");
                }
                args.Handled = true;
                break;
        }
    }

    private void OnOfferClick(object sender, ItemClickEventArgs args)
    {
        if (!closed && args.ClickedItem is FieldRow row)
            ActivateFieldRow(row);
    }

    private void SetFullScreen(bool enter)
    {
        if (enter)
        {
            wasMaximized = AppWindow.Presenter is OverlappedPresenter presenter &&
                           presenter.State == OverlappedPresenterState.Maximized;
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            if (wasMaximized && AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.Maximize();
        }
    }

#if YAB_FIXTURE
    internal IReadOnlyList<string> OfferTitles =>
        OfferPopup.IsOpen ? fieldRows.Select(row => row.Title).ToArray() : [];
    internal BrowserOffer? FirstOffer => OfferPopup.IsOpen ? fieldRows.FirstOrDefault()?.Offer : null;
    internal bool InFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
#endif
}
