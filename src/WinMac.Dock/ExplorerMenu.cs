using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;

namespace WinMac.Dock;
internal static partial class ShellService
{
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExplorerServices
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IExplorerBrowserWindow browser);
    }
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExplorerBrowserWindow
    {
        [PreserveSig] int GetWindow(out nint window);
    }
    internal static Task<Dictionary<nint, string>> ExplorerWindowFoldersAsync(HashSet<nint> handles)
    {
        var completion = new TaskCompletionSource<Dictionary<nint, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var result = new Dictionary<nint, string>();
            object? shell = null, windows = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
                windows = ((dynamic)shell!).Windows();
                foreach (var window in (dynamic)windows!)
                {
                    object? document = null, folder = null, self = null;
                    IExplorerBrowserWindow? browser = null;
                    try
                    {
                        if (window is null) continue;
                        nint handle = (nint)Convert.ToInt64(window.HWND);
                        if (!handles.Contains(handle)) continue;
                        // ShellWindows includes inactive tabs with the same top-level
                        // HWND. Only the selected tab's browser child is visible.
                        if ((object)window is IExplorerServices services)
                        {
                            var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
                            var iid = typeof(IExplorerBrowserWindow).GUID;
                            if (services.QueryService(ref service, ref iid, out browser) >= 0 && browser.GetWindow(out var tab) >= 0
                                && tab != 0 && !Native.IsWindowVisible(tab)) continue;
                        }
                        string? target = null;
                        try
                        {
                            document = window.Document;
                            folder = ((dynamic?)document)?.Folder;
                            self = ((dynamic?)folder)?.Self;
                            target = Convert.ToString(((dynamic?)self)?.Path);
                        }
                        catch (COMException ex) when (ex.ErrorCode == unchecked((int)0x80004005)) { }
                        if (string.IsNullOrEmpty(target))
                        {
                            string? location = Convert.ToString(window.LocationURL);
                            if (!Uri.TryCreate(location, UriKind.Absolute, out var uri) || !uri.IsFile) continue;
                            target = uri.LocalPath;
                        }
                        if (target.Length > 0) result[handle] = target;
                    }
                    // ShellWindows can retain a closing tab after its automation object stops responding.
                    catch (COMException ex) when (ex.ErrorCode == unchecked((int)0x80004005) ||
                                                  ex.ErrorCode == unchecked((int)0x80010108)) { }
                    catch (Exception ex) { Log.Write(ex); }
                    finally { Release(browser); Release(self); Release(folder); Release(document); Release(window); }
                }
            }
            catch (Exception ex) { Log.Write(ex); }
            finally { Release(windows); Release(shell); completion.TrySetResult(result); }
        }) { IsBackground = true, Name = "Dock Explorer locations" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task;
    }
    internal sealed record ExplorerLocation(string Name, string Target, bool Pinned, bool Folder = true);
    internal static IReadOnlyList<ExplorerLocation> ExplorerLocations(bool files, bool folders, int fileLimit, int folderLimit)
    {
        object? shell = null, folder = null, items = null;
        var result = new List<ExplorerLocation>();
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            // Quick access exposes both pinned and frequent folders, in Shell order.
            folder = ((dynamic)shell!).NameSpace("shell:::{3936e9e4-d92c-4eee-a85a-bc16d5ea0819}");
            if (folder == null) return result;
            items = ((dynamic)folder).Items();
            foreach (var entry in (dynamic)items!)
            {
                try
                {
                    if (!(bool)entry.IsFolder) continue;
                    string target = Convert.ToString(entry.Path) ?? "";
                    string name = Convert.ToString(entry.Name) ?? "";
                    if (target.Length == 0 || name.Length == 0) continue;
                    bool pinned = entry.ExtendedProperty("System.Home.IsPinned") is true;
                    if (pinned) result.Add(new(name, target, true));
                }
                finally { Release(entry); }
            }
            Release(items); items = null; Release(folder); folder = null;
            string recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            folder = ((dynamic)shell).NameSpace(recent);
            foreach (var path in Directory.EnumerateFiles(recent, "*.lnk").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                object? entry = null, link = null, target = null;
                try
                {
                    entry = ((dynamic)folder!).ParseName(Path.GetFileName(path));
                    link = ((dynamic)entry!).GetLink;
                    target = ((dynamic)link!).Target;
                    if (target == null) continue;
                    bool isFolder = (bool)((dynamic)target).IsFolder;
                    if (!(isFolder ? folders : files)) continue;
                    string targetPath = Convert.ToString(((dynamic)target).Path) ?? "";
                    string name = Convert.ToString(((dynamic)target).Name) ?? "";
                    if (!Path.IsPathFullyQualified(targetPath)) continue;
                    if (result.Count(p => !p.Pinned && p.Folder == isFolder) < (isFolder ? folderLimit : fileLimit) && targetPath.Length > 0 && name.Length > 0 && !result.Any(p => p.Target.Equals(targetPath, StringComparison.OrdinalIgnoreCase)))
                        result.Add(new(name, targetPath, false, isFolder));
                    if ((!files || result.Count(p => !p.Pinned && !p.Folder) >= fileLimit) &&
                        (!folders || result.Count(p => !p.Pinned && p.Folder) >= folderLimit)) break;
                }
                catch (Exception ex) { Log.Write(ex); }
                finally { Release(target); Release(link); Release(entry); }
            }
        }
        catch (Exception ex) { Log.Write(ex); }
        finally { Release(items); Release(folder); Release(shell); }
        return result.DistinctBy(p => p.Target, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

internal sealed partial class DockWindow
{
    private readonly Dictionary<nint, string> explorerFolderTargets = [];
    private Task<Dictionary<nint, string>>? explorerMenuFolders;
    private long explorerMenuFoldersStamp;
    private Task<Dictionary<nint, string>> ExplorerMenuFolders()
    {
        if (explorerMenuFolders == null || System.Diagnostics.Stopwatch.GetElapsedTime(explorerMenuFoldersStamp).TotalMilliseconds >= 500)
        {
            explorerMenuFoldersStamp = System.Diagnostics.Stopwatch.GetTimestamp();
            var handles = ReadDockWindows().Where(window => IsFileExplorer(new DockItem { ExecutablePath = window.ExecutablePath })).Select(window => window.Handle).ToHashSet();
            explorerMenuFolders = ShellService.ExplorerWindowFoldersAsync(handles);
        }
        return explorerMenuFolders;
    }
    private bool refreshingExplorerFolders;
    private long explorerFoldersStamp;
    private nint ExplorerLocationIconWindow(DockEntry entry)
    {
        if (entry.IsPinned || entry.Window == null || !IsFileExplorer(entry.Item)) return 0;
        if (!UsesWindowThumbnail(entry)) return entry.Window.Handle;
        return Settings.UseExplorerLocationThumbnailBadge ? ThumbnailWindowFor(entry).Handle : 0;
    }

    private async Task RefreshExplorerFolderIcons()
    {
        if (closing || refreshingExplorerFolders || System.Diagnostics.Stopwatch.GetElapsedTime(explorerFoldersStamp).TotalMilliseconds < 500) return;
        var handles = buttons.Select(b => ExplorerLocationIconWindow(b.Entry)).Where(handle => handle != 0).ToHashSet();
        foreach (var handle in explorerFolderTargets.Keys.Where(h => !handles.Contains(h)).ToArray()) explorerFolderTargets.Remove(handle);
        if (handles.Count == 0) return;
        refreshingExplorerFolders = true; explorerFoldersStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var locations = await ShellService.ExplorerWindowFoldersAsync(handles);
            if (closing) return;
            foreach (var (handle, target) in locations)
            {
                if (explorerFolderTargets.TryGetValue(handle, out var previous) && previous.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                explorerFolderTargets[handle] = target;
                foreach (var button in buttons.Where(b => ExplorerLocationIconWindow(b.Entry) == handle).ToArray())
                    // The thumbnail is a Border with an ImageBrush. Update only the app badge.
                    if (button.Icon is Grid host && host.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().LastOrDefault() is { } image
                        && host.Children.OfType<FontIcon>().FirstOrDefault() is { } fallback)
                        await LoadIcon(button.Entry.Item, image, fallback, host, false, handle);
            }
        }
        catch (Exception ex) { Log.Write(ex); }
        finally { refreshingExplorerFolders = false; }
    }
    private void AddExplorerLocations(MenuFlyout menu, DockItem? item = null)
    {
        var locations = ShellService.ExplorerLocations(item?.ShowRecentFiles ?? false, item?.ShowRecentFolders ?? true,
            Math.Clamp(item?.RecentFileLimit ?? 10, 1, 10), Math.Clamp(item?.RecentFolderLimit ?? 10, 1, 10));
        bool expandedCommands = false, submenuBoundaryAdded = false;
        foreach (bool pinned in new[] { true, false }.OrderBy(pinned => (int)(item == null ? AdditionalCommandsVisibility.Submenu : pinned ? item.ExplorerPinnedCommands : item.ExplorerRecentCommands)))
        {
            var mode = item == null ? AdditionalCommandsVisibility.Submenu : pinned ? item.ExplorerPinnedCommands : item.ExplorerRecentCommands;
            if (mode == AdditionalCommandsVisibility.Hidden) continue;
            var entries = locations.Where(p => p.Pinned == pinned).ToArray();
            if (entries.Length == 0) continue;
            if (mode == AdditionalCommandsVisibility.Submenu && expandedCommands && !submenuBoundaryAdded)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                submenuBoundaryAdded = true;
            }
            var submenu = new MenuFlyoutSubItem { Text = pinned ? L.Text("Pinned") : L.Text("Recent items"), Icon = Glyph(pinned ? "\uE718" : "\uE81C") };
            bool grouped = !pinned && item is { ShowRecentFiles: true, ShowRecentFolders: true };
            bool? previousFolder = null;
            foreach (var location in entries.OrderBy(p => grouped && p.Folder))
            {
                if (grouped && previousFolder != location.Folder)
                {
                    if (previousFolder.HasValue) submenu.Items.Add(new MenuFlyoutSeparator());
                    submenu.Items.Add(new MenuFlyoutItem { Text = location.Folder ? L.Text("Folders") : L.Text("Files"), IsEnabled = false });
                    previousFolder = location.Folder;
                }
                var icon = new ImageIcon();
                var entry = new MenuFlyoutItem { Text = location.Name, Icon = icon };
                entry.Click += (_, _) => TryAction(() => ShellService.Open(location.Target));
                submenu.Items.Add(entry);
                LoadExplorerLocationIcon(icon, location.Target);
            }
            if (mode == AdditionalCommandsVisibility.MainMenu)
            {
                expandedCommands = true;
                if (!grouped || !entries.Any(p => p.Folder) || !entries.Any(p => !p.Folder))
                    menu.Items.Add(new MenuFlyoutItem { Text = submenu.Text, IsEnabled = false });
                var commands = submenu.Items.ToArray(); submenu.Items.Clear();
                foreach (var command in commands) menu.Items.Add(command);
            }
            else menu.Items.Add(submenu);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
    }
    private async void LoadExplorerLocationIcon(ImageIcon icon, string target)
    {
        // ICONONLY asks the Shell for the location's assigned artwork, including
        // known-folder and desktop.ini custom icons, instead of a folder preview.
        icon.Source = await IconService.Load(target, requestedPixels: IconRaster.Pixels(16, scale));
    }
}
