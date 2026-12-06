using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinMac.Dock;

internal sealed partial class SettingsWindow
{
    private NavigationView? settingsNavigation;
    private Func<Task>? checkForUpdates;

    internal void CheckForUpdates()
    {
        if (settingsNavigation is { } nav) nav.SelectedItem = nav.MenuItems[0];
        if (checkForUpdates is { } check) _ = check();
    }

    private static Microsoft.UI.Xaml.Media.SolidColorBrush StatusBrush(ElementTheme theme, int light, int dark)
    {
        int rgb = theme == ElementTheme.Dark ? dark : light;
        return new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }

    private void AddVersionAndUpdatesRow()
    {
        var check = new Button
        {
            Content = L.Text("Check for updates"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(12, 5, 12, 5)
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle) && accentStyle is Style style)
            check.Style = style;
        else
        {
            check.Background = AccentBrush();
            if (Application.Current.Resources.TryGetValue("TextOnAccentFillColorPrimaryBrush", out var accentText)
                && accentText is Microsoft.UI.Xaml.Media.Brush brush)
                check.Foreground = brush;
        }

        const string initialStatus = "Latest version: Not checked";
        var status = new TextBlock { Text = L.Text(initialStatus), Opacity = .75, TextWrapping = TextWrapping.Wrap };
        bool closed = false;
        Closed += (_, _) => { closed = true; status.Text = L.Text(initialStatus); };
        int lightStatus = 0x005FB8, darkStatus = 0x60CDFF;
        void UpdateStatusColor() => status.Foreground = StatusBrush(status.ActualTheme, lightStatus, darkStatus);
        status.ActualThemeChanged += (_, _) => UpdateStatusColor();
        void ShowStatus(string message, int light, int dark)
        {
            lightStatus = light;
            darkStatus = dark;
            status.Opacity = 1;
            status.Inlines.Clear();
            status.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.Text(message) });
            UpdateStatusColor();
        }
        var versions = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        versions.Children.Add(new TextBlock { Text = L.Format($"Current version: {DockWindow.DisplayVersion}") });
        versions.Children.Add(status);
        var row = new Grid { ColumnSpacing = 20 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(versions);
        Grid.SetColumn(check, 1);
        row.Children.Add(check);

        var controls = new StackPanel { Tag = "Installed version", Spacing = 12, Padding = new Thickness(0, 8, 0, 8) };
        controls.Children.Add(row);
        var automatic = new CheckBox
        {
            Content = L.Text("Download and install updates automatically"),
            IsEnabled = DockUpdates.Supported,
            IsChecked = DockUpdates.Supported && dock.Settings.AutomaticUpdates
        };
        automatic.Checked += (_, _) => { dock.Settings.AutomaticUpdates = true; UpdateApplyState(); };
        automatic.Unchecked += (_, _) => { dock.Settings.AutomaticUpdates = false; UpdateApplyState(); };
        controls.Children.Add(automatic);
        controls.Children.Add(new TextBlock
        {
            Text = L.Text(DockUpdates.Supported
                ? "Checks for updates automatically. The dock will restart to install updates after Settings and item editors are closed. Windows may ask for administrator permission."
                : "Automatic installation is unavailable in this build."),
            Opacity = .65, FontSize = 12, TextWrapping = TextWrapping.Wrap
        });
        var folder = new Button { Content = L.Text("Open configuration folder"), HorizontalAlignment = HorizontalAlignment.Left };
        folder.Click += (_, _) => dock.TryAction(() =>
        {
            Directory.CreateDirectory(Log.DirectoryPath);
            ShellService.Open(Log.DirectoryPath);
        });
        var releaseNotes = new Button { Content = L.Text("View release notes") };
        releaseNotes.Click += (_, _) => dock.TryAction(() => ShellService.Open(DockUpdates.ReleasePage));
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        links.Children.Add(folder);
        links.Children.Add(releaseNotes);
        controls.Children.Add(links);
        panel.Children.Add(controls);

        void RefreshUpdateStatus()
        {
            if (closed) return;
            check.IsEnabled = !DockUpdates.Busy;
            if (DockUpdates.Status is { } message) ShowStatus(message, 0x005FB8, 0x60CDFF);
        }
        DockUpdates.Changed += RefreshUpdateStatus;
        Closed += (_, _) => DockUpdates.Changed -= RefreshUpdateStatus;
        RefreshUpdateStatus();
        async Task Check() => await DockUpdates.CheckAsync();
        checkForUpdates = Check;
        check.Click += async (_, _) => await Check();
    }

    private void AddLanguageRow()
    {
        var languages = new[] { "" }.Concat(L.SupportedLanguages).ToArray();
        var language = new ComboBox
        {
            ItemsSource = languages.Select(code => code.Length == 0 ? L.Text("Windows default") : System.Globalization.CultureInfo.GetCultureInfo(code).NativeName).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(languages, dock.Settings.Language))
        };
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedIndex < 0) return;
            dock.Settings.Language = languages[language.SelectedIndex];
            UpdateApplyState();
        };
        var row = SettingRow("Dock display language", language);
        var warning = new TextBlock { Text = L.Text("Experimental feature. Translations may be incomplete or inaccurate."), TextWrapping = TextWrapping.Wrap };
        AddSettingDescription(row, warning);
        warning.Opacity = 1;
        void UpdateWarningColor() => warning.Foreground = StatusBrush(warning.ActualTheme, 0x974600, 0xFFB366);
        warning.ActualThemeChanged += (_, _) => UpdateWarningColor();
        UpdateWarningColor();
        AddSettingDescription(row, new TextBlock { Text = L.Text("Apply your changes and restart WinMac Dock to change the display language."), TextWrapping = TextWrapping.Wrap, Opacity = .65 });
        panel.Children.Add(row);
    }

}
