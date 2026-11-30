using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WinMac.Dock;

internal sealed partial class DockWindow
{
    private readonly Dictionary<Button, Border> attentionHighlights = [];
    private readonly HashSet<Button> renderedAttentionHighlights = [];

    private readonly Dictionary<Button, CompositionScopedBatch> attentionCycles = [];

    // Extracted from this Windows 11 installation's TaskbarThemeLight/Dark.xbf:
    // RunningIndicatorRequestingAttentionBrush. Backplate values below are
    // RequestingAttentionBrush, RequestingAttentionHoverBrush and PressedBrush.
    private Color AttentionColor => root.ActualTheme == ElementTheme.Dark
        ? Color.FromArgb(255, 0xFF, 0x99, 0xA4) : Color.FromArgb(255, 0xC4, 0x2B, 0x1C);

    private Color AttentionBackplate(Button button)
    {
        bool dark = root.ActualTheme == ElementTheme.Dark;
        if (pressedButtons.Contains(button)) return dark ? Color.FromArgb(255, 0x4C, 0x30, 0x2F) : Color.FromArgb(255, 0xFE, 0xEE, 0xF0);
        return dark ? Color.FromArgb(255, 0x7F, 0x43, 0x4A) : Color.FromArgb(255, 0xE9, 0xAF, 0xAA);
    }

    private void AddAttentionHighlight(Button button, Grid content, FrameworkElement artwork)
    {
        var tile = new Border { IsHitTestVisible = false, Opacity = 0 };
        content.Children.Insert(Math.Max(0, content.Children.IndexOf(artwork)), tile);
        attentionHighlights[button] = tile;
    }

    private void ClearAttentionHighlights()
    {
        SuspendAttentionHighlights();
        attentionHighlights.Clear();
    }

    private void SuspendAttentionHighlights()
    {
        foreach (var button in renderedAttentionHighlights)
            ResetAttentionVisuals(button, attentionHighlights[button]);
        renderedAttentionHighlights.Clear();
    }

    private void ResetAttentionVisuals(Button button, Border tile)
    {
        attentionCycles.Remove(button);
        var plate = ElementCompositionPreview.GetElementVisual(tile);
        plate.StopAnimation("Opacity");
        plate.Opacity = 0;
        if (dragVisuals.TryGetValue(button, out var artwork))
        {
            var icon = ElementCompositionPreview.GetElementVisual(artwork);
            icon.StopAnimation("Opacity");
            icon.Opacity = 1;
        }
    }

    private void UpdateAttentionHighlight(Button button, DockEntry entry, bool restart = false)
    {
        if (!attentionHighlights.TryGetValue(button, out var tile)) return;
        bool requested = entry.Windows.Any(w => attentionWindows.Contains(w.Handle));
        bool enabled = requested && !fullscreenIdleActive && !Settings.PreventAttentionBlinking && Settings.AttentionAnimation != AttentionAnimation.HighBounce;
        if (!enabled && !renderedAttentionHighlights.Contains(button)) return;
        var visual = ElementCompositionPreview.GetElementVisual(tile);
        if (!enabled)
        {
            if (!requested && Motion && !restart && !fullscreenIdleActive && !Settings.PreventAttentionBlinking &&
                Settings.AttentionAnimation != AttentionAnimation.HighBounce && attentionCycles.ContainsKey(button)) return;
            ResetAttentionVisuals(button, tile);
            renderedAttentionHighlights.Remove(button);
            return;
        }
        bool first = renderedAttentionHighlights.Add(button);

        bool colored = Settings.AttentionAnimation == AttentionAnimation.TaskbarHighlight;
        if (first || restart) ResetAttentionVisuals(button, tile);
        if (!colored && Motion)
        {
            if (!first && !restart) return;
            if (!dragVisuals.TryGetValue(button, out var artwork)) return;
            var icon = ElementCompositionPreview.GetElementVisual(artwork);
            var blink = icon.Compositor.CreateScalarKeyFrameAnimation();
            blink.InsertKeyFrame(0, 1);
            blink.InsertKeyFrame(.5f, .1f);
            blink.InsertKeyFrame(1, 1);
            blink.Duration = TimeSpan.FromMilliseconds(800);

            blink.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            PlayAttentionCycle(button, entry, icon, blink);
            return;
        }
        if (first || restart) tile.Opacity = 1;
        var color = accessibility.HighContrast
            ? uiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.Highlight) : AttentionColor;
        var neutral = ItemHighlight.Appearance(Settings, root.ActualTheme, true, alwaysEnabled: true);
        bool borderOnly = Settings.HighlightMode == DockHighlightMode.Border;
        var plate = AttentionBackplate(button);
        tile.Background = new SolidColorBrush(colored ? borderOnly ? Microsoft.UI.Colors.Transparent : plate : neutral.Fill);
        tile.BorderBrush = colored ? new SolidColorBrush(plate) : ItemHighlight.StrokeBrush(Settings, root.ActualTheme, neutral.Stroke);
        tile.BorderThickness = colored ? new Thickness(borderOnly ? 2 : 1) : neutral.Thickness;
        tile.CornerRadius = new CornerRadius(Settings.RoundedCorners ? 4 : 0);
        if (accessibility.HighContrast)
        {
            tile.Background = new SolidColorBrush(color);
            tile.BorderBrush = new SolidColorBrush(uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground));
            tile.BorderThickness = new Thickness(2);
        }
        if (!first && !restart) return;
        visual.StopAnimation("Opacity");
        visual.Opacity = 1;
        if (!Motion) return;
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        if (colored)
        {
            // Visible backplate timing sampled on the Windows taskbar during
            // continuous Notepad attention: quick onset, longer release.
            const float cycleMs = 1740;
            var linear = visual.Compositor.CreateLinearEasingFunction();
            animation.InsertKeyFrame(0, 0);
            animation.InsertKeyFrame(200 / cycleMs, 1, linear);
            animation.InsertKeyFrame(875 / cycleMs, 1, linear);
            animation.InsertKeyFrame(1405 / cycleMs, 0, linear);
            animation.InsertKeyFrame(1, 0, linear);
            animation.Duration = TimeSpan.FromMilliseconds(cycleMs);

        }
        animation.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        PlayAttentionCycle(button, entry, visual, animation);
    }

    private void PlayAttentionCycle(Button button, DockEntry entry, Visual visual, ScalarKeyFrameAnimation animation)
    {
        var batch = visual.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        attentionCycles[button] = batch;
        batch.Completed += (_, _) =>
        {
            if (!attentionCycles.TryGetValue(button, out var current) || current != batch) return;
            attentionCycles.Remove(button);
            if (closing || !attentionHighlights.TryGetValue(button, out var tile)) return;
            if (Motion && !fullscreenIdleActive && !Settings.PreventAttentionBlinking &&
                entry.Windows.Any(w => attentionWindows.Contains(w.Handle)))
            {
                PlayAttentionCycle(button, entry, visual, animation);
                return;
            }
            ResetAttentionVisuals(button, tile);
            renderedAttentionHighlights.Remove(button);
        };
        visual.StartAnimation("Opacity", animation);
        batch.End();
    }

    private void RefreshAttentionHighlights(bool restart = false)
    {
        if (attentionWindows.Count == 0 && renderedAttentionHighlights.Count == 0) return;
        foreach (var (button, _, entry) in buttons) UpdateAttentionHighlight(button, entry, restart);
    }
}
