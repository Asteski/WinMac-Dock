namespace WinMac.Dock;

internal sealed partial class DockWindow
{
#if WINMAC_EXPERIMENTAL_MINIMIZE_ANIMATION
    private readonly Dictionary<nint, uint> publishedGenieItems = [];
    private readonly Dictionary<uint, uint> genieTargets = [];
    private readonly uint genieLookupMessage = Native.RegisterWindowMessage("WinMac.Dock.GenieLookup.v3");
    private bool perWindowGenie;

    private bool originalGenieActive;

    private void PublishOriginalGenieTargets()
    {
        if (resting.Width <= 0 || resting.Height <= 0) return;
        static uint Center(PixelRect rect) =>
            (ushort)(rect.Left + rect.Width / 2) | ((uint)(ushort)(rect.Top + rect.Height / 2) << 16);
        Native.SetPropW(Handle, "WinMac.Dock.GenieCenter.v2", unchecked((nint)Center(resting)));
        Native.SetPropW(Handle, "WinMac.Dock.GenieIconPixels.v2", DockGeometry.Pixels(DisplayIconSize, scale));
        Native.SetPropW(Handle, "WinMac.Dock.GenieEdge.v2", (int)PositionEdge + 1);
        genieTargets.Clear();
        var present = new HashSet<nint>();
        foreach (var task in windows)
        {
            if (AnimationTarget(task.Handle, task) is not { } target) continue;

            uint point = Center(target);
            genieTargets[unchecked((uint)task.Handle)] = point;
            if (!originalGenieActive) continue;
            present.Add(task.Handle);
            if (publishedGenieItems.TryGetValue(task.Handle, out uint old) && old == point) continue;
            if (Native.SetPropW(Handle, $"WinMac.Dock.GenieItem.{unchecked((uint)task.Handle):X}", unchecked((nint)point)))
                publishedGenieItems[task.Handle] = point;
        }
        foreach (var old in publishedGenieItems.Keys.Where(h => !present.Contains(h)).ToArray())
        {
            Native.RemovePropW(Handle, $"WinMac.Dock.GenieItem.{unchecked((uint)old):X}");
            publishedGenieItems.Remove(old);
        }
    }

    private EventWaitHandle? defaultMinimizeSignal;

    private void TrackGenieWindows()
    {
        if (Settings.UseGenieMinimizeAnimation)
        {
            defaultMinimizeSignal?.Dispose();
            defaultMinimizeSignal = null;
        }
        else defaultMinimizeSignal ??= new EventWaitHandle(true, EventResetMode.ManualReset, @"Local\WinMac.Dock.UseDefaultMinimize.v1");
        perWindowGenie = Settings.UseGenieMinimizeAnimation && GenieEventExists(@"Local\WinMac.Dock.GenieProtocol.v3");
        originalGenieActive = perWindowGenie || Settings.UseGenieMinimizeAnimation && GenieEventExists(@"Local\WinMac.Dock.OriginalGenie.v2");
        if (genieLookupMessage != 0) Native.SetPropW(Handle, "WinMac.Dock.GenieLookup.v3", 1);
        SyncGenieHighlights();
        dockBorder.BorderThickness = ArtworkOutlineThickness;
        if (originalGenieActive && materialHandle != 0)
            Native.SetPropW(Handle, "WinMac.Dock.GenieMaterial.v3", materialHandle);
        else Native.RemovePropW(Handle, "WinMac.Dock.GenieMaterial.v3");
        PublishOriginalGenieTargets();
    }

    private const string GenieTransitionMarker = "WinMac.Dock.GenieTransitionOwner";

    // A force-exited Dock cannot run its normal window cleanup.
    private void RecoverGenieTransitions()
    {
        Native.EnumWindows((hwnd, _) =>
        {
            var owner = Native.GetPropW(hwnd, GenieTransitionMarker);
            if (owner != 0 && !Native.IsWindow(owner))
            {
                int enable = 0;
                Native.DwmSetWindowAttribute(hwnd, 3, ref enable, 4);
                Native.RemovePropW(hwnd, GenieTransitionMarker);
            }
            return true;
        }, 0);
    }

    private Microsoft.UI.Xaml.Thickness ArtworkOutlineThickness =>
        originalGenieActive && materialHandle != 0 ? new(0) : DockOutlineThickness;

    private void ActivateWithGenie(TaskWindow task, bool minimize)
    {
        if (originalGenieActive && Native.IsIconic(task.Handle) != minimize &&
            (!perWindowGenie || Native.CanAnimateGenie(task.Handle, minimize)) &&
            Native.PostMessage(task.Handle, 0x0112, minimize ? 0xF020u : 0xF120u, 0)) return;
        ShellService.Activate(task, minimize);
    }
#else
    // Keep Default selected at runtime even when an older configuration enabled Genie.
    // The event is created once; no Genie tracking or target publication runs.
    private readonly EventWaitHandle defaultMinimizeSignal = new(true,
        EventResetMode.ManualReset, @"Local\WinMac.Dock.UseDefaultMinimize.v1");
    private bool originalGenieActive => false;
    private Microsoft.UI.Xaml.Thickness ArtworkOutlineThickness => DockOutlineThickness;
    private void ActivateWithGenie(TaskWindow task, bool minimize) => ShellService.Activate(task, minimize);
#endif

    private static bool GenieEventExists(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return false;
            signal.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

}