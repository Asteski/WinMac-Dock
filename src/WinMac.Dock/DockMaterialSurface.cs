using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinMac.Dock;

internal sealed partial class DockWindow
{
    private Window? materialWindow;
    private Grid? materialRoot;
    private readonly Canvas genieHighlights = new() { IsHitTestVisible = false };
    private readonly Dictionary<Border, (Grid Source, Grid Host, int Index)> genieHighlightSlots = [];

    private void RestoreGenieHighlights()
    {
        foreach (var (tile, slot) in genieHighlightSlots.Reverse())
        {
            slot.Host.Children.Remove(tile);
            slot.Source.Children.Insert(Math.Min(slot.Index, slot.Source.Children.Count), tile);
        }
        genieHighlightSlots.Clear();
        genieHighlights.Children.Clear();
        root.LayoutUpdated -= LocateGenieHighlights;
    }

    private void SyncGenieHighlights()
    {
        if (!originalGenieActive || materialRoot == null)
        {
            if (genieHighlightSlots.Count > 0) RestoreGenieHighlights();
            return;
        }
        bool attach = genieHighlightSlots.Count == 0;
        foreach (var tile in taskbarHighlights.Values.Concat(attentionHighlights.Values))
        {
            if (genieHighlightSlots.ContainsKey(tile) || tile.Parent is not Grid source) continue;
            var host = new Grid { IsHitTestVisible = false };
            int index = source.Children.IndexOf(tile);
            source.Children.Remove(tile);
            host.Children.Add(tile);
            genieHighlights.Children.Add(host);
            genieHighlightSlots.Add(tile, (source, host, index));
        }
        if (attach && genieHighlightSlots.Count > 0) root.LayoutUpdated += LocateGenieHighlights;
        LocateGenieHighlights(null, null);
    }

    private void LocateGenieHighlights(object? sender, object? args)
    {
        if (!materialVisible || closing) return;
        foreach (var slot in genieHighlightSlots.Values)
        {
            var source = slot.Source;
            if (!source.IsLoaded || source.XamlRoot != root.XamlRoot) continue;
            var box = source.TransformToVisual(root).TransformBounds(new(0, 0, source.ActualWidth, source.ActualHeight));
            double x = box.X + (hostBounds.Left - materialHostBounds.Left) / scale;
            double y = box.Y + (hostBounds.Top - materialHostBounds.Top) / scale;
            if (Canvas.GetLeft(slot.Host) != x) Canvas.SetLeft(slot.Host, x);
            if (Canvas.GetTop(slot.Host) != y) Canvas.SetTop(slot.Host, y);
            if (slot.Host.Width != box.Width) slot.Host.Width = box.Width;
            if (slot.Host.Height != box.Height) slot.Host.Height = box.Height;
        }
    }
    private readonly Border materialOutline = new() { IsHitTestVisible = false };
    private DockBackdrop? materialBackdrop;
    private nint materialHandle;
    private Native.SubclassProc? materialSubclass;
    private PixelRect materialHostBounds;
    private PixelRect materialViewport;
    private PixelRect? materialClip;
    private int materialClipRadius;
    private bool materialVisible;
    private bool? materialShadow;
    private uint orderedSurfaceBand;
    private readonly Canvas hoverArtwork = new() { IsHitTestVisible = false };
    private bool HoverEnvelope => !dockOverflow;
    private double HoverEnvelopeOverflow => PotentialHoverOverflow + BounceEnvelopeHeight;
    private Thickness DockOutlineThickness => !Settings.ShowDockBorder ? new Thickness(0) : !SpanDockLengthActive() ? new Thickness(1)
        : PositionEdge switch
        {
            DockEdge.Bottom => new Thickness(0, 1, 0, 0),
            DockEdge.Top => new Thickness(0, 0, 0, 1),
            DockEdge.Left => new Thickness(0, 0, 1, 0),
            _ => new Thickness(1, 0, 0, 0)
        };

    private void SyncSurfaceBandOrder()
    {
        if (!materialVisible || materialHandle == 0) return;
        uint foregroundBand = Native.WindowBand(Handle), backgroundBand = Native.WindowBand(materialHandle);
        if (foregroundBand == 0 || foregroundBand != backgroundBand || foregroundBand == orderedSurfaceBand) return;
        // Explorer moves each HWND to its shell band independently, placing
        // the later material HWND above the icons. Ordinary GetWindow traversal
        // does not reliably expose that ordering for shell-band windows. Once
        // both have arrived, explicitly restore the material behind the icons.
        if (Native.SetWindowPos(materialHandle, Handle, 0, 0, 0, 0, 0x13))
            orderedSurfaceBand = foregroundBand;
    }

    private void EnsureMaterialSurface()
    {
        if (materialWindow != null) return;
        materialRoot = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Canvas.SetZIndex(materialOutline, 1);
        materialRoot.Children.Add(materialOutline);
        Canvas.SetZIndex(genieHighlights, 2);
        materialRoot.Children.Add(genieHighlights);
        materialWindow = new Window { Title = L.Text("WinMac Dock material surface"), Content = materialRoot };
        materialHandle = WinRT.Interop.WindowNative.GetWindowHandle(materialWindow);
        Native.RegisterPassiveWindow(materialHandle);
        var presenter = (Microsoft.UI.Windowing.OverlappedPresenter)materialWindow.AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false); presenter.IsResizable = Settings.ShowDockShadow;
        presenter.IsMaximizable = false; presenter.IsMinimizable = false; presenter.IsAlwaysOnTop = true;
        materialWindow.AppWindow.IsShownInSwitchers = false;
        var style = Native.GetWindowLongPtrW(materialHandle, -20).ToInt64();
        Native.SetWindowLongPtrW(materialHandle, -20, (nint)((style & ~(0x100L | 0x200L | 0x20000L)) | 0x8 | 0x80 | 0x20 | 0x08000000)); // Topmost tool, click-through, no activation.
        var nativeStyle = Native.GetWindowLongPtrW(materialHandle, -16).ToInt64();
        // The panel owns the visible outline. Suppress the native frame.
        Native.SetWindowLongPtrW(materialHandle, -16, (nint)((nativeStyle & ~(0x00800000L | 0x00400000L | 0x00040000L)) | 0x80000000L));
        Native.SetWindowPos(materialHandle, 0, 0, 0, 0, 0, 0x20 | 0x1 | 0x2 | 0x4 | 0x10); // Recalculate client area after removing the frame.
        materialSubclass = (hwnd, msg, wp, lp, id, data) =>
        {
            if (msg == 0x0083) return 0;
            if (msg == 0x0014 && Native.ClearCompositedClient(hwnd, (nint)wp)) return 1;
            if (msg == 0x031E) Native.ConfigureCompositedClient(hwnd, Settings.ShowDockShadow);
            if (msg == 0x0047 && initialized && !closing && requestedTaskViewBand != orderedSurfaceBand) DispatcherQueue.TryEnqueue(SyncSurfaceBandOrder);
            return Native.DefSubclassProc(hwnd, msg, wp, lp);
        };
        Native.SetWindowSubclass(materialHandle, materialSubclass, 1, 0);
        materialWindow.Closed += (_, _) => { Native.RemoveWindowSubclass(materialHandle, materialSubclass, 1); Native.UnregisterPassiveWindow(materialHandle); };
        Native.SetWindowPos(materialHandle, 0, 0, 0, 0, 0, 0x20 | 0x1 | 0x2 | 0x4 | 0x10);
        var borderColor = unchecked((int)0xFFFFFFFE); Native.DwmSetWindowAttribute(materialHandle, 34, ref borderColor, 4);
        Native.ConfigureCompositedClient(materialHandle);
        materialBackdrop = new DockBackdrop(materialWindow);
    }

    private void ApplyMaterialSurface(Windows.UI.Color contrastColor)
    {
        EnsureMaterialSurface();
        bool showShadow = Settings.ShowDockShadow;
        if (materialShadow != showShadow)
        {
            materialShadow = showShadow;
            ((Microsoft.UI.Windowing.OverlappedPresenter)materialWindow!.AppWindow.Presenter).IsResizable = showShadow;
            var frame = Native.GetWindowLongPtrW(materialHandle, -16).ToInt64();
            const long thickFrame = 0x00040000L;
            Native.SetWindowLongPtrW(materialHandle, -16, (nint)(showShadow ? frame | thickFrame : frame & ~thickFrame));
            Native.SetDockLayered(materialHandle, !showShadow);
            Native.RefreshDockClassShadow(materialHandle, showShadow);
            Native.RefreshDockClassShadow(Handle, showShadow);
            // The input window extends beyond the panel during magnification.
            // Preserve its per-pixel alpha independently of the material's shadow.
            Native.ConfigureCompositedClient(Handle);
            materialClip = null;
        }
        // The interactive window is always transparent. Native Mica/Acrylic
        // stays on the same backing surface at rest, entry, hover, and exit.
        backdrop.DetachForOverlay();
        dockBorder.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var tint = Settings.TintMode == DockTintMode.WindowsAccent
            ? uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent)
            : AppearanceColor.Resolve(Settings.TintColour, Microsoft.UI.Colors.Transparent, 100);
        tint.A = Settings.TintMode == DockTintMode.Default || accessibility.HighContrast ? (byte)0
            : (byte)Math.Round(Settings.TintStrength * 255d / 100);
        materialRoot!.Background = new SolidColorBrush(tint);
        materialBackdrop!.Apply(Settings, root.RequestedTheme, accessibility.HighContrast, uiSettings.AdvancedEffectsEnabled, contrastColor);
        Native.ConfigureCompositedClient(materialHandle, showShadow);
    }

    private void PaintMaterialSurface(double expansion)
    {
        if (rowStaging || !StartupComplete) return;
        if (materialWindow == null) return;
        if ((hidden && !visibilitySliding) || closing)
        {
            if (materialVisible) Native.ShowWindow(materialHandle, 0);
            materialVisible = false; return;
        }
        var panel = ExpandedMaterialPanel(expansion);
        if (rowAnimating) panel = rowDisplayPanel;
        UpdateMaterialGrain(panel);
        // Draw the outline at the exact material bounds. Scaling the resting
        // border stretches its stroke/corners and drifts from pixel-rounded clips.
        dockBorder.RenderTransform = null;
        materialOutline.BorderThickness = DockOutlineThickness;
        materialOutline.BorderBrush = dockBorder.BorderBrush;
        materialOutline.CornerRadius = dockBorder.CornerRadius;
        dockBorder.HorizontalAlignment = HorizontalAlignment.Left;
        dockBorder.VerticalAlignment = VerticalAlignment.Top;
        dockBorder.Margin = new Thickness((panel.Left - hostBounds.Left) / scale, (panel.Top - hostBounds.Top) / scale, 0, 0);
        dockBorder.Width = panel.Width / scale;
        dockBorder.Height = panel.Height / scale;
        // Width/Margin changes otherwise wait until a later XAML layout pass,
        // while the icon composition transforms are submitted immediately.
        dockBorder.UpdateLayout();
        // The material HWND follows the visible panel. Without a custom
        // region, DWM supplies both rounded corners and its native shadow.
        var surface = panel;
        if (visibilitySliding)
        {
            var slide = DockGeometry.Slide(resting, PositionEdge, visibilityFraction, Settings.FloatingGap, keepEdgeTrigger: false);
            int dx = slide.Left - resting.Left, dy = slide.Top - resting.Top;
            surface = new(panel.Left + dx, panel.Top + dy, panel.Right + dx, panel.Bottom + dy);
        }
        var viewport = surface;
        materialViewport = viewport;
        materialOutline.HorizontalAlignment = HorizontalAlignment.Left;
        materialOutline.VerticalAlignment = VerticalAlignment.Top;
        materialOutline.Margin = new Thickness((viewport.Left - surface.Left) / scale, (viewport.Top - surface.Top) / scale, 0, 0);
        materialOutline.Width = viewport.Width / scale;
        materialOutline.Height = viewport.Height / scale;
        int radius = UseRoundedDockCorners ? DockGeometry.Pixels(8, scale) : 0;
        var clip = new PixelRect(viewport.Left - surface.Left, viewport.Top - surface.Top,
            viewport.Right - surface.Left, viewport.Bottom - surface.Top);
        if (materialClip != clip || materialClipRadius != radius)
        {
            // The backdrop has its own HWND and DWM corner preference.
            if (materialClip == null || (materialClipRadius == 0) != (radius == 0))
            {
                int cornerPreference = radius == 0 || materialShadow != true ? 1 : 2; // The window region supplies shadowless corners.
                Native.DwmSetWindowAttribute(materialHandle, 33, ref cornerPreference, 4);
            }
            if (materialShadow == true) Native.ClearDockRegion(materialHandle);
            else Native.SetDockRegion(materialHandle, clip, radius);
            materialClip = clip;
            materialClipRadius = radius;
        }
        if (materialHostBounds != surface || !materialVisible)
        {
            materialHostBounds = surface;
            
            // Match the new viewport now rather than waiting for the WinUI
            // window-size notification after SetWindowPos.
            materialRoot!.Width = surface.Width / scale;
            materialRoot.Height = surface.Height / scale;
            // Preserve the overlapping client pixels during resize. Discarding
            // them can expose a blank strip before the backdrop presents.
            if (!materialVisible) Native.ShowDockSurface(materialHandle, Settings.ShowDockShadow);
            Native.SetWindowPos(materialHandle, Handle, surface.Left, surface.Top, surface.Width, surface.Height,
                0x10u | 0x400u | (materialVisible ? 0x4u : 0u));

            materialVisible = true;
        }
        materialRoot!.UpdateLayout();
    }
    private PixelRect ExpandedMaterialPanel(double expansion)
    {
        if (laidOutSpanning) return resting;
        int before = DockGeometry.Pixels(expansion * HoverAnchor, scale), after = DockGeometry.Pixels(expansion * (1 - HoverAnchor), scale);
        return Vertical ? new(resting.Left, resting.Top - before, resting.Right, resting.Bottom + after)
            : new(resting.Left - before, resting.Top, resting.Right + after, resting.Bottom);
    }
}
