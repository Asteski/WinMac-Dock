using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace WinMac.Dock;

internal static class DragDataAccess
{
    internal static DataPackageView Read(DragEventArgs args)
    {
        try { return args.DataView; }
        catch (ArgumentException)
        {
            // Some drag sources expose a DataPackage where WinUI's DataView
            // projection expects a DataPackageView. Obtain its view explicitly.
            return args.Data.GetView();
        }
    }

    private static long lastFailure;
    internal static void LogFailure(Exception exception)
    {
        // DragOver fires for every pointer move; avoid flooding the log if the
        // source cannot provide either representation of its data.
        long now = Environment.TickCount64;
        if (lastFailure != 0 && now - lastFailure < 5000) return;
        lastFailure = now;
        Log.Write(exception);
    }
}
