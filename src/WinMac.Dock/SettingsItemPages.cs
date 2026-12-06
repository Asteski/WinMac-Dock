using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinMac.Dock;

internal sealed partial class SettingsWindow
{
    private bool recycleSoundPreviewPlaying;
    private static readonly string ApplicationSortPath = Path.Combine(Log.DirectoryPath, "applications-sort.txt");
    private int applicationSortIndex = ReadApplicationPreference(ApplicationSortPath);

    private static int ReadApplicationPreference(string path)
    {
        try
        {
            if (File.Exists(path) && int.TryParse(File.ReadAllText(path), out int index)
                && index is >= 0 and <= 2) return index;
        }
        catch (Exception ex) { Log.Write(ex); }
        return 0;
    }
    private static readonly string[] ItemSettingsPages = ["Modules", "Folders", "Applications"];

    private static void AddItemSettingsNavigation(NavigationView nav)
    {
        var items = new NavigationViewItem { Content = L.Text("Dock items"), Icon = DockWindow.Glyph("\uE81E"), SelectsOnInvoked = false };
        foreach (var page in ItemSettingsPages)
            items.MenuItems.Add(new NavigationViewItem
            {
                Content = L.Text(page),
                Tag = page,
                Icon = DockWindow.Glyph(page switch
                {
                    "Modules" => "\uE950",
                    "Folders" => "\uE8B7",
                    "Applications" => "\uE74C",
                    _ => "\uE946"
                })
            });
        nav.MenuItems.Add(items);
    }

    private void EnsureItemSettingsPage(string page)
    {
        if (categories.ContainsKey(page)) return;
        categories[page] = new StackPanel { Spacing = 18, Padding = new Thickness(28, 4, 20, 28) };
        Grid? installed = null, system = null;
        var applicationCards = new List<(string Title, DockItem Item, Grid Group, UIElement Card)>();
        if (page == "Applications")
        {
            AddApplicationSort(applicationCards);
            installed = AddApplicationGroup("Installed apps", "\uE71D", expanded: false);
            system = AddApplicationGroup("System components", "\uE782", expanded: false);
        }

        foreach (var (title, item, key) in ItemSettingsCards(page))
        {
            var group = key == "fileexplorer" || (system != null && IsSystemApplication(item)) ? system : installed;
            AddItemCard(page, title, item, key, group);
            if (group != null) applicationCards.Add((title, item, group, group.Children.Last()));
        }
        if (page == "Modules") categories[page].Spacing = 4;
        if (page == "Applications" && applicationCards.Count > 0)
        {
            var filter = new AutoSuggestBox
            {
                PlaceholderText = L.Text("Search apps"), QueryIcon = new SymbolIcon(Symbol.Find),
                MaxWidth = 364, Height = 32, IsSuggestionListOpen = false
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(filter, L.Text("Search apps"));
            var searchRow = new Grid();
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 364 });
            searchRow.Children.Add(filter);
            categories[page].Children.Insert(0, searchRow);
            filter.TextChanged += (_, _) =>
            {
                foreach (var entry in applicationCards)
                    entry.Card.Visibility = entry.Title.Contains(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                foreach (var group in applicationCards.Select(c => c.Group).Distinct()) ArrangeApps(group);
                if (filter.Text.Trim().Length > 0)
                    foreach (var expander in categories[page].Children.OfType<Expander>()) expander.IsExpanded = true;
            };
        }
        SortApplicationCards(applicationCards);

        if (installed is { Children.Count: 0 })
            installed.Children.Add(new TextBlock { Text = L.Text("Pin an app to configure it here."), Margin = new Thickness(12) });
        if (page == "Folders" && categories[page].Children.Count == 0)
        {
            categories[page].Padding = new Thickness(24);
            categories[page].Children.Add(new TextBlock
            {
                Text = L.Text("No folders are currently pinned."),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    internal void RefreshModuleSettings()
    {
        foreach (var detail in itemDetails.Where(pair => pair.Value.Page == "Modules").Select(pair => pair.Key).ToList()) itemDetails.Remove(detail);
        categories.Remove("Modules");
        if (selectedCategory == "Modules") ShowCategory(selectedCategory);
    }

    private enum AppView { List, Grid, Tile }
    private static readonly string ApplicationViewPath = Path.Combine(Log.DirectoryPath, "applications-view.txt");
    private AppView applicationView = (AppView)ReadApplicationPreference(ApplicationViewPath);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, Action> appLayouts = new();

    private void ArrangeApps(Grid group)
    {
        var visible = group.Children.Where(child => child.Visibility == Visibility.Visible).ToArray();
        double minimum = applicationView == AppView.Grid ? 148 : 224;
        int columns = applicationView == AppView.List ? 1 : Math.Clamp((int)((group.ActualWidth + group.ColumnSpacing) / (minimum + group.ColumnSpacing)), 1, Math.Max(1, visible.Length));
        while (group.ColumnDefinitions.Count < columns) group.ColumnDefinitions.Add(new ColumnDefinition());
        while (group.ColumnDefinitions.Count > columns) group.ColumnDefinitions.RemoveAt(group.ColumnDefinitions.Count - 1);
        int rows = (visible.Length + columns - 1) / columns;
        while (group.RowDefinitions.Count < rows) group.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (group.RowDefinitions.Count > rows) group.RowDefinitions.RemoveAt(group.RowDefinitions.Count - 1);
        for (int i = 0; i < visible.Length; i++)
        {
            Grid.SetRow((FrameworkElement)visible[i], i / columns);
            Grid.SetColumn((FrameworkElement)visible[i], i % columns);
        }
    }

    private void AddApplicationSort(List<(string Title, DockItem Item, Grid Group, UIElement Card)> cards)
    {
        var sort = new ComboBox
        {
            ItemsSource = new[] { L.Text("Name (A to Z)"),L.Text("Name (Z to A)"),L.Text("Date installed") },
            SelectedIndex = applicationSortIndex
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sort, L.Text("Sort by"));
        ToolTipService.SetToolTip(sort, L.Text("Date installed uses the package install date or the executable creation date when available."));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var glyph = DockWindow.Glyph("\uE8CB");
        glyph.FontSize = 12;
        glyph.Opacity = .65;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(glyph);
        row.Children.Add(new TextBlock { Text = L.Text("Sort by:"), Opacity = .65, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(sort);
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition());
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(row);
        var views = new StackPanel { Orientation = Orientation.Horizontal };
        var frame = new Border
        {
            Child = views, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(frame, 1);
        var defaultFrameBrush = frame.Background;
        var lightFrameBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 238, 238, 238));
        void SetFrameBackground() => frame.Background = frame.ActualTheme == ElementTheme.Light && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
            ? lightFrameBrush : defaultFrameBrush;
        frame.Loaded += (_, _) => SetFrameBackground();
        frame.ActualThemeChanged += (_, _) => SetFrameBackground();
        toolbar.Children.Add(frame);
        var markers = new Dictionary<AppView, Border>();
        foreach (var (mode, symbol) in new[] { (AppView.List, "\uEA37"), (AppView.Grid, "\uF0E2"), (AppView.Tile, "\uE80A") })
        {
            var icon = DockWindow.Glyph(symbol);
            icon.FontSize = 14;
            var face = new Grid { Width = 27, Height = 28 };
            face.Children.Add(icon);
            var marker = new Border { Width = 6, Height = 3, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
                Visibility = applicationView == mode ? Visibility.Visible : Visibility.Collapsed };
            markers.Add(mode, marker);
            face.Children.Add(marker);
            var button = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
            {
                Content = face, Tag = mode, Width = 29, MinWidth = 0, Height = 30, MinHeight = 0,
                Padding = new Thickness(0), BorderThickness = new Thickness(1), IsChecked = applicationView == mode
            };
            var transparent = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Resources["ToggleButtonBorderBrush"] = transparent;
            button.Resources["ToggleButtonBorderBrushChecked"] = Application.Current.Resources["ControlStrokeColorDefaultBrush"];
            button.Resources["ToggleButtonBorderBrushCheckedPointerOver"] = Application.Current.Resources["ControlStrokeColorDefaultBrush"];
            button.Resources["ToggleButtonBackground"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Resources["ToggleButtonBackgroundChecked"] = Application.Current.Resources["ControlFillColorDefaultBrush"];
            button.Resources["ToggleButtonForegroundChecked"] = Application.Current.Resources["TextFillColorPrimaryBrush"];
            button.Resources["ToggleButtonBackgroundPointerOver"] = transparent;
            button.Resources["ToggleButtonBorderBrushPointerOver"] = transparent;
            button.Resources["ToggleButtonForegroundPointerOver"] = Application.Current.Resources["TextFillColorPrimaryBrush"];
            button.Resources["ToggleButtonBackgroundCheckedPointerOver"] = button.Resources["ToggleButtonBackgroundChecked"];
            button.Resources["ToggleButtonForegroundCheckedPointerOver"] = button.Resources["ToggleButtonForegroundChecked"];
            string label = L.Format($"{L.Text(mode.ToString())} view");
            ToolTipService.SetToolTip(button, L.Text(label));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.Text(label));
            button.Click += (_, _) =>
            {
                applicationView = mode;
                foreach (var pair in markers) pair.Value.Visibility = pair.Key == mode ? Visibility.Visible : Visibility.Collapsed;
                try
                {
                    Directory.CreateDirectory(Log.DirectoryPath);
                    File.WriteAllText(ApplicationViewPath, ((int)mode).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (Exception ex) { Log.Write(ex); }
                foreach (var selector in views.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>())
                    selector.IsChecked = Equals(selector.Tag, mode);
                foreach (var entry in cards)
                    if (appLayouts.TryGetValue(entry.Card, out var update)) update();
                foreach (var group in cards.Select(c => c.Group).Distinct()) ArrangeApps(group);
            };
            views.Children.Add(button);
        }
        categories["Applications"].Children.Add(toolbar);
        sort.SelectionChanged += (_, _) =>
        {
            if (sort.SelectedIndex < 0) return;
            applicationSortIndex = sort.SelectedIndex;
            try
            {
                Directory.CreateDirectory(Log.DirectoryPath);
                File.WriteAllText(ApplicationSortPath, applicationSortIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception ex) { Log.Write(ex); }
            SortApplicationCards(cards);
        };
    }

    private void SortApplicationCards(List<(string Title, DockItem Item, Grid Group, UIElement Card)> cards)
    {
        var dates = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        if (applicationSortIndex == 2 && cards.Any(card => card.Item.AppUserModelId.Contains('!')))
        {
            try
            {
                foreach (var package in new Windows.Management.Deployment.PackageManager().FindPackagesForUser(""))
                    dates.TryAdd(package.Id.FamilyName, package.InstalledDate);
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        DateTimeOffset InstallDate(DockItem item)
        {
            int separator = item.AppUserModelId.IndexOf('!');
            if (separator > 0 && dates.TryGetValue(item.AppUserModelId[..separator], out var date)) return date;
            var path = Environment.ExpandEnvironmentVariables(string.IsNullOrEmpty(item.ExecutablePath) ? item.Target : item.ExecutablePath);
            return File.Exists(path) ? File.GetCreationTimeUtc(path) : DateTimeOffset.MinValue;
        }

        foreach (var group in cards.GroupBy(card => card.Group))
        {
            var ordered = applicationSortIndex switch
            {
                1 => group.OrderByDescending(card => card.Title, StringComparer.CurrentCultureIgnoreCase),
                2 => group.OrderByDescending(card => InstallDate(card.Item)).ThenBy(card => card.Title, StringComparer.CurrentCultureIgnoreCase),
                _ => group.OrderBy(card => card.Title, StringComparer.CurrentCultureIgnoreCase)
            };
            var children = group.Key.Children;
            children.Clear();
            foreach (var card in ordered) children.Add(card.Card);
            ArrangeApps(group.Key);
        }
    }

    private IEnumerable<(string Title, DockItem Item, string? Key)> ItemSettingsCards(string page)
    {
        switch (page)
        {
            case "Modules":
                yield return Special("Downloads", "downloads", DockWindow.IsDownloads);
                yield return Special("Recycle Bin", "recyclebin", item => item.Kind == ItemKind.RecycleBin);
                yield return Special("Start menu", "start", item => item.Kind == ItemKind.StartMenu);
                yield return Special("Task view", "taskview", item => item.Kind == ItemKind.TaskView, ItemKind.TaskView);
                yield return Special("Search", "search", item => item.Kind == ItemKind.Search, ItemKind.Search);
                yield break;
            case "Applications":
                yield return Special("File Explorer", "fileexplorer", DockWindow.IsFileExplorer);
                yield return Special("Snipping Tool", "snippingtool", ShellService.IsSnippingTool);
                break;
        }

        var kind = page == "Folders" ? ItemKind.Folder : ItemKind.Application;
        foreach (var item in dock.Settings.Items)
            if (item.Kind == kind && (page != "Applications" || !IsWsl(item)) && !item.IsAutoUsbPin && !item.IsDownloadedPin
                && !DockWindow.IsDownloads(item) && !DockWindow.IsFileExplorer(item) && !ShellService.IsSnippingTool(item))
                yield return (ShellService.IsMicrosoftStore(item) ? "Store" : page == "Applications" ? ApplicationSettingsName(item) : item.Name, item, null);
    }

    private List<DockItem>? settingsInstalledApps;
    private string ApplicationSettingsName(DockItem item)
    {
        if (ShellService.IsTaskManager(item)) return "Task Manager";
        if (ShellService.IsXbox(item)) return "Xbox";
        if (ShellService.IsSystemSettings(item)) return "System Settings";
        try
        {
            settingsInstalledApps ??= ShellService.InstalledApps();
            var registered = settingsInstalledApps.FirstOrDefault(app =>
                !string.IsNullOrWhiteSpace(item.AppUserModelId) && string.Equals(app.AppUserModelId, item.AppUserModelId, StringComparison.OrdinalIgnoreCase));
            if (registered != null) return registered.Name;
            string path = string.IsNullOrWhiteSpace(item.ExecutablePath) ? item.Target : item.ExecutablePath;
            // Frame-host metadata describes Windows' container, not the hosted app.
            if (System.IO.Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return item.Name;
            if (System.IO.File.Exists(path) && System.IO.Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription;
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName;
                return System.IO.Path.GetFileNameWithoutExtension(path);
            }
        }
        catch { }
        return item.Name;
    }

    private IEnumerable<(string Label, AutomaticPinStyle Style)> PinIndicatorOptions(DockItem item, string? key)
    {
        if (key == "downloads") yield return ("Download", dock.Settings.DownloadIndicator);
        if (key == "fileexplorer") yield return ("Drive", dock.Settings.DriveIndicator);
        if (ShellService.IsSnippingTool(item))
        {
            yield return ("Screenshot", dock.Settings.ScreenshotIndicator);
            yield return ("Screen recording", dock.Settings.RecordingIndicator);
        }
    }

    private const string SettingsIconFont = "ms-appx:///assets/fonts/SettingsIcons.ttf#Settings Fluent Icons";

    private IEnumerable<SearchResult> ItemSearchRows(string page)
    {
        EnsureItemSettingsPage(page);
        if (page != "Modules")
            foreach (var result in SearchRows(page, categories[page])) yield return result;
        foreach (var (detail, owner) in itemDetails)
        {
            if (owner.Page != page || !ReferenceEquals(owner.Category, categories[page])) continue;
            if (page == "Modules")
                yield return new SearchResult(page, owner.Title, detail) { OpenDetail = owner.Open };
            foreach (var result in SearchRows(page, detail))
                yield return result with { OpenDetail = owner.Open, DetailTitle = owner.Title };
        }
    }

    private static IEnumerable<(string Label, AdditionalCommandsVisibility Value, Action<AdditionalCommandsVisibility> Set)> CommandSettings(DockItem item, string? key)
    {
        if (key == "fileexplorer")
        {
            yield return ("Recent items", item.ExplorerRecentCommands, value => item.ExplorerRecentCommands = value);
            yield return ("Pinned", item.ExplorerPinnedCommands, value => item.ExplorerPinnedCommands = value);
        }
        else if (ShellService.IsMicrosoftEdge(item))
        {
            yield return ("Favorites", item.EdgeFavoritesCommands, value => item.EdgeFavoritesCommands = value);
            yield return ("Workspaces", item.EdgeWorkspacesCommands, value => item.EdgeWorkspacesCommands = value);
            yield return ("Profiles", item.EdgeProfilesCommands, value => item.EdgeProfilesCommands = value);
        }
        else if (ShellService.IsXbox(item))
        {
            yield return ("Categories", item.AdditionalCommands, value => item.AdditionalCommands = value);
            yield return ("Games", item.XboxGamesCommands, value => item.XboxGamesCommands = value);
        }
        else if (ShellService.IsSnippingTool(item))
        {
            yield return ("Tasks", item.AdditionalCommands, value => item.AdditionalCommands = value);
            yield return ("Folders", item.Snipping.FoldersCommands, value => item.Snipping.FoldersCommands = value);
        }
        else if (ShellService.IsTerminal(item))
            yield return ("Profiles", item.AdditionalCommands, value => item.AdditionalCommands = value);
        else if (ShellService.IsSystemSettings(item) || ShellService.IsMicrosoftStore(item))
            yield return ("Additional commands", item.AdditionalCommands, value => item.AdditionalCommands = value);
    }

    private Grid AddApplicationGroup(string title, string glyph, bool expanded)
    {
        var cards = new Grid { ColumnSpacing = 8, RowSpacing = 4 };
        cards.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) ArrangeApps(cards); };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var icon = DockWindow.Glyph(glyph);
        if (title == "System components") icon.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(SettingsIconFont);
        header.Children.Add(icon);
        header.Children.Add(new TextBlock { Text = L.Text(title), VerticalAlignment = VerticalAlignment.Center });
        var group = new Expander
        {
            Header = header,
            Content = cards,
            IsExpanded = expanded,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        categories["Applications"].Children.Add(group);
        return cards;
    }

    private static bool IsSystemApplication(DockItem item) =>
        ShellService.IsSystemSettings(item) || ShellService.IsTaskManager(item)
        || ShellService.IsMicrosoftEdge(item)
        || ShellService.IsMicrosoftStore(item) || ShellService.IsXbox(item) || ShellService.IsSnippingTool(item) || ShellService.IsTerminal(item) || IsWsl(item)
        || IsUnderWindows(item.ExecutablePath) || IsUnderWindows(item.Target);

    private static FontIcon SystemApplicationGlyph(DockItem item)
    {
        if (DockWindow.IsFileExplorer(item)) return DockWindow.Glyph("\uEC50");
        if (ShellService.IsSystemSettings(item)) return DockWindow.Glyph("\uE713");
        if (ShellService.IsTaskManager(item)) return DockWindow.Glyph("\uF120");
        if (ShellService.IsMicrosoftEdge(item))
            return new FontIcon { Glyph = "\uE3AA", FontSize = 16, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(SettingsIconFont) };
        if (ShellService.IsMicrosoftStore(item))
            return new FontIcon { Glyph = "\uEA96", FontSize = 16, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("ms-appx:///assets/fonts/StoreIcons.ttf#Store Fluent Icons") };
        if (ShellService.IsXbox(item))
            return new FontIcon { Glyph = "\uE3E3", FontSize = 16, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("ms-appx:///assets/fonts/XboxFluent.ttf#Xbox Fluent") };
        if (ShellService.IsSnippingTool(item))
            return new FontIcon { Glyph = "\uF406", FontSize = 16, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("ms-appx:///assets/fonts/SnSkFluent.ttf#Snip and Sketch Fluent Icons") };
        if (ShellService.IsTerminal(item) || IsWsl(item))
        {
            var terminal = DockWindow.Glyph("\uF1FD");
            terminal.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(SettingsIconFont);
            return terminal;
        }
        return DockWindow.Glyph("\uE74C");
    }

    private static bool IsWsl(DockItem item) =>
        string.Equals(Path.GetFileName(item.ExecutablePath), "wsl.exe", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Path.GetFileName(item.Target), "wsl.exe", StringComparison.OrdinalIgnoreCase)
        || item.AppUserModelId.StartsWith("MicrosoftCorporationII.WindowsSubsystemForLinux_", StringComparison.OrdinalIgnoreCase)
        || item.Target.StartsWith(@"shell:AppsFolder\MicrosoftCorporationII.WindowsSubsystemForLinux_", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnderWindows(string path)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length == 0 || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            return Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(windows) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
    }

    private (string Title, DockItem Item, string Key) Special(string title, string key, Func<DockItem, bool> matches, ItemKind? kind = null)
    {
        var item = dock.Settings.Items.FirstOrDefault(matches);
        if (item == null)
        {
            var defaults = kind is { } moduleKind ? new DockItem { Kind = moduleKind, Name = title }
                : DockWindow.DefaultSpecialItem(key);
            item = ItemPreferences.Restore(dock.Settings, defaults, key) ?? defaults;
        }
        return (title, item, key);
    }

    internal static string? AdvancedKey(DockItem item) => DockWindow.IsDownloads(item) ? "downloads"
        : item.Kind == ItemKind.RecycleBin ? "recyclebin" : DockWindow.IsFileExplorer(item) ? "fileexplorer"
        : ShellService.IsSnippingTool(item) ? "snippingtool" : null;

    private readonly Dictionary<StackPanel, (string Page, StackPanel Category, Action Open, string Title)> itemDetails = new();

    private void OpenDetailFor(FrameworkElement element)
    {
        for (FrameworkElement? current = element; current != null; current = current.Parent as FrameworkElement)
            if (current is StackPanel detail && itemDetails.TryGetValue(detail, out var item)) { item.Open(); return; }
    }

    private readonly Dictionary<string, (FrameworkElement Advanced, Expander? Parent)> advancedItems = new();

    private readonly Dictionary<string, Action> moduleDetails = new();

    internal void ShowAdvancedItem(string key)
    {
        string page = key is "downloads" or "recyclebin" ? "Modules" : "Applications";
        var destination = settingsNavigation?.MenuItems.OfType<NavigationViewItem>()
            .SelectMany(parent => parent.MenuItems.OfType<NavigationViewItem>().Select(child => (parent, child)))
            .FirstOrDefault(pair => Equals(pair.child.Tag, page));
        if (destination is not { } target || target.child == null) return;
        target.parent.IsExpanded = true;
        settingsNavigation!.SelectedItem = target.child;
        EnsureItemSettingsPage(page);
        if (categories[page].Children.FirstOrDefault() is TextBox filter) filter.Text = "";
        if (page == "Modules" && moduleDetails.TryGetValue(key, out var openModule)) { openModule(); return; }
        if (!advancedItems.TryGetValue(key, out var item)) return;
        if (item.Parent != null) item.Parent.IsExpanded = true;
        OpenDetailFor(item.Advanced);
        DispatcherQueue.TryEnqueue(() => { categoryScroll.UpdateLayout(); item.Advanced.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 }); });
    }

    private void AddItemCard(string page, string title, DockItem item, string? key, Panel? destination = null)
    {
        var container = destination ?? categories[page];
        var section = new StackPanel { Spacing = 6 };
        var properties = new Button();
        var actionLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var actionGlyph = DockWindow.Glyph("\uE90F");
        actionGlyph.FontSize = 14;
        actionLabel.Children.Add(actionGlyph);
        actionLabel.Children.Add(new TextBlock { Text = L.Text("Properties") });
        properties.Content = actionLabel;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(properties, L.Format($"{title} properties"));
        var row = SettingRow(title, properties);
        if (page == "Folders") AddSettingDescription(row, new TextBlock { Text = item.Target });
        properties.Width = double.NaN;
        properties.Padding = new Thickness(12, 3, 12, 3);
        row.Padding = new Thickness(12, 6, 12, 6);
        var glyph = key switch
        {
            "downloads" => DockWindow.Glyph("\uE896"), "recyclebin" => DockWindow.Glyph("\uE74D"),
            "start" => DockWindow.Glyph("\uE8FC"), "search" => DockWindow.Glyph("\uE721"),
            "taskview" => DockWindow.Glyph("\uE7C4"), _ => page == "Folders" ? DockWindow.Glyph("\uE8B7") : SystemApplicationGlyph(item)
        };
        var labels = (StackPanel)row.Children[0];
        row.Children.Remove(labels);
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        bool systemComponent = page == "Applications" && (key == "fileexplorer" || IsSystemApplication(item));
        Image? appIcon = null;
        async void RefreshAppIcon()
        {
            if (appIcon?.XamlRoot == null || appIcon.Visibility != Visibility.Visible) return;
            try
            {
                string path = IconService.PathFor(item);
                var source = await IconService.Load(path, imageFile: !string.IsNullOrEmpty(IconService.CustomPathFor(item)),
                    requestedPixels: IconRaster.Pixels(appIcon.Width, appIcon.XamlRoot.RasterizationScale));
                if (path == IconService.PathFor(item)) appIcon.Source = source;
            }
            catch (Exception ex) { Log.Write(ex); }
        }
        if (page == "Applications")
        {
            appIcon = new Image { Width = 16, Height = 16 };
            appIcon.Loaded += (_, _) => RefreshAppIcon();
            appIcon.ActualThemeChanged += (_, _) => RefreshAppIcon();
            caption.Children.Add(appIcon);
            if (systemComponent) caption.Children.Add(glyph);
        }
        else caption.Children.Add(glyph);
        caption.Children.Add(labels);
        row.Children.Add(caption);
        var open = (Border)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Background="{ThemeResource CardBackgroundFillColorDefaultBrush}"
                    BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
                    BorderThickness="1" CornerRadius="4"/>
            """);
        open.Child = row;


        section.Tag = row;
        section.Children.Add(open);
        container.Children.Add(section);
        void RegisterAppLayout(FrameworkElement action)
        {
            if (page != "Applications") return;
            for (int i = 0; i < 4; i++) row.RowDefinitions.Add(new RowDefinition());
            void Update()
            {
                bool grid = applicationView == AppView.Grid;
                bool list = applicationView == AppView.List;
                double size = grid ? 48 : 16;
                if (appIcon != null)
                {
                    appIcon.Visibility = systemComponent && !grid ? Visibility.Collapsed : Visibility.Visible;
                    glyph.Visibility = systemComponent && !grid ? Visibility.Visible : Visibility.Collapsed;
                    glyph.FontSize = size;
                    appIcon.Width = appIcon.Height = size;
                    RefreshAppIcon();
                }
                else glyph.FontSize = size;
                caption.Orientation = grid ? Orientation.Vertical : Orientation.Horizontal;
                caption.Spacing = grid ? 8 : 10;
                caption.HorizontalAlignment = grid ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                var text = (TextBlock)Microsoft.UI.Xaml.Automation.AutomationProperties.GetLabeledBy(row);
                text.MaxWidth = grid ? 130 : list ? double.PositiveInfinity : 128;
                text.MaxLines = 1;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTipService.SetToolTip(caption, L.Text(title));
                row.RowDefinitions[0].Height = row.RowDefinitions[3].Height = new GridLength(1, GridUnitType.Star);
                row.RowDefinitions[1].Height = row.RowDefinitions[2].Height = GridLength.Auto;
                Grid.SetRow(caption, 1);
                caption.VerticalAlignment = VerticalAlignment.Center;
                text.TextAlignment = grid ? TextAlignment.Center : TextAlignment.Left;
                Grid.SetColumnSpan(caption, grid ? 2 : 1);
                Grid.SetColumn(action, grid ? 0 : 1);
                Grid.SetColumnSpan(action, grid ? 2 : 1);
                Grid.SetRow(action, grid ? 2 : 1);
                action.VerticalAlignment = VerticalAlignment.Center;
                action.Visibility = grid && !ReferenceEquals(action, properties) ? Visibility.Collapsed : Visibility.Visible;
                action.HorizontalAlignment = grid ? HorizontalAlignment.Center : HorizontalAlignment.Right;
                action.Margin = grid ? new Thickness(0, 8, 0, 0) : new Thickness(0);
                row.MinHeight = grid ? 136 : 40;
                row.ColumnSpacing = list ? 20 : 6;
                if (action == properties) actionLabel.Children[1].Visibility = applicationView == AppView.Tile ? Visibility.Collapsed : Visibility.Visible;
            }
            appLayouts.Add(section, Update);
            Update();
        }

        if (page != "Modules" && (page != "Applications" || key != "fileexplorer" && !IsSystemApplication(item)))
        {
            void OpenProperties()
            {
                var editor = dock.EditItem(item, key);
                if (appIcon != null) editor.Closed += (_, _) => RefreshAppIcon();
            }
            RegisterAppLayout(properties);
            properties.Click += (_, _) => OpenProperties();
            row.Tapped += (_, e) => { if (!e.Handled) OpenProperties(); };
            return;
        }
        var detail = new StackPanel { Padding = categories[page].Padding, Spacing = 18 };
        var backLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var backGlyph = DockWindow.Glyph("\uE72B");
        backGlyph.FontSize = 12;
        backLabel.Children.Add(backGlyph);
        backLabel.Children.Add(new TextBlock { Text = L.Text("Go back") });
        var back = new Button { Content = backLabel, HorizontalAlignment = HorizontalAlignment.Left };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(back, L.Text("Go back"));
        double offset = 0;
        void OpenDetail()
        {
            if (ReferenceEquals(categoryScroll.Content, detail)) return;
            detailBackAction = BackToItems;
            offset = categoryScroll.VerticalOffset;
            detailBackHost.Content = back;
            detailBackHost.Visibility = Visibility.Visible;
            categoryTitle.Text = L.Text(title);
            categoryDescription.Visibility = Visibility.Collapsed;
            categoryScroll.Content = detail;
            categoryScroll.ChangeView(null, 0, null, true);
        }

        void BackToItems() { ShowCategory(page); categoryScroll.UpdateLayout(); categoryScroll.ChangeView(null, offset, null, true); }
        back.Click += (_, _) => BackToItems();
        if (page == "Modules" && key != null) moduleDetails[key] = OpenDetail;
        itemDetails[detail] = (page, categories[page], OpenDetail, title);
        row.Children.Remove(properties);
        row.Children.Remove(caption);
        var chevron = DockWindow.Glyph("\uE76C");
        chevron.FontSize = 12;
        Grid.SetColumn(chevron, 1);
        row.Children.Add(chevron);
        row.Children.Add(caption);
        open.Child = null;
        var configure = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(configure, L.Text(title));
        configure.Resources["ButtonBackground"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        configure.BorderThickness = new Thickness(0);
        configure.CornerRadius = open.CornerRadius;
        open.Child = configure;
        if (page == "Modules")
        {
            open.MinHeight = 68;
            configure.VerticalAlignment = VerticalAlignment.Stretch;
            configure.CornerRadius = new CornerRadius(4);
            open.CornerRadius = configure.CornerRadius;
            open.BorderThickness = new Thickness(1);
            row.Padding = new Thickness(17, 10, 17, 10);
            row.Children.Remove(caption);
            caption.Children.Clear();
            row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnSpacing = 16;
            Grid.SetColumn(labels, 1);
            Grid.SetColumn(chevron, 2);
            glyph.FontSize = 20;
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(glyph);
            row.Children.Add(labels);
            labels.Spacing = 2;
            labels.Children.Add(new TextBlock
            {
                Text = key switch
                {
                    "downloads" => L.Text("Folder flyout, automatic pinning, download indicator"),                    "recyclebin" => L.Text("Empty confirmation, sounds, empty and full icons"),                    "start" => L.Text("Icon style, colours, animation"),                    "taskview" => L.Text("Task view icon and animation"),                    _ => L.Text("Modern Search, custom icon, animation")
                },
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap
            });
            section.Tag = configure;
            configure.Tag = title;
        }
        RegisterAppLayout(chevron);
        configure.Click += (_, _) => OpenDetail();

        var body = new StackPanel();
        var currentGroup = detail;
        var currentCard = open;
        bool hasAdvancedSection = false;
        void Group(string name, bool advanced = true)
        {
            body = new StackPanel { Padding = new Thickness(20, 0, 20, 0) };
            var group = CreateSettingsSection(name, body, out currentCard);
            currentGroup = group;
            detail.Children.Add(group);
            if (advanced && !hasAdvancedSection && AdvancedKey(item) is string advancedKey)
            {
                advancedItems[advancedKey] = (group, categories[page].Children.OfType<Expander>().FirstOrDefault(e => ReferenceEquals(e.Content, container)));
                hasAdvancedSection = true;
            }
        }

        void SplitCard()
        {
            currentGroup.Spacing = 4;
            if (currentGroup.Children[0] is FrameworkElement heading) heading.Margin = new Thickness(0, 0, 0, 4);
            body = new StackPanel { Padding = body.Padding };
            currentGroup.Children.Add(new Border
            {
                Background = currentCard.Background, BorderBrush = currentCard.BorderBrush,
                BorderThickness = currentCard.BorderThickness, CornerRadius = currentCard.CornerRadius, Child = body
            });
        }

        void AddCardRow(string label, FrameworkElement control)
        {
            var row = SettingRow(label, control);
            ApplyCardRowLayout(row, body.Children.Count > 0);
            body.Children.Add(row);
        }

        void Changed()
        {
            if (key != null) ItemPreferences.Remember(dock.Settings, item, key);
            PreviewSettings();
        }

        ToggleSwitch Toggle(string label, bool initial, Action<bool> set)
        {
            var toggle = new ToggleSwitch { IsOn = initial };
            toggle.Toggled += (_, _) => { set(toggle.IsOn); Changed(); };
            AddCardRow(label, toggle);
            return toggle;
        }

        void Sound(string label, string path, Action<string> set, bool empty)
        {
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis };
            var reset = new Button { Content = L.Text("Reset") };
            var browse = new Button { Content = L.Text("Browse...") };

            void Update(string value)
            {
                name.Text = value.Length == 0 ? L.Text("Default") : Path.GetFileName(value);
                ToolTipService.SetToolTip(name, value.Length == 0 ? null : value);
                reset.IsEnabled = value.Length > 0;
            }

            void SetVolume(int percent)
            {
                if (empty) item.RecycleEmptySoundVolumePercent = percent;
                else item.RecycleDropSoundVolumePercent = percent;
            }

            void Assign(string value)
            {
                if (!string.Equals(path, value, StringComparison.OrdinalIgnoreCase))
                    SetVolume(DockItem.DefaultRecycleSoundVolumePercent);
                path = value;
                set(value);
                Update(value);
                Changed();
            }

            Update(path);
            reset.Click += (_, _) => Assign("");
            browse.Click += (_, _) => dock.TryAction(() =>
            {
                var selected = DockFileDialog.PickFile(WinRT.Interop.WindowNative.GetWindowHandle(this), audioOnly: true);
                if (selected == null) return;
                if (!string.Equals(Path.GetExtension(selected), ".mp3", StringComparison.OrdinalIgnoreCase))
                {
                    using var player = new System.Media.SoundPlayer(selected);
                    player.Load();
                }
                Assign(selected);
            });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(name);
            actions.Children.Add(reset);
            var preview = new Button { Content = new FontIcon { Glyph = "\uE768", FontSize = 14 } };
            ToolTipService.SetToolTip(preview, L.Text("Play sound preview"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, L.Format($"Preview {label}"));
            preview.Click += async (_, _) =>
            {
                if (recycleSoundPreviewPlaying) return;
                recycleSoundPreviewPlaying = true;
                preview.IsEnabled = false;
                try
                {
                    bool played = await ShellService.PlayRecycleSoundAsync(empty, item.RecycleSoundVolume(empty), path);
                    if (!played && body.XamlRoot != null)
                        await new ContentDialog { Title = L.Text("Cannot play sound"), Content = L.Text("Check that the WAV or MP3 file is available and valid."), CloseButtonText = L.Text("OK"), XamlRoot = body.XamlRoot }.ShowAsync();
                }
                catch (Exception ex) { Log.Write(ex); }
                finally
                {
                    recycleSoundPreviewPlaying = false;
                    preview.IsEnabled = true;
                }
            };
            actions.Children.Add(preview);
            var slider = new Slider { Minimum = 0, Maximum = DockItem.MaxRecycleSoundVolumePercent, StepFrequency = 1, Width = 200 };
            var volumeLabel = new TextBlock();
            var volumePanel = new StackPanel { Spacing = 8 };
            volumePanel.Children.Add(volumeLabel);
            volumePanel.Children.Add(slider);
            var volumeFlyout = new Flyout { Content = volumePanel };
            var volume = new Button { Content = new FontIcon { Glyph = "\uE767", FontSize = 16 }, Flyout = volumeFlyout };
            ToolTipService.SetToolTip(volume, L.Format($"{label} volume"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(volume, L.Format($"{label} volume"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, L.Format($"{label} volume (percent)"));
            bool syncingVolume = false;
            volumeFlyout.Opening += (_, _) =>
            {
                syncingVolume = true;
                slider.Value = item.RecycleSoundVolume(empty);
                volumeLabel.Text = L.Format($"{item.RecycleSoundVolume(empty)}%");
                syncingVolume = false;
            };
            slider.ValueChanged += (_, _) =>
            {
                if (syncingVolume) return;
                SetVolume((int)Math.Round(slider.Value));
                volumeLabel.Text = L.Format($"{item.RecycleSoundVolume(empty)}%");
                Changed();
            };
            actions.Children.Add(volume);
            actions.Children.Add(browse);
            AddCardRow(label, actions);
        }

        if (key == "recyclebin")
        {
            var confirm = new ToggleSwitch { IsOn = item.ConfirmRecycleBinEmpty };
            confirm.Toggled += (_, _) => { item.ConfirmRecycleBinEmpty = confirm.IsOn; Changed(); };
            Group("Behaviour", advanced: false);
            AddCardRow("Confirm before emptying", confirm);
            Group("Sounds");
            Toggle("Play sounds", item.PlayRecycleBinSounds, value => item.PlayRecycleBinSounds = value);
            Sound("Move to Recycle Bin sound", item.RecycleDropSoundPath, path => item.RecycleDropSoundPath = path, empty: false);
            Sound("Empty Recycle Bin sound", item.RecycleEmptySoundPath, path => item.RecycleEmptySoundPath = path, empty: true);
        }
        if (key == "fileexplorer")
        {
            Group("Recent items");
            Toggle("Show recent files", item.ShowRecentFiles, value => item.ShowRecentFiles = value);
            Toggle("Show recent folders", item.ShowRecentFolders, value => item.ShowRecentFolders = value);
            void RecentLimit(string label, int value, Action<int> set)
            {
                var limit = new NumberBox { Minimum = 1, Maximum = 10, Value = Math.Clamp(value, 1, 10), SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
                limit.ValueChanged += (_, e) =>
                {
                    if (!double.IsFinite(e.NewValue)) return;
                    set((int)Math.Clamp(Math.Round(e.NewValue), 1, 10));
                    Changed();
                };
                AddCardRow(label, limit);
            }
            RecentLimit("Maximum recent files", item.RecentFileLimit, value => item.RecentFileLimit = value);
            RecentLimit("Maximum recent folders", item.RecentFolderLimit, value => item.RecentFolderLimit = value);
            Group("Connected drives");
            Toggle("Automatically pin connected drives", item.PinUsbDrives, value => item.PinUsbDrives = value);
        }
        if (key == "snippingtool")
        {
            Group("New captures");
            Toggle("Pin new screenshots and screen recordings", item.Snipping.PinNewCaptures, value => item.Snipping.PinNewCaptures = value);
            var limit = new NumberBox { Value = item.Snipping.PinLimit, Minimum = 1, Maximum = 9, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
            limit.ValueChanged += (_, e) => { if (double.IsFinite(e.NewValue)) { item.Snipping.PinLimit = (int)Math.Clamp(Math.Round(e.NewValue), 1, 9); Changed(); } };
            AddCardRow("Maximum capture pins", limit);
            Toggle("Unpin captures after opening", item.Snipping.UnpinAfterOpening, value => item.Snipping.UnpinAfterOpening = value);
        }
        if (key == "downloads")
        {
            var target = new TextBox { Text = item.Target };
            var browse = new Button { Content = L.Text("Browse\u2026") };
            var targetRow = new Grid { Tag = "Target", ColumnSpacing = 6 };
            targetRow.ColumnDefinitions.Add(new ColumnDefinition());
            targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(browse, 1);
            targetRow.Children.Add(target);
            targetRow.Children.Add(browse);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(target, L.Text("Target"));
            void SetTarget(string path)
            {
                if (!string.IsNullOrWhiteSpace(path) && item.Target != path.Trim()) { item.Target = path.Trim(); Changed(); }
                target.Text = item.Target;
            }
            target.LostFocus += (_, _) => SetTarget(target.Text);
            browse.Click += (_, _) => dock.TryAction(() => { if (DockFileDialog.PickFolder(WinRT.Interop.WindowNative.GetWindowHandle(this)) is string path) SetTarget(path); });
            Group("Folder location", advanced: false);
            ApplyCardRowLayout(targetRow, false);
            body.Children.Add(targetRow);
            Group("Folder flyout");
            void Choice(string label, string[] options, int index, Action<int> set)
            {
                var choice = new ComboBox { ItemsSource = options.Select(L.Text).ToArray(), SelectedIndex = index };
                choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) { set(choice.SelectedIndex); Changed(); } };
                AddCardRow(label, choice);
            }
            var views = DockWindow.FolderViewChoices(item);
            Choice("Show content as", views.Select(v => v.ToString()).ToArray(), Array.IndexOf(views, item.Folder.View), i => item.Folder.View = views[i]);
            Choice("Sort by", ["Name", "Size", "Date modified", "Date created", "Type"], (int)item.Folder.Sort, i => item.Folder.Sort = (FolderSort)i);
            Choice("Display as", ["Folder", "Stack"], item.ShowThumbnail || item.Folder.StackIcon ? 1 : 0, i => { item.ShowThumbnail = i == 1; item.Folder.StackIcon = false; });
            Toggle("Show Open Downloads in Fan view", item.Folder.ShowFanOpenDownloads, value => item.Folder.ShowFanOpenDownloads = value);
            Toggle("Show Downloads folder beneath the stack", item.Folder.ShowDownloadsIconUnderStack, value => item.Folder.ShowDownloadsIconUnderStack = value);
            SplitCard();
            foreach (bool rows in new[] { true, false })
            {
                string label = rows ? "Grid rows" : "Grid columns";
                var slider = ItemPropertiesWindow.GridSizeSlider(label, rows ? item.Folder.GridRows : item.Folder.GridColumns);
                slider.Header = null;
                slider.ValueChanged += (_, e) => { if (rows) item.Folder.GridRows = (int)e.NewValue; else item.Folder.GridColumns = (int)e.NewValue; Changed(); };
                AddCardRow(label, slider);
            }
            SplitCard();
            Toggle("Disable flyout header", item.Folder.HideFolderNameInGrid ?? false, value => item.Folder.HideFolderNameInGrid = value);
            Toggle("Show files only", item.Folder.FilesOnly, v => item.Folder.FilesOnly = v);
            Toggle("Display files from bottom to top", !item.Folder.Descending, v => item.Folder.Descending = !v);
            Group("New downloads");
            var pin = Toggle("Pin newly downloaded files", item.Folder.PinNewDownloads, value => item.Folder.PinNewDownloads = value);
            var limit = new NumberBox { Minimum = 1, Maximum = 9, Value = item.Folder.DownloadPinLimit, SmallChange = 1, LargeChange = 1,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 120, IsEnabled = pin.IsOn };
            limit.ValueChanged += (_, _) =>
            {
                int next = double.IsNaN(limit.Value) ? item.Folder.DownloadPinLimit : (int)Math.Clamp(Math.Round(limit.Value), 1, 9);
                if (limit.Value != next) limit.Value = next;
                if (item.Folder.DownloadPinLimit == next) return;
                item.Folder.DownloadPinLimit = next;
                Changed();
            };
            pin.Toggled += (_, _) => limit.IsEnabled = pin.IsOn;
            AddCardRow("Maximum pinned downloads", limit);
            Toggle("Open files automatically after downloading", item.Folder.OpenNewDownloadsAutomatically, value => item.Folder.OpenNewDownloadsAutomatically = value);
            Toggle("Unpin downloads after opening", item.Folder.UnpinDownloadsAfterOpening, value => item.Folder.UnpinDownloadsAfterOpening = value);
        }
        if (page == "Applications" && !ShellService.IsMicrosoftEdge(item) && !ShellService.IsTerminal(item) && !IsWsl(item))
        {
            bool hasTarget = !(DockWindow.IsFileExplorer(item) || ShellService.IsSystemSettings(item) || ShellService.IsMicrosoftStore(item)
                || ShellService.IsTaskManager(item) || ShellService.IsXbox(item) || ShellService.IsSnippingTool(item));
            bool canElevate = ShellService.SupportsAdministratorLaunch(item);
            if (hasTarget || canElevate) Group("Launch options");
            if (hasTarget)
            {
                void Field(string label, string value, Action<string> save)
                {
                    var editor = new TextBox { Text = value };
                    editor.LostFocus += (_, _) => { if (editor.Text == value) return; value = editor.Text.Trim(); save(value); Changed(); };
                    AddCardRow(label, editor);
                }
                Field("Target", item.Target, v => { item.Target = v; item.ExecutablePath = v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? v : ""; });
                Field("Arguments", item.Arguments, v => item.Arguments = v);
                Field("Working directory", item.WorkingDirectory, v => item.WorkingDirectory = v);
                Field("Application identity (AUMID)", item.AppUserModelId, v => item.AppUserModelId = v);
            }
            if (canElevate) Toggle("Run as administrator", item.RunAsAdministrator, v => item.RunAsAdministrator = v);
        }
        if (key == "snippingtool")
        {
            Group("Capture folders");
            try
            {
                var folders = SnippingToolSettings.Read();
                void Location(string label, bool screenshots)
                {
                    var field = new TextBox { Text = screenshots ? folders.Screenshots : folders.Recordings };
                    field.LostFocus += (_, _) => dock.TryAction(() =>
                    {
                        var current = SnippingToolSettings.Read();
                        if (field.Text == (screenshots ? current.Screenshots : current.Recordings)) return;
                        SnippingToolSettings.Apply(screenshots ? field.Text : current.Screenshots, screenshots ? current.Recordings : field.Text);
                        dock.InvalidateCapturePaths();
                    });
                    AddCardRow(label, field);
                }
                Location("Screenshots folder", true);
                Location("Screen recordings folder", false);
            }
            catch (Exception ex) { body.Children.Add(new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap }); }
        }
        var commands = CommandSettings(item, key).ToArray();
        if (commands.Length > 0)
        {
            Group("Context menu");
            foreach (var cmd in commands)
            {
                var menu = new ComboBox { ItemsSource = new[] { L.Text("Show in main menu"),L.Text("Show in submenu"),L.Text("Hide") }, SelectedIndex = (int)cmd.Value };
                menu.SelectionChanged += (_, _) => { if (menu.SelectedIndex >= 0) { cmd.Set((AdditionalCommandsVisibility)menu.SelectedIndex); Changed(); } };
                AddCardRow(cmd.Label, menu);
            }
        }
        Group("Icons");
        var link = ItemPropertiesWindow.CreateIconLink(item.LinkThemeIcons);
        var fullLink = ItemPropertiesWindow.CreateIconLink(item.LinkThemeIcons);
        link.Click += (_, _) => fullLink.IsChecked = link.IsChecked;
        fullLink.Click += (_, _) => link.IsChecked = fullLink.IsChecked;
        var editors = new Dictionary<string, Action<string, bool>>();
        var updatePresetCaptions = new List<Action>();
        void Icon(string label, string value, Action<string> set, string defaultValue = "")
        {
            var browse = new Button { Content = L.Text("Browse...") };
            string bundledDefault = item.Kind switch
            {
                ItemKind.StartMenu => BundledIcons.Start,
                ItemKind.Search => BundledIcons.Search,
                ItemKind.TaskView => label == "Dark icon" ? BundledIcons.TaskViewDark : BundledIcons.TaskViewLight,
                _ => ""
            };
            bool IsDefault(string path) => path == defaultValue || (bundledDefault.Length > 0
                && string.Equals(BundledIcons.Portable(path), bundledDefault, StringComparison.OrdinalIgnoreCase));
            var reset = new Button { Content = L.Text("Restore default"), IsEnabled = !IsDefault(value) };
            var file = new TextBlock { Text = IsDefault(value) ? L.Text("Default") : Path.GetFileName(value), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            void RefreshCaption()
            {
                string style = ModuleIconPresentation.SelectedStyle(item);
                bool preset = (item.Kind is ItemKind.StartMenu or ItemKind.Search) && style is not ("default" or "custom");
                int index = preset ? Array.IndexOf(ModuleIconPresentation.Styles(item.Kind), style) : -1;
                file.Text = index >= 0 ? L.Text(ModuleIconPresentation.Labels(item.Kind)[index]) : IsDefault(value) ? L.Text("Default") : Path.GetFileName(value);
                file.FontStyle = index >= 0 ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
                if (index >= 0)
                    file.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(file.ActualTheme == ElementTheme.Dark
                        ? Windows.UI.Color.FromArgb(255, 115, 190, 255) : Windows.UI.Color.FromArgb(255, 0, 89, 177));
                else file.ClearValue(TextBlock.ForegroundProperty);
            }
            updatePresetCaptions.Add(RefreshCaption);
            file.ActualThemeChanged += (_, _) => RefreshCaption();
            RefreshCaption();
            void Update(string path, bool resetValue)
            {
                if (resetValue) path = defaultValue;
                value = path;
                set(path);
                RefreshCaption();
                reset.IsEnabled = !IsDefault(path);
            }
            editors[label] = Update;
            void Assign(string path, bool resetValue = false)
            {
                Update(path, resetValue);
                item.LinkThemeIcons = link.IsChecked == true;
                string other = label switch { "Dark icon" => "Default / light icon", "Default / light icon" => "Dark icon", "Empty icon" => "Dark empty icon", "Full icon" => "Dark full icon", "Dark empty icon" => "Empty icon", _ => "Full icon" };
                if (item.LinkThemeIcons && editors.TryGetValue(other, out var sync)) sync(path, resetValue);
                Changed();
            }
            browse.Click += async (_, _) =>
            {
                try
                {
                    var path = DockFileDialog.PickFile(WinRT.Interop.WindowNative.GetWindowHandle(this), iconsOnly: true);
                    if (path == null) return;
                    var selected = await ShortcutIconPicker.Choose(path, body.ActualTheme);
                    if (selected != null && body.XamlRoot != null) Assign(selected);
                }
                catch (Exception ex) { dock.TryAction(() => throw ex); }
            };
            reset.Click += (_, _) => Assign(defaultValue, true);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (label is "Dark icon" or "Dark empty icon") buttons.Children.Add(link);
            else if (label == "Dark full icon") buttons.Children.Add(fullLink);
            buttons.Children.Add(reset);
            var preview = new Button { Content = L.Text("Preview") };
            preview.Click += async (_, _) =>
            {
                var previewImage = new Image { Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center };
                var previewName = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 260 };
                var mode = new TextBlock
                {
                Text = label switch { "Default / light icon" => L.Text("Default"),"Dark icon" => L.Text("Dark mode"),_ => L.Text(label) },
                HorizontalAlignment = HorizontalAlignment.Center
                };
                var content = new StackPanel { Spacing = 8, Padding = new Thickness(4) };
                content.Children.Add(previewImage);
                content.Children.Add(previewName);
                content.Children.Add(mode);
                var previewTheme = label.StartsWith("Dark", StringComparison.Ordinal) ? ElementTheme.Dark : ElementTheme.Light;
                content.RequestedTheme = previewTheme;
                var presenterStyle = new Style(typeof(FlyoutPresenter));
                presenterStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, previewTheme));
                presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
                var flyout = new Flyout { Content = content, FlyoutPresenterStyle = presenterStyle };
                string path = value;
                if (string.IsNullOrWhiteSpace(path))
                    path = item.Kind == ItemKind.TaskView && string.IsNullOrWhiteSpace(item.CustomIcon)
                        ? IconResources.PathFor(label == "Dark icon" ? BundledIcons.TaskViewDark : BundledIcons.TaskViewLight)
                        : IconService.PathFor(item with { DarkModeIcon = "" });
                path = BundledIconPath.Resolve(Environment.ExpandEnvironmentVariables(path), Path.Combine(AppContext.BaseDirectory, "assets"));
                previewName.Text = Path.GetFileName(path);
                ToolTipService.SetToolTip(previewImage, path);
                ToolTipService.SetToolTip(previewName, path);
                flyout.Closed += (_, _) => { previewImage.Source = null; flyout.Content = null; };
                flyout.ShowAt(preview);
                int pixels = IconRaster.Pixels(48, body.XamlRoot?.RasterizationScale ?? 1);
                try
                {
                    var source = await IconService.Load(path, imageFile: true, requestedPixels: pixels);
                    if (flyout.Content != null) previewImage.Source = source;
                }
                catch (Exception ex) { Log.Write(ex); }
            };
            buttons.Children.Add(preview);
            buttons.Children.Add(browse);
            var row = SettingRow(label, buttons);
            AddSettingDescription(row, file);
            ApplyCardRowLayout(row, body.Children.Count > 0);
            body.Children.Add(row);
            row.SizeChanged += (_, e) =>
            {
                bool narrow = e.NewSize.Width < 490;
                Grid.SetRow(buttons, narrow ? 1 : 0);
                Grid.SetColumn(buttons, narrow ? 0 : 1);
                Grid.SetColumnSpan(buttons, narrow ? 2 : 1);
                buttons.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            };
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        if (item.Kind == ItemKind.RecycleBin)
        {
            var defaults = DockWindow.DefaultSpecialItem("recyclebin");
            Icon("Empty icon", item.RecycleEmptyIcon, v => item.RecycleEmptyIcon = v, defaults.RecycleEmptyIcon);
            Icon("Full icon", item.RecycleFullIcon, v => item.RecycleFullIcon = v, defaults.RecycleFullIcon);
            Icon("Dark empty icon", item.RecycleEmptyDarkIcon, v => item.RecycleEmptyDarkIcon = v, defaults.RecycleEmptyDarkIcon);
            Icon("Dark full icon", item.RecycleFullDarkIcon, v => item.RecycleFullDarkIcon = v, defaults.RecycleFullDarkIcon);
        }
        else
        {
            if (ModuleIconPresentation.IsModule(item))
            {
                var styles = ModuleIconPresentation.Styles(item.Kind);
                var choice = new ComboBox { ItemsSource = ModuleIconPresentation.Labels(item.Kind).Select(L.Text).ToArray(), SelectedIndex = Array.IndexOf(styles, ModuleIconPresentation.SelectedStyle(item)) };
                choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) { item.ModuleIconStyle = styles[choice.SelectedIndex]; foreach (var update in updatePresetCaptions) update(); Changed(); } };
                AddCardRow("Icon style", choice);
                Toggle("Disable icon animation", item.DisableModuleIconAnimation, v => item.DisableModuleIconAnimation = v);
                SplitCard();
            }
            Icon("Default / light icon", item.CustomIcon, v => item.CustomIcon = v);
            Icon("Dark icon", item.DarkModeIcon, v => item.DarkModeIcon = v);
        }


        foreach (var (label, style) in PinIndicatorOptions(item, key))
        {
            Group(key == "downloads" ? "Indicator" : $"{label} indicator");
            var shape = new ComboBox { ItemsSource = new[] { L.Text("Use automatic item shape"),L.Text("Pill"),L.Text("Circle") }, SelectedIndex = (int?)style.Shape + 1 ?? 0 };
            shape.SelectionChanged += (_, _) => { style.Shape = shape.SelectedIndex > 0 ? (ItemIndicatorShape)(shape.SelectedIndex - 1) : null; Changed(); };
            AddCardRow($"{label} indicator shape", shape);
            var size = new ComboBox { ItemsSource = new[] { L.Text("Default"),L.Text("Small"),L.Text("Medium"),L.Text("Large") }, SelectedIndex = (int?)style.Size + 1 ?? 0 };
            size.SelectionChanged += (_, _) => { style.Size = size.SelectedIndex > 0 ? (IndicatorPillSize)(size.SelectedIndex - 1) : null; Changed(); };
            AddCardRow($"{label} indicator size", size);
            string colour = $"{label} indicator colour";
            AddCardRow(colour, AppearanceColorControl(colour, style.Colour, value => style.Colour = value));
        }
    }
}
