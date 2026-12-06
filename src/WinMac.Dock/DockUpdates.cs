using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace WinMac.Dock;

internal static class DockUpdates
{
    internal const string ReleasePage = "https://github.com/Asteski/WinMac-Dock/releases";
    private static readonly HttpClient client = new() { Timeout = TimeSpan.FromMinutes(15) };
    private static readonly string updateDirectory = Path.Combine(Log.DirectoryPath, "updates");
    private static readonly string attemptFile = Path.Combine(updateDirectory, "last-attempt.txt");
    private static readonly DockInstallation installation = DockInstallation.Detect();
    private static readonly SemaphoreSlim gate = new(1, 1);
    private static DispatcherTimer? timer;
    private static DateTime nextCheck = DateTime.UtcNow;
    private static (DockUpdateAsset Asset, string Path, string Version)? pending;
    private static bool handingOff;
    internal static bool Supported => installation.Kind != DockInstallKind.Portable;
    internal static string? Status { get; private set; }
    internal static bool Busy { get; private set; }
    internal static event Action? Changed;

    private static DockReleaseVersion Current => new(new Version(DockWindow.DisplayVersion.Split('-')[0]),
        DockWindow.DisplayVersion.Contains('-'));

    // Read committed settings: an unchecked/checked control is only a preview until Apply.
    internal static bool Enabled
    {
        get
        {
            if (!Supported) return false;
            try
            {
                using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(Log.DirectoryPath, "settings.json")));
                return settings.RootElement.TryGetProperty("AutomaticUpdates", out var value) && value.ValueKind == JsonValueKind.True;
            }
            catch (Exception ex) { Log.Write(ex); return false; }
        }
    }

    internal static void Start(DockWindow owner)
    {
        if (!Supported || timer != null) return;
        try
        {
            if (File.Exists(attemptFile) && DateTime.TryParse(File.ReadAllText(attemptFile), null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var attempted))
                nextCheck = attempted.ToUniversalTime().AddHours(6);
        }
        catch (Exception ex) { Log.Write(ex); }
        var resultPath = Path.Combine(updateDirectory, "result.json");
        if (File.Exists(resultPath))
        {
            try
            {
                using var result = JsonDocument.Parse(File.ReadAllText(resultPath));
                if (!result.RootElement.GetProperty("Success").GetBoolean())
                    SetStatus("Automatic update failed. Check for updates to try again.");
            }
            catch (Exception ex) { Log.Write(ex); }
        }
        timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += async (_, _) =>
        {
            if (Busy || handingOff) return;
            if (!Enabled) { pending = null; return; }
            if (pending != null) { await InstallPending(owner); return; }
            if (DateTime.UtcNow >= nextCheck) await CheckAsync();
        };
        owner.Closed += (_, _) => timer?.Stop();
        timer.Start();
    }

    private static void SetStatus(string value) { Status = value; Changed?.Invoke(); }

    internal static async Task CheckAsync()
    {
        if (!await gate.WaitAsync(0)) return;
        Busy = true;
        SetStatus("Checking for updates...");
        nextCheck = DateTime.UtcNow.AddHours(6);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/Asteski/WinMac-Dock/releases?per_page=20");
            request.Headers.UserAgent.ParseAdd("WinMac-Dock");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(timeout.Token);
            string architecture = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            var release = DockUpdateRelease.Latest(json, Current, installation.Kind, architecture)
                ?? throw new InvalidDataException("GitHub did not return a versioned WinMac Dock release.");
            if (release.Version.CompareTo(Current) <= 0) { pending = null; SetStatus("You're up to date."); return; }
            SetStatus(L.Format($"WinMac Dock {release.Tag} is available."));
            if (!Enabled) return;
            if (release.Installer is not { } asset)
            {
                SetStatus("No verified installer is available for this installation. Open the release page to update manually.");
                return;
            }
            SetStatus("Downloading update...");
            string path = pending is { } cached && cached.Asset.Sha256 == asset.Sha256 && File.Exists(cached.Path)
                ? cached.Path : await Download(asset);
            if (!Enabled) return;
            pending = (asset, path, release.Version.Number.ToString());
            SetStatus("Update downloaded. Installation will start when Settings and item editors are closed.");
        }
        catch (Exception ex)
        {
            Log.Write(ex);
            SetStatus("Couldn't download or check for updates. Try again later.");
        }
        finally { Busy = false; gate.Release(); Changed?.Invoke(); }
    }

    private static async Task<string> Download(DockUpdateAsset asset)
    {
        string directory = Path.Combine(updateDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, asset.Name);
        string partial = destination + ".partial";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            using var response = await client.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != asset.Size) throw new InvalidDataException("Installer length mismatch.");
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await VerifiedUpdateDownload.CopyAsync(input, output, asset.Size, asset.Sha256, timeout.Token);
            File.Move(partial, destination);
            return destination;
        }
        catch { if (File.Exists(partial)) File.Delete(partial); throw; }
    }

    private static async Task InstallPending(DockWindow owner)
    {
        if (pending is not { } update || !App.CanInstallUpdate || !Enabled) return;
        handingOff = true;
        try
        {
            string directory = Path.Combine(Path.GetDirectoryName(update.Path)!, "handoff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string scriptPath = Path.Combine(directory, "InstallUpdate.ps1");
            using (var script = typeof(DockUpdates).Assembly.GetManifestResourceStream("WinMac.Dock.InstallUpdate.ps1")!)
            using (var output = File.Create(scriptPath)) script.CopyTo(output);
            string ready = Path.Combine(directory, "ready");
            string cancel = Path.Combine(directory, "cancel");
            string config = Path.Combine(directory, "request.json");
            File.WriteAllText(config, JsonSerializer.Serialize(new
            {
                ParentId = Environment.ProcessId, Kind = installation.Kind.ToString(), Installer = update.Path,
                Sha256 = update.Asset.Sha256, ExpectedVersion = update.Version,
                Architecture = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64", InstallDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar),
                PackageFamily = installation.PackageFamily, Ready = ready, Cancel = cancel,
                Result = Path.Combine(updateDirectory, "result.json")
            }));
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, "-RequestPath", config }) start.ArgumentList.Add(arg);
            using var helper = Process.Start(start) ?? throw new IOException("Could not start the update installer.");
            for (int i = 0; i < 300 && !File.Exists(ready) && !helper.HasExited; i++) await Task.Delay(100);
            if (!File.Exists(ready)) { File.WriteAllText(cancel, ""); throw new IOException("The update helper did not become ready."); }
            if (!Enabled || !App.CanInstallUpdate) { File.WriteAllText(cancel, ""); return; }
            File.WriteAllText(attemptFile, DateTime.UtcNow.ToString("O"));
            owner.Close();
        }
        catch (Exception ex) { Log.Write(ex); pending = null; SetStatus("Automatic update failed. Check for updates to try again."); }
        finally { handingOff = false; }
    }
}

internal sealed record DockInstallation(DockInstallKind Kind, string PackageFamily = "")
{
    internal static DockInstallation Detect()
    {
        try { return DetectCore(); }
        catch (Exception ex) { Log.Write(ex); return new(DockInstallKind.Portable); }
    }

    private static DockInstallation DetectCore()
    {
        try
        {
            var package = Windows.ApplicationModel.Package.Current;
            if (package.Id.Name == "Asteski.WinMacDock") return new(DockInstallKind.Msix, package.Id.FamilyName);
            return new(DockInstallKind.Portable);
        }
        catch (InvalidOperationException) { }
        catch (COMException) { }
        const string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinMacDock";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(keyPath);
                if (key?.GetValue("InstallLocation") is not string path || string.IsNullOrWhiteSpace(path)) continue;
                try
                {
                    if (Path.GetFullPath(path).TrimEnd('\\').Equals(Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                        && File.Exists(Path.Combine(path, "Uninstall.exe")))
                        return new(hive == RegistryHive.CurrentUser ? DockInstallKind.NsisUser : DockInstallKind.NsisMachine);
                }
                catch (ArgumentException) { }
            }
        return new(DockInstallKind.Portable);
    }
}
