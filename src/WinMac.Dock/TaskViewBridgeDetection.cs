using Microsoft.Win32;

namespace WinMac.Dock;
internal sealed partial class DockWindow
{
    private static (bool windhawk, bool installed, bool enabled) WindhawkModState(string id)
    {
        bool windhawk = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk", "windhawk.exe"));
        bool installed = false, enabled = false;
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var engine = root.OpenSubKey(@"SOFTWARE\Windhawk\Engine");
                if (engine == null) continue;
                windhawk = true;
                using var mods = engine.OpenSubKey("Mods");
                if (mods == null) continue;
                foreach (var name in mods.GetSubKeyNames().Where(name => name.Equals(id, StringComparison.OrdinalIgnoreCase) || name.EndsWith("@" + id, StringComparison.OrdinalIgnoreCase)))
                {
                    installed = true;
                    using var mod = mods.OpenSubKey(name);
                    enabled |= Convert.ToInt32(mod?.GetValue("Disabled", 0)) == 0;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        }
        return (windhawk, installed, enabled);
    }

    internal (string Text, string? ColorResource) GenieStatus()
    {
        var state = WindhawkModState("macos-minimize-animation");
        if (state.installed && !state.enabled) return ("Animation mod is installed but disabled. Enable it in Windhawk to use this option.", "SystemFillColorCautionBrush");
        if (GenieEventExists(@"Local\WinMac.Dock.GenieSelector.v1")) return ("Animation mod detected and active.", null);
        if (GenieEventExists(@"Local\WinMac.Dock.GenieProtocol.v3")) return ("Animation mod is active. Update it to the bundled version to use this option.", "SystemFillColorCautionBrush");
        if (!state.installed) return (state.windhawk ? "Windhawk was detected, but the animation mod was not. Install and enable the mod to use this option." : "Windhawk was not detected. Install Windhawk and enable the animation mod to use this option.", "SystemFillColorCriticalBrush");
        return ("Animation mod is installed and enabled, but a compatible version has not been detected running. Check that Windhawk is running with the bundled mod enabled.", "SystemFillColorCautionBrush");
    }

    internal (string Text, string? ColorResource) TaskViewBridgeStatus()
    {
        var (windhawk, installed, enabled) = WindhawkModState("winmac-dock-task-view");
        // Explorer leaves the version property on the dock after unloading the
        // bridge. Always read current configuration first and require a live broker.
        if (installed && !enabled) return ("Bridge mod is installed but disabled. Enable it in Windhawk to use this option.", "SystemFillColorCautionBrush");
        bool connected = Native.GetPropW(Handle, "WinMac.Dock.TaskViewBridgeVersion") != 0
            && Native.FindWindowExW(-3, 0, "WinMac.Dock.TaskViewBroker.V1", null) != 0;
        if (connected) return ("Bridge detected and connected.", null);
        if (!windhawk) return ("Windhawk was not detected. Install Windhawk and enable the bridge mod to use this option.", "SystemFillColorCriticalBrush");
        if (!installed) return ("Windhawk was detected, but the bridge mod was not. Install and enable the bridge mod to use this option.", "SystemFillColorCriticalBrush");
        return ("Bridge mod is installed and enabled, but has not connected. Check that Windhawk is running and the mod is loaded in Explorer.", "SystemFillColorCautionBrush");
    }
}
