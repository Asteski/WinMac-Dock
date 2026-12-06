using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinMac.Dock;
internal sealed partial class SettingsWindow : Window
{
    private readonly DockWindow dock;
    private readonly WindowChrome chrome;
    private readonly StackPanel panel = new() { Spacing = 16, Padding = new Thickness(28) };
    private readonly ContentControl content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ScrollViewer categoryScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl detailBackHost = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock categoryTitle = new() { FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock categoryDescription = new() { TextWrapping = TextWrapping.Wrap, Opacity = .7 };
    private readonly Dictionary<string, StackPanel> categories = new();
    private readonly Stack<(string Category, Action? OpenDetail)> settingsHistory = new();
    private Action? detailBackAction;
    private bool goingBack;
    private string selectedCategory = "General";
    private TextBlock? taskbarStatus;
    internal void SyncTaskbarStatus(string? error)
    {
        if (taskbarStatus == null) return;
        taskbarStatus.Text = error ?? L.Text("Enables Windows auto-hide and moves the taskbar to the bottom before hiding it. Its original position and auto-hide setting are restored when turned off or when the dock exits.");
    }
    private bool dialogOpen;
    private string? placementDisplay;
    private DisplayDockLayout Placement => dock.Settings.LayoutForDisplay(placementDisplay ?? dock.DisplayIdentity);
    private HideMode LayoutHideMode { get => Placement.HideMode ?? dock.Settings.HideMode; set => Placement.HideMode = value; }
    private bool LayoutMagnificationEnabled { get => Placement.MagnificationEnabled ?? dock.Settings.MagnificationEnabled; set => Placement.MagnificationEnabled = value; }
    private readonly List<TextBlock> displayScopeNotes = [];
    private string EditingDisplayLabel => Native.Monitors().FirstOrDefault(m => m.Identity == (placementDisplay ?? dock.DisplayIdentity))?.Label ?? "Disconnected display";
    private bool MultipleDisplays => Native.Monitors().Count > 1;
    private readonly StackPanel displayContext = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 4, 20, 4) };
    private readonly TextBlock displayContextName = new() { FontSize = 12, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? alignmentNote;
    private void UpdateAlignmentNote()
    {
        if (alignmentNote != null) alignmentNote.Visibility = dock.Settings.SpanFullWidth && dock.Settings.Items.Any(item => item.Kind == ItemKind.Spacer && item.ExpandSpacer)
            ? Visibility.Visible : Visibility.Collapsed;
    }
    private string DisplayScopeText() => L.Format($"Applies only to {EditingDisplayLabel}. Saved separately for each display.");
    private void AddDisplayScopeNote()
    {
        var row = (Grid)panel.Children[^1];
        var note = new TextBlock { Text = DisplayScopeText(), Visibility = MultipleDisplays ? Visibility.Visible : Visibility.Collapsed, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        void UpdateColor() => note.Foreground = new SolidColorBrush(note.ActualTheme == ElementTheme.Dark
            ? Windows.UI.Color.FromArgb(255, 96, 175, 255) : Windows.UI.Color.FromArgb(255, 0, 95, 184));
        note.ActualThemeChanged += (_, _) => UpdateColor(); UpdateColor();
        AddSettingDescription(row, note);
        note.Opacity = 1;
        displayScopeNotes.Add(note);
    }
    private void UpdateSettingsTitle()
    {
        bool multipleDisplays = MultipleDisplays;
        displayContext.Visibility = multipleDisplays ? Visibility.Visible : Visibility.Collapsed;
        if (multipleDisplays)
        {
            displayContextName.Text = EditingDisplayLabel;
            ToolTipService.SetToolTip(displayContext, L.Format($"Editing settings for {displayContextName.Text}"));
        }
        foreach (var note in displayScopeNotes)
        {
            note.Text = DisplayScopeText();
            note.Visibility = multipleDisplays ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    internal void SelectPlacementDisplay(string identity)
    {
        if (string.Equals(placementDisplay, identity, StringComparison.OrdinalIgnoreCase)) return;
        placementDisplay = identity;
        ShowSettings();
    }
    private void AddAppearanceColor(string label, string current, Action<string> changed) => panel.Children.Add(SettingRow(label, AppearanceColorControl(label, current, changed)));
    private FrameworkElement AppearanceColorControl(string label, string current, Action<string> changed)
    {
        var input = new TextBox { Text = current, PlaceholderText = L.Text("Automatic (or #RRGGBB)"), MaxLength = 7 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input, L.Text(label));
        var picker = new ColorPicker { IsAlphaEnabled = false, IsAlphaSliderVisible = false, IsAlphaTextInputVisible = false,
            Color = AppearanceColor.Resolve(current, Microsoft.UI.Colors.Gray, 100) };
        var choose = new Button { Content = L.Text("Choose colour"), Flyout = new Flyout { Content = picker }, VerticalAlignment = VerticalAlignment.Center };
        picker.ColorChanged += (_, e) =>
        {
            string value = $"#{e.NewColor.R:X2}{e.NewColor.G:X2}{e.NewColor.B:X2}";
            input.Text = value; changed(value); PreviewSettings();
        };
        var reset = new Button { Content = L.Text("Automatic"), VerticalAlignment = VerticalAlignment.Center };
        reset.Click += (_, _) => { input.Text = ""; changed(""); PreviewSettings(); };
        input.LostFocus += (_, _) =>
        {
            string value = input.Text.Trim();
            if (value.Length != 0 && !(value.Length == 7 && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit)))
            {
                ToolTipService.SetToolTip(input, L.Text("Enter #RRGGBB or leave blank for Automatic."));
                return;
            }
            ToolTipService.SetToolTip(input, null);
            changed(value.ToUpperInvariant()); PreviewSettings();
        };
        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new() { Width = new GridLength(88) });
        choose.HorizontalAlignment = reset.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(reset, 1);
        buttons.Children.Add(choose);
        buttons.Children.Add(reset);
        var controls = new StackPanel { Width = 220, Spacing = 4 };
        controls.Children.Add(input);
        controls.Children.Add(buttons);
        return controls;
    }
    private SettingsEditSnapshot? editSnapshot;
    private readonly Button apply = new() { Content = L.Text("Apply"), Width = 84, IsEnabled = false };
    private void UpdateApplyState() => apply.IsEnabled = HasPendingChanges;
    private void PreviewSettings()
    {
        dock.ApplySettings(persist: false);
        UpdateApplyState();
    }
    private void PreviewMotionSettings()
    {
        dock.ApplyMotionSettings(persist: false);
        UpdateApplyState();
    }
    private bool closingWithResult;
    private ComboBox? dockPosition;
    private ComboBox? dockAlignment;
    public SettingsWindow(DockWindow dock, string? displayIdentity = null)
    {
        this.dock = dock;
        placementDisplay = displayIdentity ?? dock.DisplayIdentity; IconResources.SetWindowIcon(this); AppWindow.TitleBar.IconShowOptions = Microsoft.UI.Windowing.IconShowOptions.ShowIconAndSystemMenu; Title = L.Text("WinMac Dock Settings"); SystemBackdrop = new MicaBackdrop(); SizeForCurrentMonitor();
        const double expandedPaneWidth = 1007;
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        uint startupDpi = Native.GetDpiForWindow(windowHandle);
        double startupWidth = Native.ClientBounds(windowHandle).Width * 96d / (startupDpi == 0 ? 96 : startupDpi);
        bool startExpanded = startupWidth >= expandedPaneWidth;
        var nav = settingsNavigation = new NavigationView
        {
            // Own the responsive mode here. Auto also changes the internal
            // SplitView during its first measure, racing our IsPaneOpen updates.
            PaneDisplayMode = startExpanded ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact,
            CompactPaneLength = 48,
            IsTitleBarAutoPaddingEnabled = false,
            IsPaneOpen = startExpanded,
            IsPaneToggleButtonVisible = false,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            AlwaysShowHeader = false,
            OpenPaneLength = 190,
            Content = content
        };
        void UpdateNavigationLayout(double width)
        {
            if (width <= 0) return;
            bool expanded = width >= expandedPaneWidth;
            var mode = expanded ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact;
            // Do not override a user's menu toggle on ordinary layout passes.
            if (nav.PaneDisplayMode == mode) return;
            nav.PaneDisplayMode = mode;
            nav.IsPaneOpen = expanded;
        }
        nav.Loaded += (_, _) => UpdateNavigationLayout(nav.ActualWidth);
        nav.SizeChanged += (_, e) => UpdateNavigationLayout(e.NewSize.Width);
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        nav.Resources["NavigationViewContentBackground"] = transparent;
        nav.Resources["NavigationViewContentGridBorderThickness"] = new Thickness(0);
        nav.Resources["NavigationViewBorderThickness"] = new Thickness(0);
        foreach (var (category, glyph) in new (string Category, string Glyph)[]
        {
            ("General", "\uE713"),
            ("Appearance", "\uE771"),
            ("Positioning", "\uE7C2"),
            ("Visibility", "\uE7B3"),
            ("Effects", "\uEABC"),
            ("Advanced", "\uEC7A")
        })
        {
            if (category == "Advanced") AddItemSettingsNavigation(nav);
            nav.MenuItems.Add(new NavigationViewItem
            {
                Content = L.Text(category), Tag = category,
                Icon = new FontIcon { Glyph = glyph, FontFamily = new FontFamily("Segoe Fluent Icons") }
            });
        }
        nav.MenuItems.Add(new NavigationViewItem { Content = L.Text("Exclusions"), Tag = "Exclusions", Icon = DockWindow.Glyph("\uE733") });
        var about = new NavigationViewItem
        {
            Content = L.Text("About"),
            Icon = DockWindow.Glyph(DockWindow.AboutGlyph),
            SelectsOnInvoked = false
        };
        nav.FooterMenuItems.Add(about);
        nav.ItemInvoked += (_, args) =>
        {
            if (args.InvokedItemContainer == about) dock.ShowAbout(this);
        };
        nav.SelectedItem = nav.MenuItems[0];
        nav.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is not NavigationViewItem { Tag: string category }) return;
            if (!goingBack && category != selectedCategory)
            {
                Action? reopen = categoryScroll.Content is StackPanel detail && itemDetails.TryGetValue(detail, out var item) ? item.Open : null;
                settingsHistory.Push((selectedCategory, reopen));
            }
            selectedCategory = category;
            ShowCategory(category);
        };
        var page = new Grid(); page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var pageHeader = new StackPanel { Spacing = 8, Padding = new Thickness(28, 28, 28, 16) }; pageHeader.Children.Add(categoryTitle); pageHeader.Children.Add(categoryDescription); pageHeader.Children.Add(detailBackHost);
        Grid.SetRow(categoryScroll, 1); page.Children.Add(pageHeader); page.Children.Add(categoryScroll);
        content.Content = page;
        var root = new Grid { FlowDirection = L.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Language = L.Language }; root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var focusSearch = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        focusSearch.Invoked += (_, args) => { settingsSearch?.Focus(FocusState.Keyboard); args.Handled = true; };
        root.KeyboardAccelerators.Add(focusSearch);
        var backKey = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Left, Modifiers = Windows.System.VirtualKeyModifiers.Menu };
        backKey.Invoked += (_, args) =>
        {
            if (detailBackAction != null) { args.Handled = true; detailBackAction(); return; }
            if (!settingsHistory.TryPop(out var previous)) return;
            var node = nav.MenuItems.OfType<NavigationViewItem>().SelectMany(parent => new[] { parent }.Concat(parent.MenuItems.OfType<NavigationViewItem>()))
                .FirstOrDefault(candidate => Equals(candidate.Tag, previous.Category));
            if (node == null) return;
            args.Handled = true;
            goingBack = true;
            try { nav.SelectedItem = node; previous.OpenDetail?.Invoke(); }
            finally { goingBack = false; }
        };
        root.KeyboardAccelerators.Add(backKey);
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var displayGlyph = DockWindow.Glyph("\uE7F4");
        displayGlyph.FontSize = 14;
        displayContextName.Style = (Style)Microsoft.UI.Xaml.Markup.XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='TextBlock'><Setter Property='Foreground' Value='{ThemeResource AccentTextFillColorPrimaryBrush}' /></Style>");
        displayGlyph.Style = (Style)Microsoft.UI.Xaml.Markup.XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='FontIcon'><Setter Property='Foreground' Value='{ThemeResource AccentTextFillColorPrimaryBrush}' /></Style>");
        displayContext.Children.Add(displayGlyph);
        displayContext.Children.Add(displayContextName);
        root.Children.Add(displayContext);
        Grid.SetRow(nav, 1);
        root.Children.Add(nav);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var footer = new Grid { Padding = new Thickness(20, 12, 20, 16), ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var exit = new Button { Content = L.Text("Exit"), Width = 84 };
        exit.Click += (_, _) => { RestoreAppliedSettings(); closingWithResult = true; (App.Dock ?? dock).Close(); };
        footer.Children.Add(exit);
        var ok = new Button { Content = L.Text("OK"), Width = 84 }; ok.Click += (_, _) => { if (!CommitSettings()) return; closingWithResult = true; Close(); };
        var cancel = new Button { Content = L.Text("Cancel"), Width = 84 }; cancel.Click += (_, _) => { RestoreAppliedSettings(); closingWithResult = true; Close(); };
        apply.Click += (_, _) => CommitSettings();
        actions.Children.Add(ok); actions.Children.Add(cancel); actions.Children.Add(apply); Grid.SetColumn(actions, 1); footer.Children.Add(actions); Grid.SetRow(footer, 2); root.Children.Add(footer);
        editSnapshot = new(dock.Settings);
        chrome = new WindowChrome(this, root, dock.Settings.Theme switch { DockTheme.Light => ElementTheme.Light, DockTheme.Dark => ElementTheme.Dark, _ => ElementTheme.Default }, CreateSettingsSearch(), CreateTitleNavigation(nav));
        chrome.Root.Loaded += async (_, _) =>
        {
            SizeForCurrentMonitor();
            chrome.Icon.Source = await IconService.Load(IconResources.PathFor(BundledIcons.Application), imageFile: true, requestedPixels: 32);
        };

        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Native.SetWindowSubclass(handle, minimumSizeSubclass, 105, 0);
        Closed += (_, _) => Native.RemoveWindowSubclass(handle, minimumSizeSubclass, 105);
        uint lastDpi = Native.GetDpiForWindow(handle);
        AppWindow.Changed += (_, _) =>
        {
            uint dpi = Native.GetDpiForWindow(handle);
            if (dpi == lastDpi) return;
            lastDpi = dpi; SizeForCurrentMonitor();
            DispatcherQueue.TryEnqueue(() => UpdateNavigationLayout(nav.ActualWidth));
        };
        ShowSettings();
        editSnapshot = new(dock.Settings);
        UpdateApplyState();
        Closed += (_, _) =>
        {
            if (!closingWithResult) RestoreAppliedSettings();
            searchHighlighter.Close();
            categoryScroll.Content = null;
            categories.Clear();
            if (settingsSearch != null) settingsSearch.ItemsSource = null;
            chrome.ReleaseBody();
        };
    }
    private static readonly Native.SubclassProc minimumSizeSubclass = EnforceMinimumSize;

    private static nint EnforceMinimumSize(nint hwnd, uint message, nuint wp, nint lp, nuint id, nuint data)
    {
        var result = Native.DefSubclassProc(hwnd, message, wp, lp);
        if (message == 0x0024 && lp != 0) // WM_GETMINMAXINFO
        {
            uint dpi = Native.GetDpiForWindow(hwnd);
            int minimum = (int)Math.Ceiling(500 * (dpi == 0 ? 96 : dpi) / 96d);
            // MINMAXINFO starts with three POINTs before ptMinTrackSize.
            nint minTrackSize = lp + 3 * System.Runtime.InteropServices.Marshal.SizeOf<Native.POINT>();
            var size = System.Runtime.InteropServices.Marshal.PtrToStructure<Native.POINT>(minTrackSize);
            size.X = Math.Max(size.X, minimum);
            size.Y = Math.Max(size.Y, minimum);
            System.Runtime.InteropServices.Marshal.StructureToPtr(size, minTrackSize, false);
        }
        return result;
    }

    private void SizeForCurrentMonitor()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double dpiScale = Native.GetDpiForWindow(handle) / 96d;
        if (dpiScale <= 0) dpiScale = 1;
        var displays = Native.Monitors();
        var display = displays.FirstOrDefault(m => m.Bounds.Contains(AppWindow.Position.X, AppWindow.Position.Y))
            ?? displays.First(m => m.Primary);
        var work = display.Work;
        int margin = (int)Math.Round(16 * dpiScale);
        // AppWindow sizes the outer HWND, including invisible resize borders.
        int frameWidth = (int)Math.Round(16 * dpiScale);
        if (Native.GetWindowRect(handle, out var outer))
        {
            int visibleWidth = Native.Bounds(handle).Width;
            int measuredFrame = outer.Right - outer.Left - visibleWidth;
            if (visibleWidth > 0 && measuredFrame > 0) frameWidth = measuredFrame;
        }
        int width = Math.Min((int)Math.Round(1015 * dpiScale) + frameWidth, Math.Max(1, work.Width - 2 * margin));
        int height = Math.Min((int)Math.Round(805 * dpiScale), Math.Max(1, work.Height - 2 * margin));
        int x = Math.Clamp(AppWindow.Position.X, work.Left, Math.Max(work.Left, work.Right - width));
        int y = Math.Clamp(AppWindow.Position.Y, work.Top, Math.Max(work.Top, work.Bottom - height));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, width, height));
    }
    internal bool HasPendingChanges => editSnapshot?.HasChanges(dock.Settings) == true;
    internal DockSettings SettingsForBackgroundSave() => editSnapshot?.WithoutPendingEdits(dock.Settings) ?? dock.Settings;

    private bool CommitSettings()
    {
        bool committed = false;
        dock.TryAction(() => committed = StartupSettingsCommit.TryCommit(
            editSnapshot?.StartAtLogin ?? dock.Settings.StartAtLogin,
            dock.Settings.StartAtLogin, LoginStartup.Configure, () => dock.SaveSettingsCommit()));
        if (!committed) return false;
        editSnapshot = new(dock.Settings);
        UpdateApplyState();
        return true;
    }
    private void RestoreAppliedSettings()
    {
        if (!HasPendingChanges) return;
        editSnapshot!.Restore(dock.Settings);
        PreviewSettings();
    }
    private void Header(string title, string description)
    {
        dockPosition = null;
        dockAlignment = null;
        panel.Children.Clear(); panel.Children.Add(new TextBlock { Text = L.Text(title), FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }); panel.Children.Add(new TextBlock { Text = L.Text(description), TextWrapping = TextWrapping.Wrap, Opacity = .7 });
    }
    private void ShowSettings()
    {
        UpdateSettingsTitle();
        displayScopeNotes.Clear();
        Header("General", "Changes apply immediately. Cancel restores the last applied settings.");
        AddVersionAndUpdatesRow();
        AddLanguageRow();
        AddToggle("Show tray icon", dock.Settings.ShowTrayIcon, value => { dock.Settings.ShowTrayIcon = value; PreviewSettings(); });
        var trayStyle = AddRow("Tray icon style", new ComboBox { ItemsSource = new[] { L.Text("Default"),L.Text("Monochrome"),L.Text("Accent colour") }, SelectedIndex = (int)dock.Settings.TrayIconStyle });
        trayStyle.SelectionChanged += (_, _) => { if (trayStyle.SelectedIndex >= 0) { dock.Settings.UseMonochromeTrayIcon = false; dock.Settings.TrayIconStyle = (TrayIconStyle)trayStyle.SelectedIndex; PreviewSettings(); } };
        AddToggle("Toggle dock visibility with a single click", !dock.Settings.TraySingleClickOpensSettings, value => { dock.Settings.TraySingleClickOpensSettings = !value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock
        {
            Text = L.Text("When enabled, double-click the tray icon to open Settings.")
        });
        var theme = AddRow("Appearance", new ComboBox { ItemsSource = new[] { L.Text("Windows default"),L.Text("Light"),L.Text("Dark") }, SelectedIndex = (int)dock.Settings.Theme });
        theme.SelectionChanged += (_, _) => { if (theme.SelectedIndex >= 0) { dock.Settings.Theme = (DockTheme)theme.SelectedIndex; chrome.Root.RequestedTheme = dock.Settings.Theme switch { DockTheme.Light => ElementTheme.Light, DockTheme.Dark => ElementTheme.Dark, _ => ElementTheme.Default }; PreviewSettings(); } };
        AddBackdropControls();
        AddDockTintControls();
        AddIconSizeSlider();
        var customFlyoutSize = AddToggle("Custom folder flyout icon size", dock.Settings.CustomFolderFlyoutIconSize,
            value => { dock.Settings.CustomFolderFlyoutIconSize = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("When this is off, folder flyouts use the dock icon size.") });
        AddIconSizeSlider(folderFlyout: true);
        var flyoutSizeRow = panel.Children[^1];
        void UpdateFlyoutSizeVisibility() => flyoutSizeRow.Visibility = customFlyoutSize.IsOn ? Visibility.Visible : Visibility.Collapsed;
        customFlyoutSize.Toggled += (_, _) => UpdateFlyoutSizeVisibility();
        UpdateFlyoutSizeVisibility();
        var edge = AddRow("Dock position", new ComboBox { ItemsSource = DockWindow.PositionChoices.Select(edge => L.Text(edge.ToString())).ToArray(), SelectedIndex = Array.IndexOf(DockWindow.PositionChoices, Placement.Edge) });
        AddDisplayScopeNote();
        dockPosition = edge;
        edge.SelectionChanged += (_, _) => { if (edge.SelectedIndex >= 0 && Placement.Edge != DockWindow.PositionChoices[edge.SelectedIndex]) { Placement.Edge = DockWindow.PositionChoices[edge.SelectedIndex]; PreviewSettings(); ShowSettings(); } };
        var alignmentLabels = Placement.Edge is DockEdge.Bottom or DockEdge.Top ? new[] { "Left", "Center", "Right" } : new[] { "Top", "Center", "Bottom" };
        var alignment = AddRow("Dock alignment", new ComboBox { ItemsSource = alignmentLabels.Select(L.Text).ToArray(), SelectedIndex = (int)Placement.Alignment });
        AddDisplayScopeNote();
        alignmentNote = new TextBlock { Text = L.Text("Alignment is ignored while the Dock spans the full screen edge with an expanded spacer."), Foreground = new SolidColorBrush(Microsoft.UI.Colors.Orange) };
        AddSettingDescription((Grid)panel.Children[^1], alignmentNote);
        alignmentNote.Opacity = 1;
        UpdateAlignmentNote();
        dockAlignment = alignment;
        alignment.SelectionChanged += (_, _) => { if (alignment.SelectedIndex >= 0 && Placement.Alignment != (DockAlignment)alignment.SelectedIndex) { Placement.Alignment = (DockAlignment)alignment.SelectedIndex; PreviewSettings(); } };
        panel.Children.Add(new TextBlock { Text = L.Text("Inner dock margins (physical pixels)"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        AddMarginControls();
        AddSlider("Space between icons", dock.Settings.IconSpacing, value => { dock.SetIconSpacing(value, persist: false); UpdateApplyState(); }, minimum: -16);
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Negative values tighten adjacent icons and narrow their highlights to prevent overlap. Space beside separators stays at its zero-spacing size.") });
        AddToggle("Activate dock through screen-edge gap", dock.Settings.ActivateThroughScreenEdgeGap, value => { dock.Settings.ActivateThroughScreenEdgeGap = value; PreviewSettings(); });
        AddSlider("Gap from screen edge", dock.Settings.FloatingGap, value => { dock.Settings.FloatingGap = value; PreviewSettings(); }, minimum: -12, maximum: 12);
        AddToggle("Enable rounded corners", dock.Settings.RoundedCorners, value => { dock.Settings.RoundedCorners = value; PreviewSettings(); });
        AddToggle("Focus newly launched windows", dock.Settings.FocusLaunchedWindows, value => { dock.Settings.FocusLaunchedWindows = value; PreviewSettings(); });
        AddToggle("Prevent double-clicks from launching multiple windows", dock.Settings.PreventDoubleLaunch, value => { dock.Settings.PreventDoubleLaunch = value; PreviewSettings(); });
        var middle = AddRow("Middle mouse button", new ComboBox { ItemsSource = new[] { L.Text("Close window"),L.Text("Open new window") }, SelectedIndex = dock.Settings.DefaultClickActions.Middle switch { DockClickAction.Close => 0, DockClickAction.Open => 1, _ => -1 } });
        middle.SelectionChanged += (_, _) => { if (middle.SelectedIndex >= 0) { dock.Settings.DefaultClickActions.Middle = middle.SelectedIndex == 1 ? DockClickAction.Open : DockClickAction.Close; PreviewSettings(); } };
        var wheel = AddRow("Mouse scroll wheel action", new ComboBox { ItemsSource = new[] { L.Text("None"),L.Text("Cycle app windows"),L.Text("Change app volume"),L.Text("Change global volume"),L.Text("Switch virtual desktop"),L.Text("Change monitor brightness") }, SelectedIndex = (int)dock.Settings.WheelAction });
        wheel.SelectionChanged += (_, _) => { if (wheel.SelectedIndex >= 0) { dock.Settings.WheelAction = (DockWheelAction)wheel.SelectedIndex; PreviewSettings(); } };
        AddToggle("Use wheel action with Ctrl or Alt when Dock needs to be scrolled", dock.Settings.OverrideWheelScrollWithModifier, value => { dock.Settings.OverrideWheelScrollWithModifier = value; PreviewSettings(); });
        AddToggle("Show dock shadow", dock.Settings.ShowDockShadow, value => { dock.Settings.ShowDockShadow = value; PreviewSettings(); });
        AddToggle("Show flyout shadows", dock.Settings.ShowFlyoutShadows, value => { dock.Settings.ShowFlyoutShadows = value; PreviewSettings(); });
        AddToggle("Show border around dock", dock.Settings.ShowDockBorder, value => { dock.Settings.ShowDockBorder = value; PreviewSettings(); });
        AddAppearanceColor("Dock border colour", dock.Settings.DockBorderColor, value => dock.Settings.DockBorderColor = value);
        AddPercentSlider("Dock border opacity", dock.Settings.DockBorderOpacity, value => { dock.Settings.DockBorderOpacity = value; PreviewSettings(); });
        AddToggle("Span the full screen edge", dock.Settings.SpanFullWidth, value => { dock.Settings.SpanFullWidth = value; PreviewSettings(); });
        AddToggle("Span only for maximized windows or full edge coverage", dock.Settings.SpanFullWidthOnlyWhenMaximized, value => { dock.Settings.SpanFullWidthOnlyWhenMaximized = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Spans when a window is maximized or when windows together cover the dock edge.") });
        AddToggle("Disable rounded corners while spanning", dock.Settings.SquareCornersWhenSpanning, value => { dock.Settings.SquareCornersWhenSpanning = value; PreviewSettings(); });
        AddToggle("Hide leading automatic separator", dock.Settings.HideLeadingAutomaticSeparator, value => { dock.Settings.HideLeadingAutomaticSeparator = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Hide the leading automatic divider and automatic dividers next to spacers.") });
        AddToggle("Show icon highlights", dock.Settings.ShowIconHighlights, value => { dock.Settings.ShowIconHighlights = value; PreviewSettings(); });
        AddToggle("Show icon highlights on hover", dock.Settings.ShowIconHoverHighlights, value => { dock.Settings.ShowIconHoverHighlights = value; PreviewSettings(); });
        AddToggle("Animate folder flyout opening", dock.Settings.AnimateFolderFlyoutOpening, value => { dock.Settings.AnimateFolderFlyoutOpening = value; PreviewSettings(); });
        AddToggle("Animate folder flyout closing", dock.Settings.AnimateFolderFlyoutClosing, value => { dock.Settings.AnimateFolderFlyoutClosing = value; PreviewSettings(); });
        AddToggle("Animate folder stacks", dock.Settings.AnimateFolderStacks, value => { dock.Settings.AnimateFolderStacks = value; PreviewSettings(); });
        AddToggle("Show indicators for running apps", dock.Settings.ShowRunningAppIndicators, value => { dock.Settings.ShowRunningAppIndicators = value; PreviewSettings(); });
        AddToggle("Show indicators for unpinned items", dock.Settings.ShowUnpinnedItemIndicators, value => { dock.Settings.ShowUnpinnedItemIndicators = value; PreviewSettings(); });
        var unpinnedShape = AddRow("Unpinned indicator shape", new ComboBox { ItemsSource = new[] { L.Text("Match item indicators"),L.Text("Pill"),L.Text("Circle") }, SelectedIndex = (int?)dock.Settings.UnpinnedIndicatorShape + 1 ?? 0 });
        unpinnedShape.SelectionChanged += (_, _) => { dock.Settings.UnpinnedIndicatorShape = unpinnedShape.SelectedIndex > 0 ? (ItemIndicatorShape)(unpinnedShape.SelectedIndex - 1) : null; PreviewSettings(); };
        var unpinnedSize = AddRow("Unpinned indicator size", new ComboBox { ItemsSource = new[] { L.Text("Match item indicators"),L.Text("Small"),L.Text("Medium"),L.Text("Large") }, SelectedIndex = (int?)dock.Settings.UnpinnedIndicatorSize + 1 ?? 0 });
        unpinnedSize.SelectionChanged += (_, _) => { dock.Settings.UnpinnedIndicatorSize = unpinnedSize.SelectedIndex > 0 ? (IndicatorPillSize)(unpinnedSize.SelectedIndex - 1) : null; PreviewSettings(); };
        AddAppearanceColor("Unpinned indicator colour", dock.Settings.UnpinnedIndicatorColor, value => dock.Settings.UnpinnedIndicatorColor = value);
        AddToggle("Show indicators for grouped windows", dock.Settings.ShowGroupedWindowIndicators, value => { dock.Settings.ShowGroupedWindowIndicators = value; PreviewSettings(); });
        var itemShape = AddRow("Item indicator shape", new ComboBox { ItemsSource = new[] { L.Text("Pill"),L.Text("Circle") }, SelectedIndex = (int)dock.Settings.ItemIndicatorShape });
        itemShape.SelectionChanged += (_, _) => { if (itemShape.SelectedIndex >= 0) { dock.Settings.ItemIndicatorShape = (ItemIndicatorShape)itemShape.SelectedIndex; PreviewSettings(); } };
        var pillSlider = new Slider { Minimum = 0, Maximum = 2, StepFrequency = 1, Value = (int)dock.Settings.PillSize, Foreground = AccentBrush() };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pillSlider, L.Text("Pill-shaped indicator size"));
        var pillControls = new StackPanel { Spacing = 0, Width = 220 };
        pillControls.Children.Add(pillSlider);
        var pillLabels = new Grid();
        foreach (var label in new[] { "Small", "Medium", "Large" })
        {
            pillLabels.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var text = new TextBlock { Text = L.Text(label), FontSize = 12, HorizontalAlignment = label == "Small" ? HorizontalAlignment.Left : label == "Large" ? HorizontalAlignment.Right : HorizontalAlignment.Center };
            Grid.SetColumn(text, pillLabels.ColumnDefinitions.Count - 1); pillLabels.Children.Add(text);
        }
        pillControls.Children.Add(pillLabels);
        AddRow("Pill-shaped indicator size", pillControls);
        pillSlider.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { dock.Settings.PillSize = (IndicatorPillSize)(int)Math.Round(e.NewValue); PreviewSettings(); } };
        AddPercentSlider("Item indicator position", dock.Settings.IndicatorPosition, value => { dock.Settings.IndicatorPosition = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("0% places the indicator at the dock edge; 100% moves it nearest the icon.") });
        AddPercentSlider("Item indicator opacity", dock.Settings.ItemIndicatorOpacity, value => { dock.Settings.ItemIndicatorOpacity = value; PreviewSettings(); });
        AddAppearanceColor("Item indicator colour", dock.Settings.ItemIndicatorColor, value => dock.Settings.ItemIndicatorColor = value);
        var indicatorAccent = AddRow("Item indicator accent colour", new ComboBox { ItemsSource = new[] { L.Text("Off"),L.Text("Focused application"),L.Text("All running applications") }, SelectedIndex = (int)dock.Settings.IndicatorAccent });
        indicatorAccent.SelectionChanged += (_, _) => { if (indicatorAccent.SelectedIndex >= 0) { dock.Settings.IndicatorAccent = (IndicatorAccentMode)indicatorAccent.SelectedIndex; PreviewSettings(); } };
        var groupShape = AddRow("Group indicator shape", new ComboBox { ItemsSource = new[] { L.Text("Circle"),L.Text("Squircle") }, SelectedIndex = dock.Settings.GroupIndicatorShape == GroupIndicatorShape.Circle ? 0 : 1 });
        groupShape.SelectionChanged += (_, _) => { if (groupShape.SelectedIndex >= 0) { dock.Settings.GroupIndicatorShape = groupShape.SelectedIndex == 0 ? GroupIndicatorShape.Circle : GroupIndicatorShape.Squircle; PreviewSettings(); } };
        var groupCorner = AddRow("Group indicator position", new ComboBox { ItemsSource = new[] { L.Text("Top right"),L.Text("Top left"),L.Text("Bottom right"),L.Text("Bottom left") }, SelectedIndex = (int)dock.Settings.GroupIndicatorCorner });
        groupCorner.SelectionChanged += (_, _) => { if (groupCorner.SelectedIndex >= 0) { dock.Settings.GroupIndicatorCorner = (GroupIndicatorCorner)groupCorner.SelectedIndex; PreviewSettings(); } };
        AddToggle("Keep indicators at icon base", dock.Settings.ForceIndicatorsToItemBase, value => { dock.Settings.ForceIndicatorsToItemBase = value; PreviewSettings(); });
        AddToggle("Square indicators with square corners", dock.Settings.SquareGroupIndicatorsWhenUnrounded, value => { dock.Settings.SquareGroupIndicatorsWhenUnrounded = value; PreviewSettings(); });
        AddToggle("Show indicators for auto-pinned items", dock.Settings.ShowAutomaticPinIndicators, value => { dock.Settings.ShowAutomaticPinIndicators = value; PreviewSettings(); });
        ItemIndicatorShape?[] automaticShapes = [ItemIndicatorShape.Default, null, ItemIndicatorShape.Pill, ItemIndicatorShape.Circle];
        var automaticShape = AddRow("Automatic item indicator shape", new ComboBox { ItemsSource = new[] { L.Text("Default"),L.Text("Match item indicators"),L.Text("Pill"),L.Text("Circle") }, SelectedIndex = Array.IndexOf(automaticShapes, dock.Settings.AutomaticItemIndicatorShape) });
        automaticShape.SelectionChanged += (_, _) => { if (automaticShape.SelectedIndex >= 0) { dock.Settings.AutomaticItemIndicatorShape = automaticShapes[automaticShape.SelectedIndex]; PreviewSettings(); } };
        var minimizedOnly = AddToggle("Show minimized applications only", dock.Settings.ShowMinimizedApplicationsOnly, value => { dock.Settings.ShowMinimizedApplicationsOnly = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Unpinned windows appear in the dock only while minimized. When Windows allows it, minimized windows are removed from the taskbar until restored. Pinned launchers remain visible. Requires Minimize to dock.") });
        minimizedOnly.IsEnabled = dock.Settings.RedirectWindowAnimations;
        AddToggle("Minimize to dock", dock.Settings.RedirectWindowAnimations, value => { dock.Settings.RedirectWindowAnimations = value; minimizedOnly.IsEnabled = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("When a matching dock icon is available, windows minimize toward it and restore from it. Windows controls the animation style.") });
        var modes = new[] { "Always visible", "Hide after delay", "Hide for maximized applications", "Hide when active window overlaps", "Toggle at screen edge" };
        var mode = AddRow("Dock visibility", new ComboBox { ItemsSource = modes.Select(L.Text).ToArray(), SelectedIndex = (int)LayoutHideMode });
        AddDisplayScopeNote();
        var visibilityRow = (Grid)panel.Children[^1];
        AddSettingDescription(visibilityRow, new TextBlock { Text = L.Text("When the dock and Windows taskbar share a screen edge, edge toggling is unavailable. Use the dock shortcut or tray icon to show or hide the dock.") });
        AddToggle("Hide Windows taskbar", dock.Settings.HideWindowsTaskbar, value => { dock.Settings.HideWindowsTaskbar = value; PreviewSettings(); });
        taskbarStatus = new TextBlock { Tag = "Hide Windows taskbar status", TextWrapping = TextWrapping.Wrap, Opacity = .65, FontSize = 12 };
        SyncTaskbarStatus(null);
        AddSettingDescription((Grid)panel.Children[^1], taskbarStatus);
        var startHidden = AddToggle("Start dock hidden", dock.Settings.StartHidden, value => { dock.Settings.StartHidden = value; UpdateApplyState(); });
        var reserve = AddToggle("Reserve space for the dock", dock.Settings.ReserveSpace, value => { dock.Settings.ReserveSpace = value; PreviewSettings(); });
        void RefreshVisibilityOptions() { startHidden.IsEnabled = LayoutHideMode != HideMode.AlwaysVisible; reserve.IsEnabled = LayoutHideMode is HideMode.AlwaysVisible or HideMode.Maximized; }
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex < 0) return; LayoutHideMode = (HideMode)mode.SelectedIndex; RefreshVisibilityOptions(); PreviewSettings(); };
        RefreshVisibilityOptions();
        AddSettingDescription(visibilityRow, new TextBlock { Text = L.Text("Delay, overlap and edge-toggle modes use an overlay without reserved space. Hide for maximized applications keeps its reservation while hidden if Reserve space for the dock is on.") });
        AddToggle("Disable app attention animations", dock.Settings.PreventAttentionBlinking, value => { dock.Settings.PreventAttentionBlinking = value; PreviewSettings(); });
        AddToggle("Animate dock on startup", dock.Settings.AnimateDockOnStartup, value => { dock.Settings.AnimateDockOnStartup = value; UpdateApplyState(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Slide the dock in from the screen edge when it starts visible. Respects animation settings.") });
        var attentionAnimation = AddRow("App attention animation", new ComboBox { ItemsSource = new[] { L.Text("Blink"),L.Text("Bounce"),L.Text("Pulse") }, SelectedIndex = (int)dock.Settings.AttentionAnimation });
        attentionAnimation.SelectionChanged += (_, _) => { if (attentionAnimation.SelectedIndex >= 0) { dock.Settings.AttentionAnimation = (AttentionAnimation)attentionAnimation.SelectedIndex; PreviewSettings(); } };
        AddToggle("Keep dock visible when peeking at the desktop", dock.Settings.KeepVisibleOnDesktop, value => { dock.Settings.KeepVisibleOnDesktop = value; PreviewSettings(); });
        AddToggle("Show dock when an app needs attention", dock.Settings.ShowDockForAttention, value => { dock.Settings.ShowDockForAttention = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Shows the dock until you focus the requesting window or it closes. A bounce already in progress can finish. Fullscreen hiding and Task View visibility can still take priority.") });
        var reveal = AddRow("Mouse reveal behaviour", new ComboBox { ItemsSource = new[] { L.Text("Temporary overlay"),L.Text("Restore dock reservation"),L.Text("Disabled") }, SelectedIndex = (int)dock.Settings.ManualRevealBehavior });
        reveal.SelectionChanged += (_, _) => { if (reveal.SelectedIndex >= 0) { dock.Settings.ManualRevealBehavior = (ManualRevealBehavior)reveal.SelectedIndex; PreviewSettings(); } };
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Controls how the screen edge reveals a manually hidden dock, except in Toggle at screen edge mode.") });
        AddNumber("Temporary overlay hide delay (ms)", dock.Settings.ManualOverlayHideDelayMs, 0, 5000, value => { dock.Settings.ManualOverlayHideDelayMs = value; PreviewSettings(); });
        AddToggle("Use the entire screen edge to reveal or hide the dock", dock.Settings.FullScreenEdgeTrigger, value => { dock.Settings.FullScreenEdgeTrigger = value; PreviewSettings(); });
        var fullscreenMode = AddRow("Dock behaviour in full screen", new ComboBox
        {
            ItemsSource = new[] { L.Text("Follow normal visibility"),L.Text("Hide until revealed"),L.Text("Keep behind apps") },
            SelectedIndex = (int)dock.Settings.FullscreenMode
        });
        fullscreenMode.SelectionChanged += (_, _) =>
        {
            if (fullscreenMode.SelectedIndex < 0) return;
            dock.Settings.FullscreenMode = (FullscreenBehavior)fullscreenMode.SelectedIndex;
            PreviewSettings();
        };
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Hide until revealed lets you bring the dock back with the screen edge or dock shortcut.") });
        var fullscreenExclusions = new Button { Content = L.Text("Fullscreen exclusions\u2026"), Tag = "FullscreenExclusions", HorizontalAlignment = HorizontalAlignment.Stretch };
        fullscreenExclusions.Click += async (_, _) => await EditFullscreenExclusions(); panel.Children.Add(fullscreenExclusions);
        var monitors = Native.Monitors();
        var displayOptions = new[] { "All Monitors" }.Concat(monitors.Select(m => m.Label)).ToList();
        int selectedDisplay = dock.Settings.ShowOnAllMonitors ? 0 : 1 + Math.Max(0, monitors.FindIndex(m => m.Identity == dock.Settings.Monitor || m.Device == dock.Settings.Monitor || string.IsNullOrEmpty(dock.Settings.Monitor) && m.Primary));
        var display = AddRow("Display", new ComboBox { ItemsSource = displayOptions, SelectedIndex = selectedDisplay });
        display.SelectionChanged += (_, _) =>
        {
            if (display.SelectedIndex < 0) return;
            dock.Settings.ShowOnAllMonitors = display.SelectedIndex == 0;
            if (display.SelectedIndex > 0) dock.Settings.Monitor = monitors[display.SelectedIndex - 1].Identity;
            PreviewSettings();
            placementDisplay = display.SelectedIndex > 0 ? monitors[display.SelectedIndex - 1].Identity : dock.DisplayIdentity;
            ShowSettings();
        };
        AddToggle("Hold Shift to drag items outside the dock", dock.Settings.RequireShiftToDragRemove, value => { dock.Settings.RequireShiftToDragRemove = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("When icon positions are locked, hold Alt to drag an item out of the dock.") });
        AddToggle("Group windows of the same application", dock.Settings.GroupWindows, value => { dock.Settings.GroupWindows = value; PreviewSettings(); });
        var windowThumbnails = AddToggle("Show window thumbnails", dock.Settings.ShowUngroupedWindowThumbnails, value => { dock.Settings.ShowUngroupedWindowThumbnails = value; PreviewSettings(); });
        var thumbnailCorners = AddRow("Window thumbnail corners", new ComboBox
        {
            ItemsSource = new[] { L.Text("Dynamic"),L.Text("Rounded"),L.Text("Squared") },
            SelectedIndex = (int)dock.Settings.ThumbnailCorners,
            IsEnabled = windowThumbnails.IsOn
        });
        thumbnailCorners.SelectionChanged += (_, _) =>
        {
            if (thumbnailCorners.SelectedIndex < 0) return;
            dock.Settings.ThumbnailCorners = (ThumbnailCornerStyle)thumbnailCorners.SelectedIndex;
            PreviewSettings();
        };
        var thumbnailBadges = AddToggle("Show app badges on window thumbnails", dock.Settings.ShowThumbnailAppBadges,
            value => { dock.Settings.ShowThumbnailAppBadges = value; PreviewSettings(); });
        thumbnailBadges.IsEnabled = windowThumbnails.IsOn;
        var explorerBadge = AddToggle("Use Explorer location icons on window thumbnails", dock.Settings.UseExplorerLocationThumbnailBadge,
            value => { dock.Settings.UseExplorerLocationThumbnailBadge = value; PreviewSettings(); });
        explorerBadge.IsEnabled = windowThumbnails.IsOn && thumbnailBadges.IsOn;
        thumbnailBadges.Toggled += (_, _) => explorerBadge.IsEnabled = windowThumbnails.IsOn && thumbnailBadges.IsOn;
        windowThumbnails.Toggled += (_, _) =>
        {
            thumbnailCorners.IsEnabled = windowThumbnails.IsOn;
            thumbnailBadges.IsEnabled = windowThumbnails.IsOn;
            explorerBadge.IsEnabled = windowThumbnails.IsOn && thumbnailBadges.IsOn;
        };
        AddToggle("Combine dock icons with running applications", dock.Settings.CombinePinnedIconsWithRunningApplications, value => { dock.Settings.CombinePinnedIconsWithRunningApplications = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("When Combine pinned and running apps is off, pinned icons remain launchers and open windows appear in the running section.") });
        var launcherIndicators = AddRow("Pinned launcher indicators", new ComboBox { ItemsSource = new[] { L.Text("None"),L.Text("Item indicator"),L.Text("Group count"),L.Text("Both") }, SelectedIndex = (int)dock.Settings.PinnedLauncherIndicators });
        launcherIndicators.SelectionChanged += (_, _) => { if (launcherIndicators.SelectedIndex >= 0) { dock.Settings.PinnedLauncherIndicators = (SeparatePinnedIndicators)launcherIndicators.SelectedIndex; PreviewSettings(); } };
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Shown on pinned apps when pinned and running apps are separate. Group counts appear for two or more windows.") });
        var groupedClick = AddRow("When clicking an app with multiple windows", new ComboBox { ItemsSource = new[] { L.Text("Show window list"),L.Text("Activate last used window"),L.Text("Cycle windows") }, SelectedIndex = (int)dock.Settings.GroupedClickBehavior });
        groupedClick.SelectionChanged += (_, _) => { if (groupedClick.SelectedIndex >= 0) { dock.Settings.GroupedClickBehavior = (GroupedClickBehavior)groupedClick.SelectedIndex; PreviewSettings(); } };
        AddToggle("Show items from all virtual desktops", dock.Settings.ShowItemsFromAllVirtualDesktops, value => { dock.Settings.ShowItemsFromAllVirtualDesktops = value; PreviewSettings(); });
        AddToggle("Show dock in Task View", dock.Settings.ShowInTaskView, value => { dock.Settings.ShowInTaskView = value; PreviewSettings(); });
        var bridgeHint = new TextBlock { Tag = "Show dock in Task View", TextWrapping = TextWrapping.Wrap, Opacity = .7, FontSize = 12 };
        bridgeHint.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.Text("Showing the dock in Task View requires Windhawk and the ") });
        bridgeHint.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.Text("WinMac Dock Task View Bridge"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        bridgeHint.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.Text(" mod. ") });
        static Microsoft.UI.Xaml.Documents.Run StatusRun((string Text, string? ColorResource) status)
        {
            var run = status.ColorResource == null ? new Microsoft.UI.Xaml.Documents.Run()
                : (Microsoft.UI.Xaml.Documents.Run)Microsoft.UI.Xaml.Markup.XamlReader.Load("<Run xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource " + status.ColorResource + "}'/>");
            run.Text = status.Text;
            return run;
        }
        bridgeHint.Inlines.Add(StatusRun(dock.TaskViewBridgeStatus()));
        AddSettingDescription((Grid)panel.Children[^1], bridgeHint);
        AddToggle("Show icon labels", dock.Settings.ShowIconLabels, value => { dock.Settings.ShowIconLabels = value; PreviewSettings(); });
        AddToggle("Show file extensions", dock.Settings.ShowFileExtensionsInTooltips, value => { dock.Settings.ShowFileExtensionsInTooltips = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Shows file extensions in dock file tooltips and folder flyouts.") });
        var highlightMode = AddRow("Icon highlight style", new ComboBox { ItemsSource = new[] { L.Text("Background"),L.Text("Border"),L.Text("Background + border") }, SelectedIndex = (int)dock.Settings.HighlightMode });
        highlightMode.SelectionChanged += (_, _) => { if (highlightMode.SelectedIndex >= 0) { dock.Settings.HighlightMode = (DockHighlightMode)highlightMode.SelectedIndex; PreviewSettings(); } };
        AddToggle("Show icons in menus", dock.Settings.ShowMenuGlyphs, value => { dock.Settings.ShowMenuGlyphs = value; PreviewSettings(); });
        AddPercentSlider("Hover magnification", dock.Settings.HoverMagnificationPercent, value => { dock.Settings.HoverMagnificationPercent = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Hover magnification grows icons toward the desktop and moves neighboring items aside. At 100%, icons can grow to twice their size when space allows. Disabling animations also disables magnification.") });
        AddOddSlider("Magnification span", dock.Settings.MagnificationSpan, value => { dock.Settings.MagnificationSpan = value; PreviewSettings(); });
        AddNumber("Magnification transition (ms)", dock.Settings.MagnificationMs, 0, 1000, value => { dock.Settings.MagnificationMs = value; PreviewSettings(); });
        AddNumber("Dock animation (ms)", dock.Settings.AnimationMs, 0, 1000, value => { dock.Settings.AnimationMs = value; PreviewSettings(); });
        AddNumber("Click animation duration (ms)", dock.Settings.RunningClickAnimationMs, 50, 2000, value => { dock.Settings.RunningClickAnimationMs = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Controls the click pulse for running apps and the Start button.") });
        AddNumber("Launch and attention bounce duration (ms)", dock.Settings.LaunchBounceMs, 100, 2000, value => { dock.Settings.LaunchBounceMs = value; PreviewSettings(); });
        // Opt-in only until the minimize animation setting is ready to return.
#if WINMAC_EXPERIMENTAL_MINIMIZE_ANIMATION
        var minimizeEffect = AddRow("Minimize animation", new ComboBox { ItemsSource = new[] { L.Text("Default"),L.Text("Genie") }, SelectedIndex = dock.Settings.UseGenieMinimizeAnimation ? 1 : 0 });
        minimizeEffect.SelectionChanged += (_, _) => { dock.Settings.UseGenieMinimizeAnimation = minimizeEffect.SelectedIndex == 1; PreviewSettings(); };
        var genieHint = new TextBlock { TextWrapping = TextWrapping.Wrap };
        genieHint.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.Text("Using the Genie animation requires Windhawk and the ") });
        genieHint.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.Text("MacOS Minimize Animation"), FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        genieHint.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.Text(" mod. ") });
        var lastGenieStatus = dock.GenieStatus();
        genieHint.Inlines.Add(StatusRun(lastGenieStatus));
        void RefreshGenieStatus()
        {
            var current = dock.GenieStatus();
            if (current == lastGenieStatus) return;
            genieHint.Inlines.RemoveAt(genieHint.Inlines.Count - 1);
            genieHint.Inlines.Add(StatusRun(current));
            lastGenieStatus = current;
        }
        var genieStatusTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        genieStatusTimer.Tick += (_, _) => RefreshGenieStatus();
        genieHint.Loaded += (_, _) => { RefreshGenieStatus(); genieStatusTimer.Start(); };
        genieHint.Unloaded += (_, _) => genieStatusTimer.Stop();
        AddSettingDescription((Grid)panel.Children[^1], genieHint);
#endif
        AddNumber("Automatic hide delay (ms)", dock.Settings.HideDelayMs, 0, 5000, value => { dock.Settings.HideDelayMs = value; PreviewSettings(); });
        AddNumber("Edge reveal delay (ms)", dock.Settings.RevealDelayMs, 0, 2000, value => { dock.Settings.RevealDelayMs = value; PreviewSettings(); });
        var magnification = AddToggle("Enable magnification", LayoutMagnificationEnabled, value => { LayoutMagnificationEnabled = value; PreviewMotionSettings(); });
        AddDisplayScopeNote();
        magnification.IsEnabled = !dock.Settings.ReduceMotion;
        var magnificationRow = (FrameworkElement)panel.Children[^1];
        magnificationRow.Opacity = dock.Settings.ReduceMotion ? .5 : 1;
        var animations = AddRow("Animations", new ComboBox
        {
            ItemsSource = new[] { L.Text("Windows default"), L.Text("Enabled"), L.Text("Disabled") },
            SelectedIndex = dock.Settings.ReduceMotion ? 2 : dock.Settings.FollowWindowsAnimations ? 0 : 1
        });
        animations.SelectionChanged += (_, _) =>
        {
            if (animations.SelectedIndex < 0) return;
            dock.Settings.ReduceMotion = animations.SelectedIndex == 2;
            dock.Settings.FollowWindowsAnimations = animations.SelectedIndex == 0;
            magnification.IsEnabled = !dock.Settings.ReduceMotion;
            magnificationRow.Opacity = dock.Settings.ReduceMotion ? .5 : 1;
            PreviewMotionSettings();
        };
        AddToggle("Use Explorer's delete confirmation dialogue", dock.Settings.ConfirmContextMenuDelete, value => { dock.Settings.ConfirmContextMenuDelete = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Follows the Windows delete confirmation setting. If confirmations are disabled in Windows, enabling this option will not turn them on.") });
        AddToggle("Show Dock settings in item context menus", dock.Settings.ShowDockSettingsInItemMenus, value => { dock.Settings.ShowDockSettingsInItemMenus = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("When enabled, hold Alt and right-click the dock to show Exit in the dock menu.") });
        AddToggle("Use a keyboard shortcut to show or hide the dock", dock.Settings.HotkeyEnabled, value => { dock.Settings.HotkeyEnabled = value; PreviewSettings(); });
        AddShortcutRow();
        AddToggle("Run at startup", dock.Settings.StartAtLogin, value => { dock.Settings.StartAtLogin = value; PreviewSettings(); });
        AddToggle("Always run as administrator", dock.Settings.AlwaysRunAsAdministrator, value => { dock.Settings.AlwaysRunAsAdministrator = value; PreviewSettings(); });
        AddSettingDescription((Grid)panel.Children[^1], new TextBlock { Text = L.Text("Applies after restarting the dock. Windows will ask for permission when elevation is required.") });
        var restartElevated = new Button
        {
            Content = L.Text("Restart WinMac Dock as administrator"),
            IsEnabled = !DockWindow.IsElevated
        };
        restartElevated.Click += (_, _) => (App.Dock ?? dock).RestartDock(true);
        var elevationRow = new Grid { ColumnSpacing = 12, Tag = "Restart WinMac Dock as administrator" };
        elevationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        elevationRow.ColumnDefinitions.Add(new ColumnDefinition());
        elevationRow.Children.Add(restartElevated);
        if (!restartElevated.IsEnabled)
        {
            var elevated = new TextBlock { Text = L.Text("Running as administrator"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            void UpdateColor() => elevated.Foreground = StatusBrush(elevated.ActualTheme, 0x974600, 0xFFB366);
            elevated.ActualThemeChanged += (_, _) => UpdateColor();
            UpdateColor();
            Grid.SetColumn(elevated, 1);
            elevationRow.Children.Add(elevated);
        }
        panel.Children.Add(elevationRow);
        // A fresh Settings window always begins with the everyday controls.
        OrganizeCategories();
    }
    private void OrganizeCategories()
    {
        if (settingsSearch != null) settingsSearch.ItemsSource = null;
        categories.Clear();
        var descriptions = new Dictionary<string, string>
        {
            ["General"] = "Everyday controls, startup, and dock management.",
            ["Appearance"] = "Theme, size, background material, and visual indicators.",
            ["Positioning"] = "Where the dock appears and how it fits the display.",
            ["Visibility"] = "Visibility, windows, and workspace behaviour.",
            ["Effects"] = "Customize visual effects and animations throughout the dock.",
            ["Exclusions"] = "Choose which running windows are hidden from the dock.",
            ["Advanced"] = "Configure taskbar visibility, context menus, and item interactions."
        };
        foreach (var (name, pageDescription) in descriptions)
        {
            var categoryPanel = new StackPanel { Spacing = 18, Padding = new Thickness(28, 4, 20, 28), HorizontalAlignment = HorizontalAlignment.Stretch };
            categories[name] = categoryPanel;
        }

        var sections = new Dictionary<(string Category, string Title), StackPanel>();
        var sectionCards = new Dictionary<StackPanel, Border>();
        var sectionGroups = new Dictionary<StackPanel, StackPanel>();
        StackPanel Section(string category, string title, string description)
        {
            var key = (category, title);
            if (sections.TryGetValue(key, out var existing)) return existing;
            var body = new StackPanel { Padding = new Thickness(20, 0, 20, 0) };
            var group = CreateSettingsSection(title, body, out var card, description);
            categories[category].Children.Add(group);
            sectionCards[body] = card;
            sectionGroups[body] = group;
            sections[key] = body;
            return body;
        }
        (string Category, string Section, string Description) Classify(string text, string currentCategory, string currentSection)
        {
            if (text is "Start dock hidden" or "Reserve space for the dock")
                return ("Visibility", "Dock", "Control when the dock stays visible and how it returns.");
            if (text == "Animate dock on startup")
                return ("Effects", "Startup", "Choose how the dock appears when the app starts.");
            if (text is "Hide Windows taskbar" or "Hide Windows taskbar status")
                return ("Advanced", "Windows taskbar", "Choose whether to hide the Windows taskbar while the dock is running.");
            if (text is "Activate dock through screen-edge gap" or "Gap from screen edge")
                return ("Effects", "Screen-edge gap", "Choose the dock gap and whether clicks pass through it.");
            if (text == "Animations") return ("Effects", "Motion", "Fine-tune hover and launch animation timing.");
            if (text == "Use Explorer's delete confirmation dialogue" || text.StartsWith("Hold Shift to drag items outside", StringComparison.OrdinalIgnoreCase)) return ("Advanced", "Items", "Choose how dock items can be moved and removed.");
            if (text is "Dock behaviour in full screen" or "FullscreenExclusions")
                return ("Exclusions", "Fullscreen", "Choose how the dock behaves around fullscreen apps.");
            if (text is "Mouse reveal behaviour" or "Temporary overlay hide delay (ms)" or "Edge reveal delay (ms)"
                or "Use the entire screen edge to reveal or hide the dock")
                return ("Visibility", "Mouse reveal", "Choose how the pointer reveals the dock at the screen edge.");
            if (text is "Disable app attention animations" or "App attention animation")
                return ("Effects", "App attention", "Choose how apps animate when they need your attention.");
            if (text is "Animate folder flyout closing" or "Animate folder flyout opening" or "Animate folder stacks")
                return ("Effects", "Folder flyouts", "Choose how folder flyouts and their stack previews animate.");
            if (text == "Show dock when an app needs attention")
                return ("Visibility", "Dock", "Control when the dock stays visible and how it returns.");
            if (text is "Show window thumbnails" or "Show app badges on window thumbnails" or "Window thumbnail corners" or "Use Explorer location icons on window thumbnails")
                return ("Appearance", "Window thumbnails", "Choose how window previews and their badges look.");
            if (text is "Keep dock visible when peeking at the desktop" or "Show items from all virtual desktops" or "Show dock in Task View")
                return ("Visibility", "Desktop & Task View", "Choose where the dock appears across desktops and Task View.");
            if (text is "Minimize to dock" or "Show minimized applications only")
                return ("Visibility", "Windows & tasks", "Choose which window items appear and how they behave.");
            if (text is "Always run as administrator" or "Restart WinMac Dock as administrator" || text.StartsWith("Applies after restarting the dock.", StringComparison.Ordinal)) return ("General", "Permissions", "Choose the permissions the dock requests when it starts.");
            if (text == "Dock display language") return ("General", "Language", "");
            if (text == "Installed version") return ("General", "Version & updates", "");
            if (text is "Show tray icon" or "Tray icon style" or "Toggle dock visibility with a single click" or "Run at startup") return ("General", "Startup & tray", "Choose how the dock starts and whether it appears in the notification area.");
            if (text == "Minimize animation" || text.StartsWith("Click animation duration", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Launch and attention bounce", StringComparison.OrdinalIgnoreCase)) return ("Effects", "Motion", "Fine-tune hover and launch animation timing.");
            if (text.StartsWith("Hover magnification", StringComparison.OrdinalIgnoreCase)) return ("Effects", "Motion", "Fine-tune hover and launch animation timing.");
            if (text.Contains("shortcut", StringComparison.OrdinalIgnoreCase)) return ("General", "Shortcut", "Choose the keyboard shortcut that shows or hides the dock.");
            if (text.Contains("sign-in", StringComparison.OrdinalIgnoreCase) || text.Contains("configuration folder", StringComparison.OrdinalIgnoreCase)) return ("General", "Startup & tray", "Choose how the dock starts and whether it appears in the notification area.");
            if (text == "Show indicators for unpinned items" || text.StartsWith("Unpinned indicator ", StringComparison.Ordinal)) return ("Effects", "Indicators", "Show running-app indicators on unpinned icons and window thumbnails.");
            if (text == "Pill size" || text.Contains("indicator", StringComparison.OrdinalIgnoreCase)) return ("Appearance", "Indicators", "Configure grouping marks and running-app indicators.");
            if (text == "Show icons in menus") return ("Advanced", "Context menus", "Choose which commands and icons appear in item menus.");
            if (text is "Preferred dock icon size" or "Icon size" or "Folder flyout icon size" or "Custom folder flyout icon size" || text == "Show file extensions" || text.Contains("icon label", StringComparison.OrdinalIgnoreCase)) return ("Appearance", "Icons", "Configure icon labels and highlights.");
            if (text.Contains("margin", StringComparison.OrdinalIgnoreCase) || text.Contains("gap", StringComparison.OrdinalIgnoreCase) || text.Contains("Space between", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Negative values", StringComparison.OrdinalIgnoreCase)) return ("Positioning", "Spacing & margins", "Adjust icon spacing, dock gaps, and margins.");
            if (text is "Show icon highlights" or "Show icon highlights on hover" or "Icon highlight style") return ("Appearance", "Icons", "Configure icon labels and highlights.");
            if (text is "Focus newly launched windows" or "Prevent double-clicks from launching multiple windows") return ("Advanced", "App launches", "Choose how apps and new windows open from the Dock.");
            if (text is "Middle mouse button" or "Mouse scroll wheel action" or "Use wheel action with Ctrl or Alt when Dock needs to be scrolled") return ("Advanced", "Mouse actions", "Choose how the dock responds to middle-clicks and scrolling.");
            if (text is "Show dock shadow" or "Show flyout shadows") return ("Advanced", "Shadows", "Choose whether the dock and its flyouts cast shadows. Settings and Properties follow Windows appearance settings.");
            if (text is "Enable rounded corners" or "Show border around dock" or "Dock border colour" or "Dock border opacity") return ("Appearance", "Dock", "Adjust the dock’s corners and border.");
            if (text.Contains("Dock background", StringComparison.OrdinalIgnoreCase) || text.Contains("material", StringComparison.OrdinalIgnoreCase) || text.Contains("opacity", StringComparison.OrdinalIgnoreCase) || text.Contains("tint", StringComparison.OrdinalIgnoreCase)) return ("Appearance", "Theme", "Choose the dock theme, background effect, and transparency.");
            if (text == "Hide leading automatic separator") return ("Advanced", "Separators", "Control the divider between pinned and automatic items.");
            if (text.Equals("Span the full screen edge", StringComparison.OrdinalIgnoreCase) || text.Contains("Span only for maximized windows or full edge coverage", StringComparison.OrdinalIgnoreCase) || text.Contains("while spanning", StringComparison.OrdinalIgnoreCase)) return ("Effects", "Screen-edge spanning", "Choose when the dock fills the screen edge and how its corners look while spanning.");
            if (text == "Appearance") return ("Appearance", "Theme", "Choose the dock theme, background effect, and transparency.");
            if (text.Contains("position", StringComparison.OrdinalIgnoreCase) || text.Contains("alignment", StringComparison.OrdinalIgnoreCase) || text.Contains("margin", StringComparison.OrdinalIgnoreCase) || text.Contains("gap", StringComparison.OrdinalIgnoreCase) || text.Contains("Display", StringComparison.OrdinalIgnoreCase) || text.Contains("Space between", StringComparison.OrdinalIgnoreCase)) return ("Positioning", text.Contains("margin", StringComparison.OrdinalIgnoreCase) ? "Spacing & margins" : "Placement", "Choose the dock edge, alignment, and display.");
            if (text.Contains("fullscreen", StringComparison.OrdinalIgnoreCase) || text.Contains("Visibility", StringComparison.OrdinalIgnoreCase) || text.Contains("hide", StringComparison.OrdinalIgnoreCase) || text.Contains("reveal", StringComparison.OrdinalIgnoreCase) || text.Contains("Task View", StringComparison.OrdinalIgnoreCase) || text.Contains("attention", StringComparison.OrdinalIgnoreCase) || text.Contains("taskbar", StringComparison.OrdinalIgnoreCase)) return ("Visibility", "Dock", "Control when the dock stays visible and how it returns.");
            if (text.Contains("minimiz", StringComparison.OrdinalIgnoreCase) || text.Contains("window", StringComparison.OrdinalIgnoreCase) || text.Contains("virtual desktop", StringComparison.OrdinalIgnoreCase) || text.Contains("Group windows", StringComparison.OrdinalIgnoreCase) || text.Contains("Combine dock", StringComparison.OrdinalIgnoreCase)) return ("Visibility", "Windows & tasks", "Set how running windows appear and interact with the dock.");
            if (text.Contains("Show Dock settings in item context menus", StringComparison.OrdinalIgnoreCase)) return ("Advanced", "Context menus", "Choose which commands appear in item menus.");
            if (text.Contains("magnif", StringComparison.OrdinalIgnoreCase) || text.Contains("animation", StringComparison.OrdinalIgnoreCase) || text.Contains("motion", StringComparison.OrdinalIgnoreCase)) return ("Effects", "Motion", "Fine-tune hover and launch animation timing.");
            return (currentCategory, currentSection, "");
        }

        Section("General", "Version & updates", "");
        Section("General", "Language", "");
        Section("General", "Startup & tray", "Choose how the dock starts and whether it appears in the notification area.");
        Section("General", "Shortcut", "Choose the keyboard shortcut that shows or hides the dock.");
        Section("Appearance", "Theme", "Choose the dock theme, background effect, and transparency.");
        Section("Appearance", "Dock", "Adjust the dock’s corners and border.");
        Section("Visibility", "Dock", "Control when the dock stays visible and how it returns.");
        Section("Visibility", "Mouse reveal", "Choose how the pointer reveals the dock at the screen edge.");
        Section("Visibility", "Windows & tasks", "Choose which window items appear and how they behave.");
        Section("Visibility", "Desktop & Task View", "Choose where the dock appears across desktops and Task View.");
        Section("Effects", "Motion", "Fine-tune hover and launch animation timing.");
        var orderSection = Section("Advanced", "Items order", "Drag groups to change their order after pinned items.");
        Section("Advanced", "Items", "Choose how dock items can be moved and removed.");
        Section("Advanced", "Context menus", "Choose which commands and icons appear in item menus.");
        Section("Exclusions", "Fullscreen", "Choose how the dock behaves around fullscreen apps.");
        panel.Children.RemoveAt(0); panel.Children.RemoveAt(0);
        var category = "General"; var section = "Startup & tray"; var description = "Choose how the dock starts and whether it appears in the notification area.";
        foreach (var child in panel.Children.ToArray())
        {
            var text = (child as FrameworkElement)?.Tag?.ToString() ?? child switch { TextBlock t => t.Text ?? "", ContentControl c => c.Content?.ToString() ?? "", _ => child.GetType().GetProperty("Header")?.GetValue(child)?.ToString() ?? "" };
            text = L.Source(text);
            if (text == "Inner dock margins (physical pixels)") { category = "Positioning"; section = "Spacing & margins"; description = "Adjust the dock footprint on screen."; continue; }
            panel.Children.Remove(child);
            if (child is not Slider || !string.IsNullOrWhiteSpace(text)) (category, section, description) = Classify(text, category, section);
            var body = Section(category, section, description);
            if (child is Grid optionRow)
            {
                ApplyCardRowLayout(optionRow, body.Children.Count > 0 && text != "Restart WinMac Dock as administrator");
            }
            else if (child is FrameworkElement content)
                content.Margin = new Thickness(content.Margin.Left, content.Margin.Top + 8, content.Margin.Right, content.Margin.Bottom + 8);
            body.Children.Add(child);
        }
        AddAutomaticItemOrder(orderSection);
        var exclusions = Section("Exclusions", "Process exclusion list",
            "Hide running apps and their windows from the Dock. Any matching rule applies, regardless of case. Pinned shortcuts stay visible.");
        var rules = dock.Settings.Exclusions;
        AddExclusionList("Window title", "Example: Downloads; *Setup*", rules.WindowTitles, values => rules.WindowTitles = values);
        AddExclusionList("Process name", "Example: notepad.exe; helper*.exe", rules.ProcessNames, values => rules.ProcessNames = values);
        AddExclusionList("Class name", "Example: CabinetWClass; Chrome_WidgetWin_?", rules.ClassNames, values => rules.ClassNames = values);

        void AddExclusionList(string label, string placeholder, List<string> values, Action<List<string>> update)
        {
            var input = new TextBox
            {
                Header = L.Text(label), PlaceholderText = L.Text(placeholder),
                Text = string.Join("; ", values), TextWrapping = TextWrapping.Wrap
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(input, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Disabled);
            input.TextChanged += (_, _) =>
            {
                update(input.Text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList());
                PreviewSettings();
            };
            var row = new Grid { Tag = label };
            row.Children.Add(input);
            ApplyCardRowLayout(row, exclusions.Children.Count > 0);
            exclusions.Children.Add(row);
        }
        SplitAppearanceCards();
        ShowCategory(selectedCategory);

        void SplitAppearanceCards()
        {
            foreach (var entry in sections)
            {
                var body = entry.Value;
                void MoveAfter(string label, string preceding)
                {
                    var row = body.Children.OfType<FrameworkElement>().FirstOrDefault(row => row.Tag?.ToString() == label);
                    var anchor = body.Children.OfType<FrameworkElement>().FirstOrDefault(row => row.Tag?.ToString() == preceding);
                    if (row == null || anchor == null) return;
                    body.Children.Remove(row);
                    body.Children.Insert(body.Children.IndexOf(anchor) + 1, row);
                }
                MoveAfter("Use Explorer's delete confirmation dialogue", "Hold Shift to drag items outside the dock");
                MoveAfter("Icon highlight style", "Show icon highlights");
                MoveAfter("Show icon highlights on hover", "Icon highlight style");
                MoveAfter("Show indicators for grouped windows", "Item indicator accent colour");
                MoveAfter("Keep indicators at icon base", "Automatic item indicator shape");
                MoveAfter("Square indicators with square corners", "Keep indicators at icon base");
                MoveAfter("Enable rounded corners", "Dock border opacity");
                MoveAfter("Automatic hide delay (ms)", "Dock visibility");
                MoveAfter("Hide Windows taskbar", "Show dock when an app needs attention");
                if (taskbarStatus != null && body.Children.Contains(taskbarStatus))
                {
                    var toggle = body.Children.OfType<Grid>().FirstOrDefault(row => row.Tag?.ToString() == "Hide Windows taskbar");
                    if (toggle != null) { body.Children.Remove(taskbarStatus); body.Children.Insert(body.Children.IndexOf(toggle) + 1, taskbarStatus); }
                }
                var hover = body.Children.OfType<FrameworkElement>().FirstOrDefault(row => (row.Tag?.ToString() ?? "").StartsWith("Hover magnification"));
                var magnify = body.Children.OfType<FrameworkElement>().FirstOrDefault(row => row.Tag?.ToString() == "Enable magnification");
                if (hover != null && magnify != null) { body.Children.Remove(magnify); body.Children.Insert(body.Children.IndexOf(hover), magnify); }
                var originalCard = sectionCards[body];
                var group = sectionGroups[body];
                var rows = body.Children.ToArray();
                var breaks = new HashSet<string>
                {
                    "Tint colour", "Show border around dock", "Animate folder stacks",
                    "Show file extensions", "Show icon labels", "Enable rounded corners",
                    "Show indicators for grouped windows", "Keep indicators at icon base",
                    "Square indicators with square corners", "Show indicators for auto-pinned items", "Use Explorer location icons on window thumbnails",
                    "Hide Windows taskbar", "Group windows of the same application", "Minimize animation", "Animations", "Process name", "Class name",
                    "Keep dock visible when peeking at the desktop", "Show items from all virtual desktops", "Show dock in Task View"
                };
                if (!rows.Skip(1).OfType<FrameworkElement>().Any(row => breaks.Contains(row.Tag?.ToString() ?? ""))) continue;
                body.Children.Clear();
                group.Children.Remove(originalCard);
                group.Spacing = 4;
                if (group.Children[0] is FrameworkElement heading) heading.Margin = new Thickness(0, 0, 0, 4);
                StackPanel? current = null;
                foreach (var child in rows)
                {
                    if (current == null || (child is FrameworkElement row && breaks.Contains(row.Tag?.ToString() ?? "")))
                    {
                        current = new StackPanel { Padding = new Thickness(20, 0, 20, 0) };
                        group.Children.Add(new Border
                        {
                            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = current
                        });
                    }
                    if (child is Grid option)
                    {
                        option.BorderThickness = new Thickness(0);
                        ApplyCardRowLayout(option, current.Children.Count > 0);
                    }
                    current.Children.Add(child);
                }
            }
        }
    }
    private static StackPanel CreateSettingsSection(string title, StackPanel body, out Border card, string description = "")
    {
        card = new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = body
        };
        var heading = new TextBlock { Tag = title, Text = L.Text(title), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        return SettingsGroup(heading, card, description);
    }

    private void ShowCategory(string category)
    {
        if (ItemSettingsPages.Contains(category)) EnsureItemSettingsPage(category);
        if (!categories.TryGetValue(category, out var selected)) return;
        detailBackAction = null;
        detailBackHost.Content = null;
        detailBackHost.Visibility = Visibility.Collapsed;
        categoryDescription.Visibility = Visibility.Visible;
        categoryTitle.Text = L.Text(category);
        categoryDescription.Text = category switch
        {
            "General" => L.Text("Everyday controls, startup, and dock management."),            "Appearance" => L.Text("Theme, size, background material, and visual indicators."),            "Positioning" => L.Text("Where the dock appears and how it fits the display."),            "Visibility" => L.Text("Visibility, windows, and workspace behaviour."),            "Effects" => L.Text("Customize visual effects and animations throughout the dock."),            "Exclusions" => L.Text("Separate rules with semicolons. Use * for any number of characters and ? for one character."),            "Modules" => L.Text("Customize modules and their behaviour."),            "Folders" => L.Text("Customize pinned folders and their behaviour."),            "Applications" => L.Text("Customize pinned applications and their behaviour."),            _ => L.Text("Configure taskbar visibility, context menus, and item interactions.")
        };
        bool emptyFolders = category == "Folders" && selected.Children.Count == 1 && selected.Children[0] is TextBlock;
        categoryScroll.VerticalContentAlignment = emptyFolders ? VerticalAlignment.Center : VerticalAlignment.Top;
        categoryScroll.Content = selected;
        categoryScroll.ChangeView(null, 0, null, true);
    }
    public void SyncDockPosition()
    {
        UpdateAlignmentNote();
        if (!dock.Settings.ShowOnAllMonitors || !MultipleDisplays) placementDisplay = dock.DisplayIdentity;
        UpdateSettingsTitle();
        if (dockPosition != null && dockPosition.SelectedIndex != Array.IndexOf(DockWindow.PositionChoices, Placement.Edge)) dockPosition.SelectedIndex = Array.IndexOf(DockWindow.PositionChoices, Placement.Edge);
        if (dockAlignment != null && dockAlignment.SelectedIndex != (int)Placement.Alignment) dockAlignment.SelectedIndex = (int)Placement.Alignment;
    }
    private void AddDockTintControls()
    {
        var mode = AddRow("Tint colour", new ComboBox { ItemsSource = new[] { L.Text("Default"),L.Text("Windows accent"),L.Text("Custom") }, SelectedIndex = (int)dock.Settings.TintMode });
        var picker = new ColorPicker { IsAlphaEnabled = false, IsAlphaSliderVisible = false, IsAlphaTextInputVisible = false,
            Color = AppearanceColor.Resolve(dock.Settings.TintColour, Microsoft.UI.Colors.Gray, 100) };
        var custom = AddRow("Custom tint colour", new Button { Content = dock.Settings.TintColour, Flyout = new Flyout { Content = picker } });
        var customRow = panel.Children[^1];
        var strength = AddRow("Tint strength (%)", new Slider { Minimum = 0, Maximum = 100, Value = dock.Settings.TintStrength,
            StepFrequency = 1, IsThumbToolTipEnabled = true, Foreground = AccentBrush() });
        var strengthRow = panel.Children[^1];
        void RefreshTintControls()
        {
            customRow.Visibility = dock.Settings.TintMode == DockTintMode.Custom ? Visibility.Visible : Visibility.Collapsed;
            strengthRow.Visibility = dock.Settings.TintMode == DockTintMode.Default ? Visibility.Collapsed : Visibility.Visible;
        }
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex >= 0) { dock.Settings.TintMode = (DockTintMode)mode.SelectedIndex; RefreshTintControls(); PreviewSettings(); } };
        picker.ColorChanged += (_, e) => { dock.Settings.TintColour = $"#{e.NewColor.R:X2}{e.NewColor.G:X2}{e.NewColor.B:X2}"; custom.Content = dock.Settings.TintColour; PreviewSettings(); };
        strength.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { dock.Settings.TintStrength = (int)Math.Round(e.NewValue); PreviewSettings(); } };
        RefreshTintControls();
    }
    private void AddBackdropControls()
    {
        var modes = new[] { DockMaterial.Default, DockMaterial.None, DockMaterial.Acrylic, DockMaterial.Mica };
        var material = AddRow("Dock background effect", new ComboBox { ItemsSource = new[] { L.Text("Default"),L.Text("None"),L.Text("Acrylic"),L.Text("Mica") }, SelectedIndex = Array.IndexOf(modes, dock.Settings.Material) });
        var help = new TextBlock { Tag = "Dock background effect", TextWrapping = TextWrapping.Wrap, Opacity = .65, FontSize = 12 };
        var status = new TextBlock { Tag = "Dock background effect", TextWrapping = TextWrapping.Wrap, Opacity = .7, FontSize = 12 };
        AddSettingDescription((Grid)panel.Children[^1], help);
        AddSettingDescription((Grid)panel.Children[^1], status);
        var controls = new StackPanel { Spacing = 12 }; panel.Children.Add(controls);
        void Refresh()
        {
            controls.Children.Clear();
            controls.Visibility = dock.Settings.Material == DockMaterial.Default ? Visibility.Collapsed : Visibility.Visible;
            bool plain = dock.Settings.Material == DockMaterial.None;

            status.Visibility = dock.Settings.Material == DockMaterial.Default ? Visibility.Collapsed : Visibility.Visible;
            status.Text = L.Text(dock.BackdropStatus);
            if (dock.Settings.Material == DockMaterial.Default)
            {
                help.Text = L.Text("Uses the Windows taskbar-style acrylic preset. Windows controls its colours and transparency.");
                return;
            }

            var opacityLabel = new TextBlock { Text = L.Format($"{L.Text(plain ? "Background opacity" : "Material tint opacity")}: {dock.Settings.BackgroundStrength}%") };
            var opacity = new Slider { Minimum = 0, Maximum = 100, Value = dock.Settings.BackgroundStrength, StepFrequency = 1, IsThumbToolTipEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch, Foreground = AccentBrush() };
            opacity.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { var value = (int)Math.Round(e.NewValue); opacityLabel.Text = L.Format($"{L.Text(plain ? "Background opacity" : "Material tint opacity")}: {value}%"); dock.Settings.BackgroundStrength = value; PreviewSettings(); status.Text = L.Text(dock.BackdropStatus); } };
            if (!plain)
            {
                var luminosityName = dock.Settings.Material == DockMaterial.Acrylic ? "Background opacity" : "Wallpaper tint opacity";
                var luminosityLabel = new TextBlock { Text = L.Format($"{L.Text(luminosityName)}: {dock.Settings.MaterialLuminosity}%") };
                var luminosity = new Slider { Minimum = 0, Maximum = 100, Value = dock.Settings.MaterialLuminosity, StepFrequency = 1, IsThumbToolTipEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch, Foreground = AccentBrush() };
                luminosity.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { var value = (int)Math.Round(e.NewValue); luminosityLabel.Text = L.Format($"{L.Text(luminosityName)}: {value}%"); dock.Settings.MaterialLuminosity = value; PreviewSettings(); status.Text = L.Text(dock.BackdropStatus); } };
                controls.Children.Add(luminosityLabel); controls.Children.Add(luminosity);
            }
            controls.Children.Add(opacityLabel); controls.Children.Add(opacity);
            help.Text = plain ? L.Text("With Windows transparency effects on and high contrast off, 0% is transparent and 100% is solid. Otherwise the background is solid. No blur is applied.")
                : dock.Settings.Material == DockMaterial.Acrylic ? L.Text("Background opacity has the strongest effect on translucency. Material tint opacity changes the colour balance and can be subtle with a neutral tint. Windows controls the blur radius.")
                : L.Text("Mica uses the desktop wallpaper, not windows behind the dock. Wallpaper tint opacity changes its shading; it does not reveal live windows.");
        }
        material.SelectionChanged += (_, _) => { if (material.SelectedIndex >= 0) { dock.Settings.Material = modes[material.SelectedIndex]; PreviewSettings(); Refresh(); } };
        Refresh();
    }
    private T AddRow<T>(string label, T control) where T : FrameworkElement
    {
        panel.Children.Add(SettingRow(label, control)); return control;
    }
    // Matches the selected ToggleSwitch track, including the user's system accent.
    private static Brush AccentBrush() => (Brush)Application.Current.Resources["SystemControlHighlightAltAccentBrush"];
    private ToggleSwitch AddToggle(string text, bool value, Action<bool> change)
    {
        var control = new ToggleSwitch { IsOn = value };
        control.Toggled += (_, _) => change(control.IsOn);
        panel.Children.Add(SettingRow(text, control)); return control;
    }
    private static Grid ToggleRow(string text, bool value, Action<bool> change)
    {
        var control = new ToggleSwitch { IsOn = value };
        control.Toggled += (_, _) => change(control.IsOn);
        return SettingRow(text, control);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, TextBlock> settingSearchLabels = new();

    private static void ApplyCardRowLayout(Grid row, bool divider)
    {
        if (divider)
        {
            row.BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
            row.BorderThickness = new Thickness(0, 1, 0, 0);
        }
        row.Margin = new Thickness(-20, 0, -20, 0);
        row.Padding = new Thickness(20, 8, 20, 8);
        row.MinHeight = 0;
    }

    private static void AddSettingDescription(Grid row, TextBlock description)
    {
        description.FontSize = 12;
        description.Opacity = .68;
        description.TextWrapping = TextWrapping.Wrap;
        ((StackPanel)row.Children[0]).Children.Add(description);
    }

    private static Grid SettingRow(string label, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 20, MinHeight = 36, Tag = label };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = label switch
        {
            "Appearance" => "Theme",
            "Preferred dock icon size" => "Icon size",
            "Use a keyboard shortcut to show or hide the dock" => "Enable dock shortcut",
            "Hide immediately for fullscreen applications" => "Hide for fullscreen apps",
            "When clicking an app with multiple windows" => "Multi-window click action",
            "Combine dock icons with running applications" => "Combine pinned and running apps",
            "Disable app attention animations" => "Disable attention animations",
            "Show dock when an app needs attention" => "Show dock for app attention",
            "Show items from all virtual desktops" => "Show windows from all virtual desktops",
            _ => label
        };
        var text = new TextBlock { Text = L.Text(caption), FontSize = 14, TextWrapping = TextWrapping.Wrap };
        var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        string? badge = label == "Dock display language" ? "Experimental" : SettingsBadge.NewSettings.Contains(label) ? "New" : null;
        labels.Children.Add(badge == null ? text : SettingsBadge.Caption(text, badge));
        if (badge != null)
            labels.SizeChanged += (_, _) =>
            {
                var heading = (StackPanel)labels.Children[0];
                text.MaxWidth = Math.Max(80, labels.ActualWidth - ((FrameworkElement)heading.Children[1]).ActualWidth - 8);
            };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(row, text);
        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is ToggleSwitch toggle)
        {
            toggle.MinWidth = 0;
            toggle.MinHeight = 0;
            toggle.Height = 32;
            toggle.RenderTransform = new TranslateTransform { Y = -4 };
            toggle.OnContent = "";
            toggle.OffContent = "";
            var state = new TextBlock { Text = toggle.IsOn ? L.Text("On") : L.Text("Off"), VerticalAlignment = VerticalAlignment.Center };
            toggle.Toggled += (_, _) => state.Text = toggle.IsOn ? L.Text("On") : L.Text("Off");
            toggle.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, _) => state.Opacity = toggle.IsEnabled ? 1 : .4);
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            group.Children.Add(state);
            group.Children.Add(toggle);
            Grid.SetColumn(group, 1); row.Children.Add(labels); row.Children.Add(group);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, L.Text(caption));
            return row;
        }
        else if (control is Control field)
        {
            field.MinWidth = 0;
            field.Width = 220;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, L.Text(caption));
        Grid.SetColumn(control, 1); row.Children.Add(labels); row.Children.Add(control); return row;
    }
    private void AddNumber(string header, int value, int min, int max, Action<int> change)
    {
        var box = AddRow(header, new NumberBox { Value = value, Minimum = min, Maximum = max, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact });
        box.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) change((int)e.NewValue); };
    }
    private void AddIconSizeSlider(bool folderFlyout = false)
    {
        int[] sizes = [16, 20, 24, 28, 32, 40, 48, 56, 64];
        int currentSize = folderFlyout ? dock.Settings.FolderFlyoutIconSize : dock.Settings.IconSize;
        string title = folderFlyout ? "Folder flyout icon size" : "Preferred dock icon size";
        int selectedIndex = Enumerable.Range(0, sizes.Length).MinBy(i => Math.Abs(sizes[i] - currentSize));
        var slider = new Slider
        {
            Minimum = 0, Maximum = sizes.Length - 1, Value = selectedIndex,
            StepFrequency = 1, SmallChange = 1, LargeChange = 1,
            SnapsTo = Microsoft.UI.Xaml.Controls.Primitives.SliderSnapsTo.StepValues, IsThumbToolTipEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch, Foreground = AccentBrush()
        };
        var sizeLabel = new TextBlock { Text = L.Format($"{currentSize} px"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var control = new Grid { Width = 220, ColumnSpacing = 12 };
        control.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        control.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        control.Children.Add(slider);
        Grid.SetColumn(sizeLabel, 1);
        control.Children.Add(sizeLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, folderFlyout ? L.Text(title) : L.Text("Icon size"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(slider, sizeLabel.Text);
        panel.Children.Add(SettingRow(title, control));
        slider.ValueChanged += (_, e) =>
        {
            int size = sizes[Math.Clamp((int)Math.Round(e.NewValue), 0, sizes.Length - 1)];
            sizeLabel.Text = L.Format($"{size} px");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(slider, sizeLabel.Text);
            if (folderFlyout) dock.Settings.FolderFlyoutIconSize = size;
            else dock.Settings.IconSize = size;
            PreviewSettings();
        };
    }
    private Slider AddSlider(string header, int value, Action<int> change, int minimum = 0, int maximum = 8)
    {
        var slider = AddRow(header, new Slider { Minimum = minimum, Maximum = maximum, Value = value, StepFrequency = 1, IsThumbToolTipEnabled = true, Foreground = AccentBrush() });
        slider.ValueChanged += (_, e) =>
        {
            if (double.IsNaN(e.NewValue)) return;
            int next = (int)Math.Round(e.NewValue); change(next);
        };
        return slider;
    }
    private void AddMarginControls()
    {
        bool syncing = false;
        var rows = new List<FrameworkElement>();
        void SetAll(int value)
        {
            dock.Settings.DockMarginLeft = dock.Settings.DockMarginTop = dock.Settings.DockMarginRight = dock.Settings.DockMarginBottom = value;
            PreviewSettings();
        }
        var link = AddToggle("Adjust all margins together", dock.Settings.LinkDockMargins, _ => { });
        var all = AddSlider("Margins", dock.Settings.DockMarginLeft, value => { if (!syncing) SetAll(value); });
        var allRow = (FrameworkElement)panel.Children[^1];
        var values = new[] { dock.Settings.DockMarginLeft, dock.Settings.DockMarginTop, dock.Settings.DockMarginRight, dock.Settings.DockMarginBottom };
        Action<int>[] changes = [value => dock.Settings.DockMarginLeft = value, value => dock.Settings.DockMarginTop = value, value => dock.Settings.DockMarginRight = value, value => dock.Settings.DockMarginBottom = value];
        var sliders = new List<Slider>();
        var labels = new[] { "Left margin", "Top margin", "Right margin", "Bottom margin" };
        for (int i = 0; i < labels.Length; i++)
        {
            var change = changes[i];
            sliders.Add(AddSlider(labels[i], values[i], value => { if (syncing) return; change(value); PreviewSettings(); }));
            rows.Add((FrameworkElement)panel.Children[^1]);
        }
        void UpdateRows()
        {
            allRow.Visibility = link.IsOn ? Visibility.Visible : Visibility.Collapsed;
            foreach (var row in rows) row.Visibility = link.IsOn ? Visibility.Collapsed : Visibility.Visible;
        }
        link.Toggled += (_, _) =>
        {
            syncing = true;
            if (link.IsOn) { all.Value = sliders[0].Value; SetAll((int)all.Value); }
            else foreach (var slider in sliders) slider.Value = all.Value;
            dock.Settings.LinkDockMargins = link.IsOn;
            syncing = false; UpdateRows(); PreviewSettings();
        };
        UpdateRows();
    }
    private void AddPercentSlider(string header, int value, Action<int> change)
    {
        var slider = AddRow(header, new Slider { Minimum = 0, Maximum = 100, Value = value, StepFrequency = 1, IsThumbToolTipEnabled = true, Foreground = AccentBrush() });
        slider.ValueChanged += (_, e) => { var next = (int)Math.Round(e.NewValue); change(next); };
    }
    private void AddOddSlider(string header, int value, Action<int> change)
    {
        var slider = AddRow(header, new Slider { Minimum = 1, Maximum = 9, Value = value, StepFrequency = 1, IsThumbToolTipEnabled = true, Foreground = AccentBrush() });
        slider.ValueChanged += (_, e) => { var next = Math.Clamp((int)Math.Round(e.NewValue), 1, 9); change(next); };
    }
    private void AddShortcutRow()
    {
        var edit = new Button { HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Right, Padding = new Thickness(10, 6, 10, 6) };
        SetShortcutButtonContent(edit);
        edit.Click += async (_, _) => await EditShortcutAsync(edit);
        var row = SettingRow("Dock activation shortcut", edit);
        edit.ClearValue(FrameworkElement.WidthProperty);
        AddSettingDescription(row, new TextBlock { Text = L.Text("Customize the shortcut to show or hide the dock.") });
        panel.Children.Add(row);
    }
    private void SetShortcutButtonContent(Button button)
    {
        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        var modifiers = dock.Settings.HotkeyModifiers;
        foreach (var key in new[]
        {
            (modifiers & 2) != 0 ? "Ctrl" : "",
            (modifiers & 1) != 0 ? "Alt" : "",
            (modifiers & 4) != 0 ? "Shift" : "",
            dock.Settings.HotkeyKey != 0 ? DockHotkey.KeyName(dock.Settings.HotkeyKey) : "Set shortcut"
        }.Where(x => !string.IsNullOrEmpty(x)))
        {
            keys.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["ShortcutKeyStyle"],
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6),
                Child = new TextBlock { Text = key, Style = (Style)Application.Current.Resources["ShortcutKeyTextStyle"] }
            });
        }
        keys.Children.Add(new FontIcon { Glyph = "\uE70F", FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        button.Content = keys;
    }
    private async Task EditShortcutAsync(Button opener)
    {
        uint modifiers = dock.Settings.HotkeyModifiers;
        int key = dock.Settings.HotkeyKey;
        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var badgeHost = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        badgeHost.Children.Add(badges);
        var capture = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(35, 0, 0, 0)), CornerRadius = new CornerRadius(8), Padding = new Thickness(24), MinHeight = 88, Content = badgeHost, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        void Render()
        {
            badges.Children.Clear();
            foreach (var text in new[] { (modifiers & 2) != 0 ? "Ctrl" : "", (modifiers & 1) != 0 ? "Alt" : "", (modifiers & 4) != 0 ? "Shift" : "", key != 0 ? DockHotkey.KeyName(key) : "Press a key" }.Where(text => !string.IsNullOrEmpty(text)))
                badges.Children.Add(new Border { Style = (Style)Application.Current.Resources["ShortcutKeyStyle"], CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10), Child = new TextBlock { Text = L.Text(text), Style = (Style)Application.Current.Resources["ShortcutKeyTextStyle"] } });
        }
        uint Modifier(Windows.System.VirtualKey value) => value switch { Windows.System.VirtualKey.Control => 2, Windows.System.VirtualKey.Menu => 1, Windows.System.VirtualKey.Shift => 4, _ => 0 };
        capture.KeyDown += (_, e) =>
        {
            uint modifier = Modifier(e.Key);
            if (modifier != 0) { if (key != 0) { key = 0; modifiers = modifier; } else modifiers |= modifier; Render(); e.Handled = true; return; }
            if (DockHotkey.IsValidKey((int)e.Key)) { key = (int)e.Key; Render(); e.Handled = true; }
        };
        var reset = new HyperlinkButton { Content = L.Text("Reset") }; reset.Click += (_, _) => { modifiers = 3; key = 0x44; Render(); };
        var clear = new HyperlinkButton { Content = L.Text("Clear") }; clear.Click += (_, _) => { modifiers = 0; key = 0; Render(); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center }; actions.Children.Add(reset); actions.Children.Add(clear);
        var content = new StackPanel { Spacing = 16 }; content.Children.Add(new TextBlock { Text = L.Text("Press a shortcut with Ctrl, Alt, or Shift. Clear resets the entry so you can try again. To turn off the shortcut, use Enable dock shortcut in Settings."), TextWrapping = TextWrapping.Wrap }); content.Children.Add(capture); content.Children.Add(actions);
        var dialog = new ContentDialog { XamlRoot = ((FrameworkElement)Content).XamlRoot, Title = L.Text("Activation shortcut"), Content = content, PrimaryButtonText = L.Text("Save"), CloseButtonText = L.Text("Cancel"), DefaultButton = ContentDialogButton.Primary };
        dialog.Opened += (_, _) => capture.Focus(FocusState.Programmatic);
        dialog.PrimaryButtonClick += (_, e) => { if (modifiers == 0 || !DockHotkey.IsValidKey(key)) e.Cancel = true; };
        Render();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        dock.Settings.HotkeyModifiers = modifiers; dock.Settings.HotkeyKey = key; PreviewSettings();
        SetShortcutButtonContent(opener);
    }
    public async void ShowApps()
    {
        Header("Add an application", "Includes installed desktop apps, packaged apps, and registered browser apps. You can also drop a shortcut directly onto the dock.");
        var search = new TextBox { PlaceholderText = L.Text("Search applications"), HorizontalAlignment = HorizontalAlignment.Stretch }; panel.Children.Add(search);
        var status = new TextBlock { Text = L.Text("Reading installed applications…") }; panel.Children.Add(status);
        var list = new ListView { MaxHeight = 480, SelectionMode = ListViewSelectionMode.Single, DisplayMemberPath = "Name" }; panel.Children.Add(list);
        var add = new Button { Content = L.Text("Pin selected application"), IsEnabled = false }; panel.Children.Add(add);
        list.SelectionChanged += (_, _) => add.IsEnabled = list.SelectedItem != null;
        add.Click += (_, _) => { if (list.SelectedItem is DockItem item) { dock.AddItem(item with { Id = Guid.NewGuid().ToString("N") }); status.Text = item.Name + " pinned"; } };
        try
        {
            // Shell automation enumerates on an STA, away from the UI thread.
            var apps = await ShellService.RunSta(ShellService.InstalledApps);
            list.ItemsSource = apps; status.Text = L.Format($"{apps.Count} applications");
            search.TextChanged += (_, _) => list.ItemsSource = apps.Where(a => a.Name.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        }
        catch (Exception ex) { status.Text = "Could not enumerate applications: " + ex.Message; }
    }

    private void ShowItems()
    {
        Header("Dock items", dock.Settings.LockIconPositions ? "Icon positions are locked. Hold Alt while dragging to rearrange them." : "Drag pinned items on the dock to reorder them, or edit their launch details here.");
        foreach (var item in dock.Settings.Items)
        {
            var row = new Button { Content = item.Name, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left }; row.Click += (_, _) => Edit(item); panel.Children.Add(row);
        }
    }
    private void EditDefaultClickActions()
    {
        Header("Click actions", "Used by dock icons and running tasks that have no custom click actions. Changes apply immediately.");
        var controls = new StackPanel { Spacing = 12 }; panel.Children.Add(controls);
        AddClickActionSelectors(controls, dock.Settings.DefaultClickActions, UpdateApplyState);
        ClickActionHint();
    }
    private static readonly (DockClickAction Action, string Label)[] clickActionOptions =
    [
        (DockClickAction.Default, "Default (open / activate)"),
        (DockClickAction.Nothing, "Nothing"), (DockClickAction.Minimize, "Minimize"),
        (DockClickAction.Close, "Close"), (DockClickAction.BringToFront, "Bring to Front"),
        (DockClickAction.BringToFrontOrMinimize, "Bring to Front / Minimize"),
        (DockClickAction.OpenTaskMenu, "Open Task Menu"), (DockClickAction.MinimizeSimilar, "Minimize Similar"),
        (DockClickAction.RestoreSimilar, "Restore Similar"), (DockClickAction.CloseSimilar, "Close Similar"),
        (DockClickAction.Open, "Open / launch")
    ];
    private static void AddClickActionSelectors(StackPanel controls, ClickActions actions, Action changed)
    {
        foreach (var (button, label) in new[] { (DockMouseButton.Left, "Left click"), (DockMouseButton.Right, "Right click"), (DockMouseButton.Middle, "Middle click") })
        {
            var box = new ComboBox { ItemsSource = clickActionOptions.Select(o => L.Text(o.Label)).ToArray(), SelectedIndex = Array.FindIndex(clickActionOptions, o => o.Action == actions.For(button)) };
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex < 0) return;
                var value = clickActionOptions[box.SelectedIndex].Action;
                if (button == DockMouseButton.Left) actions.Left = value;
                else if (button == DockMouseButton.Right) actions.Right = value;
                else actions.Middle = value;
                changed();
            };
            controls.Children.Add(SettingRow(label, box));
        }
    }
    private void ClickActionHint() => panel.Children.Add(new TextBlock { Text = L.Text("Default opens files and folder stacks, activates a task, or opens the grouped window picker. Open / launch opens the target directly. Window actions do nothing without a running window. Similar means all windows of the same application, including when grouping is off. Close asks the application to close normally; it does not force quit."), TextWrapping = TextWrapping.Wrap, Opacity = .7 });
    public void Edit(DockItem item)
    {
        dock.EditItem(item);
    }
    private bool dockOverflowNoticeQueued;

    internal void QueueDockOverflowNotice()
    {
        if (dockOverflowNoticeQueued) return;
        dockOverflowNoticeQueued = DispatcherQueue.TryEnqueue(async () =>
        {
            if (((FrameworkElement)Content).XamlRoot == null || dialogOpen)
            {
                dockOverflowNoticeQueued = false;
                return;
            }
            try
            {
                var orange = new SolidColorBrush(((FrameworkElement)Content).ActualTheme == ElementTheme.Dark
                    ? Microsoft.UI.Colors.Orange
                    : Windows.UI.Color.FromArgb(255, 165, 70, 0));
                var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                title.Children.Add(new FontIcon { Glyph = "\uE7BA", FontFamily = new FontFamily("Segoe Fluent Icons"), Foreground = orange });
                title.Children.Add(new TextBlock { Text = L.Text("The dock is scrollable"), Foreground = orange, TextWrapping = TextWrapping.Wrap });
                await ShowMessage(title,
                    "The dock has more items than can fit along this screen edge. Scroll to reach the remaining items. To fit more items on screen, unpin items you rarely use or reduce icon spacing and margins under Positioning.");
            }
            catch (Exception ex) { Log.Write(ex); }
        });
    }

    public async Task ShowMessage(object title, string text)
    {
        if (dialogOpen) return; dialogOpen = true;
        try { await new ContentDialog { XamlRoot = ((FrameworkElement)Content).XamlRoot, Title = title is string titleText ? L.Text(titleText) : title, Content = new TextBlock { Text = L.Text(text), TextWrapping = TextWrapping.Wrap }, CloseButtonText = L.Text("OK") }.ShowAsync(); }
        finally { dialogOpen = false; }
    }
}
