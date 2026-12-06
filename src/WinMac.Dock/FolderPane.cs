using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Storage;

namespace WinMac.Dock;
internal sealed class FolderPane : UserControl, IDisposable
{
    private readonly DockItem item;
    private readonly DockWindow owner;
    private readonly Action dismiss;
    private readonly StackPanel root = new() { Spacing = 10 };
    private readonly TextBlock heading = new() { FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Opacity = .7 };
    private readonly ContentControl body = new();
    internal ScrollViewer Scroller { get; private set; } = null!;
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer scrollbarIdle = new() { Interval = TimeSpan.FromSeconds(3) };
    private ScrollBar? gridScrollbar;
    private FileSystemWatcher? watcher;
    private CancellationTokenSource? cancellation;
    private readonly string path;
    private string? listingError;
    internal bool IsFan => item.Folder.View == FolderView.Fan && !item.IsAutoUsbPin;
    internal double FanAnchorX { get; private set; }
    private bool ShowHeading => !(item.Folder.HideFolderNameInGrid ?? false);
    private const double HeaderHeight = 63;
    private const double VerticalInset = 20;
    private double HeadingHeight => ShowHeading ? HeaderHeight : 0; // Includes the one-DIP divider below the header.
    private readonly Microsoft.UI.Xaml.Controls.Image materialGrain = new() { IsHitTestVisible = false, Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill, Opacity = .5 };
    private (int Width, int Height) grainSize;
    private readonly Grid header = new();
    private readonly Border headerSurface = new();
    private readonly Border bodySurface = new() { CornerRadius = new CornerRadius(0, 0, 8, 8) };
    private readonly Border surface = new() { CornerRadius = new CornerRadius(8) };
    private bool disposed;
    private bool initialGridScrollApplied;
    private List<FolderEntry> entries = [];
    private int loaded;
    private Task? initialLoad;
    internal Task PrepareAsync() => initialLoad ??= Reload();
    private readonly int iconSize;
    private readonly int gridCellHeight;
    private readonly double gridCellWidth;
    private readonly int gridColumns;
    private readonly double gridWidth;
    private ListViewBase? list;
    private readonly HashSet<SelectorItem> highlightedContainers = [];
    private readonly HashSet<SelectorItem> contextContainers = [];

    public FolderPane(DockItem item, DockWindow owner, Action dismiss)
    {
        this.item = item; this.owner = owner; this.dismiss = dismiss; path = item.Target;
        bool gridView = item.Folder.View == FolderView.Grid;
        double rasterScale = Native.GetDpiForWindow(owner.Handle) / 96d;
        iconSize = owner.Settings.CustomFolderFlyoutIconSize ? owner.Settings.FolderFlyoutIconSize : owner.Settings.IconSize;
        gridCellHeight = iconSize + 52;
        gridCellWidth = Math.Max(94, iconSize + 12);
        gridColumns = Math.Clamp((int)Math.Floor((owner.AvailablePopupWidth - 34 - 1 / rasterScale) / gridCellWidth), 1, Math.Clamp(item.Folder.GridColumns, 1, 7));
        // Include one physical pixel so float layout storage cannot round
        // an exact N-cell width below the ItemsWrapGrid wrapping threshold.
        gridWidth = Math.Ceiling(gridColumns * gridCellWidth * rasterScale) / rasterScale + 1 / rasterScale;
        int gridRows = Math.Clamp(item.Folder.GridRows, 1, 7);
        // The scrollbar track supplies the right inset; do not also reserve
        // another full padding inset beside it.
        Width = gridView ? gridWidth + 16 + 18 : Math.Min(490, owner.AvailablePopupWidth) + 32;
        double paneHeight = gridView ? Math.Min(owner.AvailableGridPopupHeight, gridRows * gridCellHeight + 2 * VerticalInset + HeadingHeight) : owner.AvailablePopupHeight;
        MaxHeight = paneHeight;
        if (gridView) Height = paneHeight;
        Scroller = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            MaxHeight = Math.Max(1, paneHeight - HeadingHeight)
        };
        if (gridView)
        {
            var viewer = Scroller;
            scrollbarIdle.Tick += (_, _) =>
            {
                scrollbarIdle.Stop();
                if (gridScrollbar != null) { gridScrollbar.Opacity = 0; gridScrollbar.IsHitTestVisible = false; }
            };
            viewer.Loaded += (_, _) =>
            {
                gridScrollbar = FindVerticalScrollbar(viewer);
                if (gridScrollbar != null) { gridScrollbar.Opacity = 0; gridScrollbar.IsHitTestVisible = false; }
            };
            double previousOffset = 0;
            viewer.ViewChanged += (_, _) =>
            {
                if (Math.Abs(viewer.VerticalOffset - previousOffset) > .01) ShowScrollbar();
                previousOffset = viewer.VerticalOffset;
            };
            viewer.PointerMoved += (_, e) => { if (e.GetCurrentPoint(viewer).Position.X >= viewer.ActualWidth - 20) ShowScrollbar(); };
            viewer.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => ShowScrollbar()), true);
        }
        if (IsFan)
        {
            refresh.Tick += async (_, _) => { refresh.Stop(); await Reload(); };
            return;
        }
        heading.VerticalAlignment = VerticalAlignment.Center; heading.Height = 24; heading.Margin = new Thickness(0, 0, 18, 10);
        heading.Visibility = ShowHeading ? Visibility.Visible : Visibility.Collapsed;
        header.Visibility = heading.Visibility;
        root.Padding = new Thickness(16, VerticalInset, gridView ? 0 : 16, VerticalInset);
        heading.Margin = new Thickness(0, 0, 8, 0);
        header.Height = 32; header.Margin = new Thickness(20, 15, 16, 15); header.ColumnSpacing = 4;
        header.Visibility = ShowHeading ? Visibility.Visible : Visibility.Collapsed;
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(heading);
        var command = DockWindow.FolderOpenCommand(item);
        var openFolder = new Button
        {
            Content = new FontIcon { Glyph = command.Glyph, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), FontSize = 16 },
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Width = 32, Height = 32, Padding = new Thickness(8), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(4),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        foreach (var key in new[] { "ButtonBackground", "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" })
            openFolder.Resources[key] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        openFolder.Resources["ButtonBackgroundPointerOver"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(24, 128, 128, 128));
        openFolder.Resources["ButtonBackgroundPressed"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128));
        ToolTipService.SetToolTip(openFolder, command.Label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(openFolder, command.Label);
        openFolder.Click += (_, _) => { dismiss(); owner.TryAction(() => ShellService.Open(path)); };
        openFolder.RenderTransform = new Microsoft.UI.Xaml.Media.TranslateTransform { X = 3 };
        Grid.SetColumn(openFolder, 1); header.Children.Add(openFolder);
        var layout = new Grid();
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        headerSurface.Child = header;
        headerSurface.Visibility = header.Visibility;
        layout.Children.Add(headerSurface);
        bodySurface.Child = Scroller;
        Grid.SetRow(bodySurface, 1); layout.Children.Add(bodySurface);
        var layers = new Grid();
        layers.Children.Add(layout);
        // Decorative pixels must not participate in desired-size measurement.
        // A bitmap at physical-pixel resolution otherwise enlarges the pane at
        // fractional DPI and can push its last rows past the popup bottom.
        var textureLayer = new Canvas { IsHitTestVisible = false };
        textureLayer.Children.Add(materialGrain);
        layers.Children.Add(textureLayer);
        surface.Child = layers;
        SizeChanged += (_, _) => UpdateMaterialGrain();
        Loaded += (_, _) => UpdateMaterialGrain();
        Content = surface;
        ApplyGridColors();
        ActualThemeChanged += (_, _) => ApplyGridColors();
        root.Children.Add(status); root.Children.Add(body);
        KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { dismiss(); e.Handled = true; } };
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            try
            {
                if (DragDataAccess.Read(e).Contains(StandardDataFormats.StorageItems))
                    e.AcceptedOperation = (e.Modifiers & DragDropModifiers.Shift) != 0 ? DataPackageOperation.Move : DataPackageOperation.Copy;
            }
            catch (Exception ex)
            {
                e.AcceptedOperation = DataPackageOperation.None;
                e.Handled = true;
                DragDataAccess.LogFailure(ex);
            }
        };
        Drop += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                var data = DragDataAccess.Read(e);
                if (!data.Contains(StandardDataFormats.StorageItems)) return;
                var files = await data.GetStorageItemsAsync();
                var paths = files.Select(f => f.Path).ToArray();
                var move = TransferPolicy.Move(paths, path, (e.Modifiers & DragDropModifiers.Control) != 0, (e.Modifiers & DragDropModifiers.Shift) != 0);
                owner.TryAction(() => ShellService.Transfer(owner.Handle, paths, path, move)); await Reload();
            }
            catch (Exception ex) { await owner.Message("Drop could not be completed", ex.Message); }
            finally { deferral.Complete(); }
        };
        refresh.Tick += async (_, _) => { refresh.Stop(); await Reload(); };
        Loaded += async (_, _) => { await PrepareAsync(); };
    }
    private async Task Reload()
    {
        if (disposed) return;
        cancellation?.Cancel(); cancellation?.Dispose(); cancellation = new(); var token = cancellation.Token;
        heading.Text = DockWindow.FolderHeading(item); status.Text = L.Text("Loading…");
        watcher?.Dispose(); watcher = null;
        try
        {
            var result = await FolderListing.ReadAsync(path, item.Folder, token);
            if (token.IsCancellationRequested || disposed) return;
            entries = result.Entries.Select(row => row with { ShowExtensions = owner.Settings.ShowFileExtensionsInTooltips }).ToList(); listingError = result.Error; status.Text = result.Error ?? (entries.Count == 0 ? "This folder is empty." : $"{entries.Count} items"); Render();
            if (Directory.Exists(path))
            {
                watcher = new(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite, EnableRaisingEvents = true };
                FileSystemEventHandler changed = (_, e) => DispatcherQueue.TryEnqueue(() => { IconService.Invalidate(e.FullPath); refresh.Stop(); refresh.Start(); });
                watcher.Created += changed; watcher.Deleted += changed; watcher.Changed += changed;
                watcher.Renamed += (_, _) => DispatcherQueue.TryEnqueue(() => { refresh.Stop(); refresh.Start(); });
                watcher.Error += (_, _) => DispatcherQueue.TryEnqueue(() => { listingError = status.Text = L.Text("Folder notifications interrupted. Reopen to refresh."); Render(); });
            }
        }
        catch (OperationCanceledException) { }
    }
    private async Task SetOpenFolderIcon(Image image)
    {
        var icon = await IconService.Load(IconService.PathFor(item),
            imageFile: !string.IsNullOrEmpty(IconService.CustomPathFor(item)), requestedPixels: IconRaster.Pixels(image.Width, owner.RasterScale));
        if (!disposed) image.Source = icon;
    }
    internal int AnimateFan(FrameworkElement anchor, bool reverse = false)
    {
        if (Content is not Canvas canvas) return 0;
        canvas.UpdateLayout();
        var source = anchor.TransformToVisual(canvas).TransformPoint(new Windows.Foundation.Point(anchor.ActualWidth / 2, anchor.ActualHeight / 2));
        foreach (var slot in canvas.Children.OfType<Grid>())
        {
            if (slot.Children.FirstOrDefault() is not Button { Content: StackPanel line } || line.Children[1] is not Image icon) continue;
            var end = icon.TransformToVisual(canvas).TransformPoint(new Windows.Foundation.Point(icon.ActualWidth / 2, icon.ActualHeight / 2));
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(slot, true);
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(slot);
            var compositor = visual.Compositor;
            var motion = compositor.CreateVector3KeyFrameAnimation();
            motion.InsertKeyFrame(0, new System.Numerics.Vector3((float)(source.X - end.X), (float)(source.Y - end.Y), 0));
            motion.InsertKeyFrame(1, System.Numerics.Vector3.Zero, compositor.CreateCubicBezierEasingFunction(new(.2f, .65f), new(.3f, 1f)));
            motion.Duration = TimeSpan.FromMilliseconds(200 + 6 * canvas.Children.IndexOf(slot));
            if (reverse) motion.Direction = Microsoft.UI.Composition.AnimationDirection.Reverse;
            visual.StartAnimation("Translation", motion);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(.45f, 0);
            fade.InsertKeyFrame(1, 1);
            fade.Duration = motion.Duration;
            fade.Direction = motion.Direction;
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(line.Children[0]).StartAnimation("Opacity", fade);
        }
        return 200 + 6 * Math.Max(0, canvas.Children.Count - 1);
    }

    private void RenderFan()
    {
        var rows = item.Folder.Descending ? entries.Take(10).ToArray() : entries.TakeLast(10).ToArray();
        bool downloads = DockWindow.IsDownloads(item);
        var openFolder = new FolderEntry(path, downloads ? "Open Downloads" : $"Open {item.Name} folder", true, default, default, "");
        if (ShowHeading && (!downloads || item.Folder.ShowFanOpenDownloads)) rows = [openFolder, .. rows];
        if (rows.Length == 0)
        {
            Width = Height = double.NaN;
            Content = new TextBlock { Text = listingError ?? "This folder is empty." };
            return;
        }
        // Mirror the List row: four DIPs around its content, plus the
        // ListViewItem's horizontal padding with the icon on the right.
        const double verticalInset = 4;
        const double leftInset = 12 + verticalInset, rightInset = 16 + verticalInset;
        const double iconGap = 12;
        double pitch = Math.Min(Math.Max(40, iconSize + 2 * verticalInset) + 4, (owner.AvailableFolderPopupHeight - 48) / rows.Length);
        double size = Math.Max(1, Math.Min(iconSize, pitch - 2 * verticalInset - 4));
        double bend = pitch * .014 * Math.Pow(rows.Length - 1, 2);
        double labelWidth = Math.Max(1, Math.Min(234, owner.AvailablePopupWidth - bend - size - iconGap - leftInset - rightInset));
        double rowWidth = leftInset + labelWidth + iconGap + size + rightInset;
        var fanTemplate = HighlightTemplate(typeof(Button), "Center");
        FanAnchorX = rowWidth - rightInset - size / 2;
        Width = rowWidth + bend;
        Height = rows.Length * pitch + 48;
        MaxHeight = owner.AvailableFolderPopupHeight;
        var canvas = new Canvas();
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            bool belowDock = owner.PositionEdge == DockEdge.Top;
            int distance = belowDock ? i : rows.Length - 1 - i;
            var art = new Image { Width = size, Height = size };
            var label = new TextBlock { Text = row.DisplayName(owner.Settings.ShowFileExtensionsInTooltips),
                MaxWidth = labelWidth, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) };
            var caption = new Grid { VerticalAlignment = VerticalAlignment.Center };
            var shadowHost = new Grid { IsHitTestVisible = false };
            caption.Children.Add(shadowHost);
            caption.Children.Add(label);
            label.Loaded += (_, _) =>
            {
                var compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(label).Compositor;
                var shadow = compositor.CreateDropShadow();
                shadow.Mask = label.GetAlphaMask();
                shadow.Color = Microsoft.UI.Colors.Black;
                shadow.BlurRadius = 3;
                shadow.Offset = new System.Numerics.Vector3(0, 1.5f, 0);
                var visual = compositor.CreateSpriteVisual();
                visual.RelativeSizeAdjustment = System.Numerics.Vector2.One;
                visual.Shadow = shadow;
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(shadowHost, visual);
            };
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = iconGap };
            line.Children.Add(caption);
            line.Children.Add(art);
            var button = new Button { Template = fanTemplate, Content = line, Height = Math.Min(pitch, Math.Max(40, size + 2 * verticalInset)), Padding = new Thickness(leftInset, verticalInset, rightInset, verticalInset), BorderThickness = new Thickness(0),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), MinHeight = 0, MinWidth = 0, ContextFlyout = ReferenceEquals(row, openFolder) ? null : MakeMenu(row),
                RenderTransformOrigin = new Windows.Foundation.Point(1, .5),
                RenderTransform = new Microsoft.UI.Xaml.Media.RotateTransform { Angle = (belowDock ? -1 : 1) * distance * 1.05 } };
            var slot = new Grid { Width = rowWidth };
            button.HorizontalAlignment = HorizontalAlignment.Right;
            ConfigureHighlight(button);
            slot.Children.Add(button);
            Canvas.SetLeft(slot, pitch * .014 * distance * distance);
            Canvas.SetTop(slot, (belowDock ? 0 : 48) + i * pitch);
            button.Click += (_, _) => { dismiss(); owner.TryAction(() => ShellService.Open(row.Path)); };
            ShellTooltips.Attach(button, row.Path);
            canvas.Children.Add(slot);
            if (ReferenceEquals(row, openFolder)) _ = SetOpenFolderIcon(art);
            else _ = SetImage(art, row);
        }
        Content = canvas;
    }

    private void Render()
    {
        if (IsFan) { RenderFan(); return; }
        bool compactGrid = item.Folder.View == FolderView.Grid;
        if (compactGrid)
        {
            int columns = gridColumns;
            int rows = Math.Max(1, (int)Math.Ceiling(entries.Count / (double)columns));
            double reservedHeight = HeadingHeight + VerticalInset + VerticalInset;
            int visibleRows = FolderGridLayout.VisibleRows(rows, item.Folder.GridRows,
                owner.AvailableGridPopupHeight, reservedHeight, gridCellHeight);
            Height = visibleRows * gridCellHeight + reservedHeight;
            MaxHeight = Height;
            Scroller.MaxHeight = Height - HeadingHeight;
        }
        root.Spacing = compactGrid ? 0 : 10;
        heading.Visibility = ShowHeading ? Visibility.Visible : Visibility.Collapsed;
        header.Visibility = heading.Visibility;
        headerSurface.Visibility = header.Visibility;
        ApplyGridColors();
        status.Visibility = entries.Count == 0 || listingError != null ? Visibility.Visible : Visibility.Collapsed;
        bool grid = item.Folder.View == FolderView.Grid;
        highlightedContainers.Clear();
        foreach (var rowContainer in contextContainers) rowContainer.ContextRequested -= ShowRowContextMenu;
        contextContainers.Clear();
        list = grid ? new GridView() : new ListView();
        // Reveal the prepared popup as one surface, without a second entrance
        // animation on its rows after the header has already appeared.
        list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        var cellType = grid ? typeof(GridViewItem) : typeof(ListViewItem);
        var cellStyle = new Style(cellType);
        if (grid)
        {
            // A GridViewItem adds its own spacing around the 94-DIP template.
            // Define the whole cell explicitly so N columns occupy N * 94 DIP.
            list.UseLayoutRounding = false;
            list.Padding = new Thickness(0);
            // Bound the grid to its occupied cells; the default items presenter
            // otherwise contributes trailing space to the outer scroll extent.
            list.Height = Math.Ceiling(entries.Count / (double)gridColumns) * gridCellHeight;
            cellStyle.Setters.Add(new Setter(FrameworkElement.UseLayoutRoundingProperty, false));
            cellStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, gridCellWidth));
            cellStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, (double)gridCellHeight));
            cellStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
            cellStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        }
        var alignment = grid ? "Center" : "Stretch";
        cellStyle.Setters.Add(new Setter(Control.TemplateProperty, HighlightTemplate(cellType, alignment)));
        list.ItemContainerStyle = cellStyle;
        list.Width = compactGrid ? gridWidth : Width - 32;
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        // Only the outer ScrollViewer scrolls a grid. Its content owns the
        // padding, so its scrollbar stays against the flyout's right edge.
        ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        if (grid) list.ItemsPanel = (ItemsPanelTemplate)XamlReader.Load($"<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsWrapGrid UseLayoutRounding='False' Orientation='Horizontal' ItemWidth='{gridCellWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)}' ItemHeight='{gridCellHeight}' MaximumRowsOrColumns='{gridColumns}'/></ItemsPanelTemplate>");
        list.MaxHeight = double.PositiveInfinity; list.SelectionMode = ListViewSelectionMode.Single; list.IsItemClickEnabled = true;
        list.CanDragItems = true;
        var template = grid
            ? $"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><StackPanel Width='{gridCellWidth}' Height='{gridCellHeight}' Padding='6' Spacing='5'><Image Width='{iconSize}' Height='{iconSize}'/><TextBlock Text='{{Binding DisplayLabel}}' FontSize='12' Height='34' TextAlignment='Center' TextTrimming='CharacterEllipsis' MaxLines='2' TextWrapping='Wrap'/></StackPanel></DataTemplate>"
            : $"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><StackPanel Orientation='Horizontal' Spacing='12' Padding='4'><Image Width='{iconSize}' Height='{iconSize}'/><TextBlock Text='{{Binding DisplayLabel}}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis' MaxWidth='380'/></StackPanel></DataTemplate>";
        list.ItemTemplate = (DataTemplate)XamlReader.Load(template);
        list.ItemClick += async (_, e) => { if (e.ClickedItem is FolderEntry row) await Open(row); };
        list.ContainerContentChanging += (sender, e) =>
        {
            if (!e.InRecycleQueue && grid)
            {
                bool realItem = e.Item is FolderEntry;
                e.ItemContainer.IsEnabled = realItem;
                e.ItemContainer.IsTabStop = realItem;
                e.ItemContainer.Opacity = realItem ? 1 : 0;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(e.ItemContainer, realItem
                    ? Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content : Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            }
            if (disposed || e.InRecycleQueue)
            {
                if (e.ItemContainer.ContentTemplateRoot is StackPanel recycled && recycled.Children[0] is Image image)
                {
                    image.Tag = null;
                    image.Source = null;
                }
                return;
            }
            if (e.Item is FolderEntry && highlightedContainers.Add(e.ItemContainer)) ConfigureHighlight(e.ItemContainer);
            if (e.Item is FolderEntry row && e.ItemContainer.ContentTemplateRoot is StackPanel panel)
            {
                if (panel.Children[0] is Microsoft.UI.Xaml.Controls.Image image) { image.Tag = row.Path; _ = SetImage(image, row); }
                if (contextContainers.Add(e.ItemContainer)) e.ItemContainer.ContextRequested += ShowRowContextMenu;
                ShellTooltips.Attach(e.ItemContainer, row.Path);
            }
        };
        list.DragItemsStarting += (_, e) =>
        {
            var rows = e.Items.Cast<FolderEntry>().ToArray();
            e.Data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
            e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
            {
                var deferral = request.GetDeferral();
                try { var items = new List<IStorageItem>(); foreach (var row in rows) items.Add(row.IsFolder ? await StorageFolder.GetFolderFromPathAsync(row.Path) : await StorageFile.GetFileFromPathAsync(row.Path)); request.SetData(items); }
                catch (Exception ex) { Log.Write(ex); } finally { deferral.Complete(); }
            });
        };
        var container = new StackPanel(); container.Children.Add(list); loaded = 0;
        if (grid)
        {
            // Ascending Downloads opens at the bottom. Put unused cells in the
            // first row so the last row fills without changing the sort order.
            int leadingEmptyCells = FolderGridLayout.LeadingEmptyCells(entries.Count, gridColumns,
                DockWindow.IsDownloads(item) && !item.Folder.Descending);
            for (int i = 0; i < leadingEmptyCells; i++) list.Items.Add(new { DisplayLabel = "" });
            foreach (var row in entries) list.Items.Add(row);
            loaded = entries.Count;
        }
        else if (DockWindow.IsDownloads(item) && !item.Folder.Descending) { foreach (var row in entries) list.Items.Add(row); loaded = entries.Count; }
        else AddPage();
        var more = new Button { Content = L.Text("Load more"), HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = loaded < entries.Count ? Visibility.Visible : Visibility.Collapsed };
        more.Click += (_, _) => { AddPage(); more.Visibility = loaded < entries.Count ? Visibility.Visible : Visibility.Collapsed; };
        container.Children.Add(more); body.Content = container;
        if (!initialGridScrollApplied && DockWindow.IsDownloads(item) && !item.Folder.Descending && entries.Count > 0)
        {
            var initialList = list;
            initialList.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (disposed || initialGridScrollApplied || !ReferenceEquals(list, initialList)) return;
                Scroller.UpdateLayout();
                Scroller.ChangeView(null, Scroller.ScrollableHeight, null, true);
                initialGridScrollApplied = true;
            });
        }
    }
    private void UpdateMaterialGrain()
    {
        if (disposed) return;
        bool show = owner.DefaultMaterialGrainEnabled;
        materialGrain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || ActualWidth <= 0 || ActualHeight <= 0 || XamlRoot == null) return;
        double scale = XamlRoot.RasterizationScale;
        int width = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
        int height = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
        materialGrain.Width = ActualWidth;
        materialGrain.Height = ActualHeight;
        if (grainSize == (width, height)) return;
        materialGrain.Source = owner.GetFolderMaterialGrain(width, height);
        grainSize = (width, height);
    }
    private void ApplyGridColors()
    {
        UpdateMaterialGrain();
        bool dark = ActualTheme == ElementTheme.Dark;
        byte headerShade = dark ? (byte)0x1c : (byte)0xee;
        byte bodyShade = dark ? (byte)0x24 : (byte)0xf2;
        bool acrylic = owner.Settings.Material == DockMaterial.Default && new Windows.UI.ViewManagement.UISettings().AdvancedEffectsEnabled
            && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        // Retain separate header/body tints without covering the native acrylic grain.
        byte headerAlpha = acrylic ? (byte)0 : (byte)255;
        byte bodyAlpha = acrylic ? (byte)64 : (byte)255;
        // A light overlay shifts Base acrylic from 1c to 24 (dark) / ee to f2
        // (light), while keeping most of its native grain and translucency.
        if (acrylic) bodyShade = dark ? (byte)0x3c : (byte)0xff;
        headerSurface.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(headerAlpha, headerShade, headerShade, headerShade));
        byte divider = dark ? (byte)0x19 : (byte)0xe0;
        headerSurface.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, divider, divider, divider));
        headerSurface.BorderThickness = new Thickness(0, 0, 0, 1);
        headerSurface.CornerRadius = new CornerRadius(8, 8, 0, 0);
        surface.Background = null;
        bodySurface.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(bodyAlpha, bodyShade, bodyShade, bodyShade));
    }
    private void AddPage() { if (list == null) return; foreach (var row in entries.Skip(loaded).Take(100)) list.Items.Add(row); loaded = Math.Min(entries.Count, loaded + 100); }
    private static ControlTemplate HighlightTemplate(Type targetType, string alignment) =>
        (ControlTemplate)XamlReader.Load($$"""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="{{targetType.Name}}">
                <Grid Background="Transparent">
                    <Border Background="{TemplateBinding Background}" CornerRadius="{TemplateBinding CornerRadius}"/>
                    <ContentPresenter Content="{TemplateBinding Content}" ContentTemplate="{TemplateBinding ContentTemplate}"
                        Padding="{TemplateBinding Padding}" HorizontalContentAlignment="{{alignment}}" VerticalContentAlignment="Center"/>
                    <Border IsHitTestVisible="False" BorderBrush="{TemplateBinding BorderBrush}"
                        BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="{TemplateBinding CornerRadius}"/>
                </Grid>
            </ControlTemplate>
            """);

    private void ConfigureHighlight(Control cell)
    {
        bool hovered = false, pressed = false;
        void Update() => ItemHighlight.Apply(cell, owner.Settings, ActualTheme, hovered || pressed || cell.FocusState == FocusState.Keyboard, pressed, alwaysEnabled: true);
        cell.PointerEntered += (_, _) => { hovered = true; Update(); };
        cell.PointerExited += (_, _) => { hovered = false; Update(); };
        cell.PointerPressed += (_, e) => { pressed = e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed; Update(); };
        cell.PointerReleased += (_, _) => { pressed = false; Update(); };
        cell.PointerCanceled += (_, _) => { pressed = false; Update(); };
        cell.PointerCaptureLost += (_, _) => { pressed = false; Update(); };
        cell.GotFocus += (_, _) => Update();
        cell.LostFocus += (_, _) => Update();
        cell.ActualThemeChanged += (_, _) => Update();
        Update();
    }
    private Task Open(FolderEntry row)
    {
        owner.TryAction(() => ShellService.Open(row.Path));
        dismiss();
        return Task.CompletedTask;
    }
    private MenuFlyout MakeMenu(FolderEntry row)
    {
        var menu = new MenuFlyout();
        owner.StyleMenu(menu);
        var open = new MenuFlyoutItem { Text = L.Text("Open"), Icon = DockWindow.Glyph(row.IsFolder ? "\uE8DA" : "\uE8E5") }; open.Click += (_, _) => owner.TryAction(() => ShellService.Open(row.Path)); menu.Items.Add(open);
        owner.AddFileActions(menu, row.Path);
        var downloads = new MenuFlyoutItem { Text = DockWindow.IsDownloads(item) ? L.Text("Open Downloads") : L.Text("Open containing folder"), Icon = DockWindow.Glyph(DockWindow.IsDownloads(item) ? "\uE838" : "\uED25") };
        downloads.Click += (_, _) => owner.TryAction(() => ShellService.Open(item.Target));
        menu.Items.Add(downloads);
        var pin = new MenuFlyoutItem { Text = L.Text("Pin to dock"), Icon = DockWindow.Glyph("\uE718") }; pin.Click += (_, _) => owner.PinFromFolder(ShellService.FromPath(row.Path)); menu.Items.Add(pin); return menu;
    }
    private void ShowRowContextMenu(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        if (disposed || sender is not SelectorItem { Content: FolderEntry row } container) return;
        args.Handled = true;
        var menu = MakeMenu(row);
        if (args.TryGetPosition(container, out var position))
            menu.ShowAt(container, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = position });
        else menu.ShowAt(container);
    }
    private async Task SetImage(Microsoft.UI.Xaml.Controls.Image image, FolderEntry row)
    {
        image.Tag = row.Path;
        // A cache hit completes synchronously. Finish WinUI's container-change
        // callback before attaching artwork, and ignore detached popup work.
        await Task.Yield();
        if (disposed || !Equals(image.Tag, row.Path)) return;
        var icon = await IconService.LoadFlyout(row.Path, !row.IsFolder,
            requestedPixels: IconRaster.Pixels(image.Width, image.XamlRoot?.RasterizationScale ?? owner.RasterScale));
        if (!disposed && Equals(image.Tag, row.Path)) image.Source = icon;
    }
    private static ScrollBar? FindVerticalScrollbar(DependencyObject parent)
    {
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollBar { Orientation: Orientation.Vertical } bar) return bar;
            if (FindVerticalScrollbar(child) is { } nested) return nested;
        }
        return null;
    }
    private void ShowScrollbar()
    {
        if (gridScrollbar == null || Scroller.ScrollableHeight <= 0) return;
        gridScrollbar.Opacity = 1; gridScrollbar.IsHitTestVisible = true;
        scrollbarIdle.Stop(); scrollbarIdle.Start();
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        cancellation?.Cancel();
        cancellation?.Dispose();
        watcher?.Dispose();
        refresh.Stop();
        scrollbarIdle.Stop();
        if (list != null) list.Items.Clear();
        list = null;
        highlightedContainers.Clear();
        foreach (var container in contextContainers) container.ContextRequested -= ShowRowContextMenu;
        contextContainers.Clear();
        entries.Clear();
        materialGrain.Source = null;
        body.Content = null;
        gridScrollbar = null;
    }
}
