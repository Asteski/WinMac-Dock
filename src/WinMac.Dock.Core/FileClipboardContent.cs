using System.Text;

namespace WinMac.Dock.Core;

public enum FileClipboardKind { None, Text, Image }

public static class FileClipboardContent
{
    public const int MaximumFileBytes = 32 * 1024 * 1024;
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
    { ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".ico", ".heic", ".heif", ".avif" };
    private static readonly HashSet<string> Text = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".mdown", ".mdx", ".json", ".jsonc", ".jsonl", ".ndjson",
        ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".config", ".xml", ".xaml",
        ".html", ".htm", ".css", ".scss", ".sass", ".less", ".csv", ".tsv", ".log",
        ".cs", ".csx", ".fs", ".fsx", ".vb", ".c", ".h", ".cpp", ".hpp", ".cc", ".cxx",
        ".js", ".jsx", ".ts", ".tsx", ".mjs", ".cjs", ".py", ".pyw", ".java", ".kt", ".kts",
        ".go", ".rs", ".rb", ".php", ".swift", ".sql", ".sh", ".bash", ".zsh", ".ps1", ".psm1",
        ".psd1", ".bat", ".cmd", ".lua", ".r", ".vue", ".svelte", ".graphql", ".gql",
        ".env", ".properties", ".editorconfig", ".gitignore", ".gitattributes", ".dockerignore",
        ".csproj", ".fsproj", ".vbproj", ".props", ".targets", ".sln", ".slnx",
        ".rst", ".adoc", ".tex", ".bib", ".diff", ".patch", ".srt", ".vtt"
    };
    private static readonly HashSet<string> TextNames = new(StringComparer.OrdinalIgnoreCase)
    { "README", "LICENSE", "LICENCE", "NOTICE", "CHANGELOG", "Dockerfile", "Makefile", "CMakeLists.txt", ".env", ".gitignore", ".gitattributes", ".editorconfig", ".dockerignore" };

    public static FileClipboardKind Kind(string path)
    {
        string extension = Path.GetExtension(path);
        if (Images.Contains(extension)) return FileClipboardKind.Image;
        return Text.Contains(extension) || TextNames.Contains(Path.GetFileName(path))
            ? FileClipboardKind.Text : FileClipboardKind.None;
    }

    public static string? Target(DockItem item)
    {
        if (item.Kind is not (ItemKind.File or ItemKind.Application)) return null;
        string path = item.Target;
        if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) path = item.ExecutablePath;
        return Path.IsPathFullyQualified(path) && Kind(path) != FileClipboardKind.None ? path : null;
    }

    public static async Task<byte[]> ReadAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaximumFileBytes) throw new IOException("The file is too large to copy its contents (32 MB maximum).");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes);
        return bytes;
    }

    public static string DecodeText(byte[] bytes)
    {
        // Decode Unicode strictly: a binary file renamed .txt must not silently
        // replace the clipboard with corrupted data. Preserve whitespace exactly.
        Encoding encoding = new UTF8Encoding(false, true);
        int offset = 0;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) { encoding = new UTF32Encoding(false, true, true); offset = 4; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) { encoding = new UTF32Encoding(true, true, true); offset = 4; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) { encoding = new UnicodeEncoding(false, true, true); offset = 2; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) { encoding = new UnicodeEncoding(true, true, true); offset = 2; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) offset = 3;
        string text = encoding.GetString(bytes, offset, bytes.Length - offset);
        if (text.Contains('\0')) throw new InvalidDataException("The file contains binary data and cannot be copied as text.");
        return text;
    }
}
