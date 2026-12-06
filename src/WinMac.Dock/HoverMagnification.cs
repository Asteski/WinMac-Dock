using System.Diagnostics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace WinMac.Dock;

internal sealed partial class DockWindow
{
    private sealed record HoverSlot(FrameworkElement Element, TranslateTransform Shift, FrameworkElement? Icon, Visual? Visual, Windows.Foundation.Point IconOrigin)
    {
        public double LayoutShiftX { get; set; }
        public double LayoutShiftY { get; set; }
        public double ElementOriginX { get; init; }
        public double ElementOriginY { get; init; }
        public Windows.Foundation.Rect HitBounds { get; set; }
        public Grid? OriginalParent { get; set; }
        public int OriginalIndex { get; set; }
        public Thickness OriginalMargin { get; set; }
        public Windows.Foundation.Point OriginalIconOffset { get; set; }
        public TranslateTransform ArtworkShift { get; } = new();
        public Grid? ArtworkCarrier { get; set; }
        public bool UsesArtworkProxy { get; set; }
        public double OriginalOpacity { get; set; }
        public Border? Indicator { get; set; }
        public Windows.Foundation.Point IndicatorOrigin { get; set; }
        public double IndicatorWidth { get; set; }
        public double IndicatorHeight { get; set; }
        public Grid? IndicatorCarrier { get; set; }
        public Grid? IndicatorParent { get; set; }
        public int IndicatorIndex { get; set; }
        public Thickness IndicatorMargin { get; set; }
        public HorizontalAlignment IndicatorHorizontal { get; set; }
        public VerticalAlignment IndicatorVertical { get; set; }
        public TranslateTransform IndicatorShift { get; } = new();
        public Border? GroupIndicator { get; set; }
        public Grid? GroupParent { get; set; }
        public Thickness GroupMargin { get; set; }
        public Thickness GroupInsets { get; set; }
        public Windows.Foundation.Point GroupOrigin { get; set; }
        public Windows.Foundation.Point GroupTextOrigin { get; set; }
        public Grid? GroupCarrier { get; set; }
        public TranslateTransform GroupShift { get; } = new();
    }
    private HoverSlot[] hoverSlots = [];
    private MagnificationWave? hoverWave;
    private PixelRect hostBounds;
    private PixelRect? hoverClip;
    private PixelRect[] bounceArtworkRegions = [], nativeHoverRegions = [];
    private bool compositeHoverRegion;
    private long hoverFrameStamp;
    private bool hoverRendering, hoverEngaged, hoverMenuHeld, hoverRebuilding;
    private double hoverAvailableExpansion;
    private double hoverRowOffset;
    private readonly ScaleTransform hoverPanelScale = new();
    private readonly Dictionary<string, long> launchBounces = [];
    private double LaunchHeight => Math.Min(24, DisplayIconSize * .5);
    private double LaunchBounceDuration => Settings.LaunchBounceMs / 1000d;
    private double LaunchOffset(HoverSlot slot)
    {
        if (slot.Element is not Button button || button.Tag is not DockEntry entry) return 0;
        return LaunchOffset(entry.Item.Id);
    }
    private double LaunchOffset(string itemId)
    {
        if (attentionBounces.TryGetValue(itemId, out var attentionStamp))
        {
            double seconds = Stopwatch.GetElapsedTime(attentionStamp).TotalSeconds;
            if (!attentionBounceEnds.TryGetValue(itemId, out double end) || seconds < end)
                return DockMotion.AttentionOffset(seconds, LaunchHeight, LaunchBounceDuration);
            attentionBounces.Remove(itemId); attentionBounceEnds.Remove(itemId);
        }
        if (!launchBounces.TryGetValue(itemId, out var stamp)) return 0;
        double elapsed = Stopwatch.GetElapsedTime(stamp).TotalSeconds;
        if (elapsed >= LaunchBounceDuration) { launchBounces.Remove(itemId); return 0; }
        return DockMotion.LaunchOffset(elapsed * DockMotion.LaunchDuration / LaunchBounceDuration, LaunchHeight);
    }
    private double HoverAnchor => PositionAlignment switch { DockAlignment.Start => 0, DockAlignment.End => 1, _ => .5 };
    private static void SyncHoverIndicator(HoverSlot slot)
    {
        if (slot.IndicatorCarrier == null || slot.Indicator == null) return;
        slot.IndicatorCarrier.Width = slot.Indicator.Width;
        slot.IndicatorCarrier.Height = slot.Indicator.Height;
        Canvas.SetLeft(slot.IndicatorCarrier, slot.IndicatorOrigin.X + (slot.IndicatorWidth - slot.Indicator.Width) / 2);
        Canvas.SetTop(slot.IndicatorCarrier, slot.IndicatorOrigin.Y + (slot.IndicatorHeight - slot.Indicator.Height) / 2);
    }

    private void StartHoverRendering()
    {
        if (hoverRendering || (hoverClickHeld && !HasIconBounces)) return;
        hoverFrameStamp = Stopwatch.GetTimestamp();
        hoverRendering = true;
        CompositionTarget.Rendering += HoverRendering;
    }
    private void StopHoverRendering()
    {
        if (!hoverRendering) return;
        CompositionTarget.Rendering -= HoverRendering;
        hoverRendering = false;
    }
    private bool hoverClickHeld;
    private Windows.Foundation.Point hoverClickPoint;
    private void HoldHoverForClick(Windows.Foundation.Point point)
    {
        if (hoverWave == null) return;
        hoverClickHeld = true; hoverClickPoint = point;
        // Hold the magnification lens, but keep the bounce clock painting.
        // Pausing frames here makes the fast high jump skip on activation.
        if (HasIconBounces) StartHoverRendering();
        else StopHoverRendering();
    }
    private bool KeepHoverClickHold(Windows.Foundation.Point point)
    {
        if (!hoverClickHeld) return false;
        if (Math.Abs(point.X - hoverClickPoint.X) <= 2 && Math.Abs(point.Y - hoverClickPoint.Y) <= 2) return true;
        hoverClickHeld = false;
        return false;
    }
    private void UpdateMagnification(double _)
    {
        if (!StartupComplete) return;
        // Closing a tile can route pointer movement to its neighbor even
        // while the mouse is stationary. Resume hover after the removal.
        if (rowAnimating && (rowSpanTransition || rowRemovingItem)) return;
        if (rowAnimating) FinishRowTransition();
        if (dockOverflow || dragging || hidden || popupCount > 0 || !Motion || !DisplayMagnificationEnabled || Settings.HoverMagnificationPercent == 0) return;
        {
            Native.GetCursorPos(out var cursor);
            // Native clip updates can deliver routed pointer events after the
            // cursor has already left. Do not restart the lens from those.
            if (!HoverContains(cursor)) return;
        }
        hoverEngaged = true;
        if (hoverWave == null) PrepareHoverSurface();
        StartHoverRendering();
    }
    private void PrepareHoverSurface()
    {
        if (hoverWave != null) return;
        // Capture resting placement once. Translation uses separate carriers,
        // so artwork scaling never scales row displacement or indicator size.
        hoverLayoutExpanded = true;
        hoverClip = null;
        root.UpdateLayout();
        var children = strip.Children.OfType<FrameworkElement>().ToArray();
        var starts = DockSpacing.Starts(children.Select(DragElementLength).ToArray(), children.Select(OccupiesIconSlot).ToArray(), DisplaySpacing);
        double rowStart = Vertical ? MarginDip(Settings.DockMarginTop) : MarginDip(Settings.DockMarginLeft);
        double rowEnd = Vertical ? MarginDip(Settings.DockMarginBottom) : MarginDip(Settings.DockMarginRight);
        double rowContent = DockSpacing.Length(children.Select(DragElementLength).ToArray(), children.Select(OccupiesIconSlot).ToArray(), DisplaySpacing);
        double rowExtent = (Vertical ? resting.Height : resting.Width) / scale;
        double rowOffset = PositionAlignment switch
        {
            DockAlignment.Start => rowStart,
            DockAlignment.End => rowExtent - rowEnd - rowContent,
            _ => rowStart + Math.Max(0, (rowExtent - rowStart - rowEnd - rowContent) / 2)
        };
        hoverRowOffset = rowOffset;
        double rowX = (resting.Left - hostBounds.Left) / scale + (Vertical ? MarginDip(Settings.DockMarginLeft) : rowOffset);
        double rowY = (resting.Top - hostBounds.Top) / scale + (Vertical ? rowOffset : MarginDip(Settings.DockMarginTop));
        var thumbnailTiles = children.Select(element => element is Button { Tag: DockEntry entry } && UsesWindowThumbnail(entry)).ToArray();
        hoverSlots = children.Select((element, index) =>
        {
            var shift = new TranslateTransform(); element.RenderTransform = shift;
            // Scroll alignment/offset commits can lag a content rebuild by a
            // frame. Anchor the live buttons to the intended resting row now;
            // the correction disappears when WinUI catches up.
            var originBefore = element.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            double intendedX = Vertical && OccupiesIconSlot(element) ? (resting.Left - hostBounds.Left) / scale
                : rowX + (Vertical ? (ButtonSize - element.ActualWidth) / 2 : starts[index]);
            double intendedY = !Vertical && OccupiesIconSlot(element) ? (resting.Top - hostBounds.Top) / scale
                : rowY + (Vertical ? starts[index] : (ButtonSize - element.ActualHeight) / 2);
            // Keep WinUI's settled pixel rounding. A one-pixel correction here
            // disappears at reset, producing a visible hop after hover-out.
            double correctionX = DockGeometry.Pixels(intendedX, scale) / scale - originBefore.X;
            double correctionY = DockGeometry.Pixels(intendedY, scale) / scale - originBefore.Y;
            shift.X = Math.Abs(correctionX * scale) <= 1.01 ? 0 : correctionX;
            shift.Y = Math.Abs(correctionY * scale) <= 1.01 ? 0 : correctionY;
            var icon = element is Button button ? buttons.First(b => b.Button == button).Icon : null;
            var visual = icon == null ? null : ElementCompositionPreview.GetElementVisual(icon);
            float iconSide = (float)DisplayIconSize;
            if (visual != null)
                visual.CenterPoint = PositionEdge switch { DockEdge.Top => new(iconSide / 2f, 0, 0), DockEdge.Left => new(0, iconSide / 2f, 0), DockEdge.Right => new(iconSide, iconSide / 2f, 0), _ => new(iconSide / 2f, iconSide, 0) };
            var iconOrigin = new Windows.Foundation.Point();
            if (icon?.Parent is FrameworkElement layoutParent)
            {
                // Composition can still present a scale from the previous
                // frame. Use settled layout coordinates, then preserve them
                // without a second rounding pass in the detached carrier.
                var origin = layoutParent.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
                iconOrigin = new(origin.X + icon.ActualOffset.X, origin.Y + icon.ActualOffset.Y);
            }
            var slot = new HoverSlot(element, shift, icon, visual, iconOrigin) {
                LayoutShiftX = shift.X, LayoutShiftY = shift.Y,
                OriginalIconOffset = icon == null ? default : new(icon.ActualOffset.X, icon.ActualOffset.Y),
                ElementOriginX = originBefore.X + shift.X, ElementOriginY = originBefore.Y + shift.Y
            };
            if (icon?.Parent is Grid parent)
            {
                slot.OriginalParent = parent; slot.OriginalIndex = parent.Children.IndexOf(icon); slot.OriginalMargin = icon.Margin;
                FrameworkElement artwork = icon;
                if (thumbnailTiles[index] && icon is Grid tile && CreateThumbnailHoverProxy(tile) is { } proxy)
                {
                    // Keep the snapshot attached to its tile. A separate
                    // visual can extend beyond the scroll viewer's clip.
                    var proxyVisual = ElementCompositionPreview.GetElementVisual(proxy);
                    proxyVisual.CenterPoint = visual!.CenterPoint;
                    slot = slot with { Visual = proxyVisual };
                    slot.UsesArtworkProxy = true;
                    slot.OriginalOpacity = icon.Opacity;
                    artwork = proxy;
                }
                else
                {
                    parent.Children.Remove(icon);
                    icon.Margin = new Thickness(0);
                    icon.RenderTransform = null;
                }
                slot.ArtworkCarrier = new Grid { Width = DisplayIconSize, Height = DisplayIconSize, RenderTransform = slot.ArtworkShift, UseLayoutRounding = false };
                slot.ArtworkCarrier.Children.Add(artwork); hoverArtwork.Children.Add(slot.ArtworkCarrier);
                if (slot.UsesArtworkProxy) icon.Opacity = 0;
                Canvas.SetLeft(slot.ArtworkCarrier, slot.IconOrigin.X); Canvas.SetTop(slot.ArtworkCarrier, slot.IconOrigin.Y);
            }
            if (element is Button indicatorButton && (downloadIndicators.TryGetValue(indicatorButton, out var indicator) || runningIndicators.TryGetValue(indicatorButton, out indicator)))
            {
                slot.Indicator = indicator;
                slot.IndicatorOrigin = indicator.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
                slot.IndicatorWidth = indicator.Width; slot.IndicatorHeight = indicator.Height;
                if (indicator.Parent is Grid indicatorParent)
                {
                    slot.IndicatorParent = indicatorParent;
                    slot.IndicatorIndex = indicatorParent.Children.IndexOf(indicator);
                    if (indicatorParent == slot.OriginalParent && !slot.UsesArtworkProxy && slot.IndicatorIndex >= slot.OriginalIndex) slot.IndicatorIndex++;
                    slot.IndicatorMargin = indicator.Margin; slot.IndicatorHorizontal = indicator.HorizontalAlignment; slot.IndicatorVertical = indicator.VerticalAlignment;
                    indicatorParent.Children.Remove(indicator);
                    indicator.Margin = new Thickness(0); indicator.HorizontalAlignment = HorizontalAlignment.Left; indicator.VerticalAlignment = VerticalAlignment.Top;
                    slot.IndicatorCarrier = new Grid { Width = indicator.Width, Height = indicator.Height, RenderTransform = slot.IndicatorShift };
                    slot.IndicatorCarrier.Children.Add(indicator); hoverArtwork.Children.Add(slot.IndicatorCarrier);
                    Canvas.SetLeft(slot.IndicatorCarrier, slot.IndicatorOrigin.X); Canvas.SetTop(slot.IndicatorCarrier, slot.IndicatorOrigin.Y);
                }
            }
            if (element is Button groupButton && groupIndicators.TryGetValue(groupButton, out var badge) && badge.Parent is Grid badgeParent)
            {
                slot.GroupIndicator = badge; slot.GroupParent = badgeParent; slot.GroupMargin = badge.Margin;
                var badgeOrigin = badge.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
                slot.GroupOrigin = badgeOrigin;
                slot.GroupTextOrigin = ((TextBlock)badge.Child).TransformToVisual(badge).TransformPoint(new Windows.Foundation.Point());
                slot.GroupInsets = new Thickness(slot.IconOrigin.X - badgeOrigin.X, slot.IconOrigin.Y - badgeOrigin.Y,
                    badgeOrigin.X + badge.Width - slot.IconOrigin.X - DisplayIconSize,
                    badgeOrigin.Y + badge.Height - slot.IconOrigin.Y - DisplayIconSize);
                badgeParent.Children.Remove(badge); badge.Margin = new Thickness(0);
                slot.GroupCarrier = new Grid { Width = badge.Width, Height = badge.Height, RenderTransform = slot.GroupShift };
                slot.GroupCarrier.Children.Add(badge); hoverArtwork.Children.Add(slot.GroupCarrier);
                Canvas.SetLeft(slot.GroupCarrier, badgeOrigin.X); Canvas.SetTop(slot.GroupCarrier, badgeOrigin.Y);
            }
            return slot;
        }).ToArray();
        // Badges occupy the top layer even where neighboring artwork overlaps.
        foreach (var slot in hoverSlots.Where(s => s.GroupIndicator != null))
        {
            hoverArtwork.Children.Remove(slot.GroupCarrier!); hoverArtwork.Children.Add(slot.GroupCarrier!);
        }
        root.UpdateLayout();
        for (int index = 0; index < hoverSlots.Length; index++)
        {
            var slot = hoverSlots[index];
            var actual = slot.Element.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            if (slot.Element is Border)
            {
                // Separators keep their XAML layout host. Anchor both axes to
                // its settled position, rather than retaining the ideal row
                // correction that is removed on magnification reset.
                slot = slot with { ElementOriginX = actual.X - slot.Shift.X, ElementOriginY = actual.Y - slot.Shift.Y };
                slot.LayoutShiftX = slot.LayoutShiftY = 0;
                slot.Shift.X = slot.Shift.Y = 0;
                hoverSlots[index] = slot;
                continue;
            }
            slot.LayoutShiftX += slot.ElementOriginX - actual.X;
            slot.LayoutShiftY += slot.ElementOriginY - actual.Y;
            slot.Shift.X = slot.LayoutShiftX; slot.Shift.Y = slot.LayoutShiftY;
            if (slot.OriginalParent != null && slot.ArtworkCarrier != null)
            {
                // Detaching the artwork triggers one final layout pass. Keep
                // both baselines at the parent's settled, unshifted
                // position, which is where reset will put the live icon back.
                // The lens adds its along-axis displacement during painting.
                var parent = slot.OriginalParent.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
                double dx = parent.X + slot.OriginalIconOffset.X - slot.LayoutShiftX - slot.IconOrigin.X;
                double dy = parent.Y + slot.OriginalIconOffset.Y - slot.LayoutShiftY - slot.IconOrigin.Y;
                slot = slot with { IconOrigin = new(slot.IconOrigin.X + dx, slot.IconOrigin.Y + dy) };
                hoverSlots[index] = slot;
                Canvas.SetLeft(slot.ArtworkCarrier, slot.IconOrigin.X); Canvas.SetTop(slot.ArtworkCarrier, slot.IconOrigin.Y);
                slot.IndicatorOrigin = new(slot.IndicatorOrigin.X + dx, slot.IndicatorOrigin.Y + dy);
                slot.GroupOrigin = new(slot.GroupOrigin.X + dx, slot.GroupOrigin.Y + dy);
                if (slot.IndicatorCarrier != null)
                {
                    Canvas.SetLeft(slot.IndicatorCarrier, slot.IndicatorOrigin.X); Canvas.SetTop(slot.IndicatorCarrier, slot.IndicatorOrigin.Y);
                }
                if (slot.GroupCarrier != null)
                {
                    Canvas.SetLeft(slot.GroupCarrier, slot.GroupOrigin.X); Canvas.SetTop(slot.GroupCarrier, slot.GroupOrigin.Y);
                }
            }
        }
        var capacities = children.Select(child => laidOutSpanning && child.Tag is DockEntry { Item: { Kind: ItemKind.Spacer, ExpandSpacer: true } }
            ? Math.Max(0, DragElementLength(child) - ButtonSize) : 0).ToArray();
        hoverWave = new MagnificationWave(children.Select(DragElementLength).ToArray(),
            children.Select(OccupiesIconSlot).ToArray(), DisplaySpacing, capacities);
        hoverAvailableExpansion = hoverWave.TotalSpacerCapacity + Math.Max(0, (Vertical ? hostBounds.Height : hostBounds.Width) / scale - rowContent - rowStart - rowEnd);
        hoverLayoutStamp = CaptureHoverLayout();
    }
    private static Grid? CreateThumbnailHoverProxy(Grid tile)
    {
        if (tile.Children.OfType<Border>().FirstOrDefault(b => b.Background is ImageBrush) is not { } snapshot
            || tile.Children.OfType<Image>().FirstOrDefault() is not { } badge) return null;

        var proxy = new Grid { Width = tile.Width, Height = tile.Height, UseLayoutRounding = false, IsHitTestVisible = false };
        var frame = new Border { Background = snapshot.Background, Width = snapshot.Width, Height = snapshot.Height,
            CornerRadius = snapshot.CornerRadius, HorizontalAlignment = snapshot.HorizontalAlignment, VerticalAlignment = snapshot.VerticalAlignment,
            UseLayoutRounding = false };
        var icon = new Image { Width = badge.Width, Height = badge.Height, Stretch = badge.Stretch,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, UseLayoutRounding = false };
        icon.SetBinding(Image.SourceProperty, new Microsoft.UI.Xaml.Data.Binding { Source = badge, Path = new PropertyPath(nameof(Image.Source)) });
        proxy.Children.Add(frame);
        proxy.Children.Add(icon);
        return proxy;
    }

    private void HoverRendering(object? sender, object args)
    {
        if (reconciling || positioning || hoverRebuilding || hoverGeometryRepairing || hoverPainting) return;
        long started = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(hoverFrameStamp, started).TotalMilliseconds;
        hoverFrameStamp = started;
        if (hoverMenuHeld) { StopHoverRendering(); return; }
        if (closing || hidden || dragging || visibilitySliding || popupCount > 0 || !Motion) { ResetMagnification(); return; }
        if (hoverWave == null) { StopHoverRendering(); return; }
        if (hoverClickHeld)
        {
            // Launch feedback may continue without advancing the hover lens.
            PaintHoverFrame();
            if (!HasIconBounces) StopHoverRendering();
            return;
        }
        RepairHoverGeometry();
        if (hoverWave == null) return;
        Native.GetCursorPos(out var cursor);
        double pointer;
        {
            // Derive both entry and exit from the same screen coordinates.
            // Re-entry during contraction must reverse the existing animation
            // even when WinUI misses PointerMoved at the changing native edge.
            hoverEngaged = DisplayMagnificationEnabled && HoverContains(cursor);
            pointer = (Vertical ? cursor.Y - resting.Top : cursor.X - resting.Left) / scale
                - hoverRowOffset;
        }
        if (hoverEngaged)
            hoverWave.Target(pointer, ButtonSize + DisplaySpacing, HoverOverflow, Settings.MagnificationSpan, HoverAnchor, hoverAvailableExpansion, DisplayIconSize < Settings.IconSize && !laidOutSpanning);
        else hoverWave.ClearTarget();
        bool moving = hoverWave.Advance(dt, Settings.MagnificationMs);
        PaintHoverFrame();
        
        if (!hoverEngaged && !moving && !HasIconBounces) ResetMagnification();
        else if (!moving && !HasIconBounces) StopHoverRendering();
    }
    private PixelRect HoverInteractionBounds
    {
        get
        {
            if (!HasIconBounces || hoverWave == null) return visibleBounds;
            var panel = ExpandedMaterialPanel(Math.Min(hoverWave.TotalGrowth, hoverAvailableExpansion));
            int overflow = DockGeometry.Pixels(hoverWave.Growth.DefaultIfEmpty().Max(), scale);
            return PositionEdge switch
            {
                DockEdge.Top => new(panel.Left, panel.Top, panel.Right, panel.Bottom + overflow),
                DockEdge.Left => new(panel.Left, panel.Top, panel.Right + overflow, panel.Bottom),
                DockEdge.Right => new(panel.Left - overflow, panel.Top, panel.Right, panel.Bottom),
                _ => new(panel.Left, panel.Top - overflow, panel.Right, panel.Bottom)
            };
        }
    }
    private bool BouncingArtworkContains(Native.POINT cursor)
    {
        if (!HasIconBounces || hoverWave == null) return false;
        var point = new Windows.Foundation.Point((cursor.X - hostBounds.Left) / scale, (cursor.Y - hostBounds.Top) / scale);
        return hoverSlots.Any(slot => LaunchOffset(slot) > 0 && slot.HitBounds.Contains(point));
    }
    private bool HoverContains(Native.POINT cursor) => HoverInteractionBounds.Contains(cursor.X, cursor.Y)
        || resting.Contains(cursor.X, cursor.Y) || HoverGapContains(cursor);
    private bool HoverGapContains(Native.POINT cursor) => Settings.ActivateThroughScreenEdgeGap && Settings.FloatingGap > 0 && (PositionEdge switch
    {
        DockEdge.Top => cursor.Y >= visibleBounds.Top - Settings.FloatingGap && cursor.Y < visibleBounds.Top && cursor.X >= visibleBounds.Left && cursor.X < visibleBounds.Right,
        DockEdge.Left => cursor.X >= visibleBounds.Left - Settings.FloatingGap && cursor.X < visibleBounds.Left && cursor.Y >= visibleBounds.Top && cursor.Y < visibleBounds.Bottom,
        DockEdge.Right => cursor.X >= visibleBounds.Right && cursor.X < visibleBounds.Right + Settings.FloatingGap && cursor.Y >= visibleBounds.Top && cursor.Y < visibleBounds.Bottom,
        _ => cursor.Y >= visibleBounds.Bottom && cursor.Y < visibleBounds.Bottom + Settings.FloatingGap && cursor.X >= visibleBounds.Left && cursor.X < visibleBounds.Right
    });
    private void PaintHoverFrame()
    {
        if (hoverWave == null || positioning || hoverPainting) return;
        if (!hoverGeometryRepairing && RepairHoverGeometry()) return;
        hoverPainting = true;
        try
        {
            hoverWave.ConstrainGrowth(hoverAvailableExpansion, PotentialHoverOverflow);
            double expansion = Math.Min(hoverWave.TotalGrowth, hoverAvailableExpansion);
            var previousBounds = visibleBounds;
            int before = laidOutSpanning ? 0 : DockGeometry.Pixels(expansion * HoverAnchor, scale), after = laidOutSpanning ? 0 : DockGeometry.Pixels(expansion * (1 - HoverAnchor), scale);
            int overflow = DockGeometry.Pixels(hoverWave.Growth.DefaultIfEmpty().Max() + (HasIconBounces ? BounceEnvelopeHeight : 0), scale);
            var panel = ExpandedMaterialPanel(expansion);
            visibleBounds = PositionEdge switch
            {
                DockEdge.Top => new(panel.Left, panel.Top, panel.Right, panel.Bottom + overflow),
                DockEdge.Left => new(panel.Left, panel.Top, panel.Right + overflow, panel.Bottom),
                DockEdge.Right => new(panel.Left - overflow, panel.Top, panel.Right, panel.Bottom),
                _ => new(panel.Left, panel.Top - overflow, panel.Right, panel.Bottom)
            };
            // Expand the native clip and lay out the panel before submitting
            // new artwork transforms. During contraction the compositor may
            // still display the previous frame, which must remain unclipped.
            SetHoverClip(previousBounds);
            PaintMaterialSurface(expansion);
            double growthBefore = 0;
            for (int i = 0; i < hoverSlots.Length; i++)
            {
                var slot = hoverSlots[i];
                double contraction = hoverWave.SpacerContraction(i, expansion);
                double offset = growthBefore + hoverWave.Growth[i] / 2 - HoverAnchor * Math.Max(0, expansion - hoverWave.TotalSpacerCapacity);
                growthBefore += hoverWave.Growth[i] - contraction;
                if (slot.Element.Tag is DockEntry { Item: { Kind: ItemKind.Spacer, ExpandSpacer: true } })
                {
                    if (contraction > 0)
                    {
                        slot.Element.Clip ??= new RectangleGeometry();
                        slot.Element.Clip.Rect = new(0, 0, Math.Max(0, slot.Element.ActualWidth - (Vertical ? 0 : contraction)),
                            Math.Max(0, slot.Element.ActualHeight - (Vertical ? contraction : 0)));
                    }
                    else slot.Element.Clip = null;
                }
                slot.Shift.X = slot.LayoutShiftX + (Vertical ? 0 : offset);
                slot.Shift.Y = slot.LayoutShiftY + (Vertical ? offset : 0);
                if (slot.Element is Border separator)
                    SnapSeparator(separator, slot.ElementOriginX + (Vertical ? 0 : offset), slot.ElementOriginY + (Vertical ? offset : 0));
                if (slot.Visual != null)
                {
                    double bounce = slot.ArtworkCarrier != null ? LaunchOffset(slot) : 0;
                    double bounceX = Vertical ? (PositionEdge == DockEdge.Left ? bounce : -bounce) : 0;
                    double bounceY = Vertical ? 0 : PositionEdge == DockEdge.Top ? bounce : -bounce;
                    slot.ArtworkShift.X = (Vertical ? 0 : offset) + bounceX;
                    slot.ArtworkShift.Y = (Vertical ? offset : 0) + bounceY;
                    float factor = (float)(1 + hoverWave.Growth[i] / DisplayIconSize);
                    slot.Visual.Scale = new(factor, factor, 1);
                    var pivot = slot.Visual.CenterPoint;
                    slot.HitBounds = new(slot.IconOrigin.X + (Vertical ? 0 : offset) + bounceX - (factor - 1) * pivot.X,
                        slot.IconOrigin.Y + (Vertical ? offset : 0) + bounceY - (factor - 1) * pivot.Y,
                        DisplayIconSize * factor, DisplayIconSize * factor);
                    if (slot.GroupIndicator is { } badge)
                    {
                        bool right = Settings.GroupIndicatorCorner is GroupIndicatorCorner.TopRight or GroupIndicatorCorner.BottomRight;
                        bool bottom = Settings.GroupIndicatorCorner is GroupIndicatorCorner.BottomLeft or GroupIndicatorCorner.BottomRight;
                        // Preserve the resting highlight-to-icon padding. Move the
                        // whole badge with one transform so text and fill never
                        // undergo separate layout rounding during the animation.
                        slot.GroupShift.X = (right ? slot.HitBounds.Right + slot.GroupInsets.Right - badge.Width : slot.HitBounds.Left - slot.GroupInsets.Left) - slot.GroupOrigin.X;
                        double topInset = slot.GroupInsets.Top * (1 - .4 * Math.Clamp(hoverWave.Growth[i] / Math.Max(1, HoverOverflow), 0, 1));
                        slot.GroupShift.Y = (bottom ? slot.HitBounds.Bottom + slot.GroupInsets.Bottom - badge.Height : slot.HitBounds.Top - topInset) - slot.GroupOrigin.Y;
                    }
                    bool downloadedIndicator = slot.Element is Button downloadButton && downloadIndicators.ContainsKey(downloadButton);
                    double indicatorX = Vertical && (downloadedIndicator || Settings.ForceIndicatorsToItemBase) ? (PositionEdge == DockEdge.Left ? 1 : -1) * hoverWave.Growth[i] / 2 : 0;
                    double indicatorY = downloadedIndicator || Settings.ForceIndicatorsToItemBase ? (Vertical ? hoverWave.Growth[i] / 2 : PositionEdge == DockEdge.Top ? hoverWave.Growth[i] : 0) : 0;
                    if (slot.IndicatorCarrier != null && slot.Indicator != null)
                    {
                        slot.IndicatorShift.X = (Vertical ? 0 : offset) + indicatorX;
                        slot.IndicatorShift.Y = (Vertical ? offset : 0) + indicatorY;
                        SyncHoverIndicator(slot);
                    }
                }
            }
            if (HasIconBounces) SetHoverClip();
            double baseLength = (Vertical ? resting.Height : resting.Width) / scale;
            if (Vertical) hoverPanelScale.ScaleY = laidOutSpanning ? 1 : 1 + expansion / Math.Max(1, baseLength);
            else hoverPanelScale.ScaleX = laidOutSpanning ? 1 : 1 + expansion / Math.Max(1, baseLength);
        }
        finally { hoverPainting = false; QueueHoverGeometryCheck(); FlushDeferredReposition(); }
    }
    private void SetHoverClip(PixelRect? previousBounds = null)
    {
        if (rowStaging) return;
        if (HasIconBounces && hoverWave != null && !hidden && !rowAnimating && !visibilitySliding && !dragging)
        {
            PixelRect Local(PixelRect bounds) => new(Math.Max(0, bounds.Left - hostBounds.Left), Math.Max(0, bounds.Top - hostBounds.Top),
                Math.Min(hostBounds.Width, bounds.Right - hostBounds.Left), Math.Min(hostBounds.Height, bounds.Bottom - hostBounds.Top));
            PixelRect ArtworkRegion(Windows.Foundation.Rect bounds) => new(
                Math.Max(0, (int)Math.Floor(bounds.Left * scale) - 1),
                Math.Max(0, (int)Math.Floor(bounds.Top * scale) - 1),
                Math.Min(hostBounds.Width, (int)Math.Ceiling(bounds.Right * scale) + 1),
                Math.Min(hostBounds.Height, (int)Math.Ceiling(bounds.Bottom * scale) + 1));
            var current = new List<PixelRect>();
            foreach (var slot in hoverSlots)
            {
                if (slot.Icon == null) continue;
                current.Add(ArtworkRegion(slot.HitBounds));
                // A badge can extend past the bounced icon on either axis.
                if (slot.GroupIndicator is { } badge)
                    current.Add(ArtworkRegion(new Windows.Foundation.Rect(
                        slot.GroupOrigin.X + slot.GroupShift.X, slot.GroupOrigin.Y + slot.GroupShift.Y,
                        badge.Width, badge.Height)));
            }
            // Region holes are excluded by the OS before hit testing, including
            // for windows in other processes. HTTRANSPARENT alone cannot do that.
            var regions = new[] { Local(HoverInteractionBounds), Local(resting) }.Concat(current).Concat(bounceArtworkRegions).Distinct().ToArray();
            if (!compositeHoverRegion || hoverClip == null || !nativeHoverRegions.SequenceEqual(regions))
                Native.SetDockRegions(Handle, regions);
            bounceArtworkRegions = current.ToArray();
            nativeHoverRegions = regions;
            compositeHoverRegion = true;
            hoverClip = Local(visibleBounds);
            return;
        }
        bool resetComposite = compositeHoverRegion;
        compositeHoverRegion = false;
        bounceArtworkRegions = nativeHoverRegions = [];
        var bounds = !resetComposite && previousBounds is { } previous ? Union(previous, visibleBounds) : visibleBounds;
        var clip = new PixelRect(Math.Max(0, bounds.Left - hostBounds.Left), Math.Max(0, bounds.Top - hostBounds.Top),
            Math.Min(hostBounds.Width, bounds.Right - hostBounds.Left), Math.Min(hostBounds.Height, bounds.Bottom - hostBounds.Top));
        if (hidden && !visibilitySliding)
        {
            clip = new(0, 0, 0, 0);
        }
        if (resetComposite || hoverClip != clip) { Native.SetDockRegion(Handle, clip); hoverClip = clip; }
    }
    private void ResetMagnification(bool immediate = true)
    {
        if (!immediate && hoverMenuHeld) return;
        hoverClickHeld = false;
        hoverEngaged = false;
        if (!immediate && Motion && hoverWave != null) { StartHoverRendering(); return; }
        StopHoverRendering();
        if (!hoverRebuilding) launchBounces.Clear();
        foreach (var slot in hoverSlots)
        {
            slot.Shift.X = slot.Shift.Y = 0;
            if (slot.Element.Tag is DockEntry { Item: { Kind: ItemKind.Spacer, ExpandSpacer: true } }) slot.Element.Clip = null;
            if (slot.Visual != null) slot.Visual.Scale = new(1, 1, 1);
            if (slot.UsesArtworkProxy && slot.Icon != null)
            {
                slot.Icon.Opacity = slot.OriginalOpacity;
                hoverArtwork.Children.Remove(slot.ArtworkCarrier!);
            }
            else if (slot.Icon != null && slot.OriginalParent != null)
            {
                if (slot.ArtworkCarrier != null) { slot.ArtworkCarrier.Children.Remove(slot.Icon); hoverArtwork.Children.Remove(slot.ArtworkCarrier); }
                slot.Icon.RenderTransform = null; slot.Icon.Margin = slot.OriginalMargin;
                slot.OriginalParent.Children.Insert(Math.Min(slot.OriginalIndex, slot.OriginalParent.Children.Count), slot.Icon);
            }
            if (slot.Indicator != null && slot.IndicatorCarrier != null && slot.IndicatorParent != null)
            {
                slot.IndicatorCarrier.Children.Remove(slot.Indicator); hoverArtwork.Children.Remove(slot.IndicatorCarrier);
                slot.Indicator.Margin = slot.IndicatorMargin; slot.Indicator.HorizontalAlignment = slot.IndicatorHorizontal; slot.Indicator.VerticalAlignment = slot.IndicatorVertical;
                slot.IndicatorParent.Children.Insert(Math.Min(slot.IndicatorIndex, slot.IndicatorParent.Children.Count), slot.Indicator);
            }
            if (slot.GroupIndicator is { } badge && slot.GroupParent != null)
            {
                slot.GroupCarrier!.Children.Remove(badge); hoverArtwork.Children.Remove(slot.GroupCarrier); badge.Margin = slot.GroupMargin;
                slot.GroupParent.Children.Add(badge);
            }
        }
        hoverSlots = []; hoverWave = null; hoverLayoutStamp = null;
        SnapRestingSeparators();
        hoverClip = null;
        hoverPanelScale.ScaleX = hoverPanelScale.ScaleY = 1;
        if (hoverLayoutExpanded)
        {
            hoverLayoutExpanded = false;
            if (!hoverRebuilding) { visibleBounds = resting; SetHoverClip(); PaintMaterialSurface(0); }
        }
    }

    private void EnlargedIconPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (hoverWave == null || dragging || popupCount > 0) return;
        // Normal button clicks keep their existing capture/drag/click behaviour.
        // This only covers artwork enlarged outside its original button slot.
        for (var element = e.OriginalSource as DependencyObject; element != null; element = VisualTreeHelper.GetParent(element))
            if (element is Button) return;
        var point = e.GetCurrentPoint(root);
        var slot = hoverSlots.FirstOrDefault(s => s.Icon != null && s.HitBounds.Contains(point.Position));
        if (slot?.Element is not Button button) return;
        var item = buttons.First(b => b.Button == button);
        var properties = point.Properties;
        DockMouseButton? mouse = properties.IsLeftButtonPressed ? DockMouseButton.Left : properties.IsRightButtonPressed ? DockMouseButton.Right : properties.IsMiddleButtonPressed ? DockMouseButton.Middle : null;
        if (mouse == null) return;
        e.Handled = true; CaptureClickForeground();
        InvokeClick(item.Entry, mouse.Value, item.Button, item.Icon);
    }
}
