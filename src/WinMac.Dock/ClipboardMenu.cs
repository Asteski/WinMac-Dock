using Microsoft.UI.Xaml.Controls;

namespace WinMac.Dock;

internal sealed partial class DockWindow
{
    private MenuFlyoutItem CopyFileContentCommand(string path, bool screenshot = false)
    {
        var command = new MenuFlyoutItem { Text = L.Text(FileClipboardContent.Kind(path) == FileClipboardKind.Image ? "Copy image" : "Copy file content"), Icon = screenshot ? Glyph("\uF413") : null, IsEnabled = File.Exists(path) };
        command.Click += async (_, _) =>
        {
            command.IsEnabled = false;
            try { await FileContentClipboard.CopyAsync(path); }
            catch (Exception ex)
            {
                Log.Write(ex);
                if (!closing) await Message(L.Text("Cannot copy file contents"), L.Text(ex.Message));
            }
            finally { command.IsEnabled = File.Exists(path); }
        };
        return command;
    }
}
