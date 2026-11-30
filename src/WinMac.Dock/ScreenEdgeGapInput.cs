using System.Runtime.InteropServices;

namespace WinMac.Dock;

// Polling can mirror a click but cannot stop Explorer from receiving it. Consume
// just the right-button pair in the enabled dock gap; all other input passes on.
internal sealed class ScreenEdgeGapInput : IDisposable
{
    private delegate nint MouseHook(int code, nint message, nint data);
    private readonly MouseHook callback;
    private nint hook;
    private bool captured;
    private Action? restore;
    private Native.POINT down;
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nuint extra);
    public ScreenEdgeGapInput(Func<Native.POINT, bool> accepts, Action<Native.POINT> clicked, Func<Native.POINT, Action?>? leftDown = null)
    {
        callback = (code, message, data) =>
        {
            if (code >= 0)
            {
                if (leftDown != null)
                {
                    var point = Marshal.PtrToStructure<Native.POINT>(data);
                    if (message == 0x0201 && (Marshal.ReadInt32(data, 12) & 1) == 0)
                    {
                        restore = leftDown(point);
                        down = point;
                        if (restore != null) return 1;
                    }
                    else if (restore != null && message == 0x0200 &&
                        (Math.Abs(point.X - down.X) > System.Windows.Forms.SystemInformation.DragSize.Width / 2 ||
                         Math.Abs(point.Y - down.Y) > System.Windows.Forms.SystemInformation.DragSize.Height / 2))
                    {
                        // Hand a drag back to Explorer as soon as it crosses the drag threshold.
                        restore = null;
                        mouse_event(2, 0, 0, 0, 0);
                    }
                    else if (restore != null && message == 0x0202)
                    {
                        var click = restore;
                        restore = null;
                        click();
                        return 1;
                    }
                }
                if (message == 0x0205)
                {
                    bool consume = captured || accepts(Marshal.PtrToStructure<Native.POINT>(data));
                    captured = false;
                    if (consume) return 1;
                }
                if (message == 0x0204)
                {
                    var point = Marshal.PtrToStructure<Native.POINT>(data);
                    if (accepts(point))
                    {
                        captured = true;
                        clicked(point);
                        return 1;
                    }
                }
            }
            return CallNextHookEx(hook, code, message, data);
        };
    }
    public void SetEnabled(bool enabled)
    {
        if (enabled && hook == 0)
        {
            hook = SetWindowsHookExW(14, callback, GetModuleHandleW(null), 0);
            if (hook == 0) Log.Write(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        }
        else if (!enabled && hook != 0)
        {
            UnhookWindowsHookEx(hook); hook = 0; captured = false; restore = null;
        }
    }
    public void Dispose()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
        GC.KeepAlive(callback);
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, MouseHook callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}
