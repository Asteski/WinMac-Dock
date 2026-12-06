using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace WinMac.Dock;
internal sealed class ItemPropertiesWindow : Window
{
    private readonly DockWindow dock;
    private readonly DockItem item;
    private string? moduleIconStyleOverride;
    private ToggleSwitch? moduleAnimation;
    private FrameworkElement? propertiesFooter;
    private ShellAnimatedIcon? modulePreview;
    private string? modulePreviewIdentity;
    private readonly List<Func<Task>> itemIconPreviewUpdates = [];
    private readonly DockItem? recycleDefaults;
    private readonly StackPanel panel = new() { Spacing = 12, Padding = new Thickness(24, 20, 24, 20) };
    private readonly TextBox name, target, arguments, working, icon, darkIcon, identity;
    private readonly TextBox recycleEmpty = new(), recycleFull = new(), recycleEmptyDark = new(), recycleFullDark = new();
    private readonly List<Func<Task>> recyclePreviewUpdates = [];
    private readonly Button apply = new() { Content = L.Text("Apply"), Width = 84, IsEnabled = false };
    private readonly List<Func<object?>> editValues = [];
    private readonly HashSet<FrameworkElement> trackedEdits = [];
    private string appliedValues = "";
    private string CurrentValues() => System.Text.Json.JsonSerializer.Serialize(editValues.Select(read => read()).ToArray());
    private void UpdateApplyState() => apply.IsEnabled = appliedValues.Length > 0 && CurrentValues() != appliedValues;
    private readonly Microsoft.UI.Xaml.Controls.Primitives.ToggleButton iconLink;
    internal static Microsoft.UI.Xaml.Controls.Primitives.ToggleButton CreateIconLink(bool linked)
    {
        var button = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
        {
            IsChecked = linked, Content = new FontIcon { Glyph = "\uE71B", FontSize = 16 },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(button, L.Text("Link light and dark icons"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.Text("Link light and dark icons"));
        return button;
    }
    private bool linkForEditedIcons;
    private void SetIconPath(TextBox box, string path, bool reset = false)
    {
        var previousIcons = IconValues();
        box.Text = path;
        if (iconLink.IsChecked == true)
        {
            var other = box == icon ? darkIcon : box == darkIcon ? icon : box == recycleEmpty ? recycleEmptyDark
                : box == recycleEmptyDark ? recycleEmpty : box == recycleFull ? recycleFullDark : recycleFull;
            other.Text = !reset ? path : other == recycleEmpty ? recycleDefaults?.RecycleEmptyIcon ?? ""
                : other == recycleEmptyDark ? recycleDefaults?.RecycleEmptyDarkIcon ?? ""
                : other == recycleFull ? recycleDefaults?.RecycleFullIcon ?? ""
                : other == recycleFullDark ? recycleDefaults?.RecycleFullDarkIcon ?? "" : "";
            foreach (var update in itemIconPreviewUpdates) _ = update();
        }
        if (previousIcons != IconValues()) linkForEditedIcons = iconLink.IsChecked == true;
        // These backing controls are outside the visual tree. Do not depend on
        // an unloaded TextBox dispatching TextChanged to mark an icon edit.
        UpdateApplyState();
    }
    private (string, string, string, string, string, string) IconValues() => (icon.Text, darkIcon.Text, recycleEmpty.Text, recycleFull.Text, recycleEmptyDark.Text, recycleFullDark.Text);
    private void TrackEdits(FrameworkElement element)
    {
        if (!trackedEdits.Add(element)) return;
        switch (element)
        {
            case TextBox box:
                editValues.Add(() => box.Text);
                box.TextChanged += (_, _) => UpdateApplyState();
                break;
            case CheckBox box:
                editValues.Add(() => box.IsChecked);
                box.Checked += (_, _) => UpdateApplyState();
                box.Unchecked += (_, _) => UpdateApplyState();
                box.Indeterminate += (_, _) => UpdateApplyState();
                break;
            case ToggleSwitch toggle:
                editValues.Add(() => toggle.IsOn);
                toggle.Toggled += (_, _) => UpdateApplyState();
                break;
            case ComboBox combo:
                editValues.Add(() => combo.SelectedIndex);
                combo.SelectionChanged += (_, _) => UpdateApplyState();
                break;
            case Slider slider:
                editValues.Add(() => slider.Value);
                slider.ValueChanged += (_, _) => UpdateApplyState();
                break;
            case NumberBox number:
                editValues.Add(() => double.IsNaN(number.Value) ? null : (object)number.Value);
                number.ValueChanged += (_, _) => UpdateApplyState();
                break;
            case Panel container:
                foreach (var child in container.Children.OfType<FrameworkElement>()) TrackEdits(child);
                break;
            case Border { Child: FrameworkElement child }:
                TrackEdits(child);
                break;
            case ContentControl { Content: FrameworkElement child }:
                TrackEdits(child);
                break;
        }
    }
    private readonly Image preview = new() { Width = 32, Height = 32, Stretch = Stretch.Uniform };
    private readonly ToggleSwitch? thumbnail;
    private readonly ComboBox? additionalCommands;
    private readonly ComboBox? snippingFolders;
    private readonly ComboBox? xboxGames;
    private readonly ComboBox? edgeFavorites;
    private readonly ComboBox? edgeProfiles;
    private readonly ComboBox? edgeWorkspaces;
    private readonly ComboBox? explorerRecent, explorerPinned;
    private readonly ComboBox? downloadsView;
    private readonly ComboBox? downloadsSort;
    private readonly ComboBox? downloadsDisplay;
    private readonly ToggleSwitch? folderPrimaryToggle;
    private readonly ToggleSwitch? downloadsFilesOnly;
    private readonly CheckBox? hideFolderName;
    private readonly Slider? downloadsGridRows;
    private readonly Slider? downloadsGridColumns;
    private readonly TextBox? screenshotFolder, recordingFolder;
    private readonly TextBlock? captureSettingsError;
    private readonly CheckBox? runAsAdministrator;
    private readonly CheckBox? confirmRecycleBinEmpty;
    internal bool HasFolderOptions => downloadsView != null && downloadsSort != null && downloadsDisplay != null
        && folderPrimaryToggle != null && downloadsFilesOnly != null && downloadsGridRows != null && downloadsGridColumns != null;
    private readonly WindowChrome chrome;
    private int previewRevision;
    private bool closed;
    private readonly string windowIcon = Path.Combine(Path.GetTempPath(), "WinMac-properties-" + Guid.NewGuid().ToString("N") + ".ico");
    private readonly string? preferenceKey;
    public ItemPropertiesWindow(DockWindow dock, DockItem item, string? key = null)
    {
        preferenceKey = key; this.dock = dock; this.item = item;
        iconLink = CreateIconLink(item.LinkThemeIcons);
        linkForEditedIcons = item.LinkThemeIcons;
        Title = L.Format($"{item.Name} Properties"); SystemBackdrop = new MicaBackdrop();
        IconResources.SetWindowIcon(this);
        AppWindow.TitleBar.IconShowOptions = Microsoft.UI.Windowing.IconShowOptions.ShowIconAndSystemMenu;
        panel.RequestedTheme = dock.Settings.Theme switch { DockTheme.Light => ElementTheme.Light, DockTheme.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        name = new TextBox { Text = item.Name, HorizontalAlignment = HorizontalAlignment.Stretch };
        var heading = new Grid { ColumnSpacing = 14 };
        heading.ColumnDefinitions.Add(new() { Width = new GridLength(32) }); heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        preview.VerticalAlignment = VerticalAlignment.Bottom; preview.Margin = new Thickness(0, 0, 0, 0);
        heading.Children.Add(preview); Grid.SetColumn(name, 1); heading.Children.Add(name); panel.Children.Add(heading);
        bool recycle = item.Kind == ItemKind.RecycleBin;
        recycleDefaults = recycle ? DockWindow.DefaultSpecialItem("recyclebin") : null;
        bool startMenu = item.Kind == ItemKind.StartMenu;
        bool simplified = recycle || startMenu || item.Kind is ItemKind.TaskView or ItemKind.Search || DockWindow.IsFileExplorer(item) || ShellService.IsSystemSettings(item) || ShellService.IsMicrosoftStore(item) || ShellService.IsTaskManager(item) || ShellService.IsXbox(item) || ShellService.IsSnippingTool(item);
        target = simplified ? new TextBox { Text = item.Target } : Field("Target", item.Target, true);
        bool downloads = item.Kind == ItemKind.Folder;
        arguments = downloads || simplified ? new TextBox { Text = item.Arguments } : Field("Arguments", item.Arguments);
        working = downloads || simplified ? new TextBox { Text = item.WorkingDirectory } : Field("Working directory", item.WorkingDirectory, true);
        identity = downloads || simplified ? new TextBox { Text = item.AppUserModelId } : Field("Application identity (AUMID)", item.AppUserModelId);
        AddSeparator();
        icon = new TextBox { Text = item.CustomIcon };
        darkIcon = new TextBox { Text = item.DarkModeIcon };
        if (recycle)
        {
            recycleEmpty.Text = item.RecycleEmptyIcon; recycleFull.Text = item.RecycleFullIcon;
            recycleEmptyDark.Text = item.RecycleEmptyDarkIcon; recycleFullDark.Text = item.RecycleFullDarkIcon;
            AddRecycleIconRow("Default / Light mode icons", recycleEmpty, recycleFull, false);
            panel.Children.Add(iconLink);
            AddRecycleIconRow("Dark mode icons (optional)", recycleEmptyDark, recycleFullDark, true);
        }
        else if (ModuleIconPresentation.IsModule(item)) AddModuleIconControls();
        else AddItemIconCards();
        if (!ModuleIconPresentation.IsModule(item)) AddSeparator();
        var launchOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        if (DockWindow.IsFileExplorer(item))
        {
            var locations = new Grid { ColumnSpacing = 12 };
            locations.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            locations.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            explorerRecent = CommandsDropdown("Recent items", item.ExplorerRecentCommands);
            explorerPinned = CommandsDropdown("Pinned", item.ExplorerPinnedCommands);
            locations.Children.Add(explorerRecent); Grid.SetColumn(explorerPinned, 1); locations.Children.Add(explorerPinned);
            panel.Children.Add(locations);
        }
        else if (ShellService.IsMicrosoftEdge(item))
        {
            edgeFavorites = CommandsDropdown("Favorites", item.EdgeFavoritesCommands);
            edgeWorkspaces = CommandsDropdown("Workspaces", item.EdgeWorkspacesCommands);
            edgeProfiles = CommandsDropdown("Profiles", item.EdgeProfilesCommands);
            var commands = new Grid { ColumnSpacing = 12 };
            foreach (var dropdown in new[] { edgeFavorites, edgeWorkspaces, edgeProfiles })
            {
                commands.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(dropdown, commands.Children.Count);
                dropdown.MinWidth = 0;
                commands.Children.Add(dropdown);
            }
            panel.Children.Add(commands);
        }
        else if (ShellService.IsXbox(item))
        {
            additionalCommands = CommandsDropdown("Categories", item.AdditionalCommands);
            xboxGames = CommandsDropdown("Games", item.XboxGamesCommands);
            var row = new Grid { ColumnSpacing = 12 };
            foreach (var dropdown in new[] { additionalCommands, xboxGames })
            {
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(dropdown, row.Children.Count); dropdown.MinWidth = 0; row.Children.Add(dropdown);
            }
            panel.Children.Add(row);
        }
        else if (ShellService.IsSnippingTool(item))
        {
            additionalCommands = CommandsDropdown("Tasks", item.AdditionalCommands);
            snippingFolders = CommandsDropdown("Folders", item.Snipping.FoldersCommands);
            var row = new Grid { ColumnSpacing = 12 };
            foreach (var dropdown in new[] { additionalCommands, snippingFolders })
            {
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(dropdown, row.Children.Count); dropdown.MinWidth = 0; row.Children.Add(dropdown);
            }
            panel.Children.Add(row);
        }
        else if (ShellService.IsSystemSettings(item) || ShellService.IsMicrosoftStore(item) || ShellService.IsTerminal(item) || ShellService.IsXbox(item) || ShellService.IsSnippingTool(item))
        {
            additionalCommands = CommandsDropdown(ShellService.IsTerminal(item) ? "Profiles" : "Additional commands", item.AdditionalCommands);
            panel.Children.Add(additionalCommands);
        }
        if (item.Kind == ItemKind.RecycleBin)
        {
            confirmRecycleBinEmpty = new CheckBox { Content = L.Text("Display confirmation dialog before deleting"), IsChecked = item.ConfirmRecycleBinEmpty };
            launchOptions.Children.Add(confirmRecycleBinEmpty);
        }
        else if (ShellService.SupportsAdministratorLaunch(item) && !downloads && !startMenu)
        {
            runAsAdministrator = new CheckBox { Content = L.Text("Run as administrator"), IsChecked = item.RunAsAdministrator };
            launchOptions.Children.Add(runAsAdministrator);
        }
        if (launchOptions.Children.Count > 0) panel.Children.Add(launchOptions);
        if (ShellService.IsSnippingTool(item))
        {
            AddSeparator();
            string screenshots = "", recordings = "";
            string? error = null;
            try { var locations = SnippingToolSettings.Read(); screenshots = locations.Screenshots; recordings = locations.Recordings; }
            catch (Exception ex) { error = ex.Message; Log.Write(ex); }
            screenshotFolder = CaptureFolderField("Screenshots folder", screenshots);
            recordingFolder = CaptureFolderField("Screen recordings folder", recordings);
            captureSettingsError = new TextBlock { Text = error ?? "These folders also apply to Snipping Tool.", TextWrapping = TextWrapping.Wrap, Opacity = .75 };
            panel.Children.Add(captureSettingsError);
        }
        if (!downloads && item.Kind is ItemKind.File or ItemKind.Folder)
        {
            thumbnail = new ToggleSwitch { Header = L.Text("Show as a thumbnail"), IsOn = item.ShowThumbnail || item.Folder.StackIcon };
            panel.Children.Add(thumbnail);
        }
        if (downloads)
        {
            var viewChoices = DockWindow.FolderViewChoices(item).Select(view => new ComboBoxItem { Content = L.Text(view.ToString()), Tag = view }).ToArray();
            downloadsView = new ComboBox { Header = SettingsBadge.Caption(new TextBlock { Text = L.Text("Show content as") }, "New"), ItemsSource = viewChoices, SelectedItem = viewChoices.FirstOrDefault(choice => (FolderView)choice.Tag == item.Folder.View), MinWidth = 180 };
            downloadsSort = new ComboBox { Header = L.Text("Sort by"), ItemsSource = new[] { L.Text("Name"),L.Text("Size"),L.Text("Date modified"),L.Text("Date created"),L.Text("Type") }, SelectedIndex = (int)item.Folder.Sort, MinWidth = 180 };
            downloadsDisplay = new ComboBox { Header = L.Text("Display as"), ItemsSource = new[] { L.Text("Folder"),L.Text("Stack") }, SelectedIndex = item.ShowThumbnail || item.Folder.StackIcon ? 1 : 0, MinWidth = 180 };
            var downloadsOptions = new Grid { ColumnSpacing = 12 };
            var dropdowns = new[] { downloadsView, downloadsSort, downloadsDisplay };
            for (int column = 0; column < dropdowns.Length; column++)
            {
                downloadsOptions.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                dropdowns[column].MinWidth = 0;
                dropdowns[column].HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(dropdowns[column], column);
                downloadsOptions.Children.Add(dropdowns[column]);
            }
            panel.Children.Add(downloadsOptions);
            folderPrimaryToggle = new ToggleSwitch { Header = DockWindow.IsDownloads(item) ? L.Text("Disable flyout header") : L.Text("Sort ascending"), IsOn = DockWindow.IsDownloads(item) ? item.Folder.HideFolderNameInGrid == true : !item.Folder.Descending };
            var gridLayout = new Grid { ColumnSpacing = 24, Margin = new Thickness(0, 12, 0, 0) };
            gridLayout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            gridLayout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            downloadsGridRows = GridSizeSlider("Grid rows", item.Folder.GridRows);
            downloadsGridColumns = GridSizeSlider("Grid columns", item.Folder.GridColumns);
            gridLayout.Children.Add(downloadsGridRows); Grid.SetColumn(downloadsGridColumns, 1); gridLayout.Children.Add(downloadsGridColumns);
            panel.Children.Add(gridLayout);
            downloadsFilesOnly = new ToggleSwitch { Header = L.Text("Show files only"), IsOn = item.Folder.FilesOnly };
            var toggles = new Grid { ColumnSpacing = 24 };
            toggles.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            toggles.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            toggles.Children.Add(folderPrimaryToggle); Grid.SetColumn(downloadsFilesOnly, 1); toggles.Children.Add(downloadsFilesOnly);
            panel.Children.Add(toggles);
            if (!DockWindow.IsDownloads(item))
            {
                hideFolderName = new CheckBox { Content = L.Text("Disable flyout header"), IsChecked = item.Folder.HideFolderNameInGrid ?? false };
                panel.Children.Add(hideFolderName);
            }
        }
        else { downloadsView = null; downloadsSort = null; }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = L.Text("OK"), Width = 84 }; ok.Click += (_, _) => Save(true);
        var cancel = new Button { Content = L.Text("Cancel"), Width = 84 }; cancel.Click += (_, _) => Close();
        apply.Click += (_, _) => Save(false);
        actions.Children.Add(ok); actions.Children.Add(cancel); actions.Children.Add(apply);
        var buttons = new Grid();
        buttons.Children.Add(actions);
        if (SettingsWindow.AdvancedKey(item) is string advancedKey)
        {
            var more = new HyperlinkButton { Content = L.Text("More settings…"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            more.Click += (_, _) => dock.ShowAdvancedItem(advancedKey);
            buttons.Children.Add(more);
        }
        var footer = new Border { Padding = new Thickness(24, 12, 24, 20), Child = buttons };
        propertiesFooter = footer;
        var layout = new Grid();
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.Children.Add(new ScrollViewer { Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);
        chrome = new WindowChrome(this, layout, panel.RequestedTheme);
        chrome.Root.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Close(); } }), true);
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) { presenter.IsMaximizable = false; presenter.IsMinimizable = false; }
        Native.SetWindowSubclass(WinRT.Interop.WindowNative.GetWindowHandle(this), Native.FixedHeightSubclass, 104, 430);
        panel.RequestedTheme = ElementTheme.Default;
        foreach (var box in new[] { target, icon, darkIcon, identity }) box.TextChanged += (_, _) => _ = RefreshPreview();
        panel.ActualThemeChanged += (_, _) => _ = RefreshPreview();
        var display = dock.ResolveDisplay();
        panel.Loaded += (_, _) => { ResizeToVisibleOptions(); _ = RefreshPreview(); };
        panel.LayoutUpdated += (_, _) => PositionModulePreview();
        Closed += (_, _) =>
        {
            Native.RemoveWindowSubclass(WinRT.Interop.WindowNative.GetWindowHandle(this), Native.FixedHeightSubclass, 104);
            closed = true;
            modulePreview?.Dispose(); modulePreview = null;
            previewRevision++;
            chrome.ReleaseBody();
            try { File.Delete(windowIcon); } catch { }
        };
        PositionCentered(display, ModuleIconPresentation.IsModule(item) ? 450 : 650);
        TrackEdits(panel);
        // Icon cards edit backing text boxes rather than displaying them.
        // Include those values so Browse and Reset enable Apply as well.
        foreach (var box in new[] { icon, darkIcon, recycleEmpty, recycleFull, recycleEmptyDark, recycleFullDark }) TrackEdits(box);
        appliedValues = CurrentValues();
        UpdateApplyState();
    }
    private void FitHeight(MonitorData display, double footerHeight)
    {
        panel.Measure(new Windows.Foundation.Size(Math.Min(584, display.Work.Width / display.Scale), double.PositiveInfinity));
        var client = Native.ClientBounds(WinRT.Interop.WindowNative.GetWindowHandle(this));
        int frameHeight = Math.Max(0, AppWindow.Size.Height - client.Height);
        PositionCentered(display, panel.DesiredSize.Height + footerHeight + 32 + frameHeight / display.Scale);
    }
    private void ResizeToVisibleOptions()
    {
        if (closed || panel.XamlRoot == null || propertiesFooter == null) return;
        if (ModuleIconPresentation.IsModule(item)) { PositionCentered(dock.ResolveDisplay(), 450); return; }
        panel.InvalidateMeasure();
        propertiesFooter.Measure(new Windows.Foundation.Size(600, double.PositiveInfinity));
        FitHeight(dock.ResolveDisplay(), propertiesFooter.DesiredSize.Height);
    }
    private void PositionModulePreview()
    {
        if (modulePreview == null || closed || preview.XamlRoot == null) return;
        var rect = preview.TransformToVisual(chrome.Root).TransformBounds(new Windows.Foundation.Rect(0, 0, preview.ActualWidth, preview.ActualHeight));
        double scale = preview.XamlRoot.RasterizationScale;
        modulePreview.Place(new PixelRect((int)Math.Round(rect.Left * scale), (int)Math.Round(rect.Top * scale),
            (int)Math.Round(rect.Right * scale), (int)Math.Round(rect.Bottom * scale)), rect.Width > 0 && rect.Height > 0 && rect.Bottom > 32);
    }
    private void UpdateModulePreview(DockItem draft)
    {
        bool modern = draft.Kind == ItemKind.Search && ModuleIconPresentation.UsesPreset(draft) && draft.ModuleIconStyle == "modern";
        string? desired = modern ? "modern:" + panel.ActualTheme : null;
        if (desired != modulePreviewIdentity)
        {
            modulePreview?.Dispose(); modulePreview = null; modulePreviewIdentity = null;
            if (modern)
            {
                try
                {
                    modulePreview = new ShellAnimatedIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), ItemKind.Search, panel.ActualTheme == ElementTheme.Dark, true);
                    modulePreview.SetState(false, false, false, false);
                    modulePreviewIdentity = desired;
                }
                catch (Exception ex) { Log.Write(ex); }
            }
        }
        preview.Opacity = modulePreview == null ? 1 : 0;
        PositionModulePreview();
    }
    private void PositionCentered(MonitorData display, double heightDip)
    {
        var work = display.Work;
        int width = Math.Min(work.Width, (int)Math.Round(600 * display.Scale));
        int height = Math.Min(work.Height, (int)Math.Ceiling(heightDip * display.Scale));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2, width, height));
    }
    private static ComboBox CommandsDropdown(string header, AdditionalCommandsVisibility value) => new() { Header = L.Text(header), ItemsSource = new[] { L.Text("Show in main menu"),L.Text("Show in submenu"),L.Text("Hide") }, SelectedIndex = Math.Clamp((int)value, 0, 2), HorizontalAlignment = HorizontalAlignment.Stretch };
    internal static Slider GridSizeSlider(string header, int value)
    {
        var slider = new Slider { Header = L.Text(header), Minimum = 1, Maximum = 7, StepFrequency = 1,
            SnapsTo = Microsoft.UI.Xaml.Controls.Primitives.SliderSnapsTo.StepValues,
            Value = Math.Clamp(value, 1, 7), IsThumbToolTipEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        return slider;
    }
    private TextBox CaptureFolderField(string header, string value)
    {
        var box = new TextBox { Header = L.Text(header), Text = value, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(box);
        var browse = new Button { Content = L.Text("Browse\u2026") }; panel.Children.Add(browse);
        browse.Click += async (_, _) =>
        {
            try
            {
                var folder = DockFileDialog.PickFolder(WinRT.Interop.WindowNative.GetWindowHandle(this)); if (folder != null && !closed) box.Text = folder;
            }
            catch (Exception ex) { Log.Write(ex); if (captureSettingsError != null) captureSettingsError.Text = ex.Message; }
        };
        return box;
    }
    private TextBox Field(string header, string value, bool browse = false)
    {
        var box = new TextBox { Header = L.Text(header), Text = value, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (!browse) { panel.Children.Add(box); return box; }
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var button = new Button { Content = L.Text("Browse\u2026"), VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetColumn(button, 1);
        row.Children.Add(box);
        row.Children.Add(button);
        panel.Children.Add(row);
        button.Click += async (_, _) =>
        {
            try
            {
                if (header == "Target" && item.Kind == ItemKind.Folder)
                {
                    var folder = DockFileDialog.PickFolder(WinRT.Interop.WindowNative.GetWindowHandle(this)); if (folder != null && !closed) box.Text = folder;
                    return;
                }
                var file = DockFileDialog.PickFile(WinRT.Interop.WindowNative.GetWindowHandle(this)); if (file != null && !closed)
                {
                    var selected = header.Contains("icon", StringComparison.OrdinalIgnoreCase) ? await ChooseIconSource(file) : file;
                    if (selected != null && !closed) box.Text = selected;
                }
            }
            catch (Exception ex) { Log.Write(ex); if (!closed) await new ContentDialog { XamlRoot = panel.XamlRoot, Title = L.Text("Cannot browse"), Content = ex.Message, CloseButtonText = L.Text("OK") }.ShowAsync(); }
        };
        return box;
    }
    private void AddModuleIconControls()
    {
        string[] styles = ModuleIconPresentation.Styles(item.Kind);
        var choice = new ComboBox
        {
            Header = L.Text("Icon style"), ItemsSource = ModuleIconPresentation.Labels(item.Kind).Select(L.Text).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(styles, ModuleIconPresentation.SelectedStyle(item))),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        panel.Children.Add(choice);
        moduleAnimation = new ToggleSwitch { Header = L.Text("Disable icon animation"), IsOn = item.DisableModuleIconAnimation };
        panel.Children.Add(moduleAnimation);
        AddItemIconCards();
        var customIcons = panel.Children[^1];
        void Update()
        {
            if (choice.SelectedIndex < 0) return;
            string style = styles[choice.SelectedIndex];
            moduleAnimation.Visibility = ModuleIconPresentation.Animated(style) ? Visibility.Visible : Visibility.Collapsed;
            customIcons.Visibility = style == "custom" ? Visibility.Visible : Visibility.Collapsed;
        }
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex < 0) return;
            moduleIconStyleOverride = styles[choice.SelectedIndex];
            Update(); UpdateApplyState(); _ = RefreshPreview();
            foreach (var update in itemIconPreviewUpdates) _ = update();
        };
        Update();
    }
    private void AddItemIconCards()
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(iconLink, 1); row.Children.Add(iconLink);
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int column = 0; column < 2; column++)
        {
            bool dark = column == 1;
            var box = dark ? darkIcon : icon;
            var card = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
            card.Children.Add(new TextBlock { Text = dark ? L.Text("Dark mode icon (optional)") : L.Text("Default / Light mode icon"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
            var image = new Image { Width = 48, Height = 48, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
            card.Children.Add(image);
            var filename = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, MaxLines = 1 };
            card.Children.Add(filename);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            var reset = new Button { Content = L.Text("Restore default") };
            var browse = new Button { Content = L.Text("Browse\u2026") };
            actions.Children.Add(reset); actions.Children.Add(browse); card.Children.Add(actions);
            int revision = 0;
            async Task Update()
            {
                int version = ++revision;
                string custom = box.Text.Trim();
                var moduleDraft = Draft();
                bool preset = ModuleIconPresentation.UsesPreset(moduleDraft);
                string path = string.IsNullOrEmpty(custom)
                    ? dark && !string.IsNullOrWhiteSpace(icon.Text) ? icon.Text.Trim() : IconService.PathFor(Draft() with { CustomIcon = "", DarkModeIcon = "" })
                    : custom;
                if (preset) path = ModuleIconPresentation.PathFor(moduleDraft, dark);
                string defaultPath = IconService.PathFor(Draft() with { CustomIcon = "", DarkModeIcon = "" });
                string resolved = BundledIconPath.Resolve(custom, Path.Combine(AppContext.BaseDirectory, "assets"));
                bool isDefault = string.IsNullOrEmpty(custom) || string.Equals(resolved, defaultPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(resolved, ShortcutIconTarget.DefaultIcon, StringComparison.OrdinalIgnoreCase);
                filename.Text = preset || (ModuleIconPresentation.IsModule(moduleDraft) && isDefault)
                    ? ModuleIconPresentation.Name(moduleDraft) : isDefault ? L.Text("Default") : Path.GetFileName(custom);
                reset.IsEnabled = !preset && !isDefault;
                ToolTipService.SetToolTip(filename, isDefault ? null : path);
                var source = await IconService.Load(path, imageFile: !string.IsNullOrEmpty(custom), requestedPixels: 64);
                if (!closed && version == revision) image.Source = source;
            }
            card.Loaded += async (_, _) => await Update();
            itemIconPreviewUpdates.Add(Update);
            box.TextChanged += async (_, _) => await Update();
            if (dark) icon.TextChanged += async (_, _) => await Update();
            target.TextChanged += async (_, _) => await Update();
            reset.Click += async (_, _) =>
            {
                SetIconPath(box, dark && iconLink.IsChecked != true ? IconService.PathFor(Draft() with { CustomIcon = "", DarkModeIcon = "" }) : "", reset: true);
                await Update();
            };
            browse.Click += async (_, _) =>
            {
                try
                {
                    var file = DockFileDialog.PickFile(WinRT.Interop.WindowNative.GetWindowHandle(this), iconsOnly: true);
                    if (file == null || closed) return;
                    var selected = await ChooseIconSource(file);
                    if (selected == null || closed) return;
                    if (ModuleIconPresentation.IsModule(item)) moduleIconStyleOverride = "custom";
                    IconService.Invalidate(selected); SetIconPath(box, selected); await Update();
                }
                catch (Exception ex) { Log.Write(ex); }
            };
            Grid.SetColumn(card, column * 2); row.Children.Add(card);
        }
        panel.Children.Add(row);
    }
    private async Task<string?> ChooseIconSource(string path)
    {
        if (!new[] { ".dll", ".exe" }.Contains(Path.GetExtension(path).ToLowerInvariant())) return path;
        int count = IconService.ResourceIconCount(path);
        if (count <= 0)
        {
            await new ContentDialog { XamlRoot = panel.XamlRoot, Title = L.Text("No icons found"), Content = L.Text("This file contains no selectable icons."), CloseButtonText = L.Text("OK") }.ShowAsync();
            return null;
        }
        var grid = new GridView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = false, MaxHeight = 380, MinWidth = 420 };
        var dialog = new ContentDialog { XamlRoot = panel.XamlRoot, Title = L.Text("Choose an icon"), Content = grid, PrimaryButtonText = L.Text("OK"), CloseButtonText = L.Text("Cancel"), IsPrimaryButtonEnabled = false, DefaultButton = ContentDialogButton.Primary };
        grid.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = grid.SelectedItem != null;
        bool dismissed = false;
        dialog.Closed += (_, _) => dismissed = true;
        var result = dialog.ShowAsync();
        try
        {
            for (int index = 0; index < count; index++)
            {
                if (closed || dismissed) break;
                var source = await IconService.Load(path + "," + index, imageFile: true, requestedPixels: 48);
                if (dismissed || closed) break;
                if (source == null) continue;
                var tile = new StackPanel { Width = 64, Spacing = 6, Padding = new Thickness(8), Tag = index };
                tile.Children.Add(new Image { Source = source, Width = 48, Height = 48, Stretch = Stretch.Uniform });
                tile.Children.Add(new TextBlock { Text = index.ToString(), HorizontalAlignment = HorizontalAlignment.Center });
                ToolTipService.SetToolTip(tile, "Icon " + index);
                grid.Items.Add(tile);
            }
            return await result == ContentDialogResult.Primary && grid.SelectedItem is StackPanel selected ? path + "," + selected.Tag : null;
        }
        finally { dialog.Hide(); }
    }
    private void AddSeparator() => panel.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(80, 128, 128, 128)), Margin = new Thickness(0, 2, 0, 2) });
    private void AddRecycleIconRow(string label, TextBox empty, TextBox full, bool dark, bool startMenu = false)
    {
        panel.Children.Add(new TextBlock { Text = label, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        var row = new Grid { ColumnSpacing = 24 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        if (!startMenu) row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int column = 0; column < (startMenu ? 1 : 2); column++)
        {
            bool isFull = column == 1;
            var box = isFull ? full : empty;
            string defaultPath = startMenu || recycleDefaults == null ? "" : dark
                ? (isFull ? recycleDefaults.RecycleFullDarkIcon : recycleDefaults.RecycleEmptyDarkIcon)
                : (isFull ? recycleDefaults.RecycleFullIcon : recycleDefaults.RecycleEmptyIcon);
            var card = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (!startMenu) card.Children.Add(new TextBlock { Text = isFull ? L.Text("Full") : L.Text("Empty"), HorizontalAlignment = HorizontalAlignment.Center });
            var image = new Image { Width = 48, Height = 48, Stretch = Stretch.Uniform };
            card.Children.Add(image);
            var filename = new TextBlock { TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
            card.Children.Add(filename);
            var browse = new Button { Content = L.Text("Browse\u2026"), HorizontalAlignment = HorizontalAlignment.Center };
            var reset = new Button { Content = L.Text("Restore default"), HorizontalAlignment = HorizontalAlignment.Center };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            actions.Children.Add(reset); actions.Children.Add(browse); card.Children.Add(actions);
            int revision = 0;
            async Task Update()
            {
                int version = ++revision;
                string path = startMenu ? (dark && !string.IsNullOrWhiteSpace(darkIcon.Text) ? darkIcon.Text.Trim() : icon.Text.Trim()) : IconService.RecycleCustomPath(Draft(), isFull, dark);
                if (startMenu && string.IsNullOrWhiteSpace(path)) path = IconResources.PathFor(BundledIcons.Start);
                var assets = Path.Combine(AppContext.BaseDirectory, "assets");
                bool isDefault = string.IsNullOrWhiteSpace(box.Text)
                    || (!string.IsNullOrWhiteSpace(defaultPath) && string.Equals(
                        BundledIconPath.Resolve(box.Text.Trim(), assets), BundledIconPath.Resolve(defaultPath, assets), StringComparison.OrdinalIgnoreCase));
                reset.IsEnabled = !isDefault;
                filename.Text = isDefault ? L.Text("Default") : Path.GetFileName(path);
                ToolTipService.SetToolTip(filename, isDefault ? null : path);
                try
                {
                    var source = string.IsNullOrWhiteSpace(path) ? await IconService.LoadRecycleState(isFull, 64) : await IconService.Load(path, imageFile: true, requestedPixels: 64);
                    if (!closed && version == revision) image.Source = source;
                }
                catch (Exception ex) { Log.Write(ex); }
            }
            recyclePreviewUpdates.Add(Update);
            card.Loaded += async (_, _) => await Update();
            browse.Click += async (_, _) =>
            {
                try
                {
                    var file = DockFileDialog.PickFile(WinRT.Interop.WindowNative.GetWindowHandle(this), iconsOnly: true);
                    if (file != null && !closed)
                    {
                        var selected = await ChooseIconSource(file);
                        if (selected == null || closed) return;
                        IconService.Invalidate(selected);
                        SetIconPath(box, selected);
                        await RefreshRecyclePreviews();
                    }
                }
                catch (Exception ex) { Log.Write(ex); }
            };
            reset.Click += async (_, _) => { SetIconPath(box, defaultPath, reset: true); await RefreshRecyclePreviews(); };
            Grid.SetColumn(card, column); row.Children.Add(card);
        }
        panel.Children.Add(row);
    }
    private async Task RefreshRecyclePreviews()
    {
        await Task.WhenAll(recyclePreviewUpdates.Select(update => update()));
        await RefreshPreview();
    }
    private DockItem Draft() => item with { Target = target.Text.Trim(), ExecutablePath = target.Text.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target.Text.Trim() : target.Text.Trim() != item.Target ? "" : item.ExecutablePath,
        CustomIcon = icon.Text.Trim(), DarkModeIcon = darkIcon.Text.Trim(), ModuleIconStyle = moduleIconStyleOverride ?? item.ModuleIconStyle,
        DisableModuleIconAnimation = moduleAnimation?.IsOn ?? item.DisableModuleIconAnimation, AppUserModelId = identity.Text.Trim(),
        RecycleEmptyIcon = recycleEmpty.Text.Trim(), RecycleFullIcon = recycleFull.Text.Trim(), RecycleEmptyDarkIcon = recycleEmptyDark.Text.Trim(), RecycleFullDarkIcon = recycleFullDark.Text.Trim() };
    private async Task RefreshPreview()
    {
        if (closed || panel.XamlRoot == null) return;
        int version = ++previewRevision;
        try
        {
            var draft = Draft();
            if (ModuleIconPresentation.IsModern(draft))
            {
                var artwork = await ModuleIconPresentation.ModernArtworkAsync(WinRT.Interop.WindowNative.GetWindowHandle(this), panel.ActualTheme == ElementTheme.Dark, coloured: true);
                if (closed || version != previewRevision) return;
                if (artwork != null)
                {
                    modulePreview?.Dispose(); modulePreview = null; modulePreviewIdentity = null;
                    preview.Opacity = 1;
                    preview.Source = artwork;
                    var iconFrames = await IconService.WindowIconFrames(artwork);
                    if (closed || version != previewRevision) return;
                    int targetPixels = (int)Math.Ceiling(16 * panel.XamlRoot.RasterizationScale);
                    int frameIndex = Array.FindIndex(new[] { 16, 20, 24, 32, 40, 48, 64, 256 }, size => size >= targetPixels);
                    chrome.Icon.Source = iconFrames.Length > 0 ? iconFrames[Math.Clamp(frameIndex, 0, iconFrames.Length - 1)] : artwork;
                    if (IconService.WriteWindowIcon(iconFrames, windowIcon)) AppWindow.SetIcon(windowIcon);
                    return;
                }
            }
            // The properties preview follows this window's actual theme, including unsaved icon edits.
            string custom = panel.ActualTheme == ElementTheme.Dark && !string.IsNullOrEmpty(draft.DarkModeIcon) ? draft.DarkModeIcon : draft.CustomIcon;
            if (draft.Kind == ItemKind.RecycleBin) custom = IconService.RecycleCustomPath(draft, ShellService.RecycleCount() > 0, panel.ActualTheme == ElementTheme.Dark);
            var path = string.IsNullOrEmpty(custom) ? IconService.PathFor(draft with { DarkModeIcon = "", CustomIcon = "" }) : custom;
            if (ModuleIconPresentation.UsesPreset(draft)) path = ModuleIconPresentation.PathFor(draft, panel.ActualTheme == ElementTheme.Dark);
            var source = await IconService.Load(path, imageFile: !string.IsNullOrEmpty(custom), requestedPixels: 32);
            if (closed || version != previewRevision) return;
            preview.Source = source; chrome.Icon.Source = source;
            UpdateModulePreview(draft);
            if (source == null) return;
            int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
            var frames = await Task.WhenAll(sizes.Select(size => IconService.Load(path, imageFile: !string.IsNullOrEmpty(custom), requestedPixels: size)));
            if (closed || version != previewRevision) return;
            int small = Array.FindIndex(sizes, size => size >= 16 * panel.XamlRoot.RasterizationScale);
            chrome.Icon.Source = frames[small < 0 ? 0 : small] ?? source;
            if (IconService.WriteWindowIcon(frames.OfType<ImageSource>().ToArray(), windowIcon)) AppWindow.SetIcon(windowIcon);
        }
        catch (Exception ex) { if (!closed) Log.Write(ex); }
    }
    private void Save(bool close)
    {
        if (screenshotFolder != null && recordingFolder != null)
        {
            try
            {
                var current = SnippingToolSettings.Read();
                if (!string.Equals(screenshotFolder.Text.Trim(), current.Screenshots, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(recordingFolder.Text.Trim(), current.Recordings, StringComparison.OrdinalIgnoreCase))
                    SnippingToolSettings.Apply(screenshotFolder.Text, recordingFolder.Text);
                dock.InvalidateCapturePaths();
                if (captureSettingsError != null) captureSettingsError.Text = L.Text("These folders also apply to Snipping Tool.");
            }
            catch (Exception ex) { Log.Write(ex); if (captureSettingsError != null) captureSettingsError.Text = "Could not apply Snipping Tool folders: " + ex.Message; return; }
        }
        var draft = Draft(); var oldArguments = item.Arguments;
        if (ModuleIconPresentation.IsModule(item) && moduleIconStyleOverride == null && (draft.CustomIcon != item.CustomIcon || draft.DarkModeIcon != item.DarkModeIcon))
            draft.ModuleIconStyle = "custom";
        item.Name = string.IsNullOrWhiteSpace(name.Text) ? item.Name : name.Text.Trim(); item.Target = draft.Target;
        name.Text = item.Name;
        item.Arguments = arguments.Text; item.WorkingDirectory = working.Text.Trim(); item.CustomIcon = draft.CustomIcon;
        item.LinkThemeIcons = linkForEditedIcons;
        item.DarkModeIcon = draft.DarkModeIcon; item.AppUserModelId = draft.AppUserModelId; item.ExecutablePath = draft.ExecutablePath;
        item.ModuleIconStyle = draft.ModuleIconStyle;
        item.DisableModuleIconAnimation = draft.DisableModuleIconAnimation;
        if (item.Kind == ItemKind.RecycleBin)
        {
            item.RecycleEmptyIcon = draft.RecycleEmptyIcon; item.RecycleFullIcon = draft.RecycleFullIcon;
            item.RecycleEmptyDarkIcon = draft.RecycleEmptyDarkIcon; item.RecycleFullDarkIcon = draft.RecycleFullDarkIcon;
        }
        if (runAsAdministrator != null) item.RunAsAdministrator = runAsAdministrator.IsChecked == true;
        if (edgeWorkspaces != null) item.EdgeWorkspacesCommands = (AdditionalCommandsVisibility)Math.Clamp(edgeWorkspaces.SelectedIndex, 0, 2);
        if (edgeProfiles != null) item.EdgeProfilesCommands = (AdditionalCommandsVisibility)Math.Clamp(edgeProfiles.SelectedIndex, 0, 2);
        if (edgeFavorites != null) item.EdgeFavoritesCommands = (AdditionalCommandsVisibility)Math.Clamp(edgeFavorites.SelectedIndex, 0, 2);
        if (xboxGames != null) item.XboxGamesCommands = (AdditionalCommandsVisibility)Math.Clamp(xboxGames.SelectedIndex, 0, 2);
        if (snippingFolders != null) item.Snipping.FoldersCommands = (AdditionalCommandsVisibility)Math.Clamp(snippingFolders.SelectedIndex, 0, 2);
        if (additionalCommands != null) item.AdditionalCommands = (AdditionalCommandsVisibility)Math.Clamp(additionalCommands.SelectedIndex, 0, 2);
        if (explorerRecent != null) item.ExplorerRecentCommands = (AdditionalCommandsVisibility)Math.Clamp(explorerRecent.SelectedIndex, 0, 2);
        if (explorerPinned != null) item.ExplorerPinnedCommands = (AdditionalCommandsVisibility)Math.Clamp(explorerPinned.SelectedIndex, 0, 2);
        if (!ShellService.SupportsAdministratorLaunch(item)) item.RunAsAdministrator = false;
        if (confirmRecycleBinEmpty != null) item.ConfirmRecycleBinEmpty = confirmRecycleBinEmpty.IsChecked == true;
        if (item.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && item.Arguments != oldArguments && !string.IsNullOrEmpty(item.ExecutablePath)) item.Target = item.ExecutablePath;
        if (thumbnail != null) { item.ShowThumbnail = thumbnail.IsOn; item.Folder.StackIcon = false; }
        if (downloadsDisplay != null) { item.ShowThumbnail = downloadsDisplay.SelectedIndex == 1; item.Folder.StackIcon = false; }
        if (downloadsView?.SelectedItem is ComboBoxItem { Tag: FolderView view }) item.Folder.View = view;
        if (downloadsSort != null) item.Folder.Sort = (FolderSort)Math.Clamp(downloadsSort.SelectedIndex, 0, 4);
        if (folderPrimaryToggle != null)
        {
            if (DockWindow.IsDownloads(item)) item.Folder.HideFolderNameInGrid = folderPrimaryToggle.IsOn;
            else item.Folder.Descending = !folderPrimaryToggle.IsOn;
        }
        if (downloadsFilesOnly != null) item.Folder.FilesOnly = downloadsFilesOnly.IsOn;
        if (hideFolderName != null) item.Folder.HideFolderNameInGrid = hideFolderName.IsChecked == true;
        if (downloadsGridRows != null) item.Folder.GridRows = (int)Math.Round(downloadsGridRows.Value);
        if (downloadsGridColumns != null) item.Folder.GridColumns = (int)Math.Round(downloadsGridColumns.Value);
        if (preferenceKey != null) ItemPreferences.Remember(dock.Settings, item, preferenceKey);
        dock.ApplySettings();
        if (ModuleIconPresentation.IsModule(item)) dock.RefreshModuleSettings();
        appliedValues = CurrentValues();
        UpdateApplyState();
        if (close) Close();
    }
    private List<(int Size, byte[] Png)> ReadWindowIconFrames()
    {
        using var reader = new BinaryReader(File.OpenRead(windowIcon));
        if (reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1) throw new Exception("Window icon is not an ICO container");
        int count = reader.ReadUInt16(); var frames = new List<(int Size, byte[] Png)>();
        for (int i = 0; i < count; i++)
        {
            reader.BaseStream.Position = 6 + i * 16;
            int width = reader.ReadByte(); if (width == 0) width = 256;
            reader.BaseStream.Position += 7;
            int length = reader.ReadInt32(), offset = reader.ReadInt32(); reader.BaseStream.Position = offset;
            frames.Add((width, reader.ReadBytes(length)));
        }
        if (!new[] { 16, 20, 24, 32, 40, 48, 64, 256 }.All(size => frames.Any(f => f.Size == size))) throw new Exception("Missing native/DPI icon frames");
        return frames;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
