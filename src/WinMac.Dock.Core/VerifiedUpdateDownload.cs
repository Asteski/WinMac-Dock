using System.Security.Cryptography;

namespace WinMac.Dock.Core;

public static class VerifiedUpdateDownload
{
    public static async Task CopyAsync(Stream source, Stream destination, long expectedBytes, string sha256, CancellationToken cancellation = default)
    {
        if (expectedBytes <= 0 || expectedBytes > DockUpdateRelease.MaximumInstallerBytes) throw new InvalidDataException("Invalid installer size.");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, cancellation)) > 0)
        {
            total += count;
            if (total > expectedBytes) throw new InvalidDataException("Installer exceeds declared size.");
            digest.AppendData(buffer, 0, count);
            await destination.WriteAsync(buffer.AsMemory(0, count), cancellation);
        }
        if (total != expectedBytes || !Convert.ToHexString(digest.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installer checksum or length mismatch.");
    }
}
