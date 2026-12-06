using System.Runtime.InteropServices.WindowsRuntime;
using WinMac.Dock.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Forms = System.Windows.Forms;

namespace WinMac.Dock;

internal static class FileContentClipboard
{
    internal static async Task CopyAsync(string path)
    {
        using var content = await PrepareAsync(path);
        Forms.Clipboard.SetDataObject(content.Data, true, 5, 100);
    }

    internal sealed class Prepared(Forms.DataObject data, params IDisposable[] resources) : IDisposable
    {
        internal Forms.DataObject Data { get; } = data;
        public void Dispose() { foreach (var resource in resources) resource.Dispose(); }
    }

    internal static async Task<Prepared> PrepareAsync(string path)
    {
        var kind = FileClipboardContent.Kind(path);
        if (kind == FileClipboardKind.None) throw new NotSupportedException("This file type cannot be copied as content.");
        // Read and decode before opening the clipboard. Failed reads leave its
        // previous contents intact, and decoding does not block the dock's UI.
        var bytes = await FileClipboardContent.ReadAsync(path);
        var data = new Forms.DataObject();
        if (kind == FileClipboardKind.Text)
        {
            string text = await Task.Run(() => FileClipboardContent.DecodeText(bytes));
            data.SetData(Forms.DataFormats.UnicodeText, false, text);
            return new Prepared(data);
        }

        byte[] png = await Task.Run(async () =>
        {
            using var input = new MemoryStream(bytes);
            using var random = input.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(random);
            if ((ulong)decoder.PixelWidth * decoder.PixelHeight > 40_000_000)
                throw new IOException("The image is too large to copy (40 megapixels maximum).");
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            output.Seek(0);
            using var result = new MemoryStream();
            await output.AsStreamForRead().CopyToAsync(result);
            return result.ToArray();
        });
        using var pngStream = new MemoryStream(png);
        using var image = System.Drawing.Image.FromStream(pngStream);
        var bitmapImage = new System.Drawing.Bitmap(image);
        // PNG retains alpha in consumers that support it; Bitmap covers standard
        // Windows image paste. Neither format advertises a file-drop/path.
        var nativePng = new MemoryStream(png);
        var mimePng = new MemoryStream(png);
        var prepared = new Prepared(data, bitmapImage, nativePng, mimePng);
        try
        {
            data.SetImage(bitmapImage);
            data.SetData("PNG", false, nativePng);
            data.SetData("image/png", false, mimePng);
            return prepared;
        }
        catch { prepared.Dispose(); throw; }
    }
}

