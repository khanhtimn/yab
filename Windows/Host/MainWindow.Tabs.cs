using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace YabWindows;

public sealed partial class MainWindow
{
    private bool updatingSpacePicker;
    private Guid? displayedRowID;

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
        SpacePicker.IsEnabled = enabled;
        NewSpaceButton.IsEnabled = enabled;
        SpaceOptions.IsEnabled = enabled && presented?.Rows.Length > 1;
        NewTabButton.IsEnabled = enabled;
        UndoMoveButton.IsEnabled = enabled && presented?.CanUndoMove == true;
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
        if (displayedRowID != row.ID ||
            !TabRow.Children.OfType<ToggleButton>().Select(button => (Guid)button.Tag)
                   .SequenceEqual(row.Tabs.Select(tab => tab.Surface.TabID)))
        {
            displayedRowID = row.ID;
            TabRow.Children.Clear();
            foreach (var tab in row.Tabs)
                TabRow.Children.Add(MakeTabButton(tab.Surface.TabID));
        }
        for (var index = 0; index < row.Tabs.Length; index++)
        {
            var tab = row.Tabs[index];
            var button = (ToggleButton)TabRow.Children[index];
            var label = TabLabel(tab);
            if (!Equals(button.Content, label))
                button.Content = label;
            button.IsChecked = tab.Surface.TabID == row.SelectedTabID;
            button.IsEnabled = SpacePicker.IsEnabled;
        }
        UndoMoveButton.IsEnabled = SpacePicker.IsEnabled && snapshot.CanUndoMove;
    }

    private static string TabLabel(BrowserTab tab) =>
        !string.IsNullOrWhiteSpace(tab.Title) ? tab.Title : tab.Url ?? "New Tab";

    private ToggleButton MakeTabButton(Guid tabID)
    {
        var button = new ToggleButton { Tag = tabID, MaxWidth = 190 };
        AutomationProperties.SetAutomationId(button, $"Tab-{tabID:D}");
        button.Click += async (_, _) => await RunWindowCommand(() => browser.SelectTab(tabID));
        button.ContextFlyout = MakeTabMenu(tabID);
        return button;
    }

    private MenuFlyout MakeTabMenu(Guid tabID, bool moves = true, bool splits = true)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (ActiveRow is not { } row || presented is not { } snapshot)
                return;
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
            if (moves && move.Items.Count > 0)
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
                foreach (var tab in row.Tabs.Where(tab => tab.Surface.TabID != tabID &&
                                                   !row.Splits.Any(split => split.Contains(tab.Surface.TabID))))
                {
                    var item = new MenuFlyoutItem { Text = TabLabel(tab) };
                    item.Click += async (_, _) => await RunWindowCommand(() => browser.SplitTabs(tabID, tab.Surface.TabID));
                    splitWith.Items.Add(item);
                }
                if (splitWith.Items.Count > 0)
                    menu.Items.Add(splitWith);
            }
        };
        return menu;
    }

    private void ShowTabMenu(Guid id, bool moves)
    {
        if (TabRow.Children.OfType<ToggleButton>().FirstOrDefault(button => Equals(button.Tag, id)) is { } target)
            MakeTabMenu(id, moves: moves, splits: !moves).ShowAt(target);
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
            AddressBox.Focus(FocusState.Programmatic);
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
