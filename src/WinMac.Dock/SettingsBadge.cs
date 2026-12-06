using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinMac.Dock;

internal static class SettingsBadge
{
    // Settings introduced or given new choices in 1.1.0, compared with 1.0.0.
    internal static readonly HashSet<string> NewSettings = new(StringComparer.Ordinal)
    {
        "Middle mouse button", "Mouse scroll wheel action",
        "Use wheel action with Ctrl or Alt when Dock needs to be scrolled",
        "Focus newly launched windows", "Prevent double-clicks from launching multiple windows",
        "Show dock shadow", "Show flyout shadows", "Show icon highlights on hover",
        "Animate folder flyout opening", "Animate folder stacks",
        "App attention animation", "Dock behaviour in full screen", "Minimize animation",
        "Use Explorer's delete confirmation dialogue", "Show indicators for unpinned items",
        "Unpinned indicator shape", "Unpinned indicator size", "Unpinned indicator colour",
        "Pinned launcher indicators", "Show recent files", "Show recent folders",
        "Maximum recent files", "Maximum recent folders", "Show content as",
        "Show Open Downloads in Fan view",
        "Download indicator shape", "Download indicator size", "Download indicator colour",
        "Drive indicator shape", "Drive indicator size", "Drive indicator colour",
        "Screenshot indicator shape", "Screenshot indicator size", "Screenshot indicator colour",
        "Screen recording indicator shape", "Screen recording indicator size", "Screen recording indicator colour"
    };

    internal static Border Create(string label) => new()
    {
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 103, 192)),
        CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = L.Text(label), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
        }
    };

    internal static FrameworkElement Caption(TextBlock text, string label)
    {
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        text.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(text);
        heading.Children.Add(Create(label));
        return heading;
    }
}
