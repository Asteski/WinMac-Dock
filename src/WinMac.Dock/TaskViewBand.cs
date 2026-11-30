using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinMac.Dock;
internal sealed partial class DockWindow
{
    private int requestedTaskViewBand;
    private string? lastSwitchTrace;
    private void TraceDesktopSwitch()
    {
        var preview = tracker.DesktopSwitchPreview;
        Native.DwmGetInt(Handle, 14, out int cloak, 4);
        Native.DwmGetInt(materialHandle, 14, out int materialCloak, 4);
        var state = $"preview={preview:X} band={Native.WindowBand(preview)} dock={Native.WindowBand(Handle)} material={Native.WindowBand(materialHandle)} requested={requestedTaskViewBand} hidden={hidden} cloak={cloak}/{materialCloak} bridge={Native.GetPropW(Handle, "WinMac.Dock.TaskViewBridgeVersion")} error={Native.GetPropW(Handle, "WinMac.Dock.TaskViewBridgeError")}";
        if (lastSwitchTrace == state) return;
        lastSwitchTrace = state;
        Log.Write("Virtual desktop switch: " + state);
    }
    private void RequestTaskViewBand(int band)
    {
        if (requestedTaskViewBand == band) return;
        
        Native.SetPropW(Handle, "WinMac.Dock.TaskViewBand", band);
        if (materialHandle != 0) Native.SetPropW(materialHandle, "WinMac.Dock.TaskViewBand", band);
        requestedTaskViewBand = band;
        // Wake the existing Explorer-owned broker immediately. Waiting for
        // its 200ms fallback timer leaves the dock covered at Task View entry.
        var broker = Native.FindWindowExW(-3, 0, "WinMac.Dock.TaskViewBroker.V1", null);
        if (broker != 0) Native.PostMessage(broker, 0x0113, 1, 0);
    }
}
