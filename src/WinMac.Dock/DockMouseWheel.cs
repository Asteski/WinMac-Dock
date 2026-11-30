using System.Runtime.InteropServices;
using CoreAudio;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinMac.Dock;

internal sealed partial class DockWindow
{
    private int wheelRemainder;
    private (DockWheelAction Action, string? Target) wheelContext;
    private MMDeviceEnumerator? wheelAudio;
    private readonly SemaphoreSlim brightnessLock = new(1);

    private readonly Dictionary<string, string> appVolumeLabels = new();
    private string? globalVolumeLabel;
    private ToolTip? activeVolumeTip;
    private readonly DispatcherTimer volumeIdle = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly List<(AudioSessionControl2 Session, string Device, bool IsDefault)> wheelSessions = [];
    private string? wheelSessionItem;
    private long wheelSessionRefresh;

    private void ClearWheelSessions()
    {
        foreach (var target in wheelSessions) target.Session.Dispose();
        wheelSessions.Clear();
        wheelSessionItem = null;
    }

    private void EndVolumeGesture(object? sender, object args)
    {
        volumeIdle.Stop();
        ClearWheelSessions();
        var tip = activeVolumeTip;
        activeVolumeTip = null;
        if (closing || tip == null) return;
        try
        {
            tip.IsOpen = false;
            if (tip.PlacementTarget is Button { IsLoaded: true, Tag: DockEntry entry } anchor)
                ToolTipService.SetToolTip(anchor, Settings.ShowIconLabels ? HoverText(entry.Item, EntryLabel(entry)) : null);
        }
        catch (Exception ex) { Log.Write(ex); }
    }

    private static string VolumeText(string volume, string label) => $"{volume}\n\n{label}";

    private string HoverText(DockItem item, string label)
    {
        string? volume = Settings.WheelAction switch
        {
            DockWheelAction.AppVolume => appVolumeLabels.GetValueOrDefault(item.Id),
            DockWheelAction.GlobalVolume => globalVolumeLabel,
            _ => null
        };
        return volume == null ? label : VolumeText(volume, label);
    }

    private void ShowVolume(DockEntry? entry, string device, float level)
    {
        int percent = (int)Math.Round(level * 100);
        string text = $"{device}: {percent}%";
        if (Settings.WheelAction == DockWheelAction.GlobalVolume) globalVolumeLabel = percent < 100 ? text : null;
        else if (entry != null)
        {
            if (percent < 100) appVolumeLabels[entry.Item.Id] = text;
            else appVolumeLabels.Remove(entry.Item.Id);
        }
        if (entry == null) return;
        var anchor = buttons.FirstOrDefault(b => b.Entry.Item.Id == entry.Item.Id).Button;
        if (closing || anchor?.XamlRoot == null || !anchor.IsLoaded) return;
        volumeIdle.Stop();
        if (activeVolumeTip?.PlacementTarget != anchor)
        {
            if (activeVolumeTip != null) activeVolumeTip.IsOpen = false;
            activeVolumeTip = new ToolTip { PlacementTarget = anchor, Content = new TextBlock { TextWrapping = TextWrapping.Wrap } };
            ToolTipService.SetToolTip(anchor, activeVolumeTip);
        }

        ((TextBlock)activeVolumeTip.Content).Text = VolumeText(text, EntryLabel(entry));
        if (!activeVolumeTip.IsOpen) activeVolumeTip.IsOpen = true;
        volumeIdle.Start();
    }

    private async void OnDockWheel(object sender, PointerRoutedEventArgs e)
    {
        var action = Settings.WheelAction;
        var point = e.GetCurrentPoint(root);
        bool modifier = Settings.OverrideWheelScrollWithModifier && (Native.GetAsyncKeyState(0x11) < 0 || Native.GetAsyncKeyState(0x12) < 0);
        if ((dockOverflow && !modifier) || action == DockWheelAction.ScrollDock || point.Properties.IsHorizontalMouseWheel) return;
        e.Handled = true;
        DockEntry? entry = null;
        for (var source = e.OriginalSource as DependencyObject; source != null; source = VisualTreeHelper.GetParent(source))
            if (source is FrameworkElement { Tag: DockEntry target }) { entry = target; break; }
        if (entry == null && hoverSlots.FirstOrDefault(slot => slot.Icon != null && slot.HitBounds.Contains(point.Position))?.Element is FrameworkElement hovered) entry = hovered.Tag as DockEntry;
        entry ??= gapHoveredButton?.Tag as DockEntry;
        var context = (action, action is DockWheelAction.CycleWindows or DockWheelAction.AppVolume ? entry?.Item.Id : null);
        if (context != wheelContext) { wheelContext = context; wheelRemainder = 0; }
        wheelRemainder += point.Properties.MouseWheelDelta;
        int steps = wheelRemainder / 120;
        wheelRemainder %= 120;
        if (steps == 0) return;
        try
        {
            switch (action)
            {
                case DockWheelAction.CycleWindows when entry != null:
                    var windows = DockClickPolicy.Similar(entry, ReadDockWindows()).OrderBy(w => w.Handle).ToList();
                    if (windows.Count == 0) return;
                    int current = windows.FindIndex(w => w.Handle == Native.GetForegroundWindow());
                    int next = current < 0 ? (steps > 0 ? 0 : windows.Count - 1) : ((current - steps) % windows.Count + windows.Count) % windows.Count;
                    ActivateWithGenie(windows[next], false);
                    break;
                case DockWheelAction.GlobalVolume:
                    using (var device = (wheelAudio ??= new()).GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    {
                        if (device?.AudioEndpointVolume is not { } volume) return;
                        volume.MasterVolumeLevelScalar = Math.Clamp(volume.MasterVolumeLevelScalar + steps * .02f, 0, 1);
                        ShowVolume(entry, device.DeviceFriendlyName, volume.MasterVolumeLevelScalar);
                    }
                    break;
                case DockWheelAction.AppVolume when entry != null:
                    if (wheelSessionItem != entry.Item.Id || Environment.TickCount64 >= wheelSessionRefresh)
                        FindWheelSessions(entry);
                    (string Device, float Level)? feedback = null;
                    var bestRank = (Active: false, Audible: false, Default: false);
                    foreach (var target in wheelSessions)
                    {
                        if (target.Session.SimpleAudioVolume is not { } volume) continue;
                        float level = Math.Clamp(volume.MasterVolume + steps * .02f, 0, 1);
                        volume.MasterVolume = level;
                        // A browser can retain inactive sessions on previously used outputs.
                        bool active = target.Session.State == AudioSessionState.AudioSessionStateActive;
                        bool audible = active && target.Session.AudioMeterInformation?.MasterPeakValue > 0;
                        var rank = (active, audible, target.IsDefault);
                        if (feedback == null || rank.CompareTo(bestRank) > 0)
                        {
                            feedback = (target.Device, level);
                            bestRank = rank;
                        }
                    }
                    if (feedback is { } result) ShowVolume(entry, result.Device, result.Level);
                    break;
                case DockWheelAction.VirtualDesktop:
                    for (int i = 0; i < Math.Abs(steps); i++) SendDesktopShortcut(steps > 0);
                    break;
                case DockWheelAction.MonitorBrightness:
                    var monitor = Native.MonitorFromWindow(Handle, 2);
                    await brightnessLock.WaitAsync();
                    try { await Task.Run(() => AdjustBrightness(monitor, steps)); }
                    finally { brightnessLock.Release(); }
                    break;
            }
        }
        catch (Exception ex) { Log.Write(ex); }
    }

    private void FindWheelSessions(DockEntry entry)
    {
        ClearWheelSessions();
        wheelSessionItem = entry.Item.Id;
        wheelSessionRefresh = Environment.TickCount64 + 1500;
        var processes = DockClickPolicy.Similar(entry, ReadDockWindows()).Select(w =>
        {
            Native.GetWindowThreadProcessId(w.Handle, out uint pid);
            return pid;
        }).Where(pid => pid != 0).ToHashSet();
        if (processes.Count == 0) return;

        var audio = wheelAudio ??= new();
        using var defaultEndpoint = audio.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var defaultId = defaultEndpoint?.ID;
        foreach (var endpoint in audio.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        using (endpoint)
        {
            if (endpoint.AudioSessionManager2?.Sessions is not { } sessions) continue;
            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (!MatchesAudioProcess(session.ProcessID, processes) || session.State == AudioSessionState.AudioSessionStateExpired || session.SimpleAudioVolume == null)
                {
                    session.Dispose();
                    continue;
                }
                wheelSessions.Add((session, endpoint.DeviceFriendlyName, endpoint.ID == defaultId));
            }
        }
    }

    // Chromium and Electron commonly host their audio session in a utility child.
    private static bool MatchesAudioProcess(uint pid, HashSet<uint> targets)
    {
        if (targets.Contains(pid)) return true;
        var path = Native.ProcessPath(pid);
        if (path.Length == 0) return false;
        var visited = new HashSet<uint>();
        while (pid != 0 && visited.Add(pid))
        {
            var handle = Native.OpenProcess(0x1000, false, pid);
            if (handle == 0) return false;
            try
            {
                var info = new nint[6];
                if (NtQueryInformationProcess(handle, 0, info, info.Length * IntPtr.Size, out _) != 0) return false;
                pid = (uint)info[5];
                if (targets.Contains(pid)) return string.Equals(path, Native.ProcessPath(pid), StringComparison.OrdinalIgnoreCase);
            }
            finally { Native.CloseHandle(handle); }
        }
        return false;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int infoClass, [Out] nint[] info, int size, out int returned);

    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    private static void SendDesktopShortcut(bool previous)
    {
        byte arrow = previous ? (byte)0x25 : (byte)0x27;
        bool pressWin = Native.GetAsyncKeyState(0x5B) >= 0 && Native.GetAsyncKeyState(0x5C) >= 0;
        bool pressCtrl = Native.GetAsyncKeyState(0x11) >= 0;
        if (pressWin) keybd_event(0x5B, 0, 1, 0);
        if (pressCtrl) keybd_event(0x11, 0, 0, 0);
        keybd_event(arrow, 0, 1, 0);
        keybd_event(arrow, 0, 3, 0);
        if (pressCtrl) keybd_event(0x11, 0, 2, 0);
        if (pressWin) keybd_event(0x5B, 0, 3, 0);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint value, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(nint monitor, uint value);

    private static void AdjustBrightness(nint monitor, int steps)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count == 0) return;
        var screens = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, screens)) return;
        try
        {
            foreach (var screen in screens)
                if (GetMonitorBrightness(screen.Handle, out var min, out var value, out var max) && max > min)
                    SetMonitorBrightness(screen.Handle, (uint)Math.Clamp(value + steps * Math.Max(1L, (long)Math.Round((max - min) * .05)), min, max));
        }
        finally { DestroyPhysicalMonitors(count, screens); }
    }
}
