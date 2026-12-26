using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using BedrockLauncher.Classes;
using BedrockLauncher.Handlers;
using BedrockLauncher.UI.Pages.Common;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Pages.Play.Installations
{
    public enum InstallationDataTab { Worlds, Screenshots, Packs }

    /// <summary>
    /// Overlay screen for one installation's save data: worlds, screenshots
    /// and resource/behavior packs. Where they live depends on the layout
    /// (UWP: packageData itself is com.mojang; GDK: worlds/screenshots under
    /// packageData\Users\<account id>\games\com.mojang, packs under
    /// Users\Shared), so all roots are aggregated for reading and imports
    /// are routed by InstallationDataPaths.
    /// </summary>
    public partial class InstallationDataScreen : Page
    {
        private readonly BLInstallation _installation;
        private readonly InstallationDataTab _initialTab;
        private string _packageData;
        private bool _busy;

        private readonly ObservableCollection<WorldEntry> _worlds = new();
        private readonly ObservableCollection<ScreenshotEntry> _screenshots = new();
        private readonly ObservableCollection<PackEntry> _resourcePacks = new();
        private readonly ObservableCollection<PackEntry> _behaviorPacks = new();

        public InstallationDataScreen(BLInstallation installation, InstallationDataTab tab)
        {
            InitializeComponent();
            _installation = installation;
            _initialTab = tab;
            WorldsList.ItemsSource = _worlds;
            ScreenshotsList.ItemsSource = _screenshots;
            ResourcePacksList.ItemsSource = _resourcePacks;
            BehaviorPacksList.ItemsSource = _behaviorPacks;
            Header.Text = string.Format(
                Text("Feature2_Title", "Data of {0}"), installation.DisplayName_Full);
            PackBrowseButton.Content = PackBrowserL10n.T(
                "MCPEDL / CurseForge で探す", "Browse MCPEDL / CurseForge");
            PackCheckUpdatesButton.Content = PackBrowserL10n.T("更新を確認", "Check for updates");
            PackAutoCheckToggle.Content = PackBrowserL10n.T(
                "開いた時に更新を自動チェック", "Auto-check updates on open");
            try
            {
                PackAutoCheckToggle.IsChecked =
                    PackSourceStore.LoadSettings().AutoCheckUpdates;
            }
            catch { PackAutoCheckToggle.IsChecked = true; }
        }

        private static string Text(string key, string fallback)
        {
            // GetResource returns the key itself for a missing entry, so a
            // plain ?? fallback would never apply in other languages.
            string value = BedrockLauncher.Localization.Language.LanguageManager
                .GetResource(key) as string;
            return string.IsNullOrEmpty(value) || value == key ? fallback : value;
        }

        private static string Format(string key, string fallback, params object[] args) =>
            string.Format(Text(key, fallback), args);

        private void SetStatus(string message) => StatusText.Text = message ?? string.Empty;

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowError(string message)
        {
            SetStatus(message);
            MessageBox.Show(message, Text("Feature2_Title_Short", "Installation data"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private bool _autoCheckedOnce;
        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            ShowTab(_initialTab);
            await ReloadAllAsync();
            try
            {
                if (!_autoCheckedOnce && PackSourceStore.LoadSettings().AutoCheckUpdates)
                {
                    _autoCheckedOnce = true;
                    await CheckPackUpdatesAsync(manual: false);
                }
            }
            catch (Exception ex)
            {
                SetStatus(PackBrowserL10n.T("更新チェックに失敗: ", "Update check failed: ") + ex.Message);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) =>
            MainViewModel.Default.SetOverlayFrame(null);

        private void WorldsTab_Click(object sender, RoutedEventArgs e) => ShowTab(InstallationDataTab.Worlds);
        private void ScreenshotsTab_Click(object sender, RoutedEventArgs e) => ShowTab(InstallationDataTab.Screenshots);
        private void PacksTab_Click(object sender, RoutedEventArgs e) => ShowTab(InstallationDataTab.Packs);

        private void ShowTab(InstallationDataTab tab)
        {
            WorldsPanel.Visibility = tab == InstallationDataTab.Worlds ? Visibility.Visible : Visibility.Collapsed;
            ScreenshotsPanel.Visibility = tab == InstallationDataTab.Screenshots ? Visibility.Visible : Visibility.Collapsed;
            PacksPanel.Visibility = tab == InstallationDataTab.Packs ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------- paths ----------

        private string PackageData
        {
            get
            {
                if (_packageData != null) return _packageData;
                _packageData = MainDataModel.Default.FilePaths.GetInstallationPackageDataPath(
                    Properties.LauncherSettings.Default.CurrentProfileUUID, _installation.DirectoryName_Full);
                if (string.IsNullOrEmpty(_packageData))
                    throw new InvalidOperationException(Text("Feature2_NoDataFolder",
                        "The data folder of this installation could not be found."));
                return _packageData;
            }
        }

        private BedrockLauncher.UpdateProcessor.Enums.PackageType? PackageType =>
            _installation.Version?.PackageType;

        // Reading aggregates every com.mojang root (each GDK account, Shared,
        // UWP-direct); writing/opening routes to the root the game reads.
        private List<string> WorldsFolders =>
            InstallationDataPaths.ExistingSubfolders(PackageData, InstallationDataPaths.WorldsFolderName);
        private List<string> ScreenshotsFolders =>
            InstallationDataPaths.ExistingSubfolders(PackageData, InstallationDataPaths.ScreenshotsFolderName);
        private List<string> ResourcePacksFolders =>
            InstallationDataPaths.ExistingSubfolders(PackageData, InstallationDataPaths.ResourcePacksFolderName);
        private List<string> BehaviorPacksFolders =>
            InstallationDataPaths.ExistingSubfolders(PackageData, InstallationDataPaths.BehaviorPacksFolderName);

        private string WorldsFolder => InstallationDataPaths.SubfolderForWrite(
            PackageData, InstallationDataPaths.WorldsFolderName, PackageType);
        private string ScreenshotsFolder => InstallationDataPaths.SubfolderForWrite(
            PackageData, InstallationDataPaths.ScreenshotsFolderName, PackageType);
        private string ResourcePacksFolder => InstallationDataPaths.SubfolderForWrite(
            PackageData, InstallationDataPaths.ResourcePacksFolderName, PackageType);
        private string BehaviorPacksFolder => InstallationDataPaths.SubfolderForWrite(
            PackageData, InstallationDataPaths.BehaviorPacksFolderName, PackageType);

        private static bool IsGameRunning() =>
            Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME).Length > 0;

        private static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
            return unit == 0 ? $"{bytes} B" : $"{size:0.0} {units[unit]}";
        }

        private static long DirectorySize(string path)
        {
            long total = 0;
            try
            {
                foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { /* locked/vanished file */ }
                }
            }
            catch { /* unreadable subtree: report what we could count */ }
            return total;
        }

        private void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_OpenFolder_Failed", "The folder could not be opened: {0}", ex.Message));
            }
        }

        private async Task<bool> ConfirmAsync(string titleKey, string titleFallback,
            string contentKey, string contentFallback, params object[] args)
        {
            var result = await DialogPrompt.ShowDialog_YesNo(
                Text(titleKey, titleFallback), Text(contentKey, contentFallback), args);
            return result == System.Windows.Forms.DialogResult.Yes;
        }

        private async Task ReloadAllAsync()
        {
            try
            {
                SetStatus(Text("Feature2_Loading", "Loading…"));
                await LoadWorldsAsync();
                await LoadScreenshotsAsync();
                await LoadPacksAsync();
                SetStatus(string.Empty);
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_LoadFailed", "The data could not be loaded: {0}", ex.Message));
            }
        }

        // ---------- worlds ----------

        private sealed class WorldEntry
        {
            public string Name { get; set; }
            public string Path { get; set; }
            public string MetaText { get; set; }
            public DateTime Modified { get; set; }
        }

        private async Task LoadWorldsAsync()
        {
            var folders = WorldsFolders;
            var entries = await Task.Run(() =>
            {
                var list = new List<WorldEntry>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string dir in folders
                             .Where(Directory.Exists)
                             .SelectMany(f => Directory.EnumerateDirectories(f)))
                {
                    if (!seen.Add(dir)) continue;
                    string name = Path.GetFileName(dir);
                    try
                    {
                        string levelNameFile = Path.Combine(dir, "levelname.txt");
                        if (File.Exists(levelNameFile))
                        {
                            string levelName = File.ReadAllText(levelNameFile).Trim();
                            if (!string.IsNullOrWhiteSpace(levelName)) name = levelName;
                        }
                    }
                    catch { /* fall back to the folder name */ }
                    DateTime modified;
                    try { modified = Directory.GetLastWriteTime(dir); }
                    catch { modified = DateTime.MinValue; }
                    list.Add(new WorldEntry
                    {
                        Name = name,
                        Path = dir,
                        MetaText = Format("Feature2_World_Meta", "Last updated: {0} · {1} · {2}",
                            modified == DateTime.MinValue ? "-" : modified.ToString("g"),
                            FormatSize(DirectorySize(dir)),
                            Path.GetFileName(dir)),
                        Modified = modified,
                    });
                }
                return list.OrderByDescending(w => w.Modified).ToList();
            });
            _worlds.Clear();
            foreach (var entry in entries) _worlds.Add(entry);
            WorldsEmptyText.Visibility = _worlds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void RefreshWorlds_Click(object sender, RoutedEventArgs e)
        {
            try { await LoadWorldsAsync(); }
            catch (Exception ex) { ShowError(Format("Feature2_LoadFailed", "The data could not be loaded: {0}", ex.Message)); }
        }

        private void OpenWorldsFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(WorldsFolder);

        private void WorldOpen_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is WorldEntry world) OpenFolder(world.Path);
        }

        private async void WorldExport_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as Button)?.Tag is not WorldEntry world) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Text("Feature2_World_Export", "Export as zip"),
                Filter = "ZIP (*.zip)|*.zip",
                FileName = SanitizeFileName(world.Name) + ".zip",
            };
            if (dialog.ShowDialog() != true) return;
            SetBusy(true);
            try
            {
                SetStatus(Format("Feature2_World_Exporting", "Exporting {0}…", world.Name));
                int skipped = await Task.Run(() => ZipDirectory(world.Path, dialog.FileName));
                SetStatus(skipped > 0
                    ? Format("Feature2_World_ExportDoneSkipped",
                        "Exported to {0}, but {1} file(s) could not be read and were skipped.",
                        dialog.FileName, skipped)
                    : Format("Feature2_World_ExportDone", "Exported to {0}.", dialog.FileName));
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_World_ExportFailed", "The world could not be exported: {0}", ex.Message));
            }
            finally { SetBusy(false); }
        }

        private static int ZipDirectory(string sourceDir, string zipPath)
        {
            int skipped = 0;
            string rootName = Path.GetFileName(sourceDir.TrimEnd(Path.DirectorySeparatorChar));
            if (File.Exists(zipPath)) File.Delete(zipPath);
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(sourceDir, file);
                string entryName = rootName + "/" + relative.Replace('\\', '/');
                try
                {
                    archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
            }
            return skipped;
        }

        private async void WorldDuplicate_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as Button)?.Tag is not WorldEntry world) return;
            if (IsGameRunning() && !await ConfirmAsync(
                    "Feature2_GameRunning_Title", "Minecraft is running",
                    "Feature2_World_DuplicateRunning_Text",
                    "Minecraft is currently running. Duplicating a world now can copy it in an inconsistent state. Continue anyway?"))
                return;
            SetBusy(true);
            try
            {
                SetStatus(Format("Feature2_World_Duplicating", "Duplicating {0}…", world.Name));
                string suffix = Text("Feature2_World_CopySuffix", " (copy)");
                await Task.Run(() =>
                {
                    string parent = Path.GetDirectoryName(world.Path);
                    string baseName = Path.GetFileName(world.Path);
                    string dest = Path.Combine(parent, baseName + " - copy");
                    for (int i = 2; Directory.Exists(dest); i++)
                        dest = Path.Combine(parent, $"{baseName} - copy {i}");
                    try { CopyDirectory(world.Path, dest); }
                    catch
                    {
                        try { Directory.Delete(dest, true); } catch { }
                        throw;
                    }
                    string levelNameFile = Path.Combine(dest, "levelname.txt");
                    try
                    {
                        if (File.Exists(levelNameFile))
                            File.WriteAllText(levelNameFile, File.ReadAllText(levelNameFile).Trim() + suffix);
                    }
                    catch { /* the copy itself succeeded; the name is cosmetic */ }
                });
                await LoadWorldsAsync();
                SetStatus(Format("Feature2_World_DuplicateDone", "Duplicated {0}.", world.Name));
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_World_DuplicateFailed", "The world could not be duplicated: {0}", ex.Message));
            }
            finally { SetBusy(false); }
        }

        private static void CopyDirectory(string source, string dest)
        {
            // Manual recursion that never follows junctions/symlinks:
            // EnumerateDirectories(AllDirectories) would copy through a
            // junction and could pull in (or later delete) outside data.
            Directory.CreateDirectory(dest);
            foreach (string file in Directory.EnumerateFiles(source))
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), false);
            foreach (string dir in Directory.EnumerateDirectories(source))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    continue;
                CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
            }
        }

        /// <summary>Deletes a folder only when it is a direct child of the
        /// expected parent and not a junction/symlink.</summary>
        private static void DeleteChildDirectory(string parent, string path)
        {
            string parentFull = Path.GetFullPath(parent)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string pathFull = Path.GetFullPath(path);
            if (!pathFull.StartsWith(parentFull, StringComparison.OrdinalIgnoreCase) ||
                pathFull.Substring(parentFull.Length).Contains(Path.DirectorySeparatorChar))
                throw new InvalidOperationException(
                    "Refusing to delete a folder outside its expected parent: " + path);
            if ((File.GetAttributes(pathFull) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(pathFull, false); // remove the link itself only
                return;
            }
            Directory.Delete(pathFull, true);
        }

        private async void WorldDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as Button)?.Tag is not WorldEntry world) return;
            if (IsGameRunning() && !await ConfirmAsync(
                    "Feature2_GameRunning_Title", "Minecraft is running",
                    "Feature2_World_DeleteRunning_Text",
                    "Minecraft is currently running. Deleting a world now can fail or leave it half-deleted. Continue anyway?"))
                return;
            if (!await ConfirmAsync(
                    "Feature2_World_Delete_Title", "Delete world",
                    "Feature2_World_Delete_Text",
                    "Delete the world \"{0}\" permanently? It is not moved to the recycle bin and cannot be restored.",
                    world.Name))
                return;
            SetBusy(true);
            try
            {
                string worldsFolder = Path.GetDirectoryName(world.Path);
                await Task.Run(() => DeleteChildDirectory(worldsFolder, world.Path));
                await LoadWorldsAsync();
                SetStatus(Format("Feature2_World_DeleteDone", "Deleted {0}.", world.Name));
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_World_DeleteFailed", "The world could not be deleted: {0}", ex.Message));
            }
            finally { SetBusy(false); }
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.', ' ');
            return string.IsNullOrWhiteSpace(name) ? "world" : name;
        }

        // ---------- screenshots ----------

        private sealed class ScreenshotEntry
        {
            public string FileName { get; set; }
            public string Path { get; set; }
            public string ToolTipText { get; set; }
            public BitmapImage Thumbnail { get; set; }
        }

        private async Task LoadScreenshotsAsync()
        {
            var folders = ScreenshotsFolders;
            var files = await Task.Run(() =>
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                return folders
                    .Where(Directory.Exists)
                    .SelectMany(f => new DirectoryInfo(f)
                        .EnumerateFiles("*", SearchOption.AllDirectories))
                    .Where(f => new[] { ".png", ".jpg", ".jpeg", ".bmp" }
                        .Contains(f.Extension.ToLowerInvariant()))
                    .Where(f => seen.Add(f.FullName))
                    .OrderByDescending(f => f.LastWriteTime)
                    .ToList();
            });
            var entries = await Task.Run(() => files.Take(200).Select(file =>
                new ScreenshotEntry
                {
                    FileName = file.Name,
                    Path = file.FullName,
                    ToolTipText = $"{file.Name}\n{file.LastWriteTime:g} · {FormatSize(file.Length)}",
                    Thumbnail = LoadThumbnail(file.FullName),
                }).ToList());
            _screenshots.Clear();
            foreach (var entry in entries) _screenshots.Add(entry);
            ScreenshotsEmptyText.Visibility = _screenshots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static BitmapImage LoadThumbnail(string path)
        {
            try
            {
                var image = new BitmapImage();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 352; // 2x the 176px display width
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch { return null; }
        }

        private async void RefreshScreenshots_Click(object sender, RoutedEventArgs e)
        {
            try { await LoadScreenshotsAsync(); }
            catch (Exception ex) { ShowError(Format("Feature2_LoadFailed", "The data could not be loaded: {0}", ex.Message)); }
        }

        private void OpenScreenshotsFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(ScreenshotsFolder);

        private void ScreenshotOpen_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not ScreenshotEntry shot) return;
            try
            {
                Process.Start(new ProcessStartInfo(shot.Path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_Screenshots_OpenFailed", "The screenshot could not be opened: {0}", ex.Message));
            }
        }

        // ---------- packs ----------

        private sealed class PackEntry
        {
            public string Name { get; set; }
            public string Path { get; set; }
            public string MetaText { get; set; }
            public string Uuid { get; set; }
            public string Version { get; set; }
            public PackSourceRecord Record { get; set; }
            public string UpdateText => PackBrowserL10n.T("更新あり → 更新する", "Update available → Update");
            public Visibility UpdateVisibility =>
                Record?.UpdateAvailable == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task LoadPacksAsync()
        {
            var resourceFolders = ResourcePacksFolders;
            var behaviorFolders = BehaviorPacksFolders;
            var resource = await Task.Run(() =>
                resourceFolders.SelectMany(ReadPacks).ToList());
            var behavior = await Task.Run(() =>
                behaviorFolders.SelectMany(ReadPacks).ToList());
            _resourcePacks.Clear();
            foreach (var pack in resource) _resourcePacks.Add(pack);
            _behaviorPacks.Clear();
            foreach (var pack in behavior) _behaviorPacks.Add(pack);
            ApplyPackSourceBadges();
            ResourcePacksEmptyText.Visibility = _resourcePacks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            BehaviorPacksEmptyText.Visibility = _behaviorPacks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static List<PackEntry> ReadPacks(string folder)
        {
            var list = new List<PackEntry>();
            if (!Directory.Exists(folder)) return list;
            foreach (string dir in Directory.EnumerateDirectories(folder))
            {
                string name = Path.GetFileName(dir);
                string version = null;
                string uuid = null;
                try
                {
                    string manifestPath = Path.Combine(dir, "manifest.json");
                    if (File.Exists(manifestPath))
                    {
                        var header = JObject.Parse(File.ReadAllText(manifestPath))["header"] as JObject;
                        string manifestName = header?["name"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(manifestName)) name = manifestName;
                        version = FormatManifestVersion(header?["version"]);
                        uuid = header?["uuid"]?.Value<string>();
                    }
                }
                catch { /* broken manifest: show the folder as-is */ }
                string meta = FormatSize(DirectorySize(dir));
                if (!string.IsNullOrEmpty(version))
                    meta = Format("Feature2_Packs_Meta", "Version {0} · {1} · {2}",
                        version, meta, Path.GetFileName(dir));
                else
                    meta = meta + " · " + Path.GetFileName(dir);
                list.Add(new PackEntry
                {
                    Name = name, Path = dir, MetaText = meta,
                    Uuid = uuid, Version = version,
                });
            }
            return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static string FormatManifestVersion(JToken version)
        {
            if (version is JArray array)
                return string.Join(".", array.Select(v => v.ToString()));
            return version?.Value<string>();
        }

        private async void RefreshPacks_Click(object sender, RoutedEventArgs e)
        {
            try { await LoadPacksAsync(); }
            catch (Exception ex) { ShowError(Format("Feature2_LoadFailed", "The data could not be loaded: {0}", ex.Message)); }
        }

        private void OpenResourcePacksFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(ResourcePacksFolder);
        private void OpenBehaviorPacksFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(BehaviorPacksFolder);

        private void PackOpen_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is PackEntry pack) OpenFolder(pack.Path);
        }

        private async void PackDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as Button)?.Tag is not PackEntry pack) return;
            if (!await ConfirmAsync(
                    "Feature2_Packs_Delete_Title", "Delete pack",
                    "Feature2_Packs_Delete_Text",
                    "Delete the pack \"{0}\" permanently? It is not moved to the recycle bin and cannot be restored.",
                    pack.Name))
                return;
            SetBusy(true);
            try
            {
                string packsFolder = Path.GetDirectoryName(pack.Path);
                await Task.Run(() => DeleteChildDirectory(packsFolder, pack.Path));
                await LoadPacksAsync();
                SetStatus(Format("Feature2_Packs_DeleteDone", "Deleted {0}.", pack.Name));
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_Packs_DeleteFailed", "The pack could not be deleted: {0}", ex.Message));
            }
            finally { SetBusy(false); }
        }

        private void Packs_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = GetDroppedPackFiles(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private static List<string> GetDroppedPackFiles(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return new List<string>();
            var files = e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
            return files.Where(f => new[] { ".mcpack", ".mcaddon", ".zip" }
                .Contains(Path.GetExtension(f).ToLowerInvariant())).ToList();
        }

        private async void Packs_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (_busy) return;
            var files = GetDroppedPackFiles(e);
            if (files.Count == 0)
            {
                ShowError(Text("Feature2_Packs_DropUnsupported",
                    "Only .mcpack, .mcaddon and .zip pack files can be dropped here."));
                return;
            }
            SetBusy(true);
            try
            {
                foreach (string file in files)
                    await ImportPackFileAsync(file);
                await LoadPacksAsync();
            }
            catch (Exception ex)
            {
                ShowError(Format("Feature2_Packs_ImportFailed", "The pack could not be imported: {0}", ex.Message));
            }
            finally { SetBusy(false); }
        }

        /// <summary>
        /// Imports one .mcpack/.mcaddon/.zip: extracts to a staging folder
        /// (zip-slip safe), finds every manifest.json (an .mcaddon can bundle
        /// several packs, possibly as nested .mcpack files), and moves each
        /// pack into resource_packs or behavior_packs by its module type.
        /// </summary>
        internal sealed class ImportedPack
        {
            public string Name;
            public string Uuid;
            public string Version;
            public string ModuleType;
            public string DestFolderName;
        }

        private async Task<List<ImportedPack>> ImportPackFileAsync(
            string file, bool forceOverwrite = false)
        {
            var imported = new List<ImportedPack>();
            SetStatus(Format("Feature2_Packs_Importing", "Importing {0}…", Path.GetFileName(file)));
            string staging = Path.Combine(Path.GetTempPath(),
                "BedrockLauncher-pack-" + Guid.NewGuid().ToString("N"));
            try
            {
                var packs = await Task.Run(() =>
                {
                    Directory.CreateDirectory(staging);
                    ExtractZipSafely(file, staging);
                    // Nested .mcpack files inside an .mcaddon.
                    foreach (string nested in Directory
                        .EnumerateFiles(staging, "*.mcpack", SearchOption.AllDirectories).ToList())
                    {
                        string nestedDir = Path.Combine(staging,
                            "__nested_" + Path.GetFileNameWithoutExtension(nested) + "_" +
                            Guid.NewGuid().ToString("N").Substring(0, 8));
                        Directory.CreateDirectory(nestedDir);
                        ExtractZipSafely(nested, nestedDir);
                        File.Delete(nested);
                    }
                    return FindPackRoots(staging)
                        .Select(root => (Root: root, Manifest: ReadManifest(root)))
                        .ToList();
                });

                if (packs.Count == 0)
                    throw new InvalidOperationException(Format("Feature2_Packs_NoManifest",
                        "\"{0}\" does not contain a pack manifest (manifest.json).",
                        Path.GetFileName(file)));

                foreach (var (root, manifest) in packs)
                {
                    string targetFolder = manifest.ModuleType switch
                    {
                        "resources" => ResourcePacksFolder,
                        "data" => BehaviorPacksFolder,
                        _ => throw new InvalidOperationException(Format(
                            "Feature2_Packs_UnsupportedType",
                            "The pack \"{0}\" is of type \"{1}\", which cannot be imported here.",
                            manifest.Name, manifest.ModuleType ?? "?")),
                    };
                    string destName = SanitizeFileName(
                        Path.GetFileNameWithoutExtension(file) +
                        (packs.Count > 1 ? " - " + manifest.Name : string.Empty));
                    string dest = Path.Combine(targetFolder, destName);
                    if (Directory.Exists(dest) && !forceOverwrite && !await ConfirmAsync(
                            "Feature2_Packs_Overwrite_Title", "Pack already exists",
                            "Feature2_Packs_Overwrite_Text",
                            "\"{0}\" already exists. Replace it with the imported pack?", destName))
                    {
                        SetStatus(Format("Feature2_Packs_ImportSkipped", "Skipped {0}.", destName));
                        continue;
                    }
                    await Task.Run(() =>
                    {
                        Directory.CreateDirectory(targetFolder);
                        // Copy beside the destination first, then swap, so
                        // a failed copy never destroys the existing pack.
                        string staged = dest + ".importing-" +
                            Guid.NewGuid().ToString("N").Substring(0, 8);
                        string replaced = dest + ".replaced-" +
                            Guid.NewGuid().ToString("N").Substring(0, 8);
                        try
                        {
                            CopyDirectory(root, staged);
                            bool hadOld = Directory.Exists(dest);
                            if (hadOld) Directory.Move(dest, replaced);
                            try { Directory.Move(staged, dest); }
                            catch
                            {
                                if (hadOld && !Directory.Exists(dest))
                                    Directory.Move(replaced, dest);
                                throw;
                            }
                            if (hadOld)
                            {
                                try { Directory.Delete(replaced, true); } catch { }
                            }
                        }
                        finally
                        {
                            try { if (Directory.Exists(staged)) Directory.Delete(staged, true); }
                            catch { }
                        }
                    });
                    imported.Add(new ImportedPack
                    {
                        Name = manifest.Name,
                        Uuid = manifest.Uuid,
                        Version = manifest.Version,
                        ModuleType = manifest.ModuleType,
                        DestFolderName = destName,
                    });
                    SetStatus(Format("Feature2_Packs_ImportDone", "Imported {0}.", manifest.Name));
                }
                return imported;
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                catch { /* temp folder cleanup is best effort */ }
            }
        }

        private sealed class PackManifest
        {
            public string Name;
            public string ModuleType;
            public string Uuid;
            public string Version;
        }

        private static List<string> FindPackRoots(string staging)
        {
            var roots = new List<string>();
            foreach (string manifest in Directory
                .EnumerateFiles(staging, "manifest.json", SearchOption.AllDirectories))
            {
                string root = Path.GetDirectoryName(manifest);
                // Skip manifests nested inside another pack root.
                if (roots.Any(r => root.StartsWith(r + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)))
                    continue;
                roots.RemoveAll(r => r.StartsWith(root + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase));
                roots.Add(root);
            }
            return roots;
        }

        private static PackManifest ReadManifest(string packRoot)
        {
            string manifestPath = Path.Combine(packRoot, "manifest.json");
            JObject json;
            try { json = JObject.Parse(File.ReadAllText(manifestPath)); }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"manifest.json could not be read ({ex.Message}).", ex);
            }
            var header = json["header"] as JObject;
            string name = header?["name"]?.Value<string>();
            string uuid = header?["uuid"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(uuid))
                throw new InvalidOperationException(
                    "manifest.json is missing header.name or header.uuid.");
            string moduleType = (json["modules"] as JArray)?
                .OfType<JObject>()
                .Select(m => m["type"]?.Value<string>())
                .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            return new PackManifest
            {
                Name = name,
                ModuleType = moduleType,
                Uuid = uuid,
                Version = FormatManifestVersion(header?["version"]),
            };
        }

        // ---------- pack browser / updates ----------

        private string InstallationKey =>
            Properties.LauncherSettings.Default.CurrentProfileUUID + "/" +
            _installation.DirectoryName_Full;

        private void PackBrowse_Click(object sender, RoutedEventArgs e) =>
            MainViewModel.Default.SetOverlayFrame(
                new PackBrowserScreen(_installation, this));

        private void PackAutoCheckToggle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var settings = PackSourceStore.LoadSettings();
                settings.AutoCheckUpdates = PackAutoCheckToggle.IsChecked == true;
                PackSourceStore.SaveSettings(settings);
            }
            catch (Exception ex) { ShowError(ex.Message); }
        }

        /// <summary>
        /// Imports a file downloaded by the pack browser and records where
        /// it came from, so later update checks can find it again.
        /// </summary>
        internal async Task ImportDownloadedPackAsync(
            string tempFile, PackListing listing, PackFileChoice file)
        {
            var imported = await ImportPackFileAsync(tempFile);
            if (imported.Count == 0)
                throw new InvalidOperationException(PackBrowserL10n.T(
                    "パックが導入されませんでした。", "No pack was installed."));
            var records = PackSourceStore.LoadSources();
            foreach (var pack in imported)
            {
                records.RemoveAll(r => r.InstallationKey == InstallationKey &&
                    !string.IsNullOrEmpty(pack.Uuid) &&
                    string.Equals(r.ManifestUuid, pack.Uuid, StringComparison.OrdinalIgnoreCase));
                records.Add(new PackSourceRecord
                {
                    InstallationKey = InstallationKey,
                    Source = listing.Source,
                    SourceId = listing.Id,
                    PageUrl = listing.PageUrl,
                    PackName = pack.Name,
                    ManifestUuid = pack.Uuid,
                    ManifestVersion = pack.Version,
                    FileId = file.FileId,
                    FileName = file.FileName,
                    FileDate = file.FileDate,
                    InstalledFolder = pack.DestFolderName,
                });
            }
            PackSourceStore.SaveSources(records);
            await LoadPacksAsync();
        }

        private void ApplyPackSourceBadges()
        {
            List<PackSourceRecord> records;
            try { records = PackSourceStore.LoadSources(); }
            catch (Exception ex)
            {
                Trace.WriteLine("Pack source badges unavailable: " + ex.Message);
                return;
            }
            foreach (var entry in _resourcePacks.Concat(_behaviorPacks))
            {
                entry.Record = records.FirstOrDefault(r =>
                    r.InstallationKey == InstallationKey &&
                    ((!string.IsNullOrEmpty(entry.Uuid) &&
                      string.Equals(r.ManifestUuid, entry.Uuid,
                          StringComparison.OrdinalIgnoreCase)) ||
                     string.Equals(r.InstalledFolder, Path.GetFileName(entry.Path),
                         StringComparison.OrdinalIgnoreCase)));
                if (entry.Record?.UpdateAvailable == true &&
                    !entry.MetaText.Contains("⬆"))
                    entry.MetaText = "⬆ " + PackBrowserL10n.T("更新あり", "Update available") +
                        " · " + entry.MetaText;
            }
        }

        private async void PackCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            SetBusy(true);
            try { await CheckPackUpdatesAsync(manual: true); }
            catch (Exception ex)
            {
                ShowError(PackBrowserL10n.T("更新チェックに失敗しました: ",
                    "Update check failed: ") + ex.Message);
            }
            finally { SetBusy(false); }
        }

        /// <summary>
        /// Checks recorded packs against their source. Notification only:
        /// nothing is overwritten until the user presses the update button.
        /// </summary>
        private async Task CheckPackUpdatesAsync(bool manual)
        {
            var records = PackSourceStore.LoadSources()
                .Where(r => r.InstallationKey == InstallationKey).ToList();
            if (records.Count == 0)
            {
                if (manual)
                    SetStatus(PackBrowserL10n.T(
                        "MCPEDL / CurseForge から導入したパックがまだありません。",
                        "No packs installed from MCPEDL / CurseForge yet."));
                return;
            }
            var settings = PackSourceStore.LoadSettings();
            string gameVersion = PackVersionUtil.ExtractGameVersion(_installation.VersionName);
            int updates = 0;
            var errors = new List<string>();
            foreach (var record in records)
            {
                try
                {
                    PackFileChoice latest;
                    if (record.Source == "curseforge")
                    {
                        if (string.IsNullOrWhiteSpace(settings.CurseForgeApiKey))
                        {
                            errors.Add(PackBrowserL10n.T(
                                $"{record.PackName}: CurseForge APIキー未設定",
                                $"{record.PackName}: no CurseForge API key"));
                            continue;
                        }
                        latest = await CurseForgeClient.GetLatestFileAsync(
                            settings, record.SourceId, gameVersion);
                    }
                    else
                    {
                        var (_, files, _) = await McpedlClient.GetDetailAsync(record.PageUrl);
                        latest = files.FirstOrDefault();
                        if (latest == null)
                        {
                            errors.Add(PackBrowserL10n.T(
                                $"{record.PackName}: 直リンクが無いので確認できません",
                                $"{record.PackName}: no direct link, cannot check"));
                            continue;
                        }
                    }

                    bool isNewer =
                        (!string.IsNullOrEmpty(latest.FileId) &&
                         !string.IsNullOrEmpty(record.FileId) &&
                         latest.FileId != record.FileId &&
                         (record.Source != "curseforge" ||
                          (long.TryParse(latest.FileId, out long newId) &&
                           long.TryParse(record.FileId, out long oldId) && newId > oldId))) ||
                        (latest.FileDate != null && record.FileDate != null &&
                         latest.FileDate > record.FileDate);
                    record.UpdateAvailable = isNewer;
                    record.UpdateFileId = isNewer ? latest.FileId : null;
                    record.UpdateFileName = isNewer ? latest.FileName : null;
                    record.UpdateFileDate = isNewer ? latest.FileDate : null;
                    if (isNewer) updates++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{record.PackName}: {ex.Message}");
                    // Rate limited: stop instead of hammering the source
                    // with the remaining records.
                    if (ex.Message.Contains("429")) break;
                }
            }

            var all = PackSourceStore.LoadSources();
            foreach (var record in records)
            {
                int i = all.FindIndex(r => r.InstallationKey == record.InstallationKey &&
                    r.ManifestUuid == record.ManifestUuid && r.SourceId == record.SourceId);
                if (i >= 0) all[i] = record;
            }
            PackSourceStore.SaveSources(all);
            await LoadPacksAsync();

            string message = updates > 0
                ? PackBrowserL10n.T($"{updates} 件のパックに更新があります。",
                    $"{updates} pack update(s) available.")
                : PackBrowserL10n.T("パックは最新です。", "Packs are up to date.");
            if (errors.Count > 0)
                message += " " + PackBrowserL10n.T("確認できなかったもの: ",
                    "Could not check: ") + string.Join("; ", errors);
            SetStatus(message);
            if (manual && errors.Count > 0) ShowError(message);
        }

        private async void PackUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as Button)?.Tag is not PackEntry entry ||
                entry.Record == null) return;
            var record = entry.Record;
            SetBusy(true);
            string backupDir = null;
            try
            {
                var settings = PackSourceStore.LoadSettings();
                string gameVersion = PackVersionUtil.ExtractGameVersion(_installation.VersionName);
                PackFileChoice file;
                if (record.Source == "curseforge")
                {
                    file = await CurseForgeClient.GetLatestFileAsync(
                        settings, record.SourceId, gameVersion);
                }
                else
                {
                    var (_, files, _) = await McpedlClient.GetDetailAsync(record.PageUrl);
                    file = files.FirstOrDefault();
                }
                if (file == null || string.IsNullOrEmpty(file.DownloadUrl))
                {
                    ShowError(file?.NoDirectLinkReason ?? PackBrowserL10n.T(
                        "直接ダウンロードできるリンクがありません。詳細ページを開きます。",
                        "No direct download link. Opening the detail page."));
                    try
                    {
                        Process.Start(new ProcessStartInfo(record.PageUrl)
                            { UseShellExecute = true });
                    }
                    catch { /* error already shown */ }
                    return;
                }

                SetStatus(PackBrowserL10n.T($"ダウンロード中: {file.FileName}",
                    $"Downloading: {file.FileName}"));
                var progress = new Progress<double>(p => SetStatus(
                    PackBrowserL10n.T($"ダウンロード中: {file.FileName} ({p:P0})",
                        $"Downloading: {file.FileName} ({p:P0})")));
                string tempFile = await PackHttp.DownloadToTempAsync(
                    file.DownloadUrl, file.FileName, file.Size, file.Sha1, progress);
                _updateTempFile = tempFile;

                // Back up the old pack folder; roll back on any failure.
                backupDir = Path.Combine(
                    MainDataModel.Default.FilePaths.ExecutableDataDirectory,
                    "pack-backups",
                    SanitizeFileName(entry.Name) + "-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backupDir));
                    CopyDirectory(entry.Path, backupDir);
                });

                List<ImportedPack> imported;
                try
                {
                    imported = await ImportPackFileAsync(tempFile, forceOverwrite: true);
                    if (imported.Count == 0)
                        throw new InvalidOperationException(PackBrowserL10n.T(
                            "新しいパックが導入されませんでした。",
                            "The new pack was not installed."));
                }
                catch
                {
                    await Task.Run(() =>
                    {
                        if (Directory.Exists(entry.Path)) Directory.Delete(entry.Path, true);
                        CopyDirectory(backupDir, entry.Path);
                    });
                    throw;
                }

                // If the new file installed under a different folder name,
                // remove the old folder (same uuid; backup already made)
                // so the game does not see two copies of the pack.
                if (!string.Equals(Path.GetFileName(entry.Path),
                        imported[0].DestFolderName, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(entry.Path))
                {
                    string parentFolder = Path.GetDirectoryName(entry.Path);
                    await Task.Run(() => DeleteChildDirectory(parentFolder, entry.Path));
                }

                var all = PackSourceStore.LoadSources();
                var stored = all.FirstOrDefault(r =>
                    r.InstallationKey == record.InstallationKey &&
                    r.ManifestUuid == record.ManifestUuid);
                if (stored != null)
                {
                    stored.FileId = file.FileId;
                    stored.FileName = file.FileName;
                    stored.FileDate = file.FileDate;
                    stored.ManifestVersion = imported[0].Version;
                    stored.InstalledFolder = imported[0].DestFolderName;
                    stored.UpdateAvailable = false;
                    stored.UpdateFileId = null;
                    stored.UpdateFileName = null;
                    stored.UpdateFileDate = null;
                    PackSourceStore.SaveSources(all);
                }
                await LoadPacksAsync();
                SetStatus(PackBrowserL10n.T(
                    $"更新しました: {entry.Name}（旧版は {backupDir} に退避）",
                    $"Updated: {entry.Name} (old version backed up to {backupDir})"));
            }
            catch (Exception ex)
            {
                ShowError(PackBrowserL10n.T("更新に失敗しました: ",
                    "Update failed: ") + ex.Message);
            }
            finally
            {
                SetBusy(false);
                if (_updateTempFile != null)
                {
                    try { Directory.Delete(Path.GetDirectoryName(_updateTempFile), true); }
                    catch { }
                    _updateTempFile = null;
                }
            }
        }

        private string _updateTempFile;

        private static void ExtractZipSafely(string zipPath, string destDir)
        {
            string destFull = Path.GetFullPath(destDir)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count > 100000)
                throw new InvalidOperationException("The archive contains too many entries.");
            long totalBytes = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // folder entry
                totalBytes += entry.Length;
                if (totalBytes > 4L * 1024 * 1024 * 1024)
                    throw new InvalidOperationException("The archive is too large when extracted.");
                // ':' would address an NTFS alternate data stream; trailing
                // dots/spaces and reserved device names are unsafe too.
                if (entry.FullName.Contains(':'))
                    throw new InvalidOperationException(
                        $"The archive contains an unsafe path: {entry.FullName}");
                string dest = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
                if (!seen.Add(dest))
                    throw new InvalidOperationException(
                        $"The archive contains a duplicate path: {entry.FullName}");
                if (!dest.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"The archive contains an unsafe path: {entry.FullName}");
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                entry.ExtractToFile(dest, true);
            }
        }
    }
}
