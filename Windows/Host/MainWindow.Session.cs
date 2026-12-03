using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace YabWindows;

public sealed partial class MainWindow
{
    private const string DontKeepTab = "Don’t Keep Tab";
    private const string RemoveFolder = "Remove Folder, Keep Tabs";
    private readonly record struct RowItem(Guid ID, bool IsFolder, int Section, int Depth = 0);

    private static bool IsPinned(BrowserTab tab) =>
        tab.Placement is BrowserTabPlacement.Pin or BrowserTabPlacement.SharedPin;

    private static IEnumerable<RowItem> RowItems(BrowserRow row)
    {
        foreach (var tab in row.Tabs.Where(IsPinned))
            yield return new(tab.Surface.TabID, false, 0);
        foreach (var item in FolderItems(row, null, 0))
            yield return item;
        foreach (var tab in row.Tabs.Where(tab => !IsPinned(tab) && tab.FolderID is null))
            yield return new(tab.Surface.TabID, false, tab.Placement == BrowserTabPlacement.Kept ? 1 : 2);
    }

    private static IEnumerable<RowItem> FolderItems(BrowserRow row, Guid? parent, int depth)
    {
        foreach (var folder in row.Folders.Where(folder => folder.ParentID == parent))
        {
            yield return new(folder.ID, true, 1, depth);
            if (!folder.Open)
                continue;
            foreach (var tab in row.Tabs.Where(tab => tab.FolderID == folder.ID))
                yield return new(tab.Surface.TabID, false, 1, depth + 1);
            foreach (var nested in FolderItems(row, folder.ID, depth + 1))
                yield return nested;
        }
    }

    private static bool FolderContains(BrowserRow row, Guid ancestor, Guid? folderID)
    {
        while (folderID is Guid id)
        {
            if (id == ancestor)
                return true;
            folderID = row.Folders.FirstOrDefault(folder => folder.ID == id)?.ParentID;
        }
        return false;
    }

    private FrameworkElement TabAnchor(Guid tabID)
    {
        var direct = TabRow.Children.OfType<ToggleButton>().FirstOrDefault(button => Equals(button.Tag, tabID));
        if (direct is not null)
            return direct;
        if (ActiveRow is { } row && row.Tabs.FirstOrDefault(tab => tab.Surface.TabID == tabID) is { } tab)
        {
            var folder = TabRow.Children.OfType<ToggleButton>()
                .FirstOrDefault(button => button.Tag is Guid id && FolderContains(row, id, tab.FolderID));
            if (folder is not null)
                return folder;
        }
        return AddressButton.Visibility == Visibility.Visible ? AddressButton : SidebarToggle;
    }

    private ToggleButton MakeFolderButton(Guid id)
    {
        var button = new ToggleButton { Tag = id, Style = (Style)Root.Resources["SidebarTabButton"] };
        AutomationProperties.SetAutomationId(button, $"Folder-{id:D}");
        button.Click += async (_, _) =>
        {
            if (ActiveRow?.Folders.FirstOrDefault(folder => folder.ID == id) is { } folder)
            {
                await RunWindowCommand(() => browser.SetFolderOpen(id, !folder.Open));
                button.IsChecked = false;
                TabRow.Children.OfType<ToggleButton>().FirstOrDefault(item => Equals(item.Tag, id))
                    ?.Focus(FocusState.Programmatic);
            }
        };
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (ActiveRow is not { } row || row.Folders.FirstOrDefault(folder => folder.ID == id) is not { } folder)
                return;
            AddFolderContents(menu.Items, row, folder);
            if (menu.Items.Count != 0)
                menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(SessionMenuItem("New Folder Inside…", () => EditFolderAsync(parentID: id)));
            menu.Items.Add(SessionMenuItem("Rename Folder…", () => EditFolderAsync(existing: folder)));
            menu.Items.Add(SessionMenuItem(RemoveFolder, () => RunWindowCommand(() => browser.RemoveFolder(id))));
        };
        button.ContextFlyout = menu;
        return button;
    }

    private void AddFolderContents(IList<MenuFlyoutItemBase> items, BrowserRow row, BrowserFolder folder)
    {
        foreach (var tab in row.Tabs.Where(tab => tab.FolderID == folder.ID))
            items.Add(SessionMenuItem(TabLabel(tab), () => RunWindowCommand(() => browser.SelectTab(tab.Surface.TabID))));
        foreach (var nested in row.Folders.Where(item => item.ParentID == folder.ID))
        {
            var branch = new MenuFlyoutSubItem { Text = nested.Name };
            AddFolderContents(branch.Items, row, nested);
            branch.IsEnabled = branch.Items.Count != 0;
            items.Add(branch);
        }
    }

    private bool AddPlacementItems(MenuFlyout menu, BrowserRow row, BrowserTab tab)
    {
        var pinned = IsPinned(tab);
        var kept = tab.Placement == BrowserTabPlacement.Kept;
        var canPlace = tab.CanPlace;
        if (!pinned && !kept && !canPlace)
            return false;
        if (pinned || canPlace)
            menu.Items.Add(SessionMenuItem(pinned ? "Unpin Tab" : "Pin Tab",
                () => SetTabPlacementAsync(tab.Surface.TabID, pinned ? "unpinTab" : "pinTab")));
        if (!pinned)
        {
            menu.Items.Add(SessionMenuItem(kept ? DontKeepTab : "Keep Tab",
                () => SetTabPlacementAsync(tab.Surface.TabID, kept ? "unkeepTab" : "keepTab")));
            if (canPlace && row.Folders.Length > 0)
            {
                var move = new MenuFlyoutSubItem { Text = "Move to Folder" };
                AddMoveToFolderItems(move.Items, row, tab);
                menu.Items.Add(move);
            }
            if (canPlace)
                menu.Items.Add(SessionMenuItem("New Folder with Tab…", () => EditFolderAsync(tabID: tab.Surface.TabID)));
        }
        return true;
    }

    private void AddMoveToFolderItems(IList<MenuFlyoutItemBase> items, BrowserRow row, BrowserTab tab)
    {
        if (tab.FolderID is not null)
            items.Add(SessionMenuItem("Remove from Folder",
                () => RunWindowCommand(() => browser.SetTabPlacement(tab.Surface.TabID, tab.Placement))));
        foreach (var folder in row.Folders.Where(folder => folder.ID != tab.FolderID))
            items.Add(SessionMenuItem(FolderPath(row, folder),
                () => RunWindowCommand(() => browser.SetTabPlacement(tab.Surface.TabID, BrowserTabPlacement.Kept, folder.ID))));
    }

    private static string FolderPath(BrowserRow row, BrowserFolder folder)
    {
        if (folder.ParentID is Guid parent && row.Folders.FirstOrDefault(item => item.ID == parent) is { } ancestor)
            return FolderPath(row, ancestor) + " / " + folder.Name;
        return folder.Name;
    }

    private void ShowFolderChoices(Func<BrowserFolder, Task> choose)
    {
        if (ActiveRow is not { Folders.Length: > 0 } row)
            return;
        var menu = new MenuFlyout();
        foreach (var folder in row.Folders)
            menu.Items.Add(SessionMenuItem(FolderPath(row, folder), () => choose(folder)));
        menu.ShowAt(SpaceOptions);
    }

    private void ShowMoveToFolder(Guid id, bool remove)
    {
        if (ActiveRow is not { } row || row.Tabs.FirstOrDefault(tab => tab.Surface.TabID == id) is not { } tab)
            return;
        if (remove)
        {
            _ = RunWindowCommand(() => browser.SetTabPlacement(id, tab.Placement));
            return;
        }
        var menu = new MenuFlyout();
        AddMoveToFolderItems(menu.Items, row, tab);
        menu.ShowAt(TabAnchor(id));
    }

    private static MenuFlyoutItem SessionMenuItem(string label, Func<Task> run)
    {
        var item = new MenuFlyoutItem { Text = label };
        item.Click += async (_, _) => await run();
        return item;
    }

    private Task SetTabPlacementAsync(Guid id, string action) =>
        RunWindowCommand(() => action == "pinTab" ? browser.PinTab(id) :
            browser.SetTabPlacement(id, action == "keepTab" ? BrowserTabPlacement.Kept : BrowserTabPlacement.Today));

    private async Task EditFolderAsync(Guid? parentID = null, Guid? tabID = null, BrowserFolder? existing = null)
    {
        if (closed || presenting || ActiveRow is not { } row)
            return;
        var name = new TextBox { Header = "Folder name", Text = existing?.Name ?? "" };
        AutomationProperties.SetAutomationId(name, "FolderName");
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = existing is not null ? "Rename Folder" :
                tabID is not null ? "New Folder with Tab" : parentID is not null ? "New Folder Inside" : "New Folder",
            Content = name,
            PrimaryButtonText = existing is null ? "Create" : "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = existing is not null,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || ActiveRow?.ID != row.ID)
            return;
        var text = name.Text.Trim();
        await RunWindowCommand(() => existing is null
            ? browser.CreateFolder(text, parentID, tabID)
            : browser.UpdateFolder(existing with { Name = text }));
    }

    private async void OnNewFolderClicked(object sender, RoutedEventArgs args) => await EditFolderAsync();
    private void OnNewWindowClicked(object sender, RoutedEventArgs args) => openWindow?.Invoke();
}
