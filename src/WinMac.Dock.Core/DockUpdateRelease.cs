using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinMac.Dock.Core;

public enum DockInstallKind { Portable, NsisUser, NsisMachine, Msix }
public sealed record DockUpdateAsset(string Name, Uri Url, long Size, string Sha256);
public sealed record DockUpdateRelease(DockReleaseVersion Version, string Tag, DockUpdateAsset? Installer)
{
    public const long MaximumInstallerBytes = 512L * 1024 * 1024;

    public static DockUpdateRelease? Latest(string json, DockReleaseVersion current, DockInstallKind kind, string architecture)
    {
        using var document = JsonDocument.Parse(json);
        DockUpdateRelease? latest = null;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            if (!DockReleaseVersion.TryParse(tag, release.GetProperty("prerelease").GetBoolean(), out var version)
                || !current.Prerelease && version.Prerelease) continue;
            if (latest != null && version.CompareTo(latest.Version) <= 0) continue;
            DockUpdateAsset? asset = null;
            string fileVersion = tag.TrimStart('v', 'V');
            if (kind != DockInstallKind.Portable && architecture is "x64" or "arm64"
                && Regex.IsMatch(fileVersion, @"^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$"))
            {
                string name = $"WinMac-Dock-{fileVersion}-{architecture}" + (kind == DockInstallKind.Msix ? ".msix" : "-Setup.exe");
                if (release.TryGetProperty("assets", out var assets))
                    foreach (var candidate in assets.EnumerateArray())
                    {
                        if (candidate.GetProperty("name").GetString() != name) continue;
                        string digest = candidate.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
                        long size = candidate.GetProperty("size").GetInt64();
                        if (size <= 0 || size > MaximumInstallerBytes || !Regex.IsMatch(digest, "^sha256:[a-fA-F0-9]{64}$")) continue;
                        if (!Uri.TryCreate(candidate.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url)
                            || url.Scheme != "https" || url.Host != "github.com" || !url.IsDefaultPort || url.UserInfo.Length != 0
                            || url.Query.Length != 0 || url.Fragment.Length != 0
                            || url.AbsolutePath != $"/Asteski/WinMac-Dock/releases/download/{Uri.EscapeDataString(tag)}/{name}") continue;
                        asset = new(name, url, size, digest[7..]);
                        break;
                    }
            }
            latest = new(version, tag, asset);
        }
        return latest;
    }
}
