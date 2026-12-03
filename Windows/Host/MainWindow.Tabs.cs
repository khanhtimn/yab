using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace YabWindows;

public sealed partial class MainWindow
{
    private bool updatingSpacePicker;
    private Guid? displayedRowID;
    private RowItem[] displayedItems = [];

    private BrowserRow? ActiveRow =>
        presented?.Rows.FirstOrDefault(row => row.ID == presented.ActiveSpaceID);

    private async Task RunWindowCommand(Func<BrowserUpdate> command)
    {
        if (closed || presenting)
            return;
        try
        {
            await ShowAsync(command());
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

    private void SetControlsEnabled(bool enabled)
    {
        AddressBox.IsEnabled = enabled;
        AddressButton.IsEnabled = enabled;
        SpacePicker.IsEnabled = enabled;
        NewSpaceButton.IsEnabled = enabled;
        SpaceOptions.IsEnabled = enabled;
        DeleteSpaceMenuItem.IsEnabled = enabled && presented?.Rows.Length > 1;
        NewTabButton.IsEnabled = enabled;
        UpdateUndoMove();
        RefreshNavigationButtons();
        foreach (var button in TabRow.Children.OfType<ToggleButton>())
            button.IsEnabled = enabled;
    }

    private void RenderSpaceAndTabs(BrowserSnapshot snapshot)
    {
        updatingSpacePicker = true;
        var choices = SpacePicker.Items.OfType<ComboBoxItem>();
        if (!choices.Select(item => (item.Tag, item.Content))
                    .SequenceEqual(snapshot.Rows.Select(row => ((object)row.ID, (object)row.Name))))
        {
            SpacePicker.Items.Clear();
            foreach (var choice in snapshot.Rows)
                SpacePicker.Items.Add(new ComboBoxItem { Content = choice.Name, Tag = choice.ID });
        }
        SpacePicker.SelectedItem = SpacePicker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, snapshot.ActiveSpaceID));
        updatingSpacePicker = false;

        var row = snapshot.Rows.Single(item => item.ID == snapshot.ActiveSpaceID);
        var items = RowItems(row).ToArray();
        if (displayedRowID != row.ID || !displayedItems.SequenceEqual(items))
        {
            displayedRowID = row.ID;
            displayedItems = items;
            TabRow.Children.Clear();
            int? lastSection = null;
            foreach (var item in items)
            {
                if (lastSection is int section && section != item.Section)
                    TabRow.Children.Add(new Border
                    {
                        Height = 1, Margin = new Thickness(6, 4, 6, 4),
                        Background = AddressBox.BorderBrush,
                    });
                lastSection = item.Section;
                var button = item.IsFolder ? MakeFolderButton(item.ID) : MakeTabButton(item.ID);
                button.Margin = new Thickness(item.Depth * 12, 0, 0, 0);
                TabRow.Children.Add(button);
            }
        }
        var selectedTab = row.Tabs.FirstOrDefault(tab => tab.Surface.TabID == row.SelectedTabID);
        RenderPrivateIndicator(selectedTab);
        foreach (var (item, button) in items.Zip(TabRow.Children.OfType<ToggleButton>()))
        {
            string label;
            if (item.IsFolder)
            {
                var folder = row.Folders.Single(folder => folder.ID == item.ID);
                label = (folder.Open ? "▾ " : "▸ ") + folder.Name;
                AutomationProperties.SetName(button, folder.Name);
                button.IsChecked = !folder.Open && FolderContains(row, folder.ID, selectedTab?.FolderID);
            }
            else
            {
                var tab = row.Tabs.Single(tab => tab.Surface.TabID == item.ID);
                var title = TabLabel(tab);
                label = IsPinned(tab) ? $"📌 {title}" :
                    tab.Privacy == BrowserTabPrivacy.Private && tab.Url is not null ? $"Private · {title}" : title;
                AutomationProperties.SetName(button, tab.Privacy == BrowserTabPrivacy.Private ? label : title);
                if (tab.Privacy == BrowserTabPrivacy.Private)
                    button.BorderBrush = PrivateBadge.Background;
                else
                    button.ClearValue(Control.BorderBrushProperty);
                button.IsChecked = item.ID == row.SelectedTabID;
            }
            if (button.Content is TextBlock current)
                current.Text = label;
            else
                button.Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
            button.IsEnabled = SpacePicker.IsEnabled;
        }
        UpdateUndoMove();
    }

    private void UpdateUndoMove()
    {
        var canUndo = presented?.CanUndoMove == true;
        UndoMoveButton.Visibility = canUndo && SidebarTabs.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        UndoMoveButton.IsEnabled = SpacePicker.IsEnabled && canUndo;
    }

    private static string TabLabel(BrowserTab tab) =>
        tab.Name ?? (!string.IsNullOrWhiteSpace(tab.Title) ? tab.Title :
            tab.Url ?? (tab.Privacy == BrowserTabPrivacy.Private ? "New Private Tab" : "New Tab"));

    private ToggleButton MakeTabButton(Guid tabID)
    {
        var button = new ToggleButton { Tag = tabID, Style = (Style)Root.Resources["SidebarTabButton"] };
        AutomationProperties.SetAutomationId(button, $"Tab-{tabID:D}");
        button.Click += async (_, _) => await RunWindowCommand(() => browser.SelectTab(tabID));
        button.ContextFlyout = MakeTabMenu(tabID, placement: true);
        return button;
    }

    private MenuFlyout MakeTabMenu(Guid tabID, bool moves = true, bool splits = true, bool placement = false)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (ActiveRow is not { } row || presented is not { } snapshot)
                return;
            var tab = row.Tabs.FirstOrDefault(tab => tab.Surface.TabID == tabID);
            if (placement && tab is not null)
            {
                if (tab.Privacy == BrowserTabPrivacy.Private)
                    menu.Items.Add(SessionMenuItem("New Related Private Tab", () => NewPrivateTabAsync(tab.Surface)));
                else if (AddPlacementItems(menu, row, tab) && (moves || splits))
                    menu.Items.Add(new MenuFlyoutSeparator());
            }
            var move = new MenuFlyoutSubItem { Text = "Move to Space" };
            AutomationProperties.SetAutomationId(move, "MoveToSpaceMenu");
            foreach (var target in snapshot.Rows.Where(space => space.ID != row.ID))
            {
                var item = new MenuFlyoutItem { Text = target.Name };
                AutomationProperties.SetAutomationId(item, $"MoveTo-{target.ID:D}");
                var profile = row.ProfileID == target.ProfileID ? "Uses the same sign-ins" : "Uses separate sign-ins";
                AutomationProperties.SetHelpText(item, profile);
                ToolTipService.SetToolTip(item, profile);
                item.Click += async (_, _) => await RunWindowCommand(() => browser.MoveTab(tabID, target.ID));
                move.Items.Add(item);
            }
            var split = row.Splits.FirstOrDefault(split => split.Contains(tabID));
            if (moves && move.Items.Count > 0 && !row.Tabs.Any(item => item.Placement == BrowserTabPlacement.SharedPin &&
                (item.Surface.TabID == tabID || split?.Contains(item.Surface.TabID) == true)))
                menu.Items.Add(move);

            if (!splits)
                return;
            if (row.Splits.Any(split => split.Contains(tabID)))
            {
                var close = new MenuFlyoutItem { Text = "Close Split" };
                close.Click += async (_, _) => await RunWindowCommand(() => browser.UnsplitTab(tabID));
                menu.Items.Add(close);
            }
            else
            {
                var splitWith = new MenuFlyoutSubItem { Text = "Split with" };
                foreach (var candidate in row.Tabs.Where(tab => tab.Surface.TabID != tabID &&
                                                             !row.Splits.Any(split => split.Contains(tab.Surface.TabID))))
                {
                    var item = new MenuFlyoutItem { Text = TabLabel(candidate) };
                    item.Click += async (_, _) => await RunWindowCommand(() => browser.SplitTabs(tabID, candidate.Surface.TabID));
                    splitWith.Items.Add(item);
                }
                if (splitWith.Items.Count > 0)
                    menu.Items.Add(splitWith);
            }
            if (placement && tab is not null)
            {
                if (menu.Items.Count > 0)
                    menu.Items.Add(new MenuFlyoutSeparator());
                var selection = CurrentSelection;
                var document = selection.Surface == tab.Surface ? selection.Document : null;
                var inspect = SessionMenuItem("Developer Tools",
                    () => document is null ? Task.CompletedTask : InspectFromControlAsync(document));
                inspect.KeyboardAcceleratorTextOverride = "Ctrl+Shift+I";
                inspect.IsEnabled = document is not null && CanInspect(selection);
                AutomationProperties.SetAutomationId(inspect, "DeveloperToolsMenuItem");
                menu.Items.Add(inspect);
                var closeTab = SessionMenuItem("Close Tab", () => CloseTabAsync(tabID));
                closeTab.KeyboardAcceleratorTextOverride = "Ctrl+W";
                menu.Items.Add(closeTab);
            }
        };
        return menu;
    }

    private void ShowTabMenu(Guid id, bool moves)
    {
        MakeTabMenu(id, moves: moves, splits: !moves).ShowAt(TabAnchor(id));
    }

    private async void OnSpaceSelected(object sender, SelectionChangedEventArgs args)
    {
        if (!updatingSpacePicker && SpacePicker.SelectedItem is ComboBoxItem { Tag: Guid id })
            await RunWindowCommand(() => browser.SelectSpace(id));
    }

    private async void OnNewTabClicked(object sender, RoutedEventArgs args) => await NewTabAsync();

    private async Task NewTabAsync()
    {
        await RunWindowCommand(browser.NewTab);
        if (!closed)
            OpenAddress();
    }

    private async void OnUndoMoveClicked(object sender, RoutedEventArgs args) =>
        await RunWindowCommand(browser.UndoMove);

    private async void OnNewSpaceClicked(object sender, RoutedEventArgs args) => await NewSpaceAsync();

    private async Task NewSpaceAsync()
    {
        if (closed || presenting || ActiveRow is not { } row)
            return;
        var name = new TextBox { Header = "Space name" };
        AutomationProperties.SetAutomationId(name, "SpaceName");
        var profiles = new RadioButtons
        {
            Header = "Website profile",
            ItemsSource = new[] { $"Use {row.Name} sign-ins", "Separate sign-ins" },
            SelectedIndex = 0,
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(name);
        content.Children.Add(profiles);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "New Space",
            Content = content,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled =
            !string.IsNullOrWhiteSpace(name.Text) &&
            presented?.Rows.All(space => !space.Name.Equals(name.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) == true;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await RunWindowCommand(() => browser.CreateSpace(name.Text, profiles.SelectedIndex == 1));
    }

    private async void OnDeleteSpaceClicked(object sender, RoutedEventArgs args) => await DeleteSpaceAsync();

    private async Task DeleteSpaceAsync()
    {
        if (closed || presenting || presented?.Rows.Length < 2 || ActiveRow is not { } row)
            return;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = $"Delete {row.Name}?",
            PrimaryButtonText = "Delete Space",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await RunWindowCommand(() => browser.RemoveSpace(row.ID));
    }
}
