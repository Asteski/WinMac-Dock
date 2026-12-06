using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.ViewManagement;
using WinRT;
using Microsoft.UI.Composition.SystemBackdrops;

namespace WinMac.Dock;
internal sealed partial class DockWindow : Window
{
    internal static readonly DockEdge[] PositionChoices = [DockEdge.Top, DockEdge.Left, DockEdge.Bottom, DockEdge.Right];
    internal static bool ShowItemsFromAllVirtualDesktops { get; set; }
    private const float PressedArtworkScale = .8f;
    private sealed class DockRootGrid : Grid
    {
        public void SetDragCursor(bool allowed) => ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(allowed ? Microsoft.UI.Input.InputSystemCursorShape.Arrow : Microsoft.UI.Input.InputSystemCursorShape.UniversalNo);
    }
    private readonly DockRootGrid root = new();
    private readonly Border dockBorder = new() { IsHitTestVisible = false, BackgroundSizing = BackgroundSizing.InnerBorderEdge };
    private readonly Border insertionMarker = new() { Width = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly StackPanel strip = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(8, 0, 8, 4) };
    private readonly ScrollViewer scroll;
    private readonly List<(Button Button, FrameworkElement Icon, DockEntry Entry)> buttons = [];
    private readonly SettingsStore store = new(Path.Combine(Log.DirectoryPath, "settings.json"));
    private MenuFlyout? trayMenu;
    private readonly TaskTracker tracker = new();
    private readonly DispatcherTimer visibilityTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer reconcileTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer themeTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string themeIdentity = "";
    private int themeRevision;
    private string renderedIconTheme = "";
    private readonly DispatcherTimer safetyTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer recycleTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Native.SubclassProc subclass;
    private readonly UISettings uiSettings = new();
    private readonly AccessibilitySettings accessibility = new();
    private bool highContrastSubscribed;
    private readonly System.Windows.Forms.NotifyIcon tray;
    private readonly AppBar appbar;
    private MonitorData monitor = null!;
    private PixelRect resting;
    private PixelRect visibleBounds;
    private readonly Dictionary<FrameworkElement, float> hoverTargets = [];
    private readonly Dictionary<Button, Border> runningIndicators = [];
    private readonly Dictionary<Button, Border> groupIndicators = [];
    private readonly Dictionary<FrameworkElement, FrameworkElement> dragVisuals = [];
    private readonly Canvas dragOverlay = new() { IsHitTestVisible = false };
    private Grid? dragVisualParent;
    private int dragVisualIndex;
    private Thickness dragVisualMargin;
    private Windows.Foundation.Point dragVisualOrigin;
    private readonly Dictionary<Button, Border> taskbarHighlights = [];
    private readonly HashSet<Button> hoveredButtons = [], pressedButtons = [];
    private long animationRectRequests;
    private PixelRect? lastAnimationTarget;
    private double scale = 1;
    private int popupCount;
    private bool dragging, hidden, manuallyHidden, closing, positioning, initialized;
    private string? internalDragId;
    private DateTime? hideSince, revealSince, manualHideSince;
    private string lastSignature = "";
    private nint lastStyledForeground;
    private int lastStyledThemeRevision = -1;
    private ElementTheme lastStyledTheme;
    private nint foregroundBeforeClick;
    private List<TaskWindow> windows = [];
    private SettingsWindow? settingsWindow;
    private readonly Dictionary<string, ItemPropertiesWindow> propertyEditors = new();
    private long recycleCount = -1;
    private string recycleIconIdentity = "";
    private Button? gapHoveredButton;
    private bool gapLeftPressed, gapRightPressed, gapMiddlePressed;
    private readonly uint genieRevealMessage = Native.RegisterWindowMessage("WinMac.Dock.GenieReveal.v1");
    private long genieRevealDeadline;
    private readonly uint explorerRestart = Native.RegisterWindowMessage("TaskbarCreated");
    private readonly uint shellMessage = Native.RegisterWindowMessage("SHELLHOOK");
    private readonly DockBackdrop backdrop;
    private bool keyboardFocus;
    private readonly Dictionary<string, DateTime> pendingLaunches = [];
    private readonly Dictionary<string, FileSystemWatcher> stackWatchers = [];
    private readonly Dictionary<Grid, int> folderPreviewVersions = [];
    private readonly Dictionary<string, (int Theme, int Pixels, List<Microsoft.UI.Xaml.Media.ImageSource> Sources)> folderPreviewCache = [];
    private bool hoverLayoutExpanded;
    private int? backgroundMenuInsertionSlot;
    private readonly HashSet<FrameworkElement> dragReorderElements = [];
    private bool dragDropAllowed = true;
    private double draggedVisualOpacity = 1;
    private readonly Dictionary<FrameworkElement, double> dragRestingStarts = [];
    private readonly Dictionary<FrameworkElement, double> dragPreviewOffsets = [];
    private bool preparingItemDrag;
    private int dragTargetSlot;
    private readonly Dictionary<Border, Visibility> dragIndicatorVisibility = [];
    private FrameworkElement? draggedElement;
    private FrameworkElement? draggedVisual;
    private readonly Border hoverLabel = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 30, 30, 34)), CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { TextAlignment = TextAlignment.Center, Padding = new Thickness(8, 4, 8, 4), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } };
    private Windows.Foundation.Point dragStartRoot;
    public IReadOnlyList<DockEntry> RunningEntries => buttons.Where(b => b.Entry.Windows.Count > 0).Select(b => b.Entry).ToArray();
    public ClickActions ClickActionsFor(DockEntry entry) => Settings.DefaultClickActions;
    public nint Handle { get; }
    public DockSettings Settings { get; }
    public double AvailablePopupHeight => Math.Max(200, Math.Min(620, monitor.Work.Height / scale - 120));
    internal double AvailableGridPopupHeight
    {
        get
        {
            var work = monitor.Work;
            double pixels = PositionEdge switch
            {
                DockEdge.Bottom => Math.Min(MaterialPanel.Top, work.Bottom) - work.Top,
                DockEdge.Top => work.Bottom - Math.Max(MaterialPanel.Bottom, work.Top),
                _ => work.Height
            };
            // DockPopupOptions leaves 12 DIPs beside the Dock. Reserve the
            // presenter's two border DIPs and a small outer work-area inset.
            return Math.Max(1, pixels / scale - (Vertical ? 0 : 12) - 2 - 4);
        }
    }
    public double AvailableFolderPopupHeight => Math.Max(200, monitor.Work.Height / scale - 120);
    public double AvailablePopupWidth => Math.Max(240, monitor.Work.Width / scale - 32);
    private bool SystemMotionSuppressed => Settings.FollowWindowsAnimations && !uiSettings.AnimationsEnabled;
    private bool EffectiveIconHighlights => Settings.ShowIconHighlights || SystemMotionSuppressed;
    public bool Motion => !Settings.ReduceMotion && !SystemMotionSuppressed && !accessibility.HighContrast;
    public double RasterScale => scale;
    private int IconPixels => IconRaster.Pixels(DockGeometry.HoverSizePercent(DisplayIconSize, Settings.HoverMagnificationPercent, 1), scale);
    private bool Vertical => PositionEdge is DockEdge.Left or DockEdge.Right;
    private double displayIconSize;
    private double displayPadding;
    private double? displaySpacing;
    private int displayRequestedSize;
    private bool reconciling;
    private bool dockOverflow;
    private double DisplayIconSize => displayIconSize > 0 ? displayIconSize : Settings.IconSize;
    private double DisplayPadding => displayPadding > 0 ? displayPadding : Settings.WindowsTaskbarHighlights ? 20 : 12;
    private double ButtonSize => DisplayIconSize + DisplayPadding;
    private double ButtonCrossSize => ButtonSize + MarginDip(Vertical ? Settings.DockMarginLeft + Settings.DockMarginRight : Settings.DockMarginTop + Settings.DockMarginBottom);
    private double DisplaySpacing => displaySpacing ?? Settings.IconSpacing;
    private double SeparatorWidth => 1 / scale;
    private double FitRatio => DisplayIconSize / (double)(displayRequestedSize > 0 ? displayRequestedSize : Settings.IconSize);
    private double PotentialHoverOverflow => Math.Max(0, DockGeometry.HoverSizePercent(DisplayIconSize, Settings.HoverMagnificationPercent, 1) - DisplayIconSize);
    private double HoverOverflow => DisplayMagnificationEnabled ? PotentialHoverOverflow : 0;
    private double MarginDip(int physicalPixels) => physicalPixels / Math.Max(1, scale);
    private double CurrentDockThickness => (Vertical
        ? ButtonSize + MarginDip(Settings.DockMarginLeft + Settings.DockMarginRight)
        : ButtonSize + MarginDip(Settings.DockMarginTop + Settings.DockMarginBottom));
    private FlyoutPlacementMode PopupPlacement => PositionEdge == DockEdge.Left ? FlyoutPlacementMode.Right : PositionEdge == DockEdge.Right ? FlyoutPlacementMode.Left : PositionEdge == DockEdge.Top ? FlyoutPlacementMode.Bottom : FlyoutPlacementMode.Top;
    private double Along(Windows.Foundation.Point point) => Vertical ? point.Y : point.X;
    public string BackdropStatus => materialBackdrop?.Status ?? backdrop.Status;

    internal readonly string? MonitorOverride;
    private string SelectedMonitor => MonitorOverride ?? Settings.Monitor;
    internal string DisplayIdentity => monitor?.Identity ?? ResolveDisplay().Identity;
    internal MonitorData ResolveDisplay()
    {
        var displays = Native.Monitors();
        return displays.FirstOrDefault(m => m.Identity == SelectedMonitor || m.Device == SelectedMonitor)
            ?? displays.FirstOrDefault(m => m.Primary) ?? displays[0];
    }
    internal DockEdge PositionEdge { get => Settings.LayoutForDisplay(DisplayIdentity).Edge; set => Settings.LayoutForDisplay(DisplayIdentity).Edge = value; }
    internal DockAlignment PositionAlignment { get => Settings.LayoutForDisplay(DisplayIdentity).Alignment; set => Settings.LayoutForDisplay(DisplayIdentity).Alignment = value; }
    internal HideMode DisplayHideMode { get => Settings.LayoutForDisplay(DisplayIdentity).HideMode ?? Settings.HideMode; set => Settings.LayoutForDisplay(DisplayIdentity).HideMode = value; }
    internal bool DisplayMagnificationEnabled { get => Settings.LayoutForDisplay(DisplayIdentity).MagnificationEnabled ?? Settings.MagnificationEnabled; set => Settings.LayoutForDisplay(DisplayIdentity).MagnificationEnabled = value; }
    public DockWindow(DockSettings? sharedSettings = null, string? monitorOverride = null)
    {
        Title = L.Text("WinMac Dock");
        MonitorOverride = monitorOverride;
        try { Settings = sharedSettings ?? LoadStartupSettings(); }
        catch (Exception ex) { Log.Write(ex); Settings = Defaults(); if (File.Exists(store.Path)) File.Copy(store.Path, store.Path + ".invalid-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); }
        if (sharedSettings == null)
        {
            L.Initialize(Settings.Language);
            // This app is unpackaged: ApplicationLanguages.PrimaryLanguageOverride
            // throws APPMODEL_ERROR_NO_PACKAGE. UI culture and element.Language
            // provide our localization without requiring package identity.
        }
        // Also cover shared settings and the fallback after a load error.
        // Persist before creating controls or allowing settings edits.
        if (!File.Exists(store.Path))
        {
            store.Save(Settings);
            Log.Write("Created missing settings file: " + store.Path);
        }
        monitor = ResolveDisplay();
        hidden = DockStartup.Hidden(Settings, Program.StartupCommand, DisplayHideMode);
        manuallyHidden = Program.StartupCommand == "--hide";
        startupWaiting = hidden && !manuallyHidden && DisplayHideMode != HideMode.EdgeToggle;
        edgeToggleHidden = hidden; previousHideMode = DisplayHideMode;
        root.Opacity = hidden ? 0 : 1;
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Native.RegisterPassiveWindow(Handle);
        gapInput = new ScreenEdgeGapInput(AcceptGapRightClick, GapRightClick);
        ShowItemsFromAllVirtualDesktops = Settings.ShowItemsFromAllVirtualDesktops;
        var presenter = (Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false); presenter.IsResizable = false; presenter.IsMaximizable = false; presenter.IsMinimizable = false; presenter.IsAlwaysOnTop = true;
        AppWindow.IsShownInSwitchers = false;
        backdrop = new DockBackdrop(this);
        root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        strip.UseLayoutRounding = false;
        scroll = new ScrollViewer { UseLayoutRounding = false, Content = strip, Height = DisplayIconSize + 16, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAlignment = VerticalAlignment.Bottom };
        root.Children.Add(dockBorder);
        root.Children.Add(scroll);
        insertionMarker.Background = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"];
        root.Children.Add(hoverArtwork); root.Children.Add(insertionMarker); root.Children.Add(dragOverlay); Content = root;
        root.AllowDrop = true;
        root.DragOver += DockDragOver;
        root.DragLeave += (_, _) => { dragging = internalDragId != null; insertionMarker.Visibility = Visibility.Collapsed; };
        root.Drop += DockDrop;
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PointerMoved), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(root).Position;
            
            HoldHoverForClick(point);
        }), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(EnlargedIconPressed), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(root).Properties.IsRightButtonPressed)
                backgroundMenuInsertionSlot = InsertionSlot(Along(e.GetCurrentPoint(strip).Position), false);
        }), true);
        root.LayoutUpdated += (_, _) => { SnapRestingSeparators(); QueueHoverGeometryCheck(); };
        scroll.ViewChanged += (_, _) => QueueHoverGeometryCheck();
        root.PointerEntered += PointerMoved;
        root.PointerExited += (_, _) =>
        {
            Native.GetCursorPos(out var pointer);
            if (!HoverContains(pointer)) ResetMagnification(false);
        };
        root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { CancelOutsideItemDrag(); root.Focus(FocusState.Programmatic); ResetMagnification(); } };
        root.GotFocus += (_, e) => { if (e.OriginalSource is Control control) keyboardFocus = control.FocusState == FocusState.Keyboard; };
        volumeIdle.Tick += EndVolumeGesture;
        strip.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(OnDockWheel), true);
        scroll.PointerWheelChanged += (_, e) =>
        {
            if (e.Handled || !dockOverflow || Vertical || e.GetCurrentPoint(scroll).Properties.IsHorizontalMouseWheel) return;
            scroll.ChangeView(scroll.HorizontalOffset - e.GetCurrentPoint(scroll).Properties.MouseWheelDelta / 3d, null, null, true);
            e.Handled = true;
        };
        root.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (Native.GetAsyncKeyState(0x12) < 0) ShowDockMenuAtPointer(preferSeparator: true);
            else
            {
                Windows.Foundation.Point? position = e.TryGetPosition(root, out var point) ? point : null;
                ShowDockFlyout(BackgroundMenu(pointerPosition: position), dockBorder, position);
            }
        };
        appbar = new(Handle);
        subclass = WindowMessage; Native.SetWindowSubclass(Handle, subclass, 1, 0);
        Native.RegisterShellHookWindow(Handle);
        var exStyle = Native.GetWindowLongPtrW(Handle, -20).ToInt64();
        Native.SetWindowLongPtrW(Handle, -20, (nint)((exStyle & ~(0x100L | 0x200L | 0x20000L | 0x08000000L)) | 0x80));
        var style = Native.GetWindowLongPtrW(Handle, -16).ToInt64();
        Native.SetWindowLongPtrW(Handle, -16, (nint)((style & ~(0x00800000L | 0x00400000L | 0x00040000L)) | 0x80000000L));
        var corner = 1; Native.DwmSetWindowAttribute(Handle, 33, ref corner, 4);
        var borderColor = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE: no DWM outline.
        Native.DwmSetWindowAttribute(Handle, 34, ref borderColor, 4);
        Native.SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x20 | 0x1 | 0x2 | 0x4 | 0x10);
        tray = new System.Windows.Forms.NotifyIcon { Text = L.Text("WinMac Dock"), Icon = IconResources.Load(BundledIcons.Tray), Visible = false };
        var trayClickTimer = DispatcherQueue.CreateTimer();
        trayClickTimer.Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
        trayClickTimer.IsRepeating = false;
        trayClickTimer.Tick += (_, _) =>
        {
            if (!closing) HandleCommand(Settings.TraySingleClickOpensSettings ? "--settings" : "--toggle");
        };
        tray.MouseClick += (_, e) => DispatcherQueue.TryEnqueue(() =>
        {
            if (closing) return;
            if (e.Button == System.Windows.Forms.MouseButtons.Right)
            {
                trayClickTimer.Stop();
                ShowTrayMenu();
            }
            else if (e.Button == System.Windows.Forms.MouseButtons.Left && e.Clicks <= 1)
            {
                if (Settings.TraySingleClickOpensSettings) HandleCommand("--settings");
                else trayClickTimer.Start();
            }
        });
        tray.MouseDoubleClick += (_, e) => DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || e.Button != System.Windows.Forms.MouseButtons.Left) return;
            trayClickTimer.Stop();
            if (!Settings.TraySingleClickOpensSettings) HandleCommand("--settings");
        });
        Closed += (_, _) => trayClickTimer.Stop();
        tracker.WindowMinimizing += handle => DispatcherQueue.TryEnqueue(() => { if (!closing && Native.IsWindow(handle)) RecordWindowMinimize(handle); });
#if WINMAC_EXPERIMENTAL_MINIMIZE_ANIMATION
        RecoverGenieTransitions();
#endif
        tracker.DesktopSwitchChanged += EvaluateVisibility;
        tracker.Changed += () => { if (!fullscreenIdleActive) DispatcherQueue.TryEnqueue(() => { if (!fullscreenIdleActive && !reconcileTimer.IsEnabled) reconcileTimer.Start(); }); };
        tracker.ForegroundChanged += () => DispatcherQueue.TryEnqueue(() => { UpdateFullscreenLayering(foregroundChanged: true); DismissFlyoutsOnExternalFocus(); EvaluateVisibility(); UpdateFullscreenIdle(); CheckForegroundThumbnail(); });
        reconcileTimer.Tick += (_, _) => { reconcileTimer.Stop(); Reconcile(); };
        visibilityTimer.Tick += (_, _) =>
        {
            tracker.ObserveForeground();
            if (!fullscreenIdleActive && IndicatorForeground() != lastStyledForeground && !reconcileTimer.IsEnabled) reconcileTimer.Start();
            EvaluateVisibility();
            UpdateFullscreenIdle();
            if (!fullscreenIdleActive) MaintainZOrder();
        };
        themeTimer.Tick += (_, _) => { if (!fullscreenIdleActive && (ReadThemeIdentity() != themeIdentity || renderedMotionState != $"{Motion}|{EffectiveIconHighlights}")) UpdateTheme(); };
        safetyTimer.Tick += (_, _) => { if (fullscreenIdleActive) return; EnsureDockIsNotMinimized(); Reconcile(); UpdateRecycle(); _ = RefreshPinArtwork(); };
        recycleTimer.Tick += (_, _) => UpdateRecycle();
        InitializeDesktopPeek();
        Closed += (_, _) => { defaultMinimizeSignal?.Dispose(); Cleanup(); };
        root.ActualThemeChanged += (_, _) => DispatcherQueue.TryEnqueue(() => { if (closing) return; UpdateChrome(); Reconcile(); });
        uiSettings.ColorValuesChanged += OnSystemThemeChanged;
        uiSettings.AdvancedEffectsEnabledChanged += OnSystemThemeChanged;
        // Some unpackaged Windows builds do not expose this WinRT event; WM_SETTINGCHANGE remains authoritative.
        try { accessibility.HighContrastChanged += OnHighContrastChanged; highContrastSubscribed = true; } catch (COMException) { }
    }

    private void OnSystemThemeChanged(UISettings sender, object args) => QueueSystemThemeRefresh();
    private void OnHighContrastChanged(AccessibilitySettings sender, object args) => QueueSystemThemeRefresh();
    private void QueueSystemThemeRefresh() => DispatcherQueue.TryEnqueue(() =>
    {
        // A callback may already be queued when cleanup removes the subscription.
        if (!closing) UpdateTheme();
    });

    private void UnsubscribeSystemThemeEvents()
    {
        // One unavailable WinRT event must not prevent the rest of close cleanup.
        try { uiSettings.ColorValuesChanged -= OnSystemThemeChanged; } catch (COMException ex) { Log.Write(ex); }
        try { uiSettings.AdvancedEffectsEnabledChanged -= OnSystemThemeChanged; } catch (COMException ex) { Log.Write(ex); }
        if (highContrastSubscribed)
        {
            highContrastSubscribed = false;
            try { accessibility.HighContrastChanged -= OnHighContrastChanged; } catch (COMException ex) { Log.Write(ex); }
        }
    }

    private DockSettings LoadStartupSettings()
    {
        var recovery = Path.Combine(AppContext.BaseDirectory, "settings.restore.json");
        if (!File.Exists(recovery)) return store.Load(Defaults);
        // This user-supplied recovery is consumed once, retaining both configurations.
        var receipt = store.Path + ".recovery-applied";
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(recovery)));
        if (File.Exists(receipt) && File.ReadAllText(receipt) == hash) return store.Load(Defaults);
        var settings = store.RestoreFrom(recovery);
        try { File.WriteAllText(receipt, hash); }
        catch (Exception ex) { Log.Write(ex); } // A receipt error must not replace a successful recovery with defaults.
        Log.Write("Restored saved configuration from settings.restore.json (" + settings.Items.Count + " dock items).");
        return settings;
    }
    private static DockSettings Defaults() => BetaDefaults.CreateSettings(Native.Downloads(), Environment.GetFolderPath(Environment.SpecialFolder.Windows), Path.Combine(AppContext.BaseDirectory, "assets"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    internal static DockItem DefaultSpecialItem(string key) => BetaDefaults.CreateItem(key, Native.Downloads(), Environment.GetFolderPath(Environment.SpecialFolder.Windows), Path.Combine(AppContext.BaseDirectory, "assets"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private void ShowTrayMenu()
    {
        // A WinUI flyout keeps the same commands and styling as the dock menu.
        // Anchor it at the mouse position, which is the notification icon for this event.
        SetExplicitVisibility(true);
        Native.GetCursorPos(out var cursor);
        var bounds = Native.Bounds(Handle);
        trayMenu?.Hide();
        var menu = CreateTrayMenu();
        trayMenu = menu;
        menu.Closed += (_, _) => { if (trayMenu == menu) trayMenu = null; Native.PostMessage(Handle, 0, 0, 0); };
        // Notification-area menus need a foreground owner for light dismissal.
        Native.SetForegroundWindow(Handle);
        menu.ShowAt(root, new FlyoutShowOptions { Position = new Windows.Foundation.Point(cursor.X - bounds.Left, cursor.Y - bounds.Top) });
    }
    private MenuFlyout CreateTrayMenu()
    {
        var menu = BackgroundMenu(fromTray: true);
        int position = menu.Items.ToList().FindIndex(i => i is MenuFlyoutSubItem positionItem && positionItem.Text == L.Text("Dock position"));
        int insert = position + 1;
        if (menu.Items[insert] is not MenuFlyoutSeparator) menu.Items.Insert(insert, new MenuFlyoutSeparator());
        insert++;
        var elevate = new MenuFlyoutItem { Text = IsElevated ? L.Text("Elevated") : L.Text("Elevate"), IsEnabled = !IsElevated }; elevate.Click += (_, _) => RestartDock(true);
        var reload = new MenuFlyoutItem { Text = L.Text("Reload") }; reload.Click += (_, _) => RestartDock(false);
        menu.Items.Insert(insert++, elevate); menu.Items.Insert(insert++, reload);
        var about = new MenuFlyoutItem { Text = L.Text("About"), Icon = Glyph(AboutGlyph) };
        about.Click += (_, _) =>
        {
            menu.Hide();
            DispatcherQueue.TryEnqueue(() => ShowAbout());
        };
        var hideTray = new MenuFlyoutItem { Text = L.Text("Hide tray icon") };
        hideTray.Click += (_, _) => { menu.Hide(); Settings.ShowTrayIcon = false; ApplySettings(); };
        menu.Items.Insert(insert++, hideTray);
        menu.Items.Insert(insert, new MenuFlyoutSeparator());
        int closeIndex = menu.Items.ToList().FindIndex(item => item is MenuFlyoutItem exitItem && exitItem.Text == L.Text("Exit"));
        menu.Items.Insert(closeIndex, new MenuFlyoutSeparator());
        menu.Items.Insert(closeIndex + 1, about);
        var updates = new MenuFlyoutItem { Text = L.Text("Check for updates"), Icon = Glyph("\uE895") };
        updates.Click += (_, _) =>
        {
            menu.Hide();
            DispatcherQueue.TryEnqueue(() =>
            {
                ShowSettings();
                (App.Dock ?? this).settingsWindow?.CheckForUpdates();
            });
        };
        int settingsIndex = menu.Items.ToList().FindIndex(item => item is MenuFlyoutItem settingsItem && settingsItem.Text == L.Text("Dock settings"));
        if (settingsIndex >= 0)
        {
            if (settingsIndex + 1 < menu.Items.Count && menu.Items[settingsIndex + 1] is MenuFlyoutSeparator)
                menu.Items.RemoveAt(settingsIndex + 1);
            menu.Items.Insert(settingsIndex + 1, updates);
        }
        else menu.Items.Insert(closeIndex + 2, updates);
        return menu;
    }
    private bool startupShellReady;
    private bool deferStartupReservation = true;
    private readonly HashSet<Task> startupLoads = [];
    internal event Action? StartupReady;
    internal bool StartupComplete { get; private set; }
    private void TrackStartupLoad(Task task)
    {
        if (!StartupComplete) startupLoads.Add(task);
    }
    private async Task WaitForStartupLoads()
    {
        while (!closing && startupLoads.Count > 0)
        {
            var batch = startupLoads.ToArray();
            startupLoads.Clear();
            try { await Task.WhenAll(batch); }
            catch (Exception ex) { Log.Write(ex); }
        }
    }
    public void Initialize()
    {
        if (initialized) return;
        initialized = true;
        TaskbarModuleTrigger.WarmUp();
        _ = InitializeFully();
    }
    private async Task InitializeFully()
    {
        try
        {
            if (MonitorOverride == null) { minimizedTabs.Recover(); windowsTaskbar.Recover(); }
            startupShellReady = true;
            // Keep both native surfaces hidden while the real task list,
            // material, icons and folder previews are loaded.
            UpdateTheme();
            ApplyHotkey();
            Native.SetPropW(Handle, "WinMac.Dock.HideWindowsTaskbar", 0);
            RefreshAttentionAnimations();
            UpdateRecycle();
            await WaitForStartupLoads();
            if (closing) return;
            Reposition(true);
            await WaitForStartupLoads();
            if (closing) return;
            StartupComplete = true;
            lastSignature = "";
            Reconcile();
            if (Settings.AnimateDockOnStartup && !hidden && Motion && Settings.AnimationMs > 0 && !HasExternalFullscreenForeground())
                AnimateVisibility(show: true);
            else
            {
                deferStartupReservation = false;
                Reposition(true);
            }

            Native.ShowDockSurface(Handle, Settings.ShowDockShadow);
            SetHoverClip();
            PaintMaterialSurface(0);
            tray.Visible = MonitorOverride == null && Settings.ShowTrayIcon;
            visibilityTimer.Start(); safetyTimer.Start(); themeTimer.Start(); recycleTimer.Start();
            EvaluateVisibility();
            StartupReady?.Invoke();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { _ = RefreshPinArtwork(); });
        }
        catch (Exception ex)
        {
            Log.Write(ex);
        }
    }
    private string renderedMotionState = "";
    private void UpdateTheme() => UpdateTheme(reconcile: true);
    private void UpdateTheme(bool reconcile)
    {
        if (closing) return;
        var bg = uiSettings.GetColorValue(UIColorType.Background);
        root.RequestedTheme = WindowsUsesDarkApps() ? ElementTheme.Dark : ElementTheme.Light;
        if (!accessibility.HighContrast && Settings.Theme != DockTheme.System)
            root.RequestedTheme = Settings.Theme == DockTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        if (startupShellReady) ApplyMaterialSurface(bg);
        else
        {
            // A lightweight surface can paint immediately. Native material
            // creates another HWND and is installed after the initial frame.
            var solid = accessibility.HighContrast ? bg : root.RequestedTheme == ElementTheme.Dark
                ? Windows.UI.Color.FromArgb(245, 32, 32, 32) : Windows.UI.Color.FromArgb(245, 243, 243, 243);
            dockBorder.Background = new SolidColorBrush(solid);
        }
        root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        UpdateChrome();
        themeIdentity = ReadThemeIdentity();
        UpdateTrayIcon();
        renderedMotionState = $"{Motion}|{EffectiveIconHighlights}";
        var iconTheme = $"{themeIdentity}|{root.RequestedTheme}|{bg}|{uiSettings.GetColorValue(UIColorType.Accent)}|{uiSettings.GetColorValue(UIColorType.AccentLight2)}|{accessibility.HighContrast}|{renderedMotionState}";
        if (renderedIconTheme != iconTheme)
        {
            renderedIconTheme = iconTheme;
            themeRevision++;
            IconService.SetTheme(root.RequestedTheme == ElementTheme.Dark, iconTheme);
            lastSignature = "";
        }
        if (reconcile) Reconcile();
    }
    private void UpdateChrome()
    {
        dockBorder.BorderThickness = ArtworkOutlineThickness;
        dockBorder.CornerRadius = new CornerRadius(UseRoundedDockCorners ? 8 : 0);
        var defaultBorder = accessibility.HighContrast ? uiSettings.GetColorValue(UIColorType.Foreground)
            : AppearanceColor.DefaultBorder(root.RequestedTheme == ElementTheme.Dark);
        popupBorderBrush.Color = defaultBorder;
        dockBorder.BorderBrush = new SolidColorBrush(AppearanceColor.Resolve(Settings.DockBorderColor, defaultBorder, Settings.DockBorderOpacity));
        UpdateOpenPopupBorders();
        // The transparent input envelope must never receive window chrome.
        var corner = 1;
        Native.DwmSetWindowAttribute(Handle, 33, ref corner, 4);
        var rendering = 1; Native.DwmSetWindowAttribute(Handle, 2, ref rendering, 4);
    }
    public void Save()
    {
        var editor = (App.Dock ?? this).settingsWindow;
        SaveSettingsCommit(editor?.SettingsForBackgroundSave());
    }

    internal bool SaveSettingsCommit(DockSettings? snapshot = null)
    {
        bool saved = false;
        TryAction(() =>
        {
            var savedSettings = snapshot ?? Settings;
            foreach (var item in savedSettings.Items) ItemPreferences.Remember(savedSettings, item, SpecialItemKey(item));
            store.Save(savedSettings);
            saved = true;
        });
        if (saved) App.ScheduleDockSync(this);
        return saved;
    }
    private static string? SpecialItemKey(DockItem item) => item.Kind == ItemKind.StartMenu ? "start" : item.Kind == ItemKind.RecycleBin ? "recyclebin"
        : item.Kind == ItemKind.TaskView ? "taskview" : item.Kind == ItemKind.Search ? "search" : IsDownloads(item) ? "downloads"
        : ShellService.IsSystemSettings(item) ? "settings" : ShellService.IsTaskManager(item) ? "taskmanager" : ShellService.IsMicrosoftStore(item) ? "store"
        : IsFileExplorer(item) ? "fileexplorer" : ShellService.IsSnippingTool(item) ? "snippingtool" : ShellService.IsTerminal(item) ? "terminal" : null;
    private DockItem[] ModulePreferenceItems(string key, Func<DockItem, bool> matches)
    {
        var pinned = Settings.Items.Where(matches).ToArray();
        if (pinned.Length > 0) return pinned;
        return Settings.RememberedItemProperties.TryGetValue("module:" + key, out var remembered) ? [remembered] : [];
    }

    private void UnpinItem(DockItem item)
    {
        pendingModuleBounces.Remove(item.Id);
        ItemPreferences.Remember(Settings, item, SpecialItemKey(item));
        // Retain the previous signature so Reconcile captures the live row and
        // animates the removed icon, neighboring items, and material together.
        DockOrdering.RemovePinnedItem(Settings.Items, item); Save(); Reconcile();
    }
    internal void RefreshMonitorLayout()
    {
        var display = ResolveDisplay();
        if (display.Identity != DisplayIdentity || Math.Abs(display.Scale - scale) > .001)
        {
            ApplySettings(persist: false);
            return;
        }
        // An appbar changing its work area needs layout, not another material
        // initialization or a forced rebuild of every icon on every display.
        Reposition(true);
        settingsWindow?.SyncDockPosition();
        EvaluateVisibility();
    }
    internal void ApplyMotionSettings(bool persist = true)
    {
        if (closing) return;
        if (persist) Save();
        if (!Motion)
        {
            FinishRowTransition();
            StopIndicatorAnimations();
            ResetMagnification();
            if (visibilitySliding) FinishVisibilityAnimation();
        }
        else if (!DisplayMagnificationEnabled)
        {
            ResetMagnification(immediate: false);
        }

        // Refresh highlights without tearing down the live icon controls.
        RefreshAttentionAnimations();
        lastStyledThemeRevision = -1;
        Reconcile();
    }

    public void ApplySettings() => ApplySettings(persist: true);
    internal void RefreshModuleSettings() => (App.Dock ?? this).settingsWindow?.RefreshModuleSettings();
    internal void ApplySettings(bool persist)
    {
        if (closing) return;
        UpdateFullscreenIdle();
        monitor = ResolveDisplay();
        tray.Visible = MonitorOverride == null && Settings.ShowTrayIcon;
        Settings.Validate();
        if (previousHideMode != DisplayHideMode)
        {
            edgeToggleHidden = hidden; edgeActivation.Reset(); previousHideMode = DisplayHideMode;
            if (DisplayHideMode == HideMode.AlwaysVisible) { startupWaiting = false; manuallyHidden = false; }
        }
        SyncWindowsTaskbar();
        ApplyDesktopVisibility();
        StopIndicatorAnimations();
        if (visibilitySliding && (!Motion || Settings.AnimationMs == 0)) FinishVisibilityAnimation();
        ShowItemsFromAllVirtualDesktops = Settings.ShowItemsFromAllVirtualDesktops;
        settingsWindow?.SyncDockPosition();
        // Capture the visible frame before changing geometry. In particular,
        // retarget an in-flight slider resize rather than finishing its old tween.
        bool animateSize = StartupComplete && displayRequestedSize > 0 && displayRequestedSize != Settings.IconSize
            && Motion && Settings.AnimationMs > 0 && !hidden && !visibilitySliding && !dragging && popupCount == 0 && !dockOverflow;
        if (animateSize)
        {
            pendingLayoutScene = CaptureRowScene();
            StopRowTransition();
            rowStaging = true;
        }
        try
        {
            ResetMagnification();
            if (persist) Save();
            UpdateTheme(reconcile: false); ApplyHotkey(); lastSignature = "";
            Reposition(true); EvaluateVisibility();
            RefreshAttentionAnimations();
        }
        finally { if (animateSize) rowStaging = false; }
    }
    private void ApplyHotkey()
    {
        if (MonitorOverride != null) return;
        Native.UnregisterHotKey(Handle, 1);
        if (Settings.HotkeyEnabled && !Native.RegisterHotKey(Handle, 1, 0x4000 | Settings.HotkeyModifiers, (uint)Settings.HotkeyKey))
        {
            Settings.HotkeyEnabled = false; Save(); _ = Message("Shortcut unavailable", DockHotkey.Label(Settings.HotkeyModifiers, Settings.HotkeyKey) + " could not be registered. It may already be used by another application. Choose another shortcut in Settings.");
        }
    }
    public void AddItem(DockItem item, int? at = null, bool useNewIcon = false)
    {
        // Every new file pin starts with a thumbnail.
        if (item.Kind == ItemKind.File) item.ShowThumbnail = true;
        string? special = SpecialItemKey(item);
        if (ItemPreferences.Restore(Settings, item, special) is { } remembered)
        {
            if (useNewIcon)
            {
                remembered.CustomIcon = item.CustomIcon;
                remembered.DarkModeIcon = item.DarkModeIcon;
                remembered.ExecutablePath = item.ExecutablePath;
            }
            item = remembered;
        }
        else if (special != null && special is not ("taskview" or "search")) BetaDefaults.ApplyProperties(item, DefaultSpecialItem(special));
        if (item.Kind == ItemKind.StartMenu) at = 0;
        if (item.Kind == ItemKind.Separator)
        {
            at = DockOrdering.SeparatorInsertionSlot(Settings.Items, at ?? Settings.Items.Count);
            if (!at.HasValue) return;
        }
        if (special is "start" or "search" or "taskview" or "downloads" or "recyclebin") pendingModuleBounces.Add(item.Id);
        if (item.Kind is ItemKind.Search or ItemKind.TaskView) ModulePlacement.Pin(Settings.Items, item);
        else if (at.HasValue) Settings.Items.Insert(Math.Clamp(at.Value, 0, Settings.Items.Count), item); else Settings.Items.Add(item);
        Save(); lastSignature = ""; Reconcile();
    }
    private RowScene? pendingLayoutScene;
    internal void SetIconSpacing(int value, bool persist = true)
    {
        if (Settings.IconSpacing == value) return;
        if (Motion && Settings.AnimationMs > 0 && !hidden && !dragging && popupCount == 0)
        {
            pendingLayoutScene = CaptureRowScene();
            StopRowTransition();
        }
        Settings.IconSpacing = value;
        if (persist) Save();
        Reconcile();
    }
    internal void PinFromFolder(DockItem item)
    {
        if (popupCount == 0) { AddItem(item); return; }
        if (item.Kind == ItemKind.File) item.ShowThumbnail = true;
        item = ItemPreferences.Restore(Settings, item, SpecialItemKey(item)) ?? item;
        var before = Motion && Settings.AnimationMs > 0 && !dockOverflow ? CaptureRowScene() : null;
        // Keep existing buttons attached: the Downloads button anchors the
        // open flyout. Rebuild only the magnification surface around them.
        var growth = hoverSlots.Select((slot, index) => (slot.Element, Growth: hoverWave != null && index < hoverWave.Count ? hoverWave.Growth[index] : 0d)).ToDictionary(x => x.Element, x => x.Growth);
        bool engaged = hoverEngaged;
        double peak = HoverOverflow;
        hoverRebuilding = true;
        rowStaging = before != null;
        try
        {
            ResetMagnification();
            Settings.Items.Add(item); Save();
            var firstTask = buttons.FirstOrDefault(b => !b.Entry.IsPinned).Button;
            int insertion = firstTask == null ? strip.Children.Count : strip.Children.IndexOf(firstTask);
            if (insertion > 0 && strip.Children[insertion - 1] is Border { Tag: null }) insertion--;
            AddButton(new DockEntry(item, null, true));
            var added = buttons[^1].Button;
            strip.Children.Remove(added); strip.Children.Insert(insertion, added);
            Reposition(true);
            if (Motion && !dockOverflow)
            {
                PrepareHoverSurface();
                hoverWave!.RestoreGrowth(hoverSlots.Select(slot => growth.GetValueOrDefault(slot.Element) * (peak > 0 ? HoverOverflow / peak : 0)).ToArray(), hoverAvailableExpansion, HoverOverflow);
                hoverEngaged = engaged;
                PaintHoverFrame();
            }
            lastSignature = "";
        }
        finally
        {
            hoverRebuilding = false;
            rowStaging = false;
            if (before != null) BeginRowTransition(before, allowOpenFlyout: true);
        }
    }
    private int PinInsertionIndex()
    {
        int index = Settings.Items.Count;
        while (index > 0 && Settings.Items[index - 1].Kind == ItemKind.Separator) index--;
        return index;
    }
    private readonly Dictionary<nint, long> genieCloakDeadlines = [];
    private List<TaskWindow> ReadDockWindows(bool? allDesktops = null)
    {
        var tasks = tracker.Read(allDesktops ?? Settings.ShowItemsFromAllVirtualDesktops);
        var retained = new HashSet<nint>();
        if (originalGenieActive && allDesktops == null)
        {
            var visible = tasks.Select(w => w.Handle).ToHashSet();
            foreach (var previous in windows)
            {
                if (visible.Contains(previous.Handle) || !Native.IsWindow(previous.Handle) ||
                    !Native.IsWindowOnCurrentVirtualDesktop(previous.Handle) ||
                    Native.DwmGetInt(previous.Handle, 14, out int cloak, 4) != 0 || cloak != 1) continue;
                retained.Add(previous.Handle);
                if (!genieCloakDeadlines.TryGetValue(previous.Handle, out var deadline))
                    genieCloakDeadlines[previous.Handle] = deadline = Environment.TickCount64 + 2000;
                if (Environment.TickCount64 < deadline) tasks.Add(previous);
            }
        }
        foreach (var handle in genieCloakDeadlines.Keys.Where(h => !retained.Contains(h)).ToArray())
            genieCloakDeadlines.Remove(handle);
        tasks.RemoveAll(Settings.Exclusions.Matches);
        return tasks;
    }

    private void Reconcile()
    {
        if (fullscreenIdleActive) return;
        if (initialized && Native.IsIconic(Handle) && HasExternalFullscreenForeground()) return;
        if (closing || !initialized) return;
        if (reconciling || positioning || hoverPainting || hoverGeometryRepairing || hoverRebuilding || rowPainting || rowFinishing)
        {
            if (!reconcileTimer.IsEnabled) reconcileTimer.Start();
            return;
        }

        RowScene? rowBefore = null;
        RowScene? rowCandidate = pendingLayoutScene;
        pendingLayoutScene = null;
        reconciling = true;
        try
        {
                windows = startupShellReady ? ReadDockWindows() : [];
            if (startupShellReady && MonitorOverride == null && (MinimizedOnly || minimizedTabs.Removed.Count > 0)) minimizedTabs.Sync(Settings, windows);
            // Keep task order stable while foreground/Z-order changes.
            var previous = buttons.SelectMany(x => x.Entry.Windows).Select(w => w.Handle).ToList();
            windows = windows.OrderBy(w => { var i = previous.IndexOf(w.Handle); return i < 0 ? int.MaxValue : i; }).ToList();
            SyncUsbPinning();
            SyncDownloadPinning();
            var orderedPins = DownloadPinLayout.OrderPins(Settings.Items);
            var entries = DownloadPinLayout.OrderEntries(TaskReconciler.Reconcile(orderedPins, windows, Settings.GroupWindows, Settings.CombinePinnedIconsWithRunningApplications, MinimizedOnly), Settings.AutomaticItemOrder);
            if (StartupComplete && lastSignature.Length > 0 && Motion && Settings.AnimationMs > 0 && !hidden && !dragging && popupCount == 0
                && (rowAnimating || !buttons.Select(b => b.Entry.Item.Id).SequenceEqual(entries.Where(e => e.Item.Kind is not (ItemKind.Separator or ItemKind.Spacer)).Select(e => e.Item.Id))
                    || buttons.Any(b => b.Entry.IsPinned && entries.FirstOrDefault(e => e.Item.Id == b.Entry.Item.Id)?.Windows.Count != b.Entry.Windows.Count)))
                rowCandidate ??= CaptureRowScene();
            bool hadHover = hoverWave != null && Motion;
            bool wasEngaged = hoverEngaged;
            double oldPeak = HoverOverflow;
            double GrowthFor(Button button)
            {
                int i = Array.FindIndex(hoverSlots, slot => slot.Element == button);
                return hoverWave != null && i >= 0 && i < hoverWave.Count ? hoverWave.Growth[i] : 0;
            }
            var growth = hadHover ? buttons.ToDictionary(b => b.Entry.Item.Id, b => GrowthFor(b.Button)) : null;
            var windowGrowth = hadHover ? buttons.SelectMany(b => b.Entry.Windows.Select(w => (w.Handle, Growth: GrowthFor(b.Button))))
                .GroupBy(x => x.Handle).ToDictionary(g => g.Key, g => g.First().Growth) : null;
            bool fitChanged = UpdateAutoFit(entries);
            var pinnedMode = Settings.PinnedLauncherIndicators;
            var launcherWindows = entries.Where(e => !Settings.CombinePinnedIconsWithRunningApplications && pinnedMode != SeparatePinnedIndicators.None && e.IsPinned && e.Item.Kind == ItemKind.Application)
                .ToDictionary(e => e.Item.Id, e => windows.Where(w => TaskReconciler.Matches(e.Item, w)).ToArray());
            var liveTasks = entries.Where(e => !e.IsPinned).Select(e => e.Item.Id).ToHashSet();
            if (startupShellReady) SyncStackWatchers();
            var signature = IconPixels + ":" + ButtonSize + ":" + DisplaySpacing + ":" + dockOverflow + ":" + string.Join("|", entries.Select(x => $"{x.Item.Id}:{string.Join(',', x.Windows.Select(w => w.Handle))}:{(x.IsPinned ? x.Item.Name : "")}:{x.Item.ModuleIconStyle}:{x.Item.CustomIcon}:{x.Item.DarkModeIcon}:{x.Item.ShowThumbnail}:{x.Item.AttachedDriveKind}:{x.Item.Folder.StackIcon}:{x.Item.Folder.ShowDownloadsIconUnderStack}:{x.Item.Folder.Sort}:{x.Item.Folder.Descending}:{MissingTargetForRow(x)}"));
            signature += ":" + Settings.ShowUngroupedWindowThumbnails + ":" + Settings.GroupWindows + ":" + Settings.UseExplorerLocationThumbnailBadge + ":" + Settings.ShowThumbnailAppBadges + ":" + Settings.AutomaticItemIndicatorShape;
            signature += ":" + Settings.ShowRunningAppIndicators + ":" + Settings.ShowUnpinnedItemIndicators + ":" + Settings.ShowGroupedWindowIndicators;
            signature += ":" + Settings.ShowAutomaticPinIndicators + ":" + Settings.PillSize;
            signature += ":" + pinnedMode + ":" + string.Join(",", launcherWindows.Values.Select(matches => matches.Length)) + ":" + Settings.HideLeadingAutomaticSeparator;
            PruneWindowThumbnails(windows);
            if (Settings.ShowUngroupedWindowThumbnails)
                signature += ":" + string.Join(',', entries.Where(UsesWindowThumbnail).Select(entry =>
                {
                    var thumbnail = ThumbnailWindowFor(entry);
                    return $"{thumbnail.Handle}:{thumbnail.Minimized}";
                }));
            bool entriesChanged = signature != lastSignature || (entries.Count > 0 && strip.Children.Count == 0);
            if (!entriesChanged)
                foreach (var existing in buttons.Where(b => !b.Entry.IsPinned))
                    if (entries.FirstOrDefault(e => e.Item.Id == existing.Entry.Item.Id) is { } current)
                    {
                        existing.Entry.Item.Name = current.Item.Name;
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(existing.Button, current.Item.Name);
                        if (activeVolumeTip?.PlacementTarget != existing.Button)
                            ToolTipService.SetToolTip(existing.Button, Settings.ShowIconLabels ? HoverText(current.Item, EntryLabel(current)) : null);
                    }
            if (entriesChanged && !dragging && popupCount == 0)
            {
                rowBefore = rowCandidate;
                rowStaging = rowBefore != null;
                bool resumeHover = hadHover && Motion && !dockOverflow;
                hoverRebuilding = true;
                StopIndicatorAnimations(); ResetMagnification();
                // Preserve sources held by the live controls even if thumbnail
                // activity has evicted their entries from the general cache.
                IconService.RetainVisibleArtwork(buttons.SelectMany(b => b.Icon is Grid grid
                    ? grid.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().Select(image => image.Source).OfType<ImageSource>()
                    : Enumerable.Empty<ImageSource>()));
                folderPreviewVersions.Clear();
                DetachShellAnimatedIcons();
                RestoreGenieHighlights();
                ClearAttentionHighlights();
                foreach (var id in launchBounces.Keys.Where(id => !entries.Any(e => e.Item.Id == id)).ToArray()) launchBounces.Remove(id);
                lastSignature = ""; strip.Children.Clear(); buttons.Clear(); hoverTargets.Clear(); runningIndicators.Clear(); downloadIndicators.Clear(); groupIndicators.Clear(); taskbarHighlights.Clear(); hoveredButtons.Clear(); pressedButtons.Clear(); dragVisuals.Clear();
                // Saved separators were static. The task boundary is dynamic: pins stay
                // together, then one divider appears only when live, unpinned tasks exist.

                // User-created dividers are static, including a trailing divider.
                // Hiding one when the last task is pinned changes the centered row
                // width even though its icon count has not changed.
                DockEntry? previousEntry = null;
                foreach (var entry in entries)
                {
                    if (DownloadPinLayout.NeedsSeparator(previousEntry, entry, Settings.HideLeadingAutomaticSeparator)) AddTaskSeparator();
                    AddButton(entry, launcherWindowCount: launcherWindows.GetValueOrDefault(entry.Item.Id)?.Length ?? 0);
                    previousEntry = entry;
                }
                if (NeedsEmptySlot(entries))
                    AddButton(new DockEntry(new DockItem { Kind = ItemKind.Spacer, Name = "Empty dock" }, null, false), placeholder: true);
                lastSignature = signature;
                Reposition(fitChanged);
                if (resumeHover)
                {
                    PrepareHoverSurface();
                    hoverWave!.RestoreGrowth(hoverSlots.Select(s =>
                    {
                        if (s.Element is not Button b) return 0d;
                        var entry = buttons.First(x => x.Button == b).Entry;
                        return (growth!.TryGetValue(entry.Item.Id, out double saved) ? saved : entry.Windows.Select(w => windowGrowth!.GetValueOrDefault(w.Handle)).DefaultIfEmpty().Max()) * (oldPeak > 0 ? HoverOverflow / oldPeak : 0);
                    }).ToArray(), hoverAvailableExpansion, HoverOverflow);
                    hoverEngaged = wasEngaged; PaintHoverFrame(); StartHoverRendering();
                }
                hoverRebuilding = false;
                // Do not briefly commit the destination clip before the row
                // animation restores its starting clip. DWM can present that
                // intermediate native-region change as a leading-edge blink.
                if (hoverWave == null && rowBefore == null) { visibleBounds = resting; SetHoverClip(); PaintMaterialSurface(0); }
                if (rowBefore == null && !resumeHover && CanResumeHoverHere()) UpdateMagnification(0);
            }
#if WINMAC_EXPERIMENTAL_MINIMIZE_ANIMATION
            TrackGenieWindows();
#endif
            EvaluateVisibility();
            if (startupShellReady) TrackStartupLoad(RefreshExplorerFolderIcons());
            var active = IndicatorForeground();
            if (!entriesChanged && active == lastStyledForeground && lastStyledThemeRevision == themeRevision && lastStyledTheme == root.ActualTheme) return;
            lastStyledForeground = active; lastStyledThemeRevision = themeRevision; lastStyledTheme = root.ActualTheme;
            foreach (var (button, _, entry) in buttons)
            {
                ApplyStandardHighlight(button, entry, active);
                UpdateTaskbarHighlight(button, entry);
                if (runningIndicators.TryGetValue(button, out var indicator))
                {
                    bool selected = (launcherWindows.GetValueOrDefault(entry.Item.Id) ?? entry.Windows).Any(w => w.Handle == active);
                    var (_, length, thickness) = RunningIndicatorGeometry(entry, selected);
                    bool rotated = Vertical && !Settings.ForceIndicatorsToItemBase;
                    SetIndicatorSize(indicator, rotated ? thickness : length, rotated ? length : thickness);
                    bool accent = Settings.IndicatorAccent == IndicatorAccentMode.All || (selected && Settings.IndicatorAccent == IndicatorAccentMode.Focused);
                    indicator.ClearValue(Border.BackgroundProperty);
                    indicator.Style = (Style)Application.Current.Resources[accent ? "DockAccentIndicatorStyle" : "DockNeutralIndicatorStyle"];
                    if (indicator.Background is SolidColorBrush indicatorBrush)
                        indicator.Background = new SolidColorBrush(AppearanceColor.Resolve(!entry.IsPinned && Settings.UnpinnedIndicatorColor.Length > 0 ? Settings.UnpinnedIndicatorColor : Settings.ItemIndicatorColor, indicatorBrush.Color, Settings.ItemIndicatorOpacity));
                    indicator.Opacity = 1;
                    if (Settings.AttentionAnimation == AttentionAnimation.TaskbarHighlight && !Settings.PreventAttentionBlinking
                        && entry.Windows.Any(w => attentionWindows.Contains(w.Handle)))
                        indicator.Background = new SolidColorBrush(accessibility.HighContrast ? uiSettings.GetColorValue(UIColorType.Foreground) : AttentionColor);
                    PositionIndicator(indicator);
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException ex) when (hoverRebuilding)
        {
            // A transient XAML failure can leave a partly populated strip.
            // Let the normal reconciliation timer rebuild it from scratch.
            lastSignature = "";
            rowBefore = null;
            Log.Write(ex);
        }
        finally { hoverRebuilding = false; FinishShellIconReconcile(); rowStaging = false; reconciling = false; if (rowBefore != null) BeginRowTransition(rowBefore); QueueHoverGeometryCheck(); }
    }
    private bool MissingTargetForRow(DockEntry entry)
    {
        if (!startupShellReady || !entry.IsPinned) return false;

        return DockTarget.IsMissing(entry.Item);
    }
    private void SyncStackWatchers()
    {
        var paths = Settings.Items.Where(x => x.Kind == ItemKind.Folder && (x.Folder.StackIcon || x.ShowThumbnail)).Select(x => x.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in stackWatchers.Keys.Where(p => !paths.Contains(p)).ToArray()) { stackWatchers[path].Dispose(); stackWatchers.Remove(path); }
        foreach (var path in paths.Where(p => !stackWatchers.ContainsKey(p)))
        {
            try
            {
                if (!Directory.Exists(path)) continue;
                var watcher = new FileSystemWatcher(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                FileSystemEventHandler change = (_, e) => DispatcherQueue.TryEnqueue(() => { IconService.Invalidate(e.FullPath); RefreshFolderPreviews(path); });
                watcher.Created += change; watcher.Deleted += change; watcher.Changed += change;
                watcher.Renamed += (_, e) => DispatcherQueue.TryEnqueue(() => { IconService.Invalidate(e.OldFullPath); RefreshFolderPreviews(path); });
                watcher.EnableRaisingEvents = true; stackWatchers[path] = watcher;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Log.Write(ex); }
        }
    }
    private readonly Dictionary<Button, Border> downloadIndicators = [];
    private bool UseSquareIndicators => !Settings.RoundedCorners && Settings.SquareGroupIndicatorsWhenUnrounded;
    private (ItemIndicatorShape Shape, int Length, int Thickness) RunningIndicatorGeometry(DockEntry entry, bool selected)
    {
        var shape = entry.IsPinned ? Settings.ItemIndicatorShape : Settings.UnpinnedIndicatorShape ?? Settings.ItemIndicatorShape;
        var size = entry.IsPinned ? null : Settings.UnpinnedIndicatorSize;
        if (shape == ItemIndicatorShape.Pill)
        {
            int length = IndicatorGeometry.PillLength(size ?? Settings.PillSize, selected, DisplayIconSize);
            if (!selected && size.HasValue)
                length = size switch { IndicatorPillSize.Small => 4, IndicatorPillSize.Large => 8, _ => 6 };
            return (shape, length, 3);
        }
        int diameter = size switch { IndicatorPillSize.Small => 3, IndicatorPillSize.Large => 6, _ => 4 };
        return (shape, diameter, diameter);
    }
    private ItemIndicatorShape AutomaticIndicatorShape => Settings.AutomaticItemIndicatorShape == ItemIndicatorShape.Default
        ? ItemIndicatorShape.Pill : Settings.AutomaticItemIndicatorShape ?? Settings.ItemIndicatorShape;
    private double AutomaticIndicatorWidth => IndicatorGeometry.AutomaticLength(Settings.AutomaticItemIndicatorShape, Settings.ItemIndicatorShape, Settings.PillSize, DisplayIconSize);


    private void ConfigureCircleIndicatorRendering(Border indicator, ItemIndicatorShape? shape = null)
    {
        if ((shape ?? Settings.ItemIndicatorShape) != ItemIndicatorShape.Circle) return;
        indicator.UseLayoutRounding = true;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(indicator);
        visual.IsPixelSnappingEnabled = true;
        visual.BorderMode = Microsoft.UI.Composition.CompositionBorderMode.Hard;
    }
    private void AddButton(DockEntry entry, bool placeholder = false, int launcherWindowCount = 0)
    {
        if (entry.Item.Kind == ItemKind.Separator) { AddPermanentSeparator(entry); return; }
        if (entry.Item.Kind == ItemKind.Spacer)
        {
            var spacer = new Grid
            {
                Tag = entry,
                UseLayoutRounding = false,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(spacer, entry.Item.Name);
            if (placeholder)
            {
                strip.Children.Add(spacer);
                return;
            }
            ConfigureLayoutItem(spacer, entry);
            strip.Children.Add(spacer);
            return;
        }
        var button = new Button { UseLayoutRounding = false, Width = Vertical ? ButtonCrossSize : ButtonSize, Height = Vertical ? ButtonSize : ButtonCrossSize, Padding = new Thickness(6 * FitRatio, 8 * FitRatio, 6 * FitRatio, 4 * FitRatio), VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(Settings.RoundedCorners ? 5 : 0), Tag = entry, Clip = null };
        if (!EffectiveIconHighlights)
            foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" }) button.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (PositionEdge == DockEdge.Top) button.Padding = new Thickness(6 * FitRatio, 4 * FitRatio, 6 * FitRatio, 8 * FitRatio);
        if (Vertical) { button.VerticalAlignment = VerticalAlignment.Center; button.Padding = PositionEdge == DockEdge.Left ? new Thickness(4 * FitRatio, 6 * FitRatio, 8 * FitRatio, 6 * FitRatio) : new Thickness(8 * FitRatio, 6 * FitRatio, 4 * FitRatio, 6 * FitRatio); }
        if (Settings.WindowsTaskbarHighlights) button.Padding = new Thickness(DisplayPadding / 2d);
        var dragged = ConfigureItemDrag(button, entry);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, entry.Item.Name);
        var labelText = HoverText(entry.Item, EntryLabel(entry));
        var content = new Grid { Width = ButtonSize, Height = ButtonSize,
            Margin = Vertical ? new Thickness(MarginDip(Settings.DockMarginLeft), 0, MarginDip(Settings.DockMarginRight), 0)
                : new Thickness(0, MarginDip(Settings.DockMarginTop), 0, MarginDip(Settings.DockMarginBottom)) };
        if (EffectiveIconHighlights)
        {
            foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" }) button.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            // StackPanel spacing is the one authoritative gap between tiles.
            var tile = new Border
            {
                CornerRadius = new CornerRadius(Settings.RoundedCorners ? 4 : 0), BorderThickness = new Thickness(1),
                IsHitTestVisible = false, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BackgroundTransition = !Motion ? null : new BrushTransition { Duration = TimeSpan.FromMilliseconds(83) }
            };
            content.Children.Add(tile); taskbarHighlights[button] = tile;
        }
        var icon = new Grid { Width = DisplayIconSize, Height = DisplayIconSize, VerticalAlignment = VerticalAlignment.Center };
        icon.Margin = button.Padding; button.Padding = new Thickness(0);
        var fallback = new FontIcon { Visibility = Visibility.Collapsed, FontSize = DisplayIconSize * .8 };
        icon.Children.Add(fallback);
        var image = new Microsoft.UI.Xaml.Controls.Image { Width = DisplayIconSize, Height = DisplayIconSize, Stretch = Stretch.Uniform, UseLayoutRounding = DisplayIconSize == Math.Truncate(DisplayIconSize) };
        if (entry.Item.IsDownloadedPin)
        {
            fallback.Visibility = Visibility.Collapsed;
            if (readyDownloadIcons.TryGetValue(entry.Item.Target, out var readyIcon)) image.Source = readyIcon;
        }
        icon.Children.Add(image);
        content.Children.Add(icon);
        if (entry.Item.IsDownloadedPin || entry.Item.IsAutoUsbPin)
        {
            var style = entry.Item.IsAutoUsbPin ? Settings.DriveIndicator : entry.Item.CapturePin switch
            {
                CapturePinKind.Screenshot => Settings.ScreenshotIndicator,
                CapturePinKind.Recording => Settings.RecordingIndicator,
                _ => Settings.DownloadIndicator
            };
            var shape = style.Shape ?? AutomaticIndicatorShape;
            double thickness = shape == ItemIndicatorShape.Pill ? 3 : style.Size switch { IndicatorPillSize.Small => 3, IndicatorPillSize.Large => 6, _ => 4 };
            double length = shape != ItemIndicatorShape.Pill ? thickness : style.Size.HasValue
                ? IndicatorGeometry.PillLength(style.Size.Value, true, DisplayIconSize)
                : style.Shape.HasValue ? IndicatorGeometry.DefaultAutomaticLength(DisplayIconSize) : AutomaticIndicatorWidth;
            var defaultColour = entry.Item.IsAutoUsbPin ? uiSettings.GetColorValue(UIColorType.Accent) : entry.Item.CapturePin switch
            {
                CapturePinKind.Screenshot => Windows.UI.Color.FromArgb(255, 0x23, 0xA5, 0xE4),
                CapturePinKind.Recording => Windows.UI.Color.FromArgb(255, 0xAD, 0x6E, 0xF3),
                _ => Windows.UI.Color.FromArgb(255, 0x29, 0xC0, 0x94)
            };
            var downloadIndicator = new Border
            {
                Width = length,
                Visibility = Settings.ShowAutomaticPinIndicators ? Visibility.Visible : Visibility.Collapsed,
                Height = thickness, CornerRadius = new CornerRadius(UseSquareIndicators ? 0 : thickness / 2d),
                Background = new SolidColorBrush(AppearanceColor.Resolve(style.Colour, defaultColour, 100)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, Math.Max(0, (ButtonSize - DisplayIconSize) / 2d) * (100 - Settings.IndicatorPosition) / 100d),
                IsHitTestVisible = false, Opacity = entry.Item.IsAutoUsbPin || appearedDownloadIndicators.Contains(entry.Item.Id) ? 1 : 0
            };
            downloadIndicators[button] = downloadIndicator;
            content.Children.Add(downloadIndicator);
            ConfigureCircleIndicatorRendering(downloadIndicator, shape);
        }
        if ((entry.Window != null && (entry.IsPinned ? Settings.ShowRunningAppIndicators : Settings.ShowUnpinnedItemIndicators))
            || (launcherWindowCount > 0 && Settings.PinnedLauncherIndicators is SeparatePinnedIndicators.Item or SeparatePinnedIndicators.Both))
        {
            bool rotatedIndicator = Vertical && !Settings.ForceIndicatorsToItemBase;
            var (shape, length, thickness) = RunningIndicatorGeometry(entry, false);
            var dot = new Border { Width = rotatedIndicator ? thickness : length, Height = rotatedIndicator ? length : thickness, CornerRadius = new CornerRadius(UseSquareIndicators ? 0 : thickness / 2d), Background = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"], HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
            PositionIndicator(dot);
            runningIndicators[button] = dot;
            content.Children.Add(dot);
            ConfigureCircleIndicatorRendering(dot, shape);
        }
        int badgeCount = launcherWindowCount > 0 && Settings.PinnedLauncherIndicators is SeparatePinnedIndicators.Group or SeparatePinnedIndicators.Both
            ? launcherWindowCount : Settings.ShowGroupedWindowIndicators ? entry.Windows.Count : 0;
        if (badgeCount > 1)
        {
            string count = badgeCount > 99 ? "99+" : badgeCount.ToString();
            double side = Math.Min(DisplayIconSize, Math.Max(14, count.Length * 6 + 4));
            double radius = UseSquareIndicators ? 0
                : Settings.GroupIndicatorShape switch { GroupIndicatorShape.Circle => side / 2, GroupIndicatorShape.Squircle => 4, _ => 0 };
            bool right = Settings.GroupIndicatorCorner is GroupIndicatorCorner.TopRight or GroupIndicatorCorner.BottomRight;
            bool bottom = Settings.GroupIndicatorCorner is GroupIndicatorCorner.BottomLeft or GroupIndicatorCorner.BottomRight;
            double groupInset = Math.Max(0, -DisplaySpacing) / 2d;
            var outline = DockOutlineThickness;
            double insetX = Vertical ? (right ? outline.Right : outline.Left) : groupInset;
            double insetY = Vertical ? groupInset : (bottom ? outline.Bottom : outline.Top);
            var badge = new Border { Width = side, Height = side, CornerRadius = new CornerRadius(radius), IsHitTestVisible = false,
                Background = (Brush)Application.Current.Resources["SystemControlBackgroundChromeMediumBrush"],
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(right ? ButtonSize - side - insetX : insetX, bottom ? ButtonSize - side - insetY : insetY, 0, 0),
                Child = new TextBlock { Text = count, TextLineBounds = TextLineBounds.Tight, FontSize = Math.Min(10, side / Math.Max(1.4, count.Length * .65)), TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            groupIndicators[button] = badge; content.Children.Add(badge);
        }
        button.UseSystemFocusVisuals = false;
        var focusOutline = new Border
        {
            Width = ButtonSize - 8, Height = ButtonSize - 8,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(Settings.RoundedCorners ? 4 : 0),
            IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        content.Children.Add(focusOutline);
        button.Content = content;
        AddAttentionHighlight(button, content, icon);
        dragVisuals[button] = icon;
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(button, Settings.ShowIconLabels ? labelText : null);
        nint? pressedForeground = null;
        bool pointerPressFeedback = false;
        int pressRevision = 0;
        var pressScale = new ScaleTransform();
        Storyboard? pressAnimation = null;
        bool artworkHeld = false;
        void AnimateHold(bool held)
        {
            if (artworkHeld == held) return;
            artworkHeld = held;
            double start = pressScale.ScaleX;
            double end = held ? PressedArtworkScale : 1;
            pressAnimation?.Stop();
            pressAnimation = null;
            pressScale.ScaleX = pressScale.ScaleY = end;
            foreach (var artwork in icon.Children.OfType<FrameworkElement>())
            {
                artwork.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                artwork.RenderTransform = pressScale;
            }
            if (!Motion || start == end) return;
            var animation = new Storyboard();
            foreach (var axis in new[] { nameof(ScaleTransform.ScaleX), nameof(ScaleTransform.ScaleY) })
            {
                var scale = new DoubleAnimation
                {
                    From = start, To = end, Duration = new Duration(TimeSpan.FromMilliseconds(100)),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                Storyboard.SetTarget(scale, pressScale);
                Storyboard.SetTargetProperty(scale, axis);
                animation.Children.Add(scale);
            }
            pressAnimation = animation;
            animation.Begin();
        }
        void SetPressFeedback(bool pressed)
        {
            if (pressed) pressedButtons.Add(button);
            else { pressedButtons.Remove(button); pressRevision++; }
            AnimateHold(pressed && Motion);
            UpdateTaskbarHighlight(button, entry);
            ApplyStandardHighlight(button, entry, Native.GetForegroundWindow());
        }
        button.PointerEntered += (_, _) => { if (Settings.ShowIconLabels && activeVolumeTip?.PlacementTarget != button && button.Tag is DockEntry currentEntry) ToolTipService.SetToolTip(button, HoverText(currentEntry.Item, EntryLabel(currentEntry))); hoveredButtons.Add(button); UpdateTaskbarHighlight(button, entry); ApplyStandardHighlight(button, entry, Native.GetForegroundWindow()); };
        button.PointerExited += (_, _) => { hoveredButtons.Remove(button); UpdateTaskbarHighlight(button, entry); ApplyStandardHighlight(button, entry, Native.GetForegroundWindow()); };
        void UpdateFocusOutline(bool focused)
        {
            focusOutline.BorderBrush = new SolidColorBrush(uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground));
            focusOutline.Visibility = focused && button.FocusState == FocusState.Keyboard ? Visibility.Visible : Visibility.Collapsed;
            UpdateTaskbarHighlight(button, entry);
            ApplyStandardHighlight(button, entry, Native.GetForegroundWindow());
        }
        button.GotFocus += (_, _) => UpdateFocusOutline(true);
        button.LostFocus += (_, _) => UpdateFocusOutline(false);
        button.PointerCaptureLost += (_, _) => SetPressFeedback(false);
        button.PointerCanceled += (_, _) => SetPressFeedback(false);
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(async (_, e) =>
        {
            CaptureClickForeground();
            pressedForeground = foregroundBeforeClick;
            if (e.GetCurrentPoint(button).Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.LeftButtonPressed)
            {
                pointerPressFeedback = false;
                pressedButtons.Add(button);
                UpdateTaskbarHighlight(button, entry);
                ApplyStandardHighlight(button, entry, Native.GetForegroundWindow());
                if (!Motion || !CanHoldWindowFeedback(entry)) return;
                int revision = ++pressRevision;
                await Task.Delay(150);
                if (revision != pressRevision || !pressedButtons.Contains(button) || dragging || hidden || closing || button.XamlRoot == null
                    || !Motion || !CanHoldWindowFeedback(entry)) return;
                pointerPressFeedback = true;
                SetPressFeedback(true);
                return;
            }
            if (e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed) e.Handled = true;
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.LeftButtonReleased)
                SetPressFeedback(false);
            if (e.GetCurrentPoint(button).Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.MiddleButtonReleased)
            { e.Handled = true; InvokeClick(entry, DockMouseButton.Middle, button, icon, pressedForeground); pressedForeground = null; }
        }), true);
        button.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler((_, e) =>
        { e.Handled = true; InvokeClick(entry, DockMouseButton.Right, button, icon, pressedForeground); pressedForeground = null; }), true);
        button.Click += (_, _) =>
        {
            bool skipPulse = pointerPressFeedback;
            pointerPressFeedback = false;
            if (dragged()) return;
            var foreground = pressedForeground; pressedForeground = null;
            InvokeClick(entry, DockMouseButton.Left, button, icon, foreground, skipPulse);
        };
        // Preserve keyboard access to configuration even when right-click is Nothing.
        button.ContextRequested += (sender, e) =>
        {
            e.Handled = true;
            if (Native.GetAsyncKeyState(0x12) < 0) ShowDockMenuAtPointer(preferSeparator: true);
            else if (!e.TryGetPosition(button, out var position)) ShowDockFlyout(ItemMenu(entry), button);
        };
        button.KeyDown += (_, e) =>
        {
            pointerPressFeedback = false;
            if ((!Vertical && e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right) || (Vertical && e.Key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down))
            {
                var index = buttons.FindIndex(x => x.Button == button); var next = (index + (e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Up ? buttons.Count - 1 : 1)) % buttons.Count;
                buttons[next].Button.Focus(FocusState.Keyboard); buttons[next].Button.StartBringIntoView(); e.Handled = true;
            }
        };
        buttons.Add((button, icon, entry)); strip.Children.Add(button);
        if (entry.Item.IsDownloadedPin)
        {
            button.Loaded += (_, _) => QueueDownloadFeedback(entry.Item, image, icon);
            image.ImageOpened += (_, _) => QueueDownloadFeedback(entry.Item, image, icon);
            image.ImageFailed += (_, _) =>
            {
                if (closing || !Settings.Items.Any(i => i.Id == entry.Item.Id)) return;
                readyDownloadIcons.Remove(entry.Item.Target);
                image.Source = null;
                pendingPinArtwork.Add(entry.Item.Id);
                PinArtworkFallback(entry.Item, fallback);
            };
            QueueDownloadFeedback(entry.Item, image, icon);
        }
        if (entry.Item.IsAutoUsbPin || pendingModuleBounces.Contains(entry.Item.Id))
        {
            image.ImageOpened += (_, _) => QueueUsbAppearanceBounce(entry.Item, image, icon);
            button.Loaded += (_, _) => QueueUsbAppearanceBounce(entry.Item, image, icon);
            QueueUsbAppearanceBounce(entry.Item, image, icon);
        }
        bool useWindowThumbnail = UsesWindowThumbnail(entry);
        if (startupShellReady)
        {
            if (!StartupComplete && entry.Item.CapturePin != CapturePinKind.None && entry.Item.ShowThumbnail
                && string.IsNullOrEmpty(IconService.CustomPathFor(entry.Item)))
            {
                pendingPinArtwork.Add(entry.Item.Id);
                if (image.Source == null)
                {
                    fallback.Glyph = "\uE8A5";
                    fallback.Visibility = Visibility.Visible;
                    _ = LoadCaptureFileIcon(entry.Item, image, fallback, icon);
                }
            }
            else
            {
                if (useWindowThumbnail) ConfigureThumbnailBadge(image);
                var appIcon = LoadIcon(entry.Item, image, fallback, icon, entry.IsPinned,
                    ExplorerLocationIconWindow(entry));
                TrackStartupLoad(appIcon);
                if (useWindowThumbnail) ApplyWindowThumbnail(ThumbnailWindowFor(entry), image, icon);
            }
        }
        if (startupShellReady && !useWindowThumbnail) TryAddShellAnimatedIcon(button, icon, entry);
    }
    private void PositionIndicator(Border indicator)
    {
        var hoverSlot = hoverSlots.FirstOrDefault(slot => slot.Indicator == indicator && slot.IndicatorCarrier != null);
        if (hoverSlot != null) { SyncHoverIndicator(hoverSlot); return; }
        // The available space between an icon and its dock edge is the travel
        // range. At 0 the mark sits on that edge; at 100 it is nearest the icon.
        double travel = Math.Max(0, (ButtonSize - DisplayIconSize) / 2d);
        double offset = travel * (100 - Settings.IndicatorPosition) / 100d;
        if (!Vertical || Settings.ForceIndicatorsToItemBase)
        {
            indicator.HorizontalAlignment = HorizontalAlignment.Center; indicator.VerticalAlignment = PositionEdge == DockEdge.Top && !Settings.ForceIndicatorsToItemBase ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            indicator.Margin = PositionEdge == DockEdge.Top && !Settings.ForceIndicatorsToItemBase ? new Thickness(0, offset, 0, 0) : new Thickness(0, 0, 0, offset);
        }
        else if (PositionEdge == DockEdge.Left)
        {
            indicator.HorizontalAlignment = HorizontalAlignment.Left; indicator.VerticalAlignment = VerticalAlignment.Center;
            indicator.Margin = new Thickness(offset, 0, 0, 0);
        }
        else
        {
            indicator.HorizontalAlignment = HorizontalAlignment.Right; indicator.VerticalAlignment = VerticalAlignment.Center;
            indicator.Margin = new Thickness(0, 0, offset, 0);
        }
    }
    private void AddTaskSeparator()
    {
        var separator = new Border
        {
            Width = SeparatorWidth,
            Height = CurrentDockThickness * .7,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            BackgroundSizing = BackgroundSizing.InnerBorderEdge,
            BorderThickness = new Thickness(0),
            Opacity = .45,
            IsHitTestVisible = false
        };
        if (Vertical) { separator.Width = CurrentDockThickness * .7; separator.Height = SeparatorWidth; }
        strip.Children.Add(separator);
        InitializeSeparatorStroke(separator);
    }
    private void AddPermanentSeparator(DockEntry entry)
    {
        var separator = new Border
        {
            Width = SeparatorWidth,
            Height = CurrentDockThickness * .7,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            BackgroundSizing = BackgroundSizing.InnerBorderEdge,
            BorderThickness = new Thickness(0),
            Opacity = .45,
            Tag = entry
        };
        if (Vertical) { separator.Width = CurrentDockThickness * .7; separator.Height = SeparatorWidth; }
        ConfigureLayoutItem(separator, entry);
        strip.Children.Add(separator);
        InitializeSeparatorStroke(separator);
    }
    private void ConfigureLayoutItem(FrameworkElement element, DockEntry entry)
    {
        ConfigureItemDrag(element, entry);
        element.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            if (Native.GetAsyncKeyState(0x12) < 0) ShowDockMenuAtPointer(preferSeparator: true);
            else ShowDockFlyout(ItemMenu(entry), element);
        };
    }
    private nint IndicatorForeground()
    {
        var active = Native.GetForegroundWindow();
        if (active == Handle) active = tracker.LastExternalForeground;
        return active != 0 && Native.IsWindow(active) && !Native.IsIconic(active) ? active : 0;
    }

    private void UpdateTaskbarHighlight(Button button, DockEntry entry)
    {
        if (!taskbarHighlights.TryGetValue(button, out var tile)) return;
        if (!EffectiveIconHighlights || button.FocusState == FocusState.Keyboard) { tile.Visibility = Visibility.Collapsed; return; }
        var active = IndicatorForeground();
        bool pressed = pressedButtons.Contains(button);
        bool focused = entry.Windows.Any(w => w.Handle == active);
        bool hovered = Settings.ShowIconHoverHighlights && hoveredButtons.Contains(button);
        bool visible = pressed || hovered || focused;
        var fill = Settings.HighlightMode == DockHighlightMode.Border ? Microsoft.UI.Colors.Transparent : ItemHighlight.TaskbarFill(root.ActualTheme, focused, hovered, pressed);
        Brush stroke = ItemHighlight.TaskbarStroke(root.ActualTheme, focused, hovered, pressed);
        bool customBorder = Settings.HighlightMode != DockHighlightMode.Background;
        if (customBorder) stroke = new SolidColorBrush(visible ? ItemHighlight.Appearance(Settings, root.ActualTheme, true, pressed).Stroke : Microsoft.UI.Colors.Transparent);
        if (accessibility.HighContrast)
        {
            fill = visible && Settings.HighlightMode != DockHighlightMode.Border ? uiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.Highlight) : Microsoft.UI.Colors.Transparent;
            stroke = new SolidColorBrush(visible ? uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground) : Microsoft.UI.Colors.Transparent);
        }
        double inset = Math.Max(0, -DisplaySpacing) / 2d;
        tile.Margin = Vertical ? new Thickness(0, inset, 0, inset) : new Thickness(inset, 0, inset, 0);
        // Leave the tile rendered while it fades to transparent on pointer exit.
        tile.Visibility = Visibility.Visible;
        tile.Tag = visible;
        tile.BackgroundTransition = !Motion ? null : tile.BackgroundTransition ?? new BrushTransition { Duration = TimeSpan.FromMilliseconds(83) };
        if (tile.Background is not SolidColorBrush current || current.Color != fill) tile.Background = new SolidColorBrush(fill);
        tile.BorderBrush = stroke;
        tile.BorderThickness = new Thickness(customBorder && !accessibility.HighContrast ? 2 : 1);
        tile.CornerRadius = new CornerRadius(Settings.RoundedCorners ? 4 : 0);
    }
    private void ApplyStandardHighlight(Button button, DockEntry entry, nint active)
    {
        if (taskbarHighlights.ContainsKey(button)) return;
        bool visible = EffectiveIconHighlights && !Settings.WindowsTaskbarHighlights && button.FocusState != FocusState.Keyboard
            && (Settings.ShowIconHoverHighlights && hoveredButtons.Contains(button) || pressedButtons.Contains(button) || entry.Windows.Any(w => w.Handle == active));
        ItemHighlight.Apply(button, Settings, root.ActualTheme, visible, alwaysEnabled: EffectiveIconHighlights);
    }
    private readonly Dictionary<string, WindowClickSequence> windowClickSequences = new();
    private bool CanMoveIcons => !Settings.LockIconPositions || Native.GetAsyncKeyState(0x12) < 0;
    private void KeepTaskViewOpenForDockLaunch()
    {
        if (!Settings.ShowInTaskView || !Native.IsTaskViewOpen()) return;
        // Explorer closes Task View as soon as an application receives focus.
        // The bridge consumes this short-lived request while it receives those
        // close messages, then normal Task View dismissal resumes.
        Native.SetPropW(Handle, "WinMac.Dock.KeepTaskViewOpenUntil", unchecked((nint)(Environment.TickCount64 + 750)));
    }
    private bool CanHoldWindowFeedback(DockEntry entry)
    {
        if (entry.Windows.Count == 0 || UsesWindowThumbnail(entry) || Native.GetAsyncKeyState(0x10) < 0) return false;
        return ClickActionsFor(entry).For(DockMouseButton.Left) switch
        {
            DockClickAction.Default => entry.Item.Kind == ItemKind.Application
                && (!entry.IsPinned || Settings.CombinePinnedIconsWithRunningApplications)
                && !entry.Item.RunAsAdministrator
                && (entry.Windows.Count == 1 || Settings.GroupedClickBehavior != GroupedClickBehavior.ShowWindowList),
            DockClickAction.Minimize or DockClickAction.BringToFront or DockClickAction.BringToFrontOrMinimize
                or DockClickAction.MinimizeSimilar or DockClickAction.RestoreSimilar => true,
            _ => false
        };
    }

    private bool BeginDockLaunch(DockItem item, IEnumerable<TaskWindow> current)
    {
        var now = DateTime.UtcNow;
        if (Settings.PreventDoubleLaunch && pendingLaunches.TryGetValue(item.Id, out var last) &&
            now - last < TimeSpan.FromMilliseconds(Native.GetDoubleClickTime())) return false;
        pendingLaunches[item.Id] = now;
        if (Settings.FocusLaunchedWindows && item.Kind == ItemKind.Application)
            _ = FocusNewWindow(item, current.Select(w => w.Handle).ToHashSet(), now);
        return true;
    }

    private async Task FocusNewWindow(DockItem item, HashSet<nint> existing, DateTime launchTime)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            await Task.Delay(180);
            if (closing || !Settings.FocusLaunchedWindows || pendingLaunches.GetValueOrDefault(item.Id) != launchTime) return;
            var opened = windows.FirstOrDefault(w => !existing.Contains(w.Handle) && TaskReconciler.Matches(item, w));
            if (opened == null) continue;
            Native.SetForegroundWindow(opened.Handle);
            return;
        }
    }

    private void InvokeClick(DockEntry entry, DockMouseButton mouseButton, FrameworkElement anchor, FrameworkElement icon, nint? pressedForeground = null, bool skipPulse = false)
    {
        if (mouseButton == DockMouseButton.Middle && entry.IsPinned && entry.Item.IsDownloadedPin)
        {
            UnpinItem(entry.Item);
            return;
        }
        skipPulse |= UsesWindowThumbnail(entry);
        if (mouseButton == DockMouseButton.Left) ClearClickedAttention(entry);
        
        if (mouseButton == DockMouseButton.Right && Native.GetAsyncKeyState(0x12) < 0)
        {
            ShowDockMenuAtPointer(preferSeparator: true);
            return;
        }
        if (pressedForeground.HasValue) foregroundBeforeClick = pressedForeground.Value;
        else CaptureClickForeground();
        if (mouseButton == DockMouseButton.Left && Native.GetAsyncKeyState(0x10) < 0)
        {
            if (entry.Item.Kind != ItemKind.Separator) TryAction(() =>
            {
                KeepTaskViewOpenForDockLaunch();
                if (!BeginDockLaunch(entry.Item, ReadDockWindows())) return;
                if (Native.GetAsyncKeyState(0x11) < 0) ShellService.LaunchAsAdministrator(entry.Item);
                else ShellService.LaunchWithoutElevation(entry.Item);
                if (!entry.Item.IsDownloadedPin) Bounce(icon);
                UnpinOpenedDownload(entry.Item);
            });
            return;
        }
        if (mouseButton == DockMouseButton.Left && Native.GetAsyncKeyState(0x11) < 0)
        {
            var windows = DockClickPolicy.Similar(entry, ReadDockWindows());
            if (windows.Count > 0)
            {
                windowClickSequences.Remove(DockClickPolicy.Identity(entry.Item) ?? entry.Item.Id);
                bool minimize = windows.All(w => !Native.IsIconic(w.Handle));
                TryAction(() =>
                {
                    if (!skipPulse) PulseActivatedItem(icon);
                    foreach (var window in windows.Reverse())
                        if (minimize) _ = MinimizeWithFreshThumbnail(window);
                        else if (Native.IsIconic(window.Handle)) ActivateWithGenie(window, false);
                    if (!minimize) ActivateWithGenie(windows[0], false);
                });
                tracker.ObserveForeground();
                return;
            }
        }
        var action = ClickActionsFor(entry).For(mouseButton);
        ExecuteClickAction(entry, action, anchor, icon, foregroundBeforeClick, mouseButton == DockMouseButton.Left && !skipPulse);
    }
    private void PulseActivatedItem(FrameworkElement element)
    {
        if (!Motion) return;
        if (shellIcons.FirstOrDefault(item => ReferenceEquals(item.Artwork, element)) is { } shell)
        {
            if (shell.Entry.Item.DisableModuleIconAnimation) return;
            if (shell.Entry.Item.Kind == ItemKind.StartMenu) shell.Animation.PulseClick(Settings.RunningClickAnimationMs);
            return;
        }
        // Animate artwork inside the hover carrier. Replacing RenderTransform
        // while a previous XAML storyboard is running leaves stale animation
        // targets when hover reparents or resets the icon during activation.
        foreach (var artwork in element is Panel panel ? panel.Children.OfType<FrameworkElement>() : new[] { element })
        {
            var visual = ElementCompositionPreview.GetElementVisual(artwork);
            visual.StopAnimation("Scale");
            visual.CenterPoint = new((float)artwork.ActualWidth / 2, (float)artwork.ActualHeight / 2, 0);
            visual.Scale = Vector3.One;
            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.InsertKeyFrame(0, Vector3.One);
            animation.InsertKeyFrame(167f / 667, new Vector3(PressedArtworkScale, PressedArtworkScale, 1),
                visual.Compositor.CreateCubicBezierEasingFunction(new Vector2(.2f, 0), new Vector2(0, 1)));
            animation.InsertKeyFrame(332f / 667, new Vector3(1.02f, 1.02f, 1),
                visual.Compositor.CreateCubicBezierEasingFunction(new Vector2(.16f, 1), new Vector2(.3f, 1)));
            animation.InsertKeyFrame(1, Vector3.One);
            animation.Duration = TimeSpan.FromMilliseconds(Settings.RunningClickAnimationMs);
            visual.StartAnimation("Scale", animation);
        }
    }
    private void CaptureClickForeground()
    {
        tracker.ObserveForeground();
        var foreground = Native.GetForegroundWindow();
        // WinUI button focus can activate the dock before PointerPressed is
        // delivered. Keep the application that was active before that transfer.
        // Settings is a separate window and must not count as an active task.
        foregroundBeforeClick = foreground == Handle ? tracker.LastExternalForeground : foreground;
        if (!Native.IsWindow(foregroundBeforeClick)) foregroundBeforeClick = 0;
    }
    private void ExecuteClickAction(DockEntry entry, DockClickAction action, FrameworkElement anchor, FrameworkElement icon, nint foreground, bool pulseOnClick = false)
    {
        var current = ReadDockWindows();
        var primary = DockClickPolicy.Primary(entry, current, foreground);
        void Activate(TaskWindow task, bool minimize)
        {
            if (pulseOnClick) PulseActivatedItem(icon);
            if (minimize) _ = MinimizeWithFreshThumbnail(task);
            else ActivateWithGenie(task, false);
        }
        void Open()
        {
            if (entry.Item.Kind == ItemKind.Separator) return;
            if (!BeginDockLaunch(entry.Item, current)) return;
            KeepTaskViewOpenForDockLaunch();
            if (ShellService.IsSystemSettings(entry.Item)) LaunchSystemSettings(entry.Item);
            else { ShellService.Launch(entry.Item); if (!entry.Item.IsDownloadedPin) Bounce(icon); UnpinOpenedDownload(entry.Item); }
        }
        TryAction(() =>
        {
            switch (action)
            {
                case DockClickAction.Nothing: break;
                case DockClickAction.Open: Open(); break;
                case DockClickAction.Default:
                    if (entry.Item.Kind == ItemKind.Folder)
                    {
                        if (pulseOnClick) PulseActivatedItem(icon);
                        OpenFolder(entry.Item, anchor);
                    }
                    else if (entry.IsPinned && entry.Item.Kind == ItemKind.Application && !Settings.CombinePinnedIconsWithRunningApplications) Open();
                    else if (ShellService.SupportsAdministratorLaunch(entry.Item) && entry.Item.RunAsAdministrator && primary != null && ShellService.WindowIsElevated(primary.Handle) == false) Open();
                    else if (entry.Windows.Count > 1 && Settings.GroupedClickBehavior == GroupedClickBehavior.ShowWindowList) OpenWindows(entry, anchor);
                    else if (Settings.GroupedClickBehavior == GroupedClickBehavior.Sequential && DockClickPolicy.CycleTargets(entry, current, Settings.GroupWindows, Settings.CombinePinnedIconsWithRunningApplications).Count > 1)
                    {
                        var key = DockClickPolicy.Identity(entry.Item) ?? entry.Item.Id;
                        if (!windowClickSequences.TryGetValue(key, out var sequence)) windowClickSequences[key] = sequence = new();
                        var members = tracker.MostRecentlyUsed(DockClickPolicy.CycleTargets(entry, current, Settings.GroupWindows, Settings.CombinePinnedIconsWithRunningApplications)).ToArray();
                        if (sequence.Next(members, foreground) is { } next && members.FirstOrDefault(w => w.Handle == next.Handle) is { } target)
                            Activate(target, next.Minimize);
                    }
                    else if (primary != null) Activate(primary, foreground == primary.Handle && !Native.IsIconic(primary.Handle));
                    else if (entry.Windows.Count == 0) Open();
                    break;
                case DockClickAction.OpenTaskMenu: ShowDockFlyout(ItemMenu(entry), anchor); break;
                case DockClickAction.Minimize: if (primary != null) Activate(primary, true); break;
                case DockClickAction.BringToFront: if (primary != null) Activate(primary, false); break;
                case DockClickAction.BringToFrontOrMinimize: if (primary != null) Activate(primary, foreground == primary.Handle && !Native.IsIconic(primary.Handle)); break;
                case DockClickAction.Close: if (primary != null) ShellService.Close(primary); break;
                case DockClickAction.MinimizeSimilar:
                case DockClickAction.RestoreSimilar:
                case DockClickAction.CloseSimilar:
                    foreach (var window in DockClickPolicy.Similar(entry, current))
                    {
                        if (action == DockClickAction.CloseSimilar) ShellService.Close(window);
                        else if (action == DockClickAction.MinimizeSimilar) _ = MinimizeWithFreshThumbnail(window);
                        else if (Native.IsIconic(window.Handle)) ActivateWithGenie(window, false);
                    }
                    break;
            }
        });
        // WinEvent notifications may be delayed or suppressed for transitions
        // initiated by this process. Record the accepted activation before the
        // next click can temporarily focus the dock itself.
        tracker.ObserveForeground();
    }
    private Func<bool> ConfigureItemDrag(FrameworkElement element, DockEntry entry)
    {
        Windows.Foundation.Point? pressed = null;
        bool dragged = false;
        // Buttons consume pointer events, so detect the gesture even when handled.
        // In-dock movement uses pointer capture; external file drops use WinUI DnD.
        element.CanDrag = false; element.AllowDrop = true;
        element.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            dragged = false;
            var point = e.GetCurrentPoint(element);
            pressed = entry.IsPinned && CanMoveIcons && point.Properties.IsLeftButtonPressed ? point.Position : null;
            if (pressed != null) { dragStartRoot = element.TransformToVisual(root).TransformPoint(point.Position); element.CapturePointer(e.Pointer); }
        }), true);
        element.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (pressed is not { } origin || !dragged && !CanMoveIcons) return;
            var point = e.GetCurrentPoint(element);
            if (!point.Properties.IsLeftButtonPressed) return;
            if (!dragged && Math.Abs(point.Position.X - origin.X) < 6 && Math.Abs(point.Position.Y - origin.Y) < 6) return;
            if (!dragged)
            {
                dragged = true;
                BeginItemDrag(element, entry, () => element.CapturePointer(e.Pointer));
            }
            e.Handled = true;
            UpdateOutsideItemDrag();
        }), true);
        element.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            pressed = null;
            if (dragged && internalDragId == entry.Item.Id)
            {
                e.Handled = true;
                CommitOutsideItemDrag(entry.Item);
            }
            element.ReleasePointerCapture(e.Pointer);
        }), true);
        element.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => { pressed = null; if (dragged && internalDragId == entry.Item.Id) FinishItemDrag(); }), true);
        element.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) =>
        {
            if (preparingItemDrag) return;
            pressed = null;
            if (internalDragId != entry.Item.Id) return;
            if (Native.GetAsyncKeyState(0x01) >= 0 && Native.GetAsyncKeyState(0x1B) >= 0) CommitOutsideItemDrag(entry.Item);
            else FinishItemDrag();
        }), true);
        element.DragOver += DockDragOver;
        element.Drop += async (_, e) => { e.Handled = true; await DropOn(entry.Item, e); };
        return () => dragged;
    }
    private void BeginItemDrag(FrameworkElement element, DockEntry entry, Action? capturePointer = null)
    {
        dragging = true; internalDragId = entry.Item.Id; draggedElement = element;
        preparingItemDrag = true;
        ResetMagnification(); root.UpdateLayout();
        CaptureDragRestingLayout();
        dragTargetSlot = Settings.Items.FindIndex(item => item.Id == entry.Item.Id);
        if (element is Button draggedButton)
        {
            foreach (var indicator in new[] { runningIndicators.GetValueOrDefault(draggedButton), groupIndicators.GetValueOrDefault(draggedButton) }.OfType<Border>())
            {
                dragIndicatorVisibility[indicator] = indicator.Visibility;
                indicator.Visibility = Visibility.Collapsed;
            }
        }
        draggedVisual = dragVisuals.TryGetValue(element, out var visualElement) ? visualElement : element;
        if (element is Grid spacer && entry.Item.Kind == ItemKind.Spacer)
        {
            var outline = CreateSpacerOutline(spacer);
            outline.Width = Math.Max(0, spacer.ActualWidth - 8);
            outline.Height = Math.Max(0, spacer.ActualHeight - 8);
            if (!entry.Item.ExpandSpacer)
                outline.Width = outline.Height = Math.Min(outline.Width, outline.Height);
            spacer.Children.Add(outline);
            draggedVisual = outline;
        }
        if (entry.Item.Kind == ItemKind.Spacer) draggedVisual.Visibility = Visibility.Visible;
        dragVisualOrigin = draggedVisual.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
        draggedVisualOpacity = draggedVisual.Opacity;
        draggedVisual.Opacity = .68;
        if (draggedVisual != element && draggedVisual.Parent is Grid parent)
        {
            var parentOrigin = parent.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            dragVisualOrigin = new Windows.Foundation.Point(
                parentOrigin.X + (parent.ActualWidth - draggedVisual.Width + draggedVisual.Margin.Left - draggedVisual.Margin.Right) / 2,
                parentOrigin.Y + (parent.ActualHeight - draggedVisual.Height + draggedVisual.Margin.Top - draggedVisual.Margin.Bottom) / 2);
            dragVisualParent = parent;
            dragVisualIndex = parent.Children.IndexOf(draggedVisual);
            dragVisualMargin = draggedVisual.Margin;
            parent.Children.Remove(draggedVisual);
            draggedVisual.Margin = new Thickness(0);
            dragOverlay.Children.Add(draggedVisual);
            Canvas.SetLeft(draggedVisual, dragVisualOrigin.X);
            Canvas.SetTop(draggedVisual, dragVisualOrigin.Y);
        }
        capturePointer?.Invoke();
        preparingItemDrag = false;
        if (capturePointer != null) BeginOutsideItemDrag();
    }
    private void UpdateItemDragPosition(Windows.Foundation.Point pointer)
    {
        if (draggedVisual == null) return;
        var panel = MaterialPanel;
        double minimum = (Vertical ? panel.Top - hostBounds.Top : panel.Left - hostBounds.Left) / scale;
        double end = (Vertical ? panel.Bottom - hostBounds.Top : panel.Right - hostBounds.Left) / scale;
        double length = Vertical ? draggedVisual.ActualHeight : draggedVisual.ActualWidth;
        double origin = Along(dragVisualOrigin);
        double position = Math.Clamp(origin + Along(pointer) - Along(dragStartRoot), minimum, Math.Max(minimum, end - length));
        draggedVisual.RenderTransform = new TranslateTransform { X = Vertical ? 0 : position - origin, Y = Vertical ? position - origin : 0 };
    }
    private static bool OccupiesIconSlot(FrameworkElement child) => child is Button || child.Tag is DockEntry { Item.Kind: ItemKind.Spacer };
    private double DragElementLength(FrameworkElement child) => child.Tag is DockEntry { Item: { Kind: ItemKind.Spacer, ExpandSpacer: true } }
        ? (Vertical ? child.Height : child.Width)
        : OccupiesIconSlot(child) ? ButtonSize : SeparatorWidth;
    private void CaptureDragRestingLayout()
    {
        // Use the same layout model as Reposition and magnification. Visual
        // transforms can still expose the previous hover frame during reset.
        dragRestingStarts.Clear();
        var children = strip.Children.OfType<FrameworkElement>().ToArray();
        var starts = DockSpacing.Starts(children.Select(DragElementLength).ToArray(), children.Select(OccupiesIconSlot).ToArray(), DisplaySpacing);
        double origin = Vertical ? strip.Padding.Top : strip.Padding.Left;
        for (int i = 0; i < children.Length; i++) dragRestingStarts[children[i]] = origin + starts[i];
    }
    private bool IsPinnedDropTarget(double along)
    {
        var firstUnpinned = strip.Children.OfType<FrameworkElement>().FirstOrDefault(child => child.Tag is DockEntry { IsPinned: false } || child.Tag == null && child is Border);
        if (firstUnpinned == null) return true;
        var start = dragRestingStarts.TryGetValue(firstUnpinned, out var restingStart) ? restingStart : Along(firstUnpinned.TransformToVisual(strip).TransformPoint(new Windows.Foundation.Point()));
        return along < start;
    }
    private int DragInsertionSlot(double along)
    {
        var pins = strip.Children.OfType<FrameworkElement>().Where(child => child.Tag is DockEntry { IsPinned: true }).ToList();
        var next = pins.FindIndex(child => along < DragRestingStart(child) + DragElementLength(child) / 2);
        return next < 0 ? Settings.Items.Count : Settings.Items.FindIndex(item => item.Id == ((DockEntry)pins[next].Tag).Item.Id);
    }
    private double DragRestingStart(FrameworkElement child) => dragRestingStarts.TryGetValue(child, out var start) ? start : Along(child.TransformToVisual(strip).TransformPoint(new Windows.Foundation.Point()));
    private void SetDragCursor(bool allowed)
    {
        root.SetDragCursor(allowed);
        // IDC_ARROW / IDC_NO. Pointer capture keeps this cursor stable while
        // a drag crosses the dynamic, unpinned task section.
        Native.SetCursor(Native.LoadCursor(0, (nint)(allowed ? 32512 : 32648)));
    }
    private void PreviewPinnedReorder(FrameworkElement source, double along)
    {
        var pins = strip.Children.OfType<FrameworkElement>().Where(child => child.Tag is DockEntry { IsPinned: true }).ToList();
        var sourceIndex = pins.IndexOf(source);
        if (sourceIndex < 0) return;
        var next = double.IsNaN(along) ? sourceIndex : pins.FindIndex(child => along < DragRestingStart(child) + DragElementLength(child) / 2);
        var target = next < 0 ? pins.Count : next;
        var orderedPins = pins.ToList(); orderedPins.RemoveAt(sourceIndex);
        orderedPins.Insert(target > sourceIndex ? target - 1 : target, source);
        // Keep automatic section dividers and running items in their row slots.
        int pinSlot = 0;
        var ordered = strip.Children.OfType<FrameworkElement>().Select(child => pins.Contains(child) ? orderedPins[pinSlot++] : child).ToArray();
        var starts = DockSpacing.Starts(ordered.Select(DragElementLength).ToArray(), ordered.Select(OccupiesIconSlot).ToArray(), DisplaySpacing);
        double origin = DragRestingStart(pins[0]);
        foreach (var child in ordered.Where(child => child != source))
        {
            double offset = origin + starts[Array.IndexOf(ordered, child)] - DragRestingStart(child);
            if (dragPreviewOffsets.TryGetValue(child, out var previousOffset) && previousOffset == offset) continue;
            dragPreviewOffsets[child] = offset;
            var visual = ElementCompositionPreview.GetElementVisual(child);
            ElementCompositionPreview.SetIsTranslationEnabled(child, true);
            var translation = Vertical ? new Vector3(0, (float)offset, 0) : new Vector3((float)offset, 0, 0);
            if (Motion)
            {
                var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
                animation.InsertKeyFrame(1, translation, visual.Compositor.CreateCubicBezierEasingFunction(new Vector2(DockMotion.RearrangeX1, DockMotion.RearrangeY1), new Vector2(DockMotion.RearrangeX2, DockMotion.RearrangeY2)));
                animation.Duration = TimeSpan.FromMilliseconds(DockMotion.RearrangeMs);
                visual.StartAnimation("Translation", animation);
            }
            else visual.Properties.InsertVector3("Translation", translation);
            dragReorderElements.Add(child);
        }
    }
    private void ClearPinnedReorderPreview()
    {
        foreach (var element in dragReorderElements)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
        dragReorderElements.Clear();
        dragPreviewOffsets.Clear();
    }
    private void FinishItemDrag(bool removed = false)
    {
        internalDragId = null; // Closing the preview may release pointer capture.
        EndOutsideItemDrag(removed);
        foreach (var pair in dragIndicatorVisibility) pair.Key.Visibility = pair.Value;
        dragIndicatorVisibility.Clear();
        ClearPinnedReorderPreview();
        SetDragCursor(true);
        if (draggedVisual != null)
        {
            if (draggedElement?.Tag is DockEntry { Item.Kind: ItemKind.Spacer }) draggedVisual.Visibility = Visibility.Collapsed;
            draggedVisual.RenderTransform = null;
            draggedVisual.Opacity = draggedVisualOpacity;
            if (dragVisualParent != null)
            {
                dragOverlay.Children.Remove(draggedVisual);
                Canvas.SetLeft(draggedVisual, double.NaN); Canvas.SetTop(draggedVisual, double.NaN);
                draggedVisual.Margin = dragVisualMargin;
                if (draggedElement?.Tag is not DockEntry { Item.Kind: ItemKind.Spacer } || draggedVisual is not Border)
                    dragVisualParent.Children.Insert(dragVisualIndex, draggedVisual);
                dragVisualParent = null;
            }
            draggedVisual = null;
        }
        draggedElement = null; dragDropAllowed = true; dragRestingStarts.Clear();
        internalDragId = null; dragging = false; insertionMarker.Visibility = Visibility.Collapsed;
        DispatcherQueue.TryEnqueue(Reconcile);
    }
    private async Task LoadIcon(DockItem item, Microsoft.UI.Xaml.Controls.Image image, FontIcon fallback, Grid host, bool pinned, nint explorerWindow = 0)
    {
        var revision = themeRevision;
        var request = new object(); image.Tag = request;
        if (ModuleIconPresentation.IsModern(item))
        {
            var artwork = await ModuleIconPresentation.ModernArtworkAsync(Handle, root.RequestedTheme == ElementTheme.Dark);
            if (closing || revision != themeRevision || !ReferenceEquals(image.Tag, request)) return;
            if (artwork != null && !closing)
            {
                image.Source = artwork;
                fallback.Visibility = Visibility.Collapsed;
                return;
            }
        }
        int artworkPixels = image.HorizontalAlignment == HorizontalAlignment.Right && image.VerticalAlignment == VerticalAlignment.Bottom
            ? Math.Max(16, (int)Math.Ceiling(image.Width * scale * 2)) : IconPixels;
        if (item.IsDownloadedPin)
        {
            pendingPinArtwork.Add(item.Id);
            if (image.Source == null) PinArtworkFallback(item, fallback);
        }
        if (pinned && ((IsDownloads(item) && !Directory.Exists(item.Target)) || (item.CapturePin != CapturePinKind.None
            ? await Task.Run(() => DockTarget.IsMissing(item)) : DockTarget.IsMissing(item))))
        {
            folderPreviewCache.Remove(item.Id);
            var missingIcon = await IconService.Load(Path.Combine(Environment.SystemDirectory, IsDownloads(item) ? "imageres.dll,-184" : "shell32.dll,-289"), imageFile: true, requestedPixels: IconPixels);
            if (closing || revision != themeRevision || !ReferenceEquals(image.Tag, request)) return;
            image.Source = missingIcon;
            image.Visibility = Visibility.Visible;
            fallback.Visibility = Visibility.Collapsed;
            pendingPinArtwork.Remove(item.Id);
            return;
        }
        if (item.Kind == ItemKind.Folder && (item.ShowThumbnail || item.Folder.StackIcon)
            && folderPreviewCache.TryGetValue(item.Id, out var cached) && cached.Theme == revision && cached.Pixels == IconPixels)
        {
            for (int layer = 0; layer < cached.Sources.Count; layer++)
                host.Children.Add(CreateStackPreview(cached.Sources[layer], layer));
            if (cached.Sources.Count > 0) { image.Visibility = Visibility.Collapsed; fallback.Visibility = Visibility.Collapsed; }
            ApplyDownloadsStackBase(item, image, fallback);
        }
        var path = explorerWindow != 0 && explorerFolderTargets.TryGetValue(explorerWindow, out var folderTarget) ? folderTarget : IconService.PathFor(item);
        bool custom = !string.IsNullOrEmpty(IconService.CustomPathFor(item));
        bool thumbnail = item.ShowThumbnail && item.Kind != ItemKind.Folder && !custom;
        bool imageFile = custom || item.IsAutoUsbPin && item.AttachedDriveKind != AttachedDriveKind.ExternalDisk;
        bool associatedApp = item.Kind == ItemKind.File && !item.IsDownloadedPin && !item.ShowThumbnail && !custom;
        var retained = IconService.TryGetLoaded(path, thumbnail, imageFile, associatedApp, artworkPixels);
        if (retained == null && item.Kind == ItemKind.Application && !custom && path != item.Target)
            retained = IconService.TryGetLoaded(item.Target, requestedPixels: IconPixels);
        if (retained != null) { image.Source = retained; fallback.Visibility = Visibility.Collapsed; }
        var source = await IconService.Load(path, thumbnail, imageFile, associatedApp, artworkPixels);
        if (source == null && item.Kind == ItemKind.Application && string.IsNullOrEmpty(IconService.CustomPathFor(item)) && path != item.Target)
            source = await IconService.Load(item.Target, requestedPixels: IconPixels);
        if (revision != themeRevision || !ReferenceEquals(image.Tag, request)) return;
        if (item.IsDownloadedPin)
        {
            bool needsThumbnail = item.CapturePin != CapturePinKind.None && thumbnail;
            if (source != null && (!needsThumbnail || IconService.IsThumbnail(source))) pendingPinArtwork.Remove(item.Id);
            if (source == null && image.Source == null)
            {
                PinArtworkFallback(item, fallback);
            }
        }
        if (source != null) { image.Source = source; fallback.Visibility = Visibility.Collapsed; QueueUsbAppearanceBounce(item, image, host); if (item.IsDownloadedPin) { readyDownloadIcons[item.Target] = source; QueueDownloadFeedback(item, image, host); } }
        else if (image.Source == null && !item.IsDownloadedPin) fallback.Visibility = Visibility.Collapsed;
        if (item.Kind == ItemKind.Folder && (item.ShowThumbnail || item.Folder.StackIcon))
        {
            ApplyDownloadsStackBase(item, image, fallback);
            await RefreshFolderPreview(item, host, image, fallback);
        }
    }
    private Microsoft.UI.Xaml.Controls.Image CreateStackPreview(ImageSource source, int layer)
    {
        int hostPixels = Math.Max(1, (int)Math.Floor(DisplayIconSize * scale));
        int previewPixels = Math.Max(1, (int)Math.Round(hostPixels * .72));
        int spare = hostPixels - previewPixels;
        int offset = (int)Math.Round(spare * (.5 + .25 * Math.Clamp(layer, 0, 2)));
        return new Microsoft.UI.Xaml.Controls.Image
        {
            Source = source, Width = previewPixels / scale, Height = previewPixels / scale,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(offset / scale, 0, 0, offset / scale)
        };
    }

    private void ApplyDownloadsStackBase(DockItem item, Microsoft.UI.Xaml.Controls.Image image, FontIcon fallback)
    {
        if (!IsDownloads(item) || !item.Folder.ShowDownloadsIconUnderStack || !(item.ShowThumbnail || item.Folder.StackIcon)) return;
        // LoadIcon already supplies the Downloads item's assigned theme icon.
        image.Visibility = image.Source != null ? Visibility.Visible : Visibility.Collapsed;
        fallback.Visibility = image.Source == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private Flyout? expandedFan;
    private string? expandedFanItem;

    private void UpdateFanStack(DockItem item, bool lift = false, bool returning = false)
    {
        if (!(item.Folder.StackIcon || item.ShowThumbnail)) return;
        if (!Settings.AnimateFolderStacks) lift = false;
        foreach (var entry in buttons.Where(b => b.Entry.Item.Id == item.Id))
        {
            if (entry.Icon is not Grid host) continue;
            var images = host.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().ToArray();
            if (images.Length < 2) continue;
            bool open = expandedFanItem == item.Id;
            foreach (var preview in images.Skip(1))
            {
                var visual = ElementCompositionPreview.GetElementVisual(preview);
                ElementCompositionPreview.SetIsTranslationEnabled(preview, true);
                visual.StopAnimation("Translation");
                visual.StopAnimation("Opacity");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Opacity = 1;
                preview.Visibility = open && !lift ? Visibility.Collapsed : Visibility.Visible;
                if (!open || !lift) continue;
                var direction = PositionEdge switch { DockEdge.Top => Vector3.UnitY, DockEdge.Left => Vector3.UnitX,
                    DockEdge.Right => -Vector3.UnitX, _ => -Vector3.UnitY };
                var move = visual.Compositor.CreateVector3KeyFrameAnimation();
                move.InsertKeyFrame(0, Vector3.Zero);
                bool panel = item.Folder.View is FolderView.Grid or FolderView.List;
                float extent = (float)DisplayIconSize;
                var travel = direction * extent * (panel ? .65f : 1f);
                if (item.Folder.View == FolderView.Grid)
                {
                    float column = Array.IndexOf(images, preview) - images.Length / 2f;
                    travel += (Vertical ? Vector3.UnitY : Vector3.UnitX) * column * extent * .48f;
                }
                var ease = visual.Compositor.CreateCubicBezierEasingFunction(new(.25f, 0), new(.25f, 1));
                move.InsertKeyFrame(1, travel, ease);
                move.Duration = TimeSpan.FromMilliseconds(panel ? FolderSlideDurationMs : 110 + Array.IndexOf(images, preview) * 18);
                if (returning) move.Direction = Microsoft.UI.Composition.AnimationDirection.Reverse;
                visual.StartAnimation("Translation", move);
                var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(0, 1);
                fade.InsertKeyFrame(1, 0);
                if (panel) fade.InsertKeyFrame(.24f, 1);
                fade.Direction = move.Direction;
                fade.Duration = move.Duration;
                visual.StartAnimation("Opacity", fade);
            }
            images[0].Visibility = open || item.Folder.ShowDownloadsIconUnderStack ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void RefreshFolderPreviews(string path)
    {
        foreach (var entry in buttons.Where(b => b.Entry.Item.Kind == ItemKind.Folder && string.Equals(b.Entry.Item.Target, path, StringComparison.OrdinalIgnoreCase)).ToArray())
            if (entry.Icon is Grid host && host.Children.OfType<FontIcon>().FirstOrDefault() is { } fallback && host.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().FirstOrDefault() is { } image)
                _ = RefreshFolderPreview(entry.Entry.Item, host, image, fallback);
    }
    private async Task RefreshFolderPreview(DockItem item, Grid host, Microsoft.UI.Xaml.Controls.Image image, FontIcon fallback)
    {
        int version = folderPreviewVersions.GetValueOrDefault(host) + 1;
        folderPreviewVersions[host] = version;
        try
        {
            var revision = themeRevision;
            // Downloads' stack is its own icon treatment. Keeping the folder
            // image beneath it makes the stack look like a folder badge.
            var stackOptions = FolderListing.StackOptions(item.Folder, IsDownloads(item));
            var rows = await FolderListing.ReadAsync(item.Target, stackOptions, default);
            var previews = new List<Microsoft.UI.Xaml.Controls.Image>();
            foreach (var row in rows.Entries.Take(3).Reverse())
            {
                var preview = await IconService.LoadFlyout(row.Path, !row.IsFolder, requestedPixels: IconRaster.Pixels(DockGeometry.HoverSizePercent(DisplayIconSize, Settings.HoverMagnificationPercent, 1) * .72, scale));
                if (revision != themeRevision || folderPreviewVersions.GetValueOrDefault(host) != version || closing) return;
                if (preview != null) previews.Add(CreateStackPreview(preview, previews.Count));
            }
            if (revision != themeRevision || folderPreviewVersions.GetValueOrDefault(host) != version || closing) return;
            foreach (var old in host.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().Where(child => child != image).ToArray()) host.Children.Remove(old);
            foreach (var preview in previews) host.Children.Add(preview);
            folderPreviewCache[item.Id] = (revision, IconPixels, previews.Select(p => p.Source).ToList());
            image.Visibility = previews.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            fallback.Visibility = previews.Count > 0 || image.Source != null ? Visibility.Collapsed : Visibility.Visible;
            ApplyDownloadsStackBase(item, image, fallback);
            if (expandedFanItem == item.Id) UpdateFanStack(item);
            foreach (var id in folderPreviewCache.Keys.Where(id => !Settings.Items.Any(i => i.Id == id)).ToArray()) folderPreviewCache.Remove(id);
        }
        catch (Exception ex) { Log.Write(ex); }
    }
    private void PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (dragging || popupCount > 0 || !Motion) return;
        if (KeepHoverClickHold(e.GetCurrentPoint(root).Position)) return;
        UpdateMagnification(Along(e.GetCurrentPoint(strip).Position));
    }
    private string EntryLabel(DockEntry entry) => entry.Item.Kind == ItemKind.File ? ItemTooltip.Label(entry.Item, Settings.ShowFileExtensionsInTooltips) : entry.Windows.Count > 1 ? $"{entry.Item.Name} ({entry.Windows.Count} windows)" : entry.Window?.Title ?? entry.Item.Name;

    private void ShowHoverLabel(Button button, string text)
    {
        hoverLabel.Tag = button;
        ((TextBlock)hoverLabel.Child).Text = text;
        hoverLabel.Visibility = Visibility.Visible;
        hoverLabel.UpdateLayout();
        var point = button.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
        var x = point.X + (button.ActualWidth - hoverLabel.ActualWidth) / 2;
        double y;
        if (!Vertical)
        {
            y = PositionEdge == DockEdge.Top ? point.Y + button.ActualHeight + 4 : point.Y - hoverLabel.ActualHeight - 4;
        }
        else if (PositionEdge == DockEdge.Left)
        {
            x = point.X + button.ActualWidth + 6;
            y = point.Y + (button.ActualHeight - hoverLabel.ActualHeight) / 2;
        }
        else
        {
            x = point.X - hoverLabel.ActualWidth - 6;
            y = point.Y + (button.ActualHeight - hoverLabel.ActualHeight) / 2;
        }
        hoverLabel.Margin = new Thickness(Math.Max(0, x), Math.Max(0, y), 0, 0);
    }
    private ScreenEdgeGapInput? gapInput;
    private PixelRect ScreenEdgeGap => PositionEdge switch
        {
            DockEdge.Top => new(visibleBounds.Left, visibleBounds.Top - Settings.FloatingGap, visibleBounds.Right, visibleBounds.Top),
            DockEdge.Left => new(visibleBounds.Left - Settings.FloatingGap, visibleBounds.Top, visibleBounds.Left, visibleBounds.Bottom),
            DockEdge.Right => new(visibleBounds.Right, visibleBounds.Top, visibleBounds.Right + Settings.FloatingGap, visibleBounds.Bottom),
            _ => new(visibleBounds.Left, visibleBounds.Bottom, visibleBounds.Right, visibleBounds.Bottom + Settings.FloatingGap)
    };
    private bool AcceptGapRightClick(Native.POINT point) => !closing && initialized
        && Settings.ActivateThroughScreenEdgeGap && !hidden && Settings.FloatingGap > 0 && ScreenEdgeGap.Contains(point.X, point.Y);
    private void GapRightClick(Native.POINT point)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || hidden || popupCount > 0) return;
            CaptureClickForeground();
            double along = (Vertical ? point.Y - hostBounds.Top : point.X - hostBounds.Left) / scale;
            var target = buttons.FirstOrDefault(item =>
            {
                double start = Along(item.Button.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()));
                return along >= start && along < start + (Vertical ? item.Button.ActualHeight : item.Button.ActualWidth);
            });
            if (target.Button != null) InvokeClick(target.Entry, DockMouseButton.Right, target.Button, target.Icon);
            else ShowDockMenuAtPointer(point, preferSeparator: Native.GetAsyncKeyState(0x12) < 0);
        });
    }
    private bool UpdateGapInteraction(Native.POINT cursor)
    {
        bool active = Settings.ActivateThroughScreenEdgeGap && !hidden && Settings.FloatingGap > 0;
        var gap = ScreenEdgeGap;
        if (!active || !gap.Contains(cursor.X, cursor.Y))
        {
            if (gapHoveredButton != null) { hoveredButtons.Remove(gapHoveredButton); UpdateTaskbarHighlight(gapHoveredButton, (DockEntry)gapHoveredButton.Tag); gapHoveredButton = null; }
            gapLeftPressed = gapRightPressed = gapMiddlePressed = false;
            return false;
        }
        double rootAlong = (Vertical ? cursor.Y - hostBounds.Top : cursor.X - hostBounds.Left) / scale;
        var stripOrigin = strip.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
        double stripAlong = rootAlong - Along(stripOrigin);
        var target = buttons.FirstOrDefault(item =>
        {
            var start = Along(item.Button.TransformToVisual(strip).TransformPoint(new Windows.Foundation.Point()));
            return stripAlong >= start && stripAlong < start + (Vertical ? item.Button.ActualHeight : item.Button.ActualWidth);
        });
        if (gapHoveredButton != target.Button)
        {
            if (gapHoveredButton != null) { hoveredButtons.Remove(gapHoveredButton); UpdateTaskbarHighlight(gapHoveredButton, (DockEntry)gapHoveredButton.Tag); }
            gapHoveredButton = target.Button;
            if (gapHoveredButton != null) { hoveredButtons.Add(gapHoveredButton); UpdateTaskbarHighlight(gapHoveredButton, target.Entry); }
        }
        UpdateMagnification(stripAlong);
        bool left = Native.GetAsyncKeyState(0x01) < 0, right = Native.GetAsyncKeyState(0x02) < 0, middle = Native.GetAsyncKeyState(0x04) < 0;
        if (target.Button != null)
        {
            CaptureClickForeground();
            if (left && !gapLeftPressed) InvokeClick(target.Entry, DockMouseButton.Left, target.Button, target.Icon);
            // Right-click is handled by gapInput so Explorer never sees it.
            if (middle && !gapMiddlePressed) InvokeClick(target.Entry, DockMouseButton.Middle, target.Button, target.Icon);
        }
        gapLeftPressed = left; gapRightPressed = right; gapMiddlePressed = middle;
        return true;
    }
    private void Bounce(FrameworkElement element, bool appearance = false)
    {
        if (!Motion || dockOverflow) return;
        var item = buttons.FirstOrDefault(b => b.Icon == element);
        if (item.Button == null) return;
        if (!appearance && item.Entry.Item.Kind is (ItemKind.StartMenu or ItemKind.TaskView or ItemKind.Search)) return;
        if (hoverWave == null) PrepareHoverSurface();
        launchBounces[item.Entry.Item.Id] = System.Diagnostics.Stopwatch.GetTimestamp();
        StartHoverRendering();
    }
    private void UpdateRecycle()
    {
        if (fullscreenIdleActive) return;
        if (!startupShellReady) return;

        var iconIdentity = IconService.ReadThemeIdentity();
        var count = ShellService.RecycleCount(); bool changed = count != recycleCount || iconIdentity != recycleIconIdentity; recycleCount = count; recycleIconIdentity = iconIdentity;
        if (changed) IconService.Invalidate("shell:RecycleBinFolder");
        foreach (var (button, icon, entry) in buttons.Where(x => x.Entry.Item.Kind == ItemKind.RecycleBin))
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, count == 0 ? L.Text("Recycle Bin (empty)") : L.Format($"Recycle Bin ({count} {(count == 1 ? "item" : "items")})"));
            button.Opacity = 1;
            if (changed && icon is Grid grid && grid.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().FirstOrDefault() is { } image)
                TrackStartupLoad(RefreshRecycleImage(image, entry.Item));
        }
    }
    private async Task RefreshRecycleImage(Microsoft.UI.Xaml.Controls.Image image, DockItem item) { var revision = themeRevision; var count = recycleCount; var identity = recycleIconIdentity; var source = await IconService.Load(IconService.PathFor(item), imageFile: !string.IsNullOrWhiteSpace(IconService.CustomPathFor(item)), requestedPixels: IconPixels); if (source != null && revision == themeRevision && count == recycleCount && identity == recycleIconIdentity && !closing) image.Source = source; }
    private void Reposition(bool reservation)
    {
        if (initialized && Native.IsIconic(Handle) && HasExternalFullscreenForeground()) return;
        if (closing || positioning) return;
        if (rowAnimating && !rowFinishing) FinishRowTransition();
        if (hoverPainting || hoverGeometryRepairing)
        {
            deferredReposition = true; deferredReservation |= reservation;
            return;
        }
        positioning = true;
        var previousScale = scale;
        try
        {
            monitor = ResolveDisplay(); scale = monitor.Scale;
            var baseHeight = CurrentDockThickness;
            var expandedHeight = baseHeight + (HoverEnvelope ? HoverEnvelopeOverflow : 0);
            strip.Spacing = Math.Max(0, DisplaySpacing);
            var layoutChildren = strip.Children.OfType<FrameworkElement>().ToArray();
            for (int i = 0; i < layoutChildren.Length; i++)
            {
                if (layoutChildren[i] is Border separator) SynchronizeSeparatorGeometry(separator);
                if (layoutChildren[i].Tag is DockEntry { Item.Kind: ItemKind.Spacer })
                {
                    layoutChildren[i].Width = Vertical ? ButtonCrossSize : ButtonSize;
                    layoutChildren[i].Height = Vertical ? ButtonSize : ButtonCrossSize;
                }
                double inset = i > 0 && DisplaySpacing < 0 && OccupiesIconSlot(layoutChildren[i - 1]) && OccupiesIconSlot(layoutChildren[i]) ? DisplaySpacing : 0;
                layoutChildren[i].Margin = layoutChildren[i] is Border
                    ? Vertical ? new Thickness(MarginDip(Settings.DockMarginLeft), inset, MarginDip(Settings.DockMarginRight), 0)
                        : new Thickness(inset, MarginDip(Settings.DockMarginTop), 0, MarginDip(Settings.DockMarginBottom))
                    : Vertical ? new Thickness(0, inset, 0, 0) : new Thickness(inset, 0, 0, 0);
            }
            var visibleHeight = expandedHeight;
            double canvasThickness = Settings.IconSize + (Settings.WindowsTaskbarHighlights ? 20 : 12)
                + MarginDip(Vertical ? Settings.DockMarginLeft + Settings.DockMarginRight : Settings.DockMarginTop + Settings.DockMarginBottom)
                + Math.Max(0, DockGeometry.HoverSizePercent(Settings.IconSize, Settings.HoverMagnificationPercent, 1) - Settings.IconSize)
                + Math.Min(24, Settings.IconSize * .5);
            var h = DockGeometry.Pixels(HoverEnvelope ? Math.Max(expandedHeight, canvasThickness) : expandedHeight, scale);
            strip.Orientation = Vertical ? Orientation.Vertical : Orientation.Horizontal;
            strip.VerticalAlignment = Vertical ? VerticalAlignment.Center : PositionEdge == DockEdge.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            strip.HorizontalAlignment = Vertical ? (PositionEdge == DockEdge.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left) : HorizontalAlignment.Center;
            // The four physical-pixel settings are converted at the monitor DPI.
            // Along-axis padding remains background. Cross-axis padding belongs to
            // each button so clicks at the screen edge reach that item.
            strip.Padding = Vertical ? new Thickness(0, MarginDip(Settings.DockMarginTop), 0, MarginDip(Settings.DockMarginBottom))
                : new Thickness(MarginDip(Settings.DockMarginLeft), 0, MarginDip(Settings.DockMarginRight), 0);
            scroll.Height = Vertical ? double.NaN : visibleHeight; scroll.Width = Vertical ? visibleHeight : double.NaN;
            scroll.HorizontalAlignment = Vertical ? (PositionEdge == DockEdge.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left) : HorizontalAlignment.Center; scroll.VerticalAlignment = Vertical ? VerticalAlignment.Center : PositionEdge == DockEdge.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            scroll.HorizontalContentAlignment = dockOverflow && !Vertical ? HorizontalAlignment.Left : Vertical ? (PositionEdge == DockEdge.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left)
                : PositionAlignment switch { DockAlignment.Start => HorizontalAlignment.Left, DockAlignment.End => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
            scroll.VerticalContentAlignment = dockOverflow && Vertical ? VerticalAlignment.Top : !Vertical ? (PositionEdge == DockEdge.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom)
                : PositionAlignment switch { DockAlignment.Start => VerticalAlignment.Top, DockAlignment.End => VerticalAlignment.Bottom, _ => VerticalAlignment.Center };
            scroll.HorizontalScrollBarVisibility = Vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
            scroll.VerticalScrollBarVisibility = Vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
            scroll.HorizontalScrollMode = Vertical ? ScrollMode.Disabled : ScrollMode.Enabled; scroll.VerticalScrollMode = Vertical ? ScrollMode.Enabled : ScrollMode.Disabled;
            // Let the startup slide finish before resizing other applications.
            var reserve = !deferStartupReservation && VisibilityPolicy.Reserve(Settings, manuallyHidden, DisplayHideMode);
            if (reservation)
            {
                appbar.Update(monitor, DockGeometry.Pixels(baseHeight, scale) + Settings.FloatingGap, reserve, PositionEdge);
                // Removing the appbar changes the work area synchronously. Do
                // not position against the stale work area read before removal.
                if (!reserve) monitor = Native.Monitors().FirstOrDefault(m => m.Device == monitor.Device) ?? monitor;
            }
            var area = appbar.IsRegistered ? appbar.Area : monitor.Work;
            bool spanDockLength = SpanDockLengthActive();
            var placementArea = Vertical
                ? new PixelRect(area.Left, Math.Max(area.Top, monitor.Work.Top), area.Right, Math.Min(area.Bottom, monitor.Work.Bottom))
                : new PixelRect(Math.Max(area.Left, monitor.Work.Left), area.Top, Math.Min(area.Right, monitor.Work.Right), area.Bottom);
            var rowStart = Vertical ? MarginDip(Settings.DockMarginTop) : MarginDip(Settings.DockMarginLeft);
            var rowEnd = Vertical ? MarginDip(Settings.DockMarginBottom) : MarginDip(Settings.DockMarginRight);
            var widthDips = DockSpacing.Length(layoutChildren.Select(DragElementLength).ToArray(), layoutChildren.Select(OccupiesIconSlot).ToArray(), DisplaySpacing) + rowStart + rowEnd;
            int availableLength = Vertical ? placementArea.Height : placementArea.Width;
            var expandedSpacers = layoutChildren.Where(child => child.Tag is DockEntry { Item: { Kind: ItemKind.Spacer, ExpandSpacer: true } }).ToArray();
            laidOutSpanning = spanDockLength;
            if (expandedSpacers.Length > 0)
            {
                double hoverRoom = !spanDockLength && Motion && DisplayMagnificationEnabled
                    ? DockAutoFit.ExpansionBudget(DisplayIconSize, layoutChildren.Count(child => child is Button), Settings.HoverMagnificationPercent, Settings.MagnificationSpan)
                    : 0;
                double spacerLength = ButtonSize + Math.Max(0, availableLength / scale - widthDips - hoverRoom) / expandedSpacers.Length;
                foreach (var spacer in expandedSpacers)
                {
                    if (Vertical) spacer.Height = spacerLength;
                    else spacer.Width = spacerLength;
                }
                widthDips += (spacerLength - ButtonSize) * expandedSpacers.Length;
            }
            var width = spanDockLength ? availableLength : Math.Min(DockGeometry.Pixels(widthDips, scale), availableLength);
            resting = DockGeometry.PlaceEdge(placementArea, width, DockGeometry.Pixels(baseHeight, scale), PositionEdge, Settings.FloatingGap, PositionAlignment);
            if (!hoverLayoutExpanded || hoverWave == null) visibleBounds = resting;
            dockBorder.Width = Vertical ? baseHeight : double.NaN; dockBorder.Height = Vertical ? double.NaN : baseHeight;
            dockBorder.HorizontalAlignment = Vertical && PositionEdge == DockEdge.Right ? HorizontalAlignment.Right : Vertical ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            dockBorder.VerticalAlignment = Vertical ? VerticalAlignment.Stretch : PositionEdge == DockEdge.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            // The hidden edge detector uses the global cursor timer, so an
            // off-screen one-pixel host is enough when the strip is invisible.
            // Hidden docks retain their layout and native client dimensions.
            // Only the input region shrinks to the screen-edge trigger.
            var bounds = resting;
            if (HoverEnvelope)
            {
                // Membership changes (including desktop switches) must only
                // change the visible/input clips. Resizing a native compositor
                // surface first exposes a blank strip at its leading edge.
                // A stable transparent canvas also leaves room for hover.
                // Use the same transparent viewport in both span modes. A
                // narrower normal host shifts its native origin at span entry
                // before WinUI presents the compensated artwork (8 px when
                // centered), briefly moving every icon along the screen edge.
                // The separate material window still follows the visible dock.
                var hostLength = Vertical ? placementArea.Height : placementArea.Width;
                bounds = DockGeometry.PlaceEdge(placementArea, hostLength, h, PositionEdge, Settings.FloatingGap, PositionAlignment);
                if (Vertical) scroll.Height = hostLength / scale; else scroll.Width = hostLength / scale;
                strip.HorizontalAlignment = Vertical ? strip.HorizontalAlignment : PositionAlignment switch { DockAlignment.Start => HorizontalAlignment.Left, DockAlignment.End => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
                strip.VerticalAlignment = !Vertical ? strip.VerticalAlignment : PositionAlignment switch { DockAlignment.Start => VerticalAlignment.Top, DockAlignment.End => VerticalAlignment.Bottom, _ => VerticalAlignment.Center };
                dockBorder.Width = Vertical ? baseHeight : width / scale;
                dockBorder.Height = Vertical ? width / scale : baseHeight;
                if (Vertical) dockBorder.VerticalAlignment = strip.VerticalAlignment; else dockBorder.HorizontalAlignment = strip.HorizontalAlignment;
            }
            // Keep the larger native surface while staging a span contraction;
            // only its visible material region should shrink during the tween.
            if (spanTransitionHost is { } previousSpanHost) bounds = Union(previousSpanHost, bounds);
            bounds = RetainRowHost(bounds);
            if (HoverEnvelope) { if (Vertical) scroll.Height = bounds.Height / scale; else scroll.Width = bounds.Width / scale; }
            // Native HWND resizing and WinUI's client-size notification can
            // complete in different dispatch turns. Lay out against the new
            // logical viewport immediately instead of centering in the old one.
            root.HorizontalAlignment = HorizontalAlignment.Left;
            root.VerticalAlignment = VerticalAlignment.Top;
            root.Width = bounds.Width / scale;
            root.Height = bounds.Height / scale;
            if (hostBounds != bounds || (!visibilitySliding && Native.Bounds(Handle) != bounds))
            {
                hostBounds = bounds;
                
                Native.ClearDockRegion(Handle);
                hoverClip = null;
                if (StartupComplete && !Native.IsWindowVisible(Handle)) Native.ShowDockSurface(Handle, Settings.ShowDockShadow);
                Native.SetWindowPos(Handle, DockZOrderTarget, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x10u);
            }
            if (!hoverRebuilding)
            {
                if (hoverWave == null) { visibleBounds = resting; SetHoverClip(); }
                PaintMaterialSurface(hoverWave == null ? 0 : Math.Min(hoverWave.TotalGrowth, hoverAvailableExpansion));
            }
        }
        finally
        {
            positioning = false;
            KeepTaskbarsAboveDock();
            // Refit before resuming hover when a monitor/work-area/edge change
            // makes the previously rendered row too long for the new viewport.
            if (initialized && !closing && !reconciling && !hoverRebuilding) Reconcile();
            if (hoverWave != null && !hoverRebuilding) RepairHoverGeometry();
            if (initialized && !closing && Math.Abs(previousScale - scale) > .001) { lastSignature = ""; DispatcherQueue.TryEnqueue(Reconcile); }
        }
    }
    private bool laidOutSpanning;
    private bool SpanDockLengthActive() => Settings.SpanFullWidth && (!Settings.SpanFullWidthOnlyWhenMaximized || WindowsFillDockScreen());
    private bool UseRoundedDockCorners => Settings.RoundedCorners && !(SpanDockLengthActive() && Settings.SquareCornersWhenSpanning);
    private void EnsureDockIsNotMinimized()
    {
        if (!initialized || closing || !Native.IsIconic(Handle) || HasExternalFullscreenForeground()) return;
        // SW_RESTORE activates the dock. Background recovery must leave focus
        // with the application the user is working in.
        Native.ShowWindowAsync(Handle, 4);
        Reposition(true); Reconcile();
    }
    private long coverageChecked;
    private bool coverageResult;
    private bool WindowsFillDockScreen()
    {
        // Corner styling is evaluated during construction, before the first layout selects a monitor.
        if (monitor == null || !startupShellReady) return false;
        long now = Environment.TickCount64;
        if (now - coverageChecked < 60) return coverageResult;
        coverageChecked = now;
        var visible = tracker.Read(false).Where(window => !window.Minimized && window.Handle != tracker.OwnTaskWindow
            && window.Bounds.Right > monitor.Work.Left && window.Bounds.Left < monitor.Work.Right
            && window.Bounds.Bottom > monitor.Work.Top && window.Bounds.Top < monitor.Work.Bottom).ToArray();
        coverageResult = visible.Any(window => window.Maximized)
            || WindowCoverage.TouchesDockAcrossScreen(monitor.Work, resting, visible.Select(window => window.Bounds), PositionEdge);
        return coverageResult;
    }
    private bool SyncWindowsTaskbar()
    {
        if (MonitorOverride != null) return false;
        windowsTaskbar.SetSuppressed = value => Native.SetPropW(Handle, "WinMac.Dock.HideWindowsTaskbar", value ? 1 : 0);
        bool changed = windowsTaskbar.Sync(Settings.HideWindowsTaskbar);
        settingsWindow?.SyncTaskbarStatus(windowsTaskbar.Error);
        return changed;
    }
    private nint lastAllowedFullscreenWindow;
    private void EvaluateVisibility()
    {
        if (!initialized || !StartupComplete || closing || monitor == null) return;
        if (tracker.DesktopSwitchVisible)
        {
            if (!hidden && !manuallyHidden) RequestTaskViewBand(4);
            TraceDesktopSwitch();
            hideSince = revealSince = manualHideSince = null;
            return;
        }
        UpdateFullscreenLayering();
        if (IsWindowsSearchWindow(Native.GetForegroundWindow()))
        {
            hideSince = revealSince = manualHideSince = null;
            return;
        }
        if (fullscreenUnderlay != 0 && Environment.TickCount64 < fullscreenRestoreUntil)
        {
            HideDock(immediate: true);
            return;
        }
        if (!positioning && laidOutSpanning != SpanDockLengthActive())
        {
            TransitionDockSpan();
        }
        if (SyncWindowsTaskbar() && !positioning) Reposition(true);
        Native.SetPropW(Handle, "WinMac.Dock.TaskViewEnabled", Settings.ShowInTaskView ? 1 : 0);
        taskViewOpen = Native.IsTaskViewOpen();
        // Notification-band HWNDs are not ordinary desktop input surfaces.
        // Use that layer only while Task View actually covers the desktop;
        // leaving it enabled permanently changes activation/click semantics.
        // Request the layer before the arrow key starts the shell animation.
        // A preview show event can arrive after Explorer has drawn its first frame.
        bool switchModifiers = !hidden && !manuallyHidden && fullscreenUnderlay == 0
            && !taskViewOpen && Native.GetAsyncKeyState(0x11) < 0
            && (Native.GetAsyncKeyState(0x5B) < 0 || Native.GetAsyncKeyState(0x5C) < 0);
        int taskViewBand = switchModifiers || (Settings.ShowInTaskView && taskViewOpen) || (Settings.KeepVisibleOnDesktop && desktopPeekActive) ? 4 : 1;
        RequestTaskViewBand(taskViewBand);
        if (taskViewOpen)
        {
            hideSince = revealSince = manualHideSince = null;
            if (!Settings.ShowInTaskView || manuallyHidden) HideDock(immediate: true);
            else if (hidden) ShowDock(restoreManualReservation: false);
            return;
        }
        if (KeepDesktopPeekVisible && !manuallyHidden)
        {
            hideSince = revealSince = manualHideSince = null;
            if (hidden) ShowDock(restoreManualReservation: false);
            return;
        }
        Native.GetCursorPos(out var cursor);
        var foreground = Native.GetForegroundWindow(); Native.GetWindowThreadProcessId(foreground, out var pid);
        bool own = pid == Environment.ProcessId;
        var active = own ? null : tracker.Describe(foreground) ?? DescribeFullscreenForeground(foreground);
        bool gapInteraction = UpdateGapInteraction(cursor);
        var triggerBounds = EdgeTriggerBounds;
        bool edge = monitor.Bounds.Contains(cursor.X, cursor.Y) && DockGeometry.AtEdge(triggerBounds, PositionEdge, cursor.X, cursor.Y, Settings.FloatingGap);
        bool inDock = !hidden && (HoverContains(cursor) || BouncingArtworkContains(cursor) || gapInteraction || (Settings.FullScreenEdgeTrigger && edge));
        bool fullscreen = active != null && !active.Minimized && active.Bounds.Left <= monitor.Bounds.Left && active.Bounds.Top <= monitor.Bounds.Top && active.Bounds.Right >= monitor.Bounds.Right && active.Bounds.Bottom >= monitor.Bounds.Bottom;
        bool interacting = inDock || popupCount > 0 || dragging || (own && (settingsWindow != null || keyboardFocus));
        nint allowedFullscreenWindow = fullscreen && CanRevealAboveFullscreen(active) ? foreground : 0;
        bool hideForFullscreen = VisibilityPolicy.HideForFullscreen(Settings, fullscreen, allowedFullscreenWindow != 0);
        bool enteringAllowedFullscreen = allowedFullscreenWindow != 0 && allowedFullscreenWindow != lastAllowedFullscreenWindow;
        lastAllowedFullscreenWindow = allowedFullscreenWindow;
        if (enteringAllowedFullscreen && hideForFullscreen)
        {
            hideSince = revealSince = manualHideSince = null;
            edgeActivation.Reset();
            HideDock(immediate: true);
            return;
        }
        if (fullscreen && allowedFullscreenWindow == 0 && hideForFullscreen)
        {
            hideSince = revealSince = manualHideSince = null;
            edgeActivation.Reset();
            HideDock(immediate: true);
            return;
        }
        bool genieHold = Environment.TickCount64 < genieRevealDeadline;
        bool attentionHold = !fullscreen && AttentionRequiresDock(foreground);
        if (genieHold || attentionHold)
        {
            hideSince = revealSince = manualHideSince = null;
            if (hidden) ShowDock(restoreManualReservation: false);
            return;
        }
        if ((DisplayHideMode == HideMode.EdgeToggle || startupWaiting)
            && (!manuallyHidden || Settings.ManualRevealBehavior != ManualRevealBehavior.Disabled))
        {
            if (EvaluateEdgeVisibility(cursor, edge, hideForFullscreen, interacting)) return;
        }
        if (manuallyHidden)
        {
            if (hidden && edge && Settings.ManualRevealBehavior != ManualRevealBehavior.Disabled)
            {
                revealSince ??= DateTime.UtcNow;
                if ((DateTime.UtcNow - revealSince.Value).TotalMilliseconds >= Settings.RevealDelayMs)
                    ShowDock(Settings.ManualRevealBehavior == ManualRevealBehavior.RestoreReservation);
            }
            else if (!hidden && !interacting && !edge)
            {
                manualHideSince ??= DateTime.UtcNow;
                if ((DateTime.UtcNow - manualHideSince.Value).TotalMilliseconds >= Settings.ManualOverlayHideDelayMs) HideDock();
            }
            else { revealSince = null; manualHideSince = null; }
            return;
        }
        if (hidden && edge)
        {
            revealSince ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - revealSince.Value).TotalMilliseconds >= Settings.RevealDelayMs) ShowDock();
            return;
        }
        revealSince = null;
        bool shouldHide = VisibilityPolicy.ShouldHide(DisplayHideMode, resting, active, interacting, hideForFullscreen, monitor.Bounds);
        if (own && popupCount > 0) shouldHide = false;
        if (shouldHide)
        {
            // Start the delay after the reveal animation has reached its resting pose.
            if (visibilitySliding && !hidden) { hideSince = null; return; }
            hideSince ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - hideSince.Value).TotalMilliseconds >= Settings.HideDelayMs) HideDock();
        }
        else { hideSince = null; if (hidden) ShowDock(); }
    }
    private void HideDock(bool immediate = false)
    {
        gapInput?.SetEnabled(false);
        manualHideSince = null;
        if (hidden) { if (immediate && visibilitySliding) { visibilityTo = 1; FinishVisibilityAnimation(); } return; }
        ResetMagnification(); hidden = true;
        AnimateVisibility(false, immediate);
    }
    // Edge previews after a shortcut hide can remain in the manual-hidden state.
    // That keeps the appbar released until an explicit keyboard/tray show restores it.
    private void ShowDock(bool restoreManualReservation = true)
    {
        SetFullscreenIdleActive(false);
        bool wasHidden = hidden;
        if (restoreManualReservation) manuallyHidden = false;
        hideSince = null; manualHideSince = null;
        hidden = false;
        if (wasHidden || visibilitySliding) AnimateVisibility(true); else { root.Opacity = 1; Reposition(true); }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct DockStyleChange { public uint OldStyle, NewStyle; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DockWindowPosition { public nint Window, InsertAfter; public int X, Y, Width, Height; public uint Flags; }
    private nint WindowMessage(nint hwnd, uint msg, nuint wp, nint lp, nuint id, nuint data)
    {
#if WINMAC_EXPERIMENTAL_MINIMIZE_ANIMATION
        if (genieLookupMessage != 0 && msg == genieLookupMessage)
            return unchecked((nint)genieTargets.GetValueOrDefault((uint)wp));
#endif
        if (msg == genieRevealMessage && genieRevealMessage != 0)
        {
            if (initialized && !closing && wp is > 0 and <= 5000)
            {
                genieRevealDeadline = Math.Max(genieRevealDeadline, Environment.TickCount64 + (long)wp);
                EvaluateVisibility();
            }
            return 0;
        }
        if (msg == 0x0084 && HasIconBounces && !hidden && !dragging && !rowAnimating && popupCount == 0)
        {
            var cursor = new Native.POINT { X = (short)(lp.ToInt64() & 0xffff), Y = (short)((lp.ToInt64() >> 16) & 0xffff) };
            if (!HoverContains(cursor) && !BouncingArtworkContains(cursor)) return -1;
        }
        // Reject shell state changes before DWM can minimize the icon surface.
        // Recovering after WM_SIZE is too late and exposes the background alone.
        if (!closing && msg == 0x007C && unchecked((int)wp) == -16 && lp != 0)
        {
            var change = Marshal.PtrToStructure<DockStyleChange>(lp);
            change.NewStyle &= ~(0x20000000u | 0x01000000u);
            Marshal.StructureToPtr(change, lp, false);
        }
        if (initialized && !closing && !positioning && !visibilitySliding && msg == 0x0046 && lp != 0)
        {
            var position = Marshal.PtrToStructure<DockWindowPosition>(lp);
            position.Flags = (position.Flags & ~0x0080u) | 0x0001u | 0x0002u;
            Marshal.StructureToPtr(position, lp, false);
        }
        // The dock is a fixed shell surface. Block every standard route that
        // can minimize, maximize, restore, move, or resize it, including
        // keyboard shortcuts and touchpad/window-manager gestures.
        if (msg == 0x0112 && ((uint)wp & 0xFFF0) is 0xF000 or 0xF010 or 0xF020 or 0xF030 or 0xF120)
        {
            DispatcherQueue.TryEnqueue(() => { if (!closing) Reposition(false); });
            return 0;
        }
        // Shell-wide minimize commands can bypass WM_SYSCOMMAND. Restore the
        // fixed dock immediately instead of leaving an empty compositor host.
        if (msg == 0x0005 && wp == 1)
        {
            DispatcherQueue.TryEnqueue(EnsureDockIsNotMinimized);
            return 0;
        }
        // WM_ACTIVATE supplies the window losing activation before WinUI
        // delivers pointer events. Unlike an out-of-context WinEvent hook,
        // this cannot arrive too late for the click that focused the dock.
        if (msg == 0x0006 && (wp & 0xffff) != 0)
        {
            
            tracker.RecordForeground(lp);
        }
        if (msg == shellMessage && wp == 5 && Settings.RedirectWindowAnimations && initialized && !closing && lp != 0 && Native.ReadShellInfo(lp, out var info))
        {
            var target = App.AnimationDock(info.Window, this).AnimationTarget(info.Window);
            if (target is { } rect)
            {
                var encoded = new Native.RECT(rect);
                // Some Windows 11 shell implementations exchange two packed
                // signed POINTS in the first two RECT fields.
                if (info.Rect.Right == 0 && info.Rect.Bottom == 0)
                { encoded.Left = (rect.Left & 0xffff) | (rect.Top << 16); encoded.Top = (rect.Right & 0xffff) | (rect.Bottom << 16); encoded.Right = 0; encoded.Bottom = 0; }
                if (Native.WriteShellRect(lp, encoded)) { animationRectRequests++; lastAnimationTarget = rect; return 1; }
            }
        }
        if (msg == 0x001C && wp == 0) DispatcherQueue.TryEnqueue(() => trayMenu?.Hide());
        if (msg == 0x0014 && Native.ClearCompositedClient(hwnd, (nint)wp)) return 1;
        if (msg == 0x031E) Native.ConfigureCompositedClient(hwnd);
        // Appbar work-area updates are layout changes, not icon theme changes.
        if (msg == 0x0219) DispatcherQueue.TryEnqueue(() => { if (!closing) _ = ScanUsbPins(); });
        if (msg == 0x001A && wp != 0x002F) DispatcherQueue.TryEnqueue(UpdateTheme);
        if (msg == 0x031A) DispatcherQueue.TryEnqueue(() => { renderedIconTheme = ""; UpdateTheme(); });
        if (msg == shellMessage && wp == 0x8006) DispatcherQueue.TryEnqueue(() => AttentionRequested(lp));
        if (msg == 0x0020 && internalDragId != null) { SetDragCursor(true); return 1; }
        if (msg == 0x0020 && preparingFolderFlyout != 0 && (lp.ToInt64() & 0xffff) == 1)
        {
            Native.SetCursor(Native.LoadCursor(0, (nint)32512));
            return 1;
        }
        if (msg == 0x0312) { HandleCommand("--toggle"); return 0; }
        if (msg == 0x0047 && initialized && !closing && !positioning && !visibilitySliding && Native.Bounds(Handle) != hostBounds)
            DispatcherQueue.TryEnqueue(() => { if (!closing && !positioning && !visibilitySliding && Native.Bounds(Handle) != hostBounds) Reposition(false); });
        if (msg == 0x0047 && initialized && !closing && requestedTaskViewBand != orderedSurfaceBand) DispatcherQueue.TryEnqueue(SyncSurfaceBandOrder);
        if (msg == explorerRestart) DispatcherQueue.TryEnqueue(() => { minimizedTabs.ExplorerRestarted(); appbar.Dispose(); Native.DeregisterShellHookWindow(Handle); Native.RegisterShellHookWindow(Handle); Reposition(true); Reconcile(); });
        else if (msg == 0x007E || msg == 0x02E0 || (msg == appbar.Callback && wp == 1)) DispatcherQueue.TryEnqueue(() => { if (!positioning) Reposition(true); });
        if (msg == 0x0021 && popupCount == 0) {  tracker.ObserveForeground(); return ((lp.ToInt64() >> 16) & 0xffff) == 0x0204 ? 1 : 3; } // Activate for a right-click menu; task clicks remain non-activating.
        return Native.DefSubclassProc(hwnd, msg, wp, lp);
    }
    private PixelRect? AnimationTarget(nint window, TaskWindow? knownTask = null)
    {
        var task = knownTask ?? tracker.Describe(window);
        int index = DockAnimationTarget.FindIndex(buttons.Select(b => b.Entry).ToArray(), window, MinimizedOnly || !Settings.CombinePinnedIconsWithRunningApplications ? null : task);
        var match = index >= 0 ? buttons[index] : default;
        if (match.Button == null || match.Button.ActualWidth <= 0) return task != null && (MinimizedOnly || Settings.GroupWindows) ? PendingMinimizeTarget(task) : null;
        if (!match.Button.IsLoaded || match.Button.XamlRoot != root.XamlRoot) return null;
        Windows.Foundation.Point point;
        try { point = match.Button.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()); }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            Log.Write($"Animation target unavailable for HWND {window:X}: {ex}");
            return null;
        }
        int x = (hidden ? resting.Left : hostBounds.Left) + DockGeometry.Pixels(point.X, scale), y = (hidden ? resting.Top : hostBounds.Top) + DockGeometry.Pixels(point.Y, scale);
        int size = DockGeometry.Pixels(ButtonSize, scale);
        // Hidden docks keep the same animation destination as their resting icons.
        if (!Vertical) y = resting.Top + Settings.DockMarginTop;
        else x = resting.Left + Settings.DockMarginLeft;
        x = Math.Clamp(x, resting.Left, Math.Max(resting.Left, resting.Right - size));
        y = Math.Clamp(y, resting.Top, Math.Max(resting.Top, resting.Bottom - size));
        return new(x, y, x + size, y + size);
    }
    private void TrackFlyout(FlyoutBase flyout, bool preserveMagnification = false)
    {
        if (flyout is MenuFlyout menu) StyleMenu(menu);
        flyout.Opening += (_, _) =>
        {
            if (openingFlyouts.Add(flyout)) popupCount++; StartFlyoutDismissWatch();
            if (flyout is MenuFlyout || preserveMagnification) { hoverMenuHeld = true; StopHoverRendering(); }
            else ResetMagnification();
        };
        flyout.Opened += (_, _) => UpdateOpenPopupBorders();
        flyout.Closed += (_, _) =>
        {
            if (openingFlyouts.Remove(flyout)) popupCount = Math.Max(0, popupCount - 1);
            if (popupCount == 0)
            {
                hoverMenuHeld = false;
                hoverClickHeld = false;
                if (Native.GetCursorPos(out var cursor) && visibleBounds.Contains(cursor.X, cursor.Y) && hoverWave != null)
                { hoverEngaged = true; StartHoverRendering(); }
                else ResetMagnification(immediate: false);
            }
            DispatcherQueue.TryEnqueue(Reconcile);
        };
    }
    private MenuFlyout BackgroundMenu(bool fromTray = false, Windows.Foundation.Point? pointerPosition = null)
    {
        var menu = new MenuFlyout(); TrackFlyout(menu);
        var addNewItem = new MenuFlyoutSubItem { Text = L.Text("Add new item"), Icon = Glyph("\uE710") };
        SubMenu(addNewItem, "File", () => PickItem(false));
        SubMenu(addNewItem, "Folder", () => PickItem(true));
        SubMenu(addNewItem, "Shortcut", ShowNewShortcut);
        int requestedSeparatorSlot = pointerPosition is { } point
            ? InsertionSlot(Along(root.TransformToVisual(strip).TransformPoint(point)), false)
            : Settings.Items.Count - 1;
        var separator = new MenuFlyoutItem
        {
            Text = L.Text("Separator"),
            IsEnabled = DockOrdering.SeparatorInsertionSlot(Settings.Items, requestedSeparatorSlot).HasValue
        };
        separator.Click += (_, _) => AddItem(new() { Kind = ItemKind.Separator, Name = "Separator" }, requestedSeparatorSlot);
        addNewItem.Items.Add(separator);
        SubMenu(addNewItem, "Spacer", () => AddItem(new() { Kind = ItemKind.Spacer, Name = "Spacer" }, backgroundMenuInsertionSlot ?? PinInsertionIndex()));
        addNewItem.Items.Add(new MenuFlyoutSeparator());
        var modules = new MenuFlyoutSubItem { Text = L.Text("Modules"), Icon = Glyph("\uE950") };
        var hasRecycleBin = Settings.Items.Any(item => item.Kind == ItemKind.RecycleBin);
        var hasDownloads = Settings.Items.Any(IsDownloads);
        var hasStartMenu = Settings.Items.Any(item => item.Kind == ItemKind.StartMenu);
        var downloads = new MenuFlyoutItem { Text = L.Text("Downloads"), IsEnabled = !hasDownloads, Icon = Glyph("\uE896") };
        downloads.Click += (_, _) => AddItem(new() { Kind = ItemKind.Folder, Name = "Downloads", Target = Native.Downloads(), Folder = new() { Sort = FolderSort.Modified, Descending = true } });
        modules.Items.Add(downloads);
        var recycleBin = new MenuFlyoutItem { Text = L.Text("Recycle Bin"), IsEnabled = !hasRecycleBin, Icon = Glyph("\uE74D") };
        recycleBin.Click += (_, _) => AddItem(new() { Kind = ItemKind.RecycleBin, Name = "Recycle Bin" });
        modules.Items.Add(recycleBin);
        var startMenu = new MenuFlyoutItem { Text = L.Text("Start Menu"), IsEnabled = !hasStartMenu, Icon = Glyph("\uE8FC") };
        startMenu.Click += (_, _) => AddItem(new() { Kind = ItemKind.StartMenu, Name = "Start Menu", CustomIcon = BundledIcons.Start });
        modules.Items.Add(startMenu);
        foreach (var module in new[] { (ItemKind.TaskView, "Task View", "\uE7C4"), (ItemKind.Search, "Search", "\uE721") })
        {
            var command = new MenuFlyoutItem { Text = L.Text(module.Item2), Icon = Glyph(module.Item3), IsEnabled = !Settings.Items.Any(i => i.Kind == module.Item1) };
            command.Click += (_, _) => AddItem(new() { Kind = module.Item1, Name = module.Item2 });
            modules.Items.Add(command);
        }
        addNewItem.Items.Add(modules);
        menu.Items.Add(addNewItem);
        var position = new MenuFlyoutSubItem { Text = L.Text("Dock position") };
        var choices = new List<(DockEdge Edge, ToggleMenuFlyoutItem Item)>();
        var alignChoices = new List<(DockAlignment Alignment, ToggleMenuFlyoutItem Item)>();
        DockEdge? pendingPosition = null;
        DockAlignment? pendingAlignment = null;
        var align = new MenuFlyoutSubItem { Text = L.Text("Align to") };
        foreach (var edge in PositionChoices)
        {
            var item = new ToggleMenuFlyoutItem { Text = edge.ToString(), IsChecked = PositionEdge == edge };
            item.Click += (_, _) => { pendingPosition = edge; RefreshPositionChoices(); };
            choices.Add((edge, item)); position.Items.Add(item);
        }
        position.Items.Add(new MenuFlyoutSeparator());
        position.Items.Add(align);
        foreach (var alignment in Enum.GetValues<DockAlignment>())
        {
            var item = new ToggleMenuFlyoutItem();
            item.Click += (_, _) => pendingAlignment = alignment;
            alignChoices.Add((alignment, item)); align.Items.Add(item);
        }
        void RefreshPositionChoices()
        {
            var edge = pendingPosition ?? PositionEdge;
            foreach (var choice in choices) choice.Item.IsChecked = choice.Edge == edge;
            foreach (var choice in alignChoices)
            {
                choice.Item.Text = edge is DockEdge.Bottom or DockEdge.Top
                    ? choice.Alignment switch { DockAlignment.Start => L.Text("Left"),DockAlignment.Center => L.Text("Center"),_ => L.Text("Right") }
                    : choice.Alignment switch { DockAlignment.Start => L.Text("Top"),DockAlignment.Center => L.Text("Center"),_ => L.Text("Bottom") };
                choice.Item.IsChecked = choice.Alignment == (pendingAlignment ?? PositionAlignment);
            }
        }
        menu.Opening += (_, _) => { pendingPosition = null; pendingAlignment = null; RefreshPositionChoices(); };
        // Apply after dismissal so moving the owner cannot displace an open menu.
        menu.Closed += (_, _) =>
        {
            if (closing || pendingPosition == null && pendingAlignment == null) return;
            if (pendingPosition is { } edge) PositionEdge = edge;
            if (pendingAlignment is { } alignment) PositionAlignment = alignment;
            ApplySettings();
        };
        menu.Items.Add(position);
        menu.Items.Add(new MenuFlyoutSeparator());
        if (!fromTray)
        {
            Menu(menu, DisplayHideMode == HideMode.AlwaysVisible ? "Enable hiding" : "Disable hiding", () =>
            {
                DisplayHideMode = DisplayHideMode == HideMode.AlwaysVisible ? HideMode.AfterDelay : HideMode.AlwaysVisible;
                previousHideMode = DisplayHideMode;
                edgeToggleHidden = hidden;
                edgeActivation.Reset();
                hideSince = revealSince = manualHideSince = null;
                if (DisplayHideMode == HideMode.AlwaysVisible)
                {
                    startupWaiting = false;
                    manuallyHidden = false;
                }
                Save();
                // Keep the current hover scene until TrackFlyout releases it smoothly.
                // Visibility changes use ShowDock/HideDock's normal slide animation.
                Reposition(true);
                EvaluateVisibility();
            });
            Menu(menu, DisplayMagnificationEnabled ? "Disable magnification" : "Enable magnification", () =>
            {
                DisplayMagnificationEnabled = !DisplayMagnificationEnabled;
                Settings.ShowIconHighlights = !DisplayMagnificationEnabled;
                ApplyMotionSettings();
            });
            ((MenuFlyoutItem)menu.Items[^1]).IsEnabled = !Settings.ReduceMotion;
            Menu(menu, Settings.LockIconPositions ? "Unlock items" : "Lock items", () =>
            {
                Settings.LockIconPositions = !Settings.LockIconPositions;
                // Drag permission is read live; rebuilding would snap the held hover wave.
                Save();
            });
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        AddDockSettingsMenu(menu, fromTray);
        if (fromTray || Settings.ShowDockSettingsInItemMenus) Menu(menu, "Exit", () => App.Dock?.Close(), "\uE711");
        return menu;
    }
    private MenuFlyout ItemMenu(DockEntry entry)
    {
        if (entry.Windows.Count > 0)
        {
            var members = entry.Windows.Select(w => tracker.Describe(w.Handle)).OfType<TaskWindow>().ToArray();
            entry = entry with { Window = members.FirstOrDefault(), Group = members };
        }
        if (!entry.IsPinned && entry.Windows.Count == 1 && entry.Window is { } additionalWindow
            && !ShellService.IsSystemSettings(entry.Item) && !ShellService.IsTaskManager(entry.Item)
            && Settings.Items.Any(pin => TaskReconciler.Matches(pin, additionalWindow)))
        {
            var windowMenu = new MenuFlyout();
            TrackFlyout(windowMenu);
            AddQuotedWindowAction(windowMenu, additionalWindow);
            Menu(windowMenu, "Close window", () => ShellService.Close(additionalWindow), "\uE624");
            return windowMenu;
        }
        bool terminal = ShellService.IsTerminal(entry.Item);
        bool singleton = ShellService.OnlyAlwaysOnTopOptions(entry.Item);
        if (entry.IsPinned || terminal || singleton)
        {
            var matching = ReadDockWindows().Where(w => TaskReconciler.Matches(entry.Item, w)).ToArray();
            if (entry.IsPinned || matching.Length > 0) entry = entry with { Window = matching.FirstOrDefault(), Group = matching };
        }
        if (IsFileExplorer(entry.Item))
        {
            // Explorer also owns the desktop. Only folder windows count as
            // running instances for this menu, including minimized windows.
            var windows = ReadDockWindows().Where(w => IsFileExplorer(new DockItem { ExecutablePath = w.ExecutablePath })
                && Native.Class(w.Handle) is "CabinetWClass" or "ExploreWClass").ToArray();
            entry = entry with { Window = windows.FirstOrDefault(), Group = windows };
        }
        var menu = new MenuFlyout(); TrackFlyout(menu);
        if (entry.Item.IsDownloadedPin)
        {
            Menu(menu, "Open", () => LaunchMenuItem(entry.Item), entry.Item.CapturePin switch { CapturePinKind.Recording => "\uE8B2", CapturePinKind.Screenshot => "\uE91B", _ => "\uE737" });
            AddFileActions(menu, entry.Item.Target, copyContents: entry.Item.CapturePin == CapturePinKind.Screenshot);
            if (entry.Item.CapturePin == CapturePinKind.None && FileClipboardContent.Target(entry.Item) != null)
                AddPinnedItemOptions(menu, entry.Item);
            var folderLabel = entry.Item.CapturePin switch { CapturePinKind.Recording => "Open Screen recordings folder", CapturePinKind.Screenshot => "Open Screenshots folder", _ => "Open Downloads" };
            Menu(menu, folderLabel, () => TryAction(() => ShellService.Open(entry.Item.CapturePin == CapturePinKind.None ? Native.Downloads() : Path.GetDirectoryName(entry.Item.Target)!)), "\uE838");
            Menu(menu, "Unpin from dock", () => { UnpinItem(entry.Item); }, "\uE77A");
            return menu;
        }
        if (entry.Item.Kind is ItemKind.Separator or ItemKind.Spacer)
        {
            if (entry.Item.Kind == ItemKind.Spacer)
            {
                Menu(menu, entry.Item.ExpandSpacer ? "Collapse spacer" : "Expand spacer", () =>
                {
                    entry.Item.ExpandSpacer = !entry.Item.ExpandSpacer;
                    Save();
                    Reposition(false);
                }, entry.Item.ExpandSpacer ? "\uE73F" : "\uE9E3",
                    font: entry.Item.ExpandSpacer ? null : new FontFamily("Segoe Fluent Icons"));
                void AddAdjacentSpacer(int offset)
                {
                    int index = Settings.Items.FindIndex(item => item.Id == entry.Item.Id);
                    if (index >= 0)
                        AddItem(new() { Kind = ItemKind.Spacer, Name = "Spacer" }, index + offset);
                }

                Menu(menu, Vertical ? "Add spacer above" : "Add spacer to the left", () => AddAdjacentSpacer(0), Vertical ? "\uE3B0" : "\uE3B1", font: xboxFont);
                Menu(menu, Vertical ? "Add spacer below" : "Add spacer to the right", () => AddAdjacentSpacer(1), Vertical ? "\uE3AF" : "\uE3B2", font: xboxFont);
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            Menu(menu, entry.Item.Kind == ItemKind.Spacer ? "Remove spacer" : "Remove separator", () => { UnpinItem(entry.Item); }, "\uE77A");
            AddDockSettingsMenu(menu);
            return menu;
        }
        var hasRunningWindow = entry.Window != null;
        bool systemSettings = ShellService.IsSystemSettings(entry.Item);
        bool edgeBrowser = ShellService.IsMicrosoftEdge(entry.Item);
        if (!edgeBrowser) AddAdditionalCommands(menu, entry.Item);
        bool administrator = ShellService.SupportsAdministratorLaunch(entry.Item) && entry.Item.Kind == ItemKind.Application && entry.Item.RunAsAdministrator;
        string openLabel = administrator ? "Open" : hasRunningWindow ? "Open new window" : "Open";
        string openGlyph = administrator ? "\uE7EF" : "\uE737";
        if (entry.Item.Kind == ItemKind.StartMenu) { openLabel = "Show Start Menu"; openGlyph = "\uE8FC"; }
        else if (entry.Item.Kind == ItemKind.RecycleBin) { openLabel = "Open Recycle Bin"; openGlyph = "\uE838"; }
        else if (entry.Item.Kind == ItemKind.Search) { openLabel = "Show Search"; openGlyph = "\uE721"; }
        else if (entry.Item.Kind == ItemKind.TaskView) { openLabel = "Show Task view"; openGlyph = "\uE7C4"; }
        else if (ShellService.IsMicrosoftEdge(entry.Item) && !hasRunningWindow) { openLabel = "Open Edge"; }
        else if (systemSettings) { openLabel = "Open System Settings"; openGlyph = "\uE713"; }
        else if (ShellService.IsTaskManager(entry.Item)) { openLabel = "Open Task Manager"; openGlyph = "\uF120"; }
        else if (ShellService.IsMicrosoftStore(entry.Item)) { openLabel = "Open Microsoft Store"; openGlyph = "\uEA04"; }
        else if (terminal) { openLabel = "Open Terminal"; openGlyph = administrator ? "\uE7EF" : "\uF1FD"; }
        else if (!hasRunningWindow && IsFileExplorer(entry.Item)) { openLabel = "Open File Explorer"; openGlyph = "\uEC50"; }
        if (singleton && entry.Windows.Any(w => !Native.IsIconic(w.Handle))) openLabel = "Minimize " + openLabel[5..];
        bool showWindowList = !systemSettings && !ShellService.IsTaskManager(entry.Item) && !ShellService.IsXbox(entry.Item);
        if (showWindowList && !entry.IsPinned && hasRunningWindow)
        {
            foreach (var window in entry.Windows) AddQuotedWindowAction(menu, window);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        else if (showWindowList && entry.IsPinned && entry.Windows.Count > 0)
        {
            foreach (var window in entry.Windows) MenuWindow(menu, window, () => ActivateWithGenie(window, false));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (edgeBrowser) AddAdditionalCommands(menu, entry.Item);
        if (entry.IsPinned || !hasRunningWindow || !showWindowList)
        {
            if (!hasRunningWindow && entry.Item.Kind == ItemKind.Folder)
            {
                var command = FolderOpenCommand(entry.Item, dockMenu: true);
                Menu(menu, command.Label, () => TryAction(() => { ShellService.Open(entry.Item.Target); BounceItem(entry.Item); }), command.Glyph);
            }
            else if (terminal && hasRunningWindow)
            {
                Menu(menu, "Open in new window", () => OpenTerminal(entry.Item, true), "\uE737");
                Menu(menu, "Open in new tab", () => OpenTerminal(entry.Item, false), "\uEC6C");
            }
            else if (ShellService.IsXbox(entry.Item)) AddXboxOpen(menu, entry);
            else if (singleton)
            {
                Menu(menu, openLabel, () => InvokeSingletonMenu(entry), openGlyph);
                if (ShellService.IsMicrosoftStore(entry.Item))
                {
                    var storeIcon = (FontIcon)((MenuFlyoutItem)menu.Items[^1]).Icon;
                    storeIcon.FontFamily = storeFont;
                    storeIcon.FontSize = 20;
                    storeIcon.IsTextScaleFactorEnabled = false;
                    storeIcon.UseLayoutRounding = true;
                }
            }
            else
            {
                Menu(menu, openLabel, () => LaunchMenuItem(entry.Item), openGlyph);
                if (terminal && !administrator && ((MenuFlyoutItem)menu.Items[^1]).Icon is FontIcon terminalIcon)
                {
                    terminalIcon.FontFamily = new FontFamily("ms-appx:///assets/fonts/SettingsIcons.ttf#Settings Fluent Icons");
                    terminalIcon.IsTextScaleFactorEnabled = false;
                }
            }
        }
        if (!entry.IsPinned && terminal && hasRunningWindow)
            Menu(menu, "Open in new tab", () => OpenTerminal(entry.Item, false), "\uEC6C");
        if (hasRunningWindow && IsFileExplorer(entry.Item))
            Menu(menu, "Open new tab", () => OpenExplorerTab(), "\uEC6C");
        if (ShellService.IsMicrosoftEdge(entry.Item))
        {
            if (HasEdgeWindow) Menu(menu, "Open new tab", () => OpenEdgeTab(entry.Item), "\uEC6C");
        }
        else if (entry.IsPinned && entry.Item.Kind == ItemKind.Application && !IsFileExplorer(entry.Item) && ShellService.SupportsAdministratorLaunch(entry.Item))
        {
            if (IsElevated) Menu(menu, "Run as a user", () => TryAction(() => ShellService.LaunchWithoutElevation(entry.Item)), "\uE7EE");
            else if (administrator) Menu(menu, "Open without elevation", () => TryAction(() => ShellService.LaunchWithoutElevation(entry.Item)), terminal ? "\uE756" : "\uE737");
            else Menu(menu, "Run as administrator", () => TryAction(() => ShellService.LaunchAsAdministrator(entry.Item)), "\uE7EF");
        }
        if (entry.Item.Kind == ItemKind.RecycleBin)
        {
            var empty = new MenuFlyoutItem { Text = L.Text("Empty Recycle Bin"), Icon = Glyph("\uE74D"), IsEnabled = !ShellService.IsEmptyingRecycleBin && ShellService.RecycleCount() > 0 };
            empty.Click += async (_, _) =>
            {
                try
                {
                    bool emptied = await ShellService.EmptyRecycleBinAsync(entry.Item.ConfirmRecycleBinEmpty);
                    if (closing) return;
                    if (emptied && entry.Item.PlayRecycleBinSounds)
                        ShellService.PlayRecycleSound(empty: true, entry.Item.RecycleSoundVolume(empty: true), entry.Item.RecycleEmptySoundPath);
                    UpdateRecycle();
                }
                catch (Exception ex)
                {
                    Log.Write(ex);
                    if (!closing) await Message("WinMac Dock", ex.Message);
                }
            };
            menu.Items.Add(empty);
        }
        if (entry.Item.IsAutoUsbPin)
            Menu(menu, "Eject", () => TryAction(() => ShellService.EjectDrive(entry.Item.Target)), "\uF847");
        bool permanentModule = IsFileExplorer(entry.Item);
        if (!entry.IsPinned) Menu(menu, "Pin to dock", () => AddItem(entry.Item with { Id = Guid.NewGuid().ToString("N"), ClickActions = null }, PinInsertionIndex()), "\uE718");
        if (entry.IsPinned)
        {
            if (hasRunningWindow)
                Menu(menu, "Unpin from dock", () => { UnpinItem(entry.Item); }, "\uE77A");
            if (hasRunningWindow)
            {
                if (!permanentModule) Menu(menu, "End task", () => ShellService.EndTask(entry.Window!), "\uF140");
                Menu(menu, "Close window", () => ShellService.Close(entry.Window!), "\uE624");
                menu.Items.Add(new MenuFlyoutSeparator());
                AddWindowOptions(menu, entry);
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            if (entry.Item.Kind == ItemKind.File)
                Menu(menu, entry.Item.ShowThumbnail || entry.Item.Folder.StackIcon ? "Show as icon" : "Show as thumbnail", () => { entry.Item.ShowThumbnail = !(entry.Item.ShowThumbnail || entry.Item.Folder.StackIcon); entry.Item.Folder.StackIcon = false; ApplySettings(); }, entry.Item.ShowThumbnail || entry.Item.Folder.StackIcon ? "\uE7C3" : "\uE91B");
            if (!hasRunningWindow)
            {
                Menu(menu, "Unpin from dock", () => { UnpinItem(entry.Item); }, "\uE77A");
                menu.Items.Add(new MenuFlyoutSeparator());
                if (entry.Item.Kind == ItemKind.Folder)
                {
                    AddDownloadsOptions(menu, entry.Item);
                    menu.Items.Add(new MenuFlyoutSeparator());
                }
                else if (HasPinnedItemOptions(entry.Item))
                {
                    AddPinnedItemOptions(menu, entry.Item);
                    menu.Items.Add(new MenuFlyoutSeparator());
                }
            }
            if (!entry.Item.IsAutoUsbPin)
                Menu(menu, "Properties", () => EditItem(entry.Item), "\uE90F");
        }
        else if (hasRunningWindow)
        {
            if (!permanentModule) Menu(menu, "End task", () => ShellService.EndTask(entry.Window!), "\uF140");
            Menu(menu, "Close window", () => ShellService.Close(entry.Window!), "\uE624");
            menu.Items.Add(new MenuFlyoutSeparator());
            AddWindowOptions(menu, entry);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (!hasRunningWindow && !entry.IsPinned) menu.Items.Add(new MenuFlyoutSeparator());
        if (Settings.ShowDockSettingsInItemMenus) AddDockSettingsMenu(menu);
        else while (menu.Items.LastOrDefault() is MenuFlyoutSeparator) menu.Items.RemoveAt(menu.Items.Count - 1);
        return menu;
    }
    internal static FolderView[] FolderViewChoices(DockItem item) => item.Kind == ItemKind.Folder && !item.IsAutoUsbPin
        ? [FolderView.Fan, FolderView.Grid, FolderView.List, FolderView.Menu]
        : [FolderView.Grid, FolderView.List, FolderView.Menu];

    internal static FontIcon Glyph(string glyph, double fontSize = 16) => new() { Glyph = glyph, FontSize = fontSize };
    internal void AddFileActions(MenuFlyout menu, string path, bool copyContents = false)
    {
        menu.Items.Add(new MenuFlyoutSeparator());
        Menu(menu, "Cut", () => TryAction(() => ShellService.CopyToClipboard(path, move: true)), "\uE8C6");
        Menu(menu, "Copy", () => TryAction(() => ShellService.CopyToClipboard(path, move: false)), "\uE8C8");
        if (copyContents && FileClipboardContent.Kind(path) != FileClipboardKind.None)
            menu.Items.Add(CopyFileContentCommand(path, screenshot: true));
        Menu(menu, "Delete", () => TryAction(() =>
        {
            ShellService.Recycle(Handle, new[] { path }, Settings.ConfirmContextMenuDelete);
        }), "\uE74D");
        menu.Items.Add(new MenuFlyoutSeparator());
    }

    private static void Menu(MenuFlyout flyout, string text, Action action, string? glyph = null, double glyphSize = 16, FontFamily? font = null)
    {
        var icon = glyph == null ? null : Glyph(glyph, glyphSize);
        if (icon != null && font != null) icon.FontFamily = font;
        var item = new MenuFlyoutItem { Text = L.Text(text), Icon = icon };
        item.Click += (_, _) => action();
        flyout.Items.Add(item);
    }
    private static void SubMenu(MenuFlyoutSubItem flyout, string text, Action action, string? glyph = null) { var item = new MenuFlyoutItem { Text = L.Text(text), Icon = glyph == null ? null : Glyph(glyph) }; item.Click += (_, _) => action(); flyout.Items.Add(item); }
    private void AddWindowOptions(MenuFlyout menu, DockEntry entry)
    {
        var options = new MenuFlyoutSubItem { Text = L.Text("Options") };
        if (entry.IsPinned && FileClipboardContent.Target(entry.Item) is { } contentPath)
            options.Items.Add(CopyFileContentCommand(contentPath));
        var windows = entry.Windows.Where(w => Native.IsWindow(w.Handle)).ToArray();
        if (ShellService.IsXbox(entry.Item) && windows.Length == 0) return;
        bool separateRunningItem = !entry.IsPinned && Settings.GroupWindows && !Settings.CombinePinnedIconsWithRunningApplications;
        var bulkWindows = separateRunningItem
            ? DockClickPolicy.Similar(entry, ReadDockWindows()).Where(w => Native.IsWindow(w.Handle)).ToArray()
            : windows;
        bool pinnedBulkOptions = entry.IsPinned && !ShellService.OnlyAlwaysOnTopOptions(entry.Item) && !ShellService.IsXbox(entry.Item);
        if (pinnedBulkOptions || (separateRunningItem && bulkWindows.Length > 1))
        {
            SubMenu(options, "Restore all windows", () => { foreach (var window in bulkWindows) ActivateWithGenie(window, false); });
            SubMenu(options, "Minimize all windows", () => { foreach (var window in bulkWindows) ActivateWithGenie(window, true); });
            if (bulkWindows.Length > 0)
                SubMenu(options, "Close all windows", () => { foreach (var window in bulkWindows.Where(w => Native.IsWindow(w.Handle))) ShellService.Close(window); });
            options.Items.Add(new MenuFlyoutSeparator());
        }
        bool IsTopmost(TaskWindow window) => (Native.GetWindowLongPtrW(window.Handle, -20).ToInt64() & 8) != 0;
        var alwaysOnTop = new ToggleMenuFlyoutItem
        {
            Text = L.Text("Always on top"),
            IsEnabled = windows.Length > 0,
            IsChecked = windows.Length > 0 && windows.All(IsTopmost)
        };
        alwaysOnTop.Click += (_, _) => TryAction(() =>
        {
            bool enabled = alwaysOnTop.IsChecked;
            foreach (var window in windows.Where(w => Native.IsWindow(w.Handle)))
                Native.SetWindowPos(window.Handle, enabled ? (nint)(-1) : (nint)(-2), 0, 0, 0, 0, 0x13);
            alwaysOnTop.IsChecked = windows.Any(w => Native.IsWindow(w.Handle))
                && windows.Where(w => Native.IsWindow(w.Handle)).All(IsTopmost);
        });
        options.Items.Add(alwaysOnTop);
        if (IsFileExplorer(entry.Item))
            SubMenu(options, "File Explorer options", () => TryAction(() => ShellService.Open("shell:::{6DFD7C5C-2451-11d3-A299-00C04F8EF6AF}")));
        if (!IsFileExplorer(entry.Item) && !ShellService.OnlyAlwaysOnTopOptions(entry.Item) && !ShellService.IsTerminal(entry.Item) && !ShellService.IsXbox(entry.Item))
            SubMenu(options, "Open file location", () => ShellService.ShowInExplorer(entry.Window!));
        menu.Items.Add(options);
    }
    private void AddPinnedItemOptions(MenuFlyout menu, DockItem item)
    {
        var options = new MenuFlyoutSubItem { Text = L.Text("Options") };
        SubMenu(options, "Open file location", () => ShellService.ShowInExplorer(item));
        if (FileClipboardContent.Target(item) is { } path)
            options.Items.Add(CopyFileContentCommand(path));
        menu.Items.Add(options);
    }
    private void AddDownloadsOptions(MenuFlyout menu, DockItem item)
    {
        var options = new MenuFlyoutSubItem { Text = L.Text("Options") };
        if (IsDownloads(item) && Settings.Items.Any(i => i.IsDownloadedPin && i.CapturePin == CapturePinKind.None))
            Menu(menu, "Unpin downloaded files", () =>
            {
                Settings.Items.RemoveAll(i => i.IsDownloadedPin && i.CapturePin == CapturePinKind.None);
                Save(); Reconcile();
            }, "\uE77A");
        bool stack = item.ShowThumbnail || item.Folder.StackIcon;
        options.Items.Add(new MenuFlyoutItem { Text = L.Text("Sort by"), IsEnabled = false });
        foreach (var sort in new[] { FolderSort.Name, FolderSort.Size, FolderSort.Modified, FolderSort.Created, FolderSort.Type })
        {
            string label = sort switch { FolderSort.Modified => "Date modified", FolderSort.Created => "Date created", _ => sort.ToString() };
            var choice = new ToggleMenuFlyoutItem { Text = L.Text(label), IsChecked = item.Folder.Sort == sort };
            choice.Click += (_, _) => { item.Folder.Sort = sort; Save(); };
            options.Items.Add(choice);
        }
        options.Items.Add(new MenuFlyoutSeparator());
        options.Items.Add(new MenuFlyoutItem { Text = L.Text("Show content as"), IsEnabled = false });
        foreach (var view in FolderViewChoices(item))
        {
            var choice = new ToggleMenuFlyoutItem { Text = L.Text(view.ToString()), IsChecked = item.Folder.View == view };
            choice.Click += (_, _) => { item.Folder.View = view; Save(); PulseItem(item); };
            options.Items.Add(choice);
        }
        if (!item.IsAutoUsbPin)
        {
            options.Items.Add(new MenuFlyoutSeparator());
            options.Items.Add(new MenuFlyoutItem { Text = L.Text("Display as"), IsEnabled = false });
            var displayFolder = new ToggleMenuFlyoutItem { Text = L.Text("Folder"), IsChecked = !stack };
            displayFolder.Click += (_, _) => { item.ShowThumbnail = false; item.Folder.StackIcon = false; _ = ApplyDownloadsDisplayAfterDismissal(item); };
            var displayStack = new ToggleMenuFlyoutItem { Text = L.Text("Stack"), IsChecked = stack };
            displayStack.Click += (_, _) => { item.ShowThumbnail = true; item.Folder.StackIcon = false; _ = ApplyDownloadsDisplayAfterDismissal(item); };
            options.Items.Add(displayFolder); options.Items.Add(displayStack);
        }
        menu.Items.Add(options);
    }
    private async Task ApplyDownloadsDisplayAfterDismissal(DockItem item)
    {
        Save();
        // Reconcile preserves the active row and hover geometry; a full settings
        // rebuild snaps the dock back to its resting frame.
        while (!closing && popupCount > 0) await Task.Delay(16);
        if (closing) return;
        folderPreviewCache.Remove(item.Id);
        Reconcile();
        while (!closing && (rowAnimating || rowStaging || rowFinishing)) await Task.Delay(16);
        if (!closing) PulseItem(item);
    }
    private void PulseItem(DockItem item)
    {
        var button = buttons.FirstOrDefault(b => b.Entry.Item.Id == item.Id);
        if (button.Icon != null) PulseActivatedItem(button.Icon);
    }
    private void BounceItem(DockItem item)
    {
        var button = buttons.FirstOrDefault(b => b.Entry.Item.Id == item.Id);
        if (button.Icon != null) Bounce(button.Icon);
    }
    private void OpenExplorerTab()
    {
        var windows = ReadDockWindows().Where(w =>
            IsFileExplorer(new DockItem { ExecutablePath = w.ExecutablePath })
            && Native.Class(w.Handle) is "CabinetWClass" or "ExploreWClass");
        var target = tracker.MostRecentlyUsed(windows).FirstOrDefault();
        if (target == null) return;
        TryAction(() =>
        {
            var tab = Native.FindWindowExW(target.Handle, 0, "ShellTabWindowClass", null);
            if (tab == 0) throw new InvalidOperationException("This File Explorer window does not support tabs.");
            ActivateWithGenie(target, false);
            // Address the selected Explorer tab directly, without sending
            // keyboard input to whichever application currently has focus.
            if (!Native.PostMessage(tab, 0x0111, 0xA21B, 0))
                throw new InvalidOperationException("File Explorer could not open a new tab.");
        });
    }
    private static bool HasPinnedItemOptions(DockItem item)
    {
        if (item.Kind is ItemKind.RecycleBin or ItemKind.StartMenu or ItemKind.TaskView or ItemKind.Search || IsFileExplorer(item) || ShellService.OnlyAlwaysOnTopOptions(item) || ShellService.IsTerminal(item) || ShellService.IsXbox(item)) return false;
        return !IsDownloads(item);
    }
    internal static bool IsFileExplorer(DockItem item) =>
        string.Equals(Path.GetFileName(item.ExecutablePath), "explorer.exe", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Path.GetFileName(item.Target), "explorer.exe", StringComparison.OrdinalIgnoreCase)
        || string.Equals(item.AppUserModelId, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase);
    private static bool IsDrivePin(DockItem item) =>
        item.Kind == ItemKind.Folder && Path.IsPathFullyQualified(item.Target)
        && Path.GetPathRoot(item.Target) is { Length: 3 } root && root[1] == ':'
        && string.Equals(item.Target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root[..2], StringComparison.OrdinalIgnoreCase);

    internal static (string Label, string Glyph) FolderOpenCommand(DockItem item, bool dockMenu = false)
    {
        if (IsDrivePin(item))
        {
            string root = item.Target[..2] + "\\";
            var kind = item.AttachedDriveKind;
            if (!item.IsAutoUsbPin && !TryReadAttachedVolume(root, out kind))
            {
                var driveType = new DriveInfo(root).DriveType;
                if (driveType == DriveType.Network) return ("Open disk", "\uE839");
                if (driveType == DriveType.CDRom) kind = AttachedDriveKind.Optical;
            }

            return ("Open disk", kind switch
            {
                AttachedDriveKind.UsbFlashDrive => "\uE88E",
                AttachedDriveKind.MemoryCard => "\uE7F1",
                AttachedDriveKind.Optical => "\uE958",
                _ => "\uEDA2"
            });
        }

        if (IsDownloads(item)) return ("Open Downloads", "\uE838");
        return dockMenu ? ("Open", "\uEC50") : ("Open folder", "\uED25");
    }

    internal static string FolderHeading(DockItem item)
    {
        if (!IsDrivePin(item)) return item.Name;
        if (item.IsAutoUsbPin && !string.IsNullOrWhiteSpace(item.Name)) return item.Name;

        string driveLetter = item.Target[..2].ToUpperInvariant();
        string label = "";
        try { label = new DriveInfo(driveLetter).VolumeLabel; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return $"{(string.IsNullOrWhiteSpace(label) ? "Local Disk" : label)} ({driveLetter})";
    }

    internal static bool IsDownloads(DockItem item)
    {
        if (item.Kind != ItemKind.Folder) return false;
        if (string.Equals(item.Name, "Downloads", StringComparison.OrdinalIgnoreCase)) return true;
        try { return string.Equals(Path.GetFullPath(item.Target), Path.GetFullPath(Native.Downloads()), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(item.Name, "Downloads", StringComparison.OrdinalIgnoreCase); }
    }
    private void MenuWindow(MenuFlyout flyout, TaskWindow window, Action action)
    {
        var icon = new ImageIcon();
        var item = new MenuFlyoutItem { Text = window.Title, Icon = icon };
        item.MaxWidth = Math.Min(560, AvailablePopupWidth);
        TextBlock? titleBlock = null;
        static TextBlock? FindTitle(DependencyObject parent, string title)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is TextBlock text && text.Text == title) return text;
                if (FindTitle(child, title) is { } nested) return nested;
            }
            return null;
        }
        void UpdateTooltip() => ToolTipService.SetToolTip(item, titleBlock?.IsTextTrimmed == true ? window.Title : null);
        item.Loaded += (_, _) =>
        {
            titleBlock = FindTitle(item, window.Title);
            if (titleBlock == null) return;
            titleBlock.TextWrapping = TextWrapping.NoWrap;
            titleBlock.MaxLines = 1;
            titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            UpdateTooltip();
        };
        item.LayoutUpdated += (_, _) => UpdateTooltip();
        item.Click += (_, _) => action(); flyout.Items.Add(item);
        LoadMenuWindowIcon(icon, window);
    }
    private async void LoadMenuWindowIcon(ImageIcon icon, TaskWindow window)
    {
        Microsoft.UI.Xaml.Media.ImageSource? source = null;
        if (IsFileExplorer(new DockItem { ExecutablePath = window.ExecutablePath }))
        {
            var locations = await ExplorerMenuFolders();
            if (locations.TryGetValue(window.Handle, out var folder))
                source = await IconService.Load(folder, requestedPixels: IconPixels);
        }
        source ??= await IconService.LoadWindowIcon(window.Handle, IconPixels);
        if (source != null && Settings.ShowMenuGlyphs) icon.Source = source;
    }
    public void StyleMenu(MenuFlyout menu)
    {
        var style = new Style(typeof(MenuFlyoutPresenter));
        style.Setters.Add(new Setter(MenuFlyoutPresenter.IsDefaultShadowEnabledProperty, Settings.ShowFlyoutShadows));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, Math.Min(560d, AvailablePopupWidth)));
        menu.MenuFlyoutPresenterStyle = style;
        // Keep assigned icons for the next opening so the preference can hide
        // them without discarding future menu-icon assignments.
        var assigned = new Dictionary<MenuFlyoutItem, IconElement?>();
        var assignedSubItems = new Dictionary<MenuFlyoutSubItem, IconElement?>();
        menu.Opening += (_, _) =>
        {
            foreach (var item in MenuItems(menu.Items))
            {
                if (!assigned.ContainsKey(item)) assigned[item] = item.Icon;
                item.Icon = Settings.ShowMenuGlyphs ? assigned[item] : null;
            }
            foreach (var item in MenuSubItems(menu.Items))
            {
                if (!assignedSubItems.ContainsKey(item)) assignedSubItems[item] = item.Icon;
                item.Icon = Settings.ShowMenuGlyphs ? assignedSubItems[item] : null;
            }
            bool hasIcons = MenuItems(menu.Items).Any(i => i.Icon != null) || MenuSubItems(menu.Items).Any(i => i.Icon != null);
            foreach (var item in menu.Items)
            {
                if (!hasIcons)
                {
                    item.Resources["MenuFlyoutItemPlaceholderThemeThickness"] = new Thickness(0);
                    item.Resources["MenuFlyoutItemDoublePlaceholderThemeThickness"] = new Thickness(0);
                }
                else
                {
                    item.Resources.Remove("MenuFlyoutItemPlaceholderThemeThickness");
                    item.Resources.Remove("MenuFlyoutItemDoublePlaceholderThemeThickness");
                }
            }
        };
    }
    private static IEnumerable<MenuFlyoutItem> MenuItems(IList<MenuFlyoutItemBase> items)
    {
        foreach (var item in items)
        {
            if (item is MenuFlyoutItem menuItem) yield return menuItem;
            if (item is MenuFlyoutSubItem subItem)
                foreach (var nested in MenuItems(subItem.Items)) yield return nested;
        }
    }
    private static IEnumerable<MenuFlyoutSubItem> MenuSubItems(IList<MenuFlyoutItemBase> items)
    {
        foreach (var item in items.OfType<MenuFlyoutSubItem>())
        {
            yield return item;
            foreach (var nested in MenuSubItems(item.Items)) yield return nested;
        }
    }
    private void OpenWindows(DockEntry entry, FrameworkElement anchor)
    {
        var menu = new MenuFlyout(); TrackFlyout(menu);
        foreach (var window in entry.Windows.Select(w => tracker.Describe(w.Handle)).OfType<TaskWindow>()) MenuWindow(menu, window, () => ActivateWithGenie(window, false));
        ShowDockFlyout(menu, anchor);
    }
    private int folderOpenVersion;
    private int preparingFolderFlyout;
    private async void OpenFolder(DockItem item, FrameworkElement anchor)
    {
        int version = ++folderOpenVersion;
        if (item.Folder.View == FolderView.Menu) { ShowDockFlyout(CreateFolderMenu(item), anchor); return; }
        var flyout = new Flyout { Placement = PopupPlacement, ShouldConstrainToRootBounds = false };
        var pane = new FolderPane(item, this, () => flyout.Hide());
        preparingFolderFlyout = version;
        if (Native.GetCursorPos(out var cursor) && visibleBounds.Contains(cursor.X, cursor.Y))
            Native.SetCursor(Native.LoadCursor(0, (nint)32512));
        try { await pane.PrepareAsync(); }
        catch (Exception ex) { pane.Dispose(); Log.Write(ex); return; }
        finally { if (preparingFolderFlyout == version) preparingFolderFlyout = 0; }
        if (closing || version != folderOpenVersion || anchor.XamlRoot == null) { pane.Dispose(); return; }
        TrackFlyout(flyout, preserveMagnification: true);
        if (item.ShowThumbnail || item.Folder.StackIcon)
        {
            flyout.Opened += (_, _) =>
            {
                expandedFan = flyout;
                expandedFanItem = item.Id;
                if (pane.IsFan || !Motion || !Settings.AnimateFolderFlyoutOpening) UpdateFanStack(item, Motion && Settings.AnimateFolderFlyoutOpening);

            };
            flyout.Closed += (_, _) =>
            {
                if (expandedFan != flyout) return;
                expandedFan = null;
                expandedFanItem = null;
                UpdateFanStack(item);
            };
        }
        if (pane.IsFan)
        {
            var presenter = new Style(typeof(FlyoutPresenter));
            presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            presenter.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            presenter.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            presenter.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
            presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, AvailablePopupWidth));
            presenter.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, AvailableFolderPopupHeight));
            presenter.Setters.Add(new Setter(FlyoutPresenter.IsDefaultShadowEnabledProperty, false));
            presenter.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="FlyoutPresenter">
                    <ContentPresenter Content="{TemplateBinding Content}"/>
                </ControlTemplate>
                """)));
            flyout.FlyoutPresenterStyle = presenter;
            flyout.AreOpenCloseAnimationsEnabled = false;
            flyout.Content = pane;
            bool exiting = false, allowClose = false;
            pane.IsHitTestVisible = false;
            flyout.Opened += async (_, _) =>
            {
                if (Motion && Settings.AnimateFolderFlyoutOpening)
                    await Task.Delay(pane.AnimateFan(anchor));
                if (!exiting && flyout.IsOpen) pane.IsHitTestVisible = true;
            };
            flyout.Closing += async (_, args) =>
            {
                if (allowClose || closing || !Motion || !Settings.AnimateFolderFlyoutClosing || !anchor.IsLoaded || !pane.IsLoaded) return;
                args.Cancel = true;
                if (exiting) return;
                exiting = true;
                pane.IsHitTestVisible = false;
                int duration = pane.AnimateFan(anchor, reverse: true);
                await Task.Delay(duration);
                allowClose = true;
                if (flyout.IsOpen) flyout.Hide();
            };
            if (Vertical) AlignFolderFlyout(flyout, pane, anchor);
            flyout.Closed += (_, _) => { flyout.Content = null; pane.Dispose(); };
            var origin = anchor.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point());
            double iconCenter = origin.X + anchor.ActualWidth / 2;
            ShowDockFlyout(flyout, anchor, Vertical || !double.IsFinite(pane.Width) ? null : new Windows.Foundation.Point(iconCenter + pane.Width / 2 - pane.FanAnchorX, 0));
            return;
        }
        var folderBackdrop = new DockBackdrop();
        folderBackdrop.Apply(Settings, root.RequestedTheme, accessibility.HighContrast, uiSettings.AdvancedEffectsEnabled, uiSettings.GetColorValue(UIColorType.Background));
        flyout.SystemBackdrop = folderBackdrop;
        flyout.Closed += (_, _) => { flyout.SystemBackdrop = null; folderBackdrop.Dispose(); };
        var style = new Style(typeof(FlyoutPresenter)); style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, AvailablePopupWidth + 50)); style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, item.Folder.View == FolderView.Grid ? AvailableGridPopupHeight + 2 : AvailableFolderPopupHeight + 32)); style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0))); style.Setters.Add(new Setter(FlyoutPresenter.IsDefaultShadowEnabledProperty, Settings.ShowFlyoutShadows)); flyout.FlyoutPresenterStyle = style;
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, popupBorderBrush));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        // Hide presenter artwork until the native backdrop clip is initialized.
        if (Motion && Settings.AnimateFolderFlyoutOpening) style.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        flyout.Content = pane;
        AlignFolderFlyout(flyout, pane, anchor);
        AnimateFolderFlyout(flyout, pane, returning => UpdateFanStack(item, lift: true, returning: returning));
        flyout.Closed += (_, _) =>
        {
            flyout.Content = null;
            pane.Dispose();
        };
        ShowDockFlyout(flyout, anchor);
    }
    internal MenuFlyout CreateFolderMenu(DockItem item)
    {
        var menu = new MenuFlyout(); TrackFlyout(menu);
        if (item.Folder.HideFolderNameInGrid != true)
        {
            var command = FolderOpenCommand(item);
            var openFolder = new MenuFlyoutItem { Text = command.Label, Icon = Glyph(command.Glyph) };
            openFolder.Click += (_, _) => TryAction(() => ShellService.Open(item.Target));
            menu.Items.Add(openFolder);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        try
        {
            var files = Directory.EnumerateFileSystemEntries(item.Target).Select(p => new FileInfo(p));
            if (item.Folder.FilesOnly) files = files.Where(p => !Directory.Exists(p.FullName));
            files = item.Folder.Sort switch
            {
                FolderSort.Size => files.OrderBy(p => p.Exists ? p.Length : 0),
                FolderSort.Created => files.OrderBy(p => p.CreationTimeUtc),
                FolderSort.Modified => files.OrderBy(p => p.LastWriteTimeUtc),
                FolderSort.Type => files.OrderBy(p => p.Extension, StringComparer.CurrentCultureIgnoreCase),
                _ => files.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            };
            if (item.Folder.Descending) files = files.Reverse();
            var visibleFiles = IsDownloads(item)
                ? item.Folder.Descending ? files.Take(25) : files.TakeLast(25)
                : files;
            foreach (var file in visibleFiles)
            {
                var path = file.FullName;
                var icon = new ImageIcon();
                var row = new FolderEntry(path, file.Name, Directory.Exists(path), default, default, file.Extension);
                string label = row.DisplayName(Settings.ShowFileExtensionsInTooltips);
                if (label.Length > 48) label = label[..45].TrimEnd() + "...";
                var entry = new MenuFlyoutItem { Text = label, Icon = icon };
                entry.Click += (_, _) => TryAction(() => ShellService.Open(path));
                var actions = new MenuFlyout();
                StyleMenu(actions);
                Menu(actions, "Open", () => TryAction(() => ShellService.Open(path)), row.IsFolder ? "\uE8DA" : "\uE8E5");
                AddFileActions(actions, path);
                Menu(actions, IsDownloads(item) ? "Open Downloads" : "Open containing folder",
                    () => TryAction(() => ShellService.Open(item.Target)), "\uE838");
                entry.ContextFlyout = actions;
                menu.Items.Add(entry);
                ShellTooltips.Attach(entry, path);
                _ = LoadFolderMenuIcon(icon, path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write(ex); }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = L.Text("No items to show"), IsEnabled = false });
        if (IsDownloads(item) && !item.Folder.Descending && menu.Items.LastOrDefault() is MenuFlyoutItem last)
            menu.Opened += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (last.IsLoaded) last.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 1, AnimationDesired = false });
            });
        return menu;
    }
    private async Task LoadFolderMenuIcon(ImageIcon icon, string path)
    {
        icon.Source = await IconService.LoadFlyout(path, thumbnail: false, requestedPixels: IconPixels);
    }
    private async void PickItem(bool folder)
    {
        try
        {
            if (folder) { var result = DockFileDialog.PickFolder(Handle); if (result != null) AddItem(ShellService.FromPath(result)); }
            else { var result = DockFileDialog.PickFile(Handle); if (result != null) AddItem(ShellService.FromPath(result)); }
        }
        catch (Exception ex) { await Message("Cannot add item", ex.Message); }
    }
    private int InsertionSlot(double x, bool showMarker)
    {
        var pins = strip.Children.OfType<FrameworkElement>().Where(child => child.Tag is DockEntry { IsPinned: true }).ToList();
        var next = pins.FindIndex(child => x < Along(child.TransformToVisual(strip).TransformPoint(Vertical ? new Windows.Foundation.Point(0, child.ActualHeight / 2) : new Windows.Foundation.Point(child.ActualWidth / 2, 0))));
        var slot = next < 0 ? Settings.Items.Count : Settings.Items.FindIndex(item => item.Id == ((DockEntry)pins[next].Tag).Item.Id);
        if (showMarker)
        {
            double markerX;
            if (pins.Count == 0) markerX = Vertical ? strip.Padding.Top : strip.Padding.Left;
            else if (next == 0) markerX = Along(pins[0].TransformToVisual(strip).TransformPoint(new Windows.Foundation.Point())) - 3;
            else
            {
                var previous = pins[next < 0 ? pins.Count - 1 : next - 1];
                var right = Along(previous.TransformToVisual(strip).TransformPoint(Vertical ? new Windows.Foundation.Point(0, previous.ActualHeight) : new Windows.Foundation.Point(previous.ActualWidth, 0)));
                markerX = next < 0 ? right + 3 : (right + Along(pins[next].TransformToVisual(strip).TransformPoint(new Windows.Foundation.Point()))) / 2;
            }
            var rootX = Along(strip.TransformToVisual(root).TransformPoint(Vertical ? new Windows.Foundation.Point(0, markerX) : new Windows.Foundation.Point(markerX, 0)));
            insertionMarker.HorizontalAlignment = HorizontalAlignment.Left; insertionMarker.VerticalAlignment = VerticalAlignment.Top;
            insertionMarker.Width = Vertical ? DisplayIconSize + 4 : 3;
            insertionMarker.Height = Vertical ? 3 : DisplayIconSize + 4;
            insertionMarker.Margin = Vertical ? new Thickness(6, Math.Clamp(rootX - 1.5, 0, Math.Max(0, root.ActualHeight - 3)), 0, 0) : new Thickness(Math.Clamp(rootX - 1.5, 0, Math.Max(0, root.ActualWidth - 3)), 6, 0, 0);
            insertionMarker.Visibility = Visibility.Visible;
        }
        return slot;
    }
    private void DockDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            var data = DragDataAccess.Read(e);
            dragging = true; ResetMagnification();
            bool internalItem = data.Properties.ContainsKey("WinMacItemId");
            bool recycle = sender is FrameworkElement { Tag: DockEntry entry } && entry.Item.Kind == ItemKind.RecycleBin;
            e.AcceptedOperation = internalItem ? (!CanMoveIcons ? DataPackageOperation.None : DataPackageOperation.Move)
                : data.Contains(StandardDataFormats.StorageItems) && (!Settings.LockIconPositions || recycle) ? DataPackageOperation.Copy : DataPackageOperation.None;
            if (e.AcceptedOperation != DataPackageOperation.None && (internalItem || !recycle)) { insertionMarker.Visibility = Visibility.Collapsed; InsertionSlot(Along(e.GetPosition(strip)), false); }
            else insertionMarker.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            insertionMarker.Visibility = Visibility.Collapsed;
            if (internalDragId == null) dragging = false;
            DragDataAccess.LogFailure(ex);
        }
    }
    private async void DockDrop(object sender, DragEventArgs e) { e.Handled = true; await DropOn(null, e); }
    private async Task DropOn(DockItem? target, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var data = DragDataAccess.Read(e);
            if (data.Properties.TryGetValue("WinMacItemId", out var raw))
            {
                if (DockOrdering.Move(Settings, raw?.ToString() ?? "", InsertionSlot(Along(e.GetPosition(strip)), false), Native.GetAsyncKeyState(0x12) < 0)) Save();
            }
            else if (data.Contains(StandardDataFormats.StorageItems))
            {
                if (Settings.LockIconPositions && target?.Kind != ItemKind.RecycleBin) return;
                var at = InsertionSlot(Along(e.GetPosition(strip)), false);
                var rows = await data.GetStorageItemsAsync();
                if (target?.Kind == ItemKind.RecycleBin)
                {
                    bool recycled = rows.Count > 0 && ShellService.Recycle(Handle, rows.Select(x => x.Path));
                    if (recycled && target.PlayRecycleBinSounds)
                        ShellService.PlayRecycleSound(empty: false, target.RecycleSoundVolume(empty: false), target.RecycleDropSoundPath);
                    UpdateRecycle();
                    if (recycled)
                    {
                        var bin = buttons.FirstOrDefault(b => b.Entry.Item.Id == target.Id);
                        if (bin.Icon != null) PulseActivatedItem(bin.Icon);
                    }
                }
                else { foreach (var row in rows) AddItem(ShellService.FromPath(row.Path), at++); }
            }
        }
        catch (Exception ex) { await Message("Drop could not be completed", ex.Message); }
        finally { insertionMarker.Visibility = Visibility.Collapsed; deferral.Complete(); if (internalDragId == null) { dragging = false; Reconcile(); } }
    }
    public void ShowSettings()
    {
        (App.Dock ?? this).ShowSettingsForDisplay(DisplayIdentity);
    }
    private void ShowSettingsForDisplay(string identity)
    {
        if (settingsWindow != null)
        {
            settingsWindow.SelectPlacementDisplay(identity);
             settingsWindow.Activate();
            return;
        }
        settingsWindow = new SettingsWindow(this, identity);
        tracker.OwnTaskWindow = WinRT.Interop.WindowNative.GetWindowHandle(settingsWindow);
        settingsWindow.Closed += (_, _) => { tracker.OwnTaskWindow = 0; settingsWindow = null; Reconcile(); };
         settingsWindow.Activate(); Reconcile();
    }
    private void ShowAppPicker() { if (MonitorOverride != null) { App.Dock?.ShowAppPicker(); return; } ShowSettings(); settingsWindow!.ShowApps(); }
    internal void ShowAdvancedItem(string key)
    {
        var owner = App.Dock ?? this;
        owner.ShowSettingsForDisplay(DisplayIdentity);
        owner.settingsWindow!.ShowAdvancedItem(key);
    }
    internal ItemPropertiesWindow EditItem(DockItem item, string? key = null)
    {
        key ??= SettingsWindow.AdvancedKey(item) ?? (item.Kind switch { ItemKind.StartMenu => "start", ItemKind.TaskView => "taskview", ItemKind.Search => "search", _ => null });
        string id = key ?? item.Id;
        if (propertyEditors.TryGetValue(id, out var existing))
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(existing);
            if (Native.IsIconic(handle)) Native.ShowWindow(handle, 9);
            existing.Activate();
            Native.SetForegroundWindow(handle);
            return existing;
        }
        var editor = new ItemPropertiesWindow(this, item, key);
        propertyEditors[id] = editor;
        editor.Closed += (_, _) => propertyEditors.Remove(id);
        editor.Activate();
        return editor;
    }
    public void TryAction(Action action)
    {
        try { action(); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
        catch (Exception ex) { Log.Write(ex); _ = Message("WinMac Dock", ex.Message); }
    }
    public async Task Message(string title, string text)
    {
        try
        {
            var window = new Window { Title = L.Text(title), SystemBackdrop = new MicaBackdrop() };
            IconResources.SetWindowIcon(window);
            var panel = new StackPanel { Padding = new Thickness(24, 24, 24, 16), Spacing = 20 };
            panel.Children.Add(new TextBlock { Text = L.Text(text), TextWrapping = TextWrapping.Wrap });
            var close = new Button { Content = L.Text("OK"), HorizontalAlignment = HorizontalAlignment.Right };
            close.Click += (_, _) => window.Close();
            panel.Children.Add(close);
            var chrome = new WindowChrome(window, panel, root.ActualTheme);
            var appWindow = window.AppWindow;
            if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
            }
            var display = ResolveDisplay();
            var work = display.Work;
            int width = Math.Min(work.Width, (int)Math.Round(506 * display.Scale));
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            void Position(int height) => appWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                work.Left + (work.Width - width) / 2, work.Top + Math.Max(0, (work.Height - height) / 2), width, height));

            Position(appWindow.Size.Height);
            chrome.Root.Loaded += async (_, _) =>
            {
                var client = Native.ClientBounds(handle);
                double scale = chrome.Root.XamlRoot.RasterizationScale;
                // Measure the styled controls at the real client width with no height constraint.
                panel.Measure(new Windows.Foundation.Size(client.Width / scale, double.PositiveInfinity));
                int frameHeight = Math.Max(0, appWindow.Size.Height - client.Height);
                int contentHeight = (int)Math.Ceiling((chrome.Root.RowDefinitions[0].Height.Value + panel.DesiredSize.Height) * scale);
                Position(frameHeight + contentHeight);
                chrome.Icon.Source = await IconService.Load(IconResources.PathFor(BundledIcons.Application), imageFile: true, requestedPixels: 32);
            };
             window.Activate(); await Task.CompletedTask;
        }
        catch (Exception ex) { Log.Write(ex); }
    }
    private void Cleanup()
    {
        if (closing) return;
        // Stop delayed work and external notifications before disposing visuals.
        closing = true;
        volumeIdle.Stop();
        ClearWheelSessions();
        RestoreGenieHighlights();
        ClearAttentionHighlights();
        fullscreenIdleResumeTimer.Stop();
        UnsubscribeSystemThemeEvents();
        ClearShellAnimatedIcons(); usbPinTimer.Stop(); StopRowTransition(); StopIndicatorAnimations(); StopHoverRendering(); downloadPinTimer.Stop(); downloadChangeTimer.Stop(); foreach (var watcher in downloadPinWatchers.Values) watcher.Dispose(); downloadPinWatchers.Clear(); downloadTrackers.Clear(); visibilityTimer.Stop(); reconcileTimer.Stop(); safetyTimer.Stop(); themeTimer.Stop(); recycleTimer.Stop();
        if (desktopPeekHook != 0) { Native.UnhookWinEvent(desktopPeekHook); desktopPeekHook = 0; }
        Native.SetPropW(Handle, "WinMac.Dock.HideWindowsTaskbar", 0); windowsTaskbar.Dispose();
        EndOutsideItemDrag(false);
        gapInput?.Dispose(); gapInput = null;
        minimizedTabs.Dispose();
        StopVisibilityAnimation(); foreach (var watcher in stackWatchers.Values) watcher.Dispose(); Native.UnregisterHotKey(Handle, 1); Native.DeregisterShellHookWindow(Handle); appbar.Dispose(); tracker.Dispose(); materialBackdrop?.Dispose(); materialWindow?.Close(); backdrop.Dispose(); tray.Visible = false; tray.Dispose();
        Native.RemoveWindowSubclass(Handle, subclass, 1); Native.UnregisterPassiveWindow(Handle); settingsWindow?.Close(); if (MonitorOverride == null) { App.CloseSecondaryDocks(); Application.Current.Exit(); }
    }
    internal bool CanInstallUpdate => !closing && settingsWindow == null && propertyEditors.Count == 0 && popupCount == 0 && !dragging;

    public void HandleCommand(string command)
    {
        switch (command)
        {
            case "--about": ShowAbout(); break;
            case "--reload": RestartDock(false); break;
            case "--elevate": RestartDock(true); break;
            case "--exit": Close(); break;
            case "--hide": SetExplicitVisibility(false); break;
            case "--toggle": SetExplicitVisibility(hidden || manuallyHidden); break;
            case "--settings": ShowSettings(); break;
            case "--show": SetExplicitVisibility(true); break;
        }
    }
}

