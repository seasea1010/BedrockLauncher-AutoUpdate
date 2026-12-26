using BedrockLauncher.Core;
using BedrockLauncher.ViewModels;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace BedrockLauncher.Pages.Settings
{
    public partial class AboutPage : Page
    {
        private bool _updateBusy;
        private DateTime? _lastCheckedAt;
        private long _packageCacheBytes = -1;

        public AboutPage()
        {
            InitializeComponent();
            Loaded += AboutPage_Loaded;
        }

        private void Page_Initialized(object sender, EventArgs e)
        {
        }

        private async void AboutPage_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshUpdateMeta();
            InitExtraTools();
            await RefreshStorageAsync();
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            if (button?.Tag != null)
                JemExtensions.WebExtensions.LaunchWebLink(button.Tag.ToString());
            e.Handled = true;
        }

        // ---------- helpers ----------

        private static string L(string key, string fallback, params object[] args)
        {
            string text = BedrockLauncher.Localization.Language.LanguageManager.GetResource(key) as string;
            if (string.IsNullOrEmpty(text) || text == key) text = fallback;
            if (args == null || args.Length == 0) return text;
            try { return string.Format(text, args); }
            catch { return text; }
        }

        private void SetUpdateBusy(bool busy, string status)
        {
            _updateBusy = busy;
            CheckForUpdatesButton.IsEnabled = !busy;
            ForceUpdateButton.IsEnabled = !busy;
            if (status != null) UpdateStatusText.Text = status;
        }

        private void RefreshUpdateMeta()
        {
            var updater = MainDataModel.Updater;
            string latest = updater?.LatestStableRelease?.tag_name;
            string latestText = string.IsNullOrEmpty(latest)
                ? L("Update_LatestUnknown", "Latest stable release: not checked yet")
                : L("Update_LatestKnown", "Latest stable release: {0}", latest);
            string checkedText = _lastCheckedAt.HasValue
                ? L("Update_LastChecked", "Last checked: {0}", _lastCheckedAt.Value.ToString("yyyy-MM-dd HH:mm:ss"))
                : !string.IsNullOrEmpty(latest)
                    // A latest version is known, so a check (startup or
                    // elsewhere) did happen; "never" would contradict it.
                    ? L("Update_LastCheckedEarlier", "Last checked: earlier this session")
                    : L("Update_NeverChecked", "Last checked: never (this session)");
            UpdateMetaText.Text = latestText + "  /  " + checkedText;
        }

        private string DescribeUpdateState()
        {
            var updater = MainDataModel.Updater;
            string latest = updater?.LatestStableRelease?.tag_name;
            if (!string.IsNullOrEmpty(updater?.LastCheckError))
                // The last check failed: say so instead of presenting a
                // stale latest version as the current state.
                return L("Update_CheckFailed", "Could not check for updates. Check your internet connection and try again.") +
                       " (" + updater.LastCheckError + ")" +
                       (string.IsNullOrEmpty(latest) ? ""
                           : " " + L("Update_LastKnownLatest", "Last known latest stable release: {0}.", latest));
            if (string.IsNullOrEmpty(latest))
                return L("Update_CheckFailed", "Could not check for updates. Check your internet connection and try again.");
            if (AutoUpdatePlanner.IsNewer(updater.CurrentVersion, latest))
                return L("Update_StatusAvailable", "BedrockLauncher {0} is available (current version {1}).", latest, updater.CurrentVersion)
                       + " " + L("Update_StatusForkWarning",
                           "Installing the official release replaces this customized build and removes its added features, so it is never installed without confirmation.");
            if (AutoUpdatePlanner.IsNewer(latest, updater.CurrentVersion))
                return L("Update_StatusNewerThanUpstream",
                    "This build ({0}) is already newer than the latest official release ({1}). There is nothing to download.",
                    updater.CurrentVersion, latest);
            return L("Update_StatusUpToDate", "BedrockLauncher is up to date (version {0}).", updater.CurrentVersion);
        }

        // ---------- update buttons ----------

        private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_updateBusy) return;
            SetUpdateBusy(true, L("Update_Checking", "Checking for updates…"));
            try
            {
                await MainDataModel.Updater.CheckManuallyAsync();
                _lastCheckedAt = DateTime.Now;
                UpdateStatusText.Text = DescribeUpdateState();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Manual update check failed: " + ex);
                UpdateStatusText.Text = L("Update_CheckError", "Update check failed: {0}", ex.Message);
                MessageBox.Show(UpdateStatusText.Text,
                    L("Update_Title", "BedrockLauncher Updates"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                SetUpdateBusy(false, null);
                RefreshUpdateMeta();
            }
        }

        private async void ForceUpdateButton_Click(object sender, RoutedEventArgs e)
        {
            if (_updateBusy) return;
            SetUpdateBusy(true, L("Update_Getting", "Getting the update…"));
            try
            {
                // Await the real check + confirmation instead of guessing
                // with a fixed delay: a slow check used to re-enable the
                // buttons and stamp "last checked" while still running.
                await MainDataModel.Updater.UpdateButtonAsync(sender, e);
                _lastCheckedAt = DateTime.Now;
                UpdateStatusText.Text = DescribeUpdateState();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Manual update failed: " + ex);
                UpdateStatusText.Text = L("Update_CheckError", "Update check failed: {0}", ex.Message);
                MessageBox.Show(UpdateStatusText.Text,
                    L("Update_Title", "BedrockLauncher Updates"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                SetUpdateBusy(false, null);
                RefreshUpdateMeta();
            }
        }

        private void OpenReleasesButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                JemExtensions.WebExtensions.LaunchWebLink(Constants.UPDATES_RELEASE_PAGE);
                UpdateStatusText.Text = L("AboutUtil_OpenedReleases", "Opened the releases page in your browser.");
            }
            catch (Exception ex)
            {
                UpdateStatusText.Text = L("AboutUtil_OpenFailed", "Could not open: {0}", ex.Message);
            }
        }

        private void AutoUpdateCheckBox_Click(object sender, RoutedEventArgs e)
        {
            Properties.LauncherSettings.Default.Save();
            bool enabled = Properties.LauncherSettings.Default.AutoUpdate;
            UpdateStatusText.Text = enabled
                ? L("Update_AutoUpdateOn", "Automatic updates are on.")
                : L("Update_AutoUpdateOff", "Automatic updates are off.");
            System.Threading.Tasks.Task.Run(() =>
            {
                string error = Handlers.AutoUpdater.SyncScheduledTask(enabled);
                if (error != null)
                {
                    // Warn on removal failure too: a task that could not
                    // be deleted keeps updating even though the setting
                    // (and the status line above) now says off.
                    string message = L(enabled ? "Update_TaskRegisterFailed" : "Update_TaskRemoveFailed",
                        enabled
                            ? "BedrockLauncher could not register its automatic update task, so updates will only be checked while this version is installed."
                            : "BedrockLauncher could not remove its automatic update task, so it may keep updating in the background. You can delete the \"BedrockLauncher AutoUpdate\" task in Task Scheduler.")
                        + "\n\n" + error;
                    Dispatcher.Invoke(() =>
                    {
                        UpdateStatusText.Text = message;
                        MessageBox.Show(message,
                            L("AutoUpdate_Title", "BedrockLauncher Auto-Update"),
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    });
                }
            });
        }

        // ---------- tools ----------

        private string DataDirectory => MainDataModel.Default.FilePaths.ExecutableDataDirectory;
        private string VersionsDirectory => MainDataModel.Default.FilePaths.VersionsFolder;
        private string InstallationsDirectory => MainDataModel.Default.FilePaths.InstallersFolder;
        private string PackageCacheDirectory => Path.Combine(VersionsDirectory, "AppxBackups");
        private string LogsDirectory => Path.Combine(DataDirectory, "logs");
        private string AutoUpdateLogPath => Path.Combine(DataDirectory, "autoupdate", "autoupdate.log");

        private bool OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + path + "\"",
                    UseShellExecute = true
                });
                ToolsStatusText.Text = L("AboutUtil_OpenedFolder", "Opened: {0}", path);
                return true;
            }
            catch (Exception ex)
            {
                ToolsStatusText.Text = L("AboutUtil_OpenFailed", "Could not open: {0}", ex.Message);
                MessageBox.Show(ToolsStatusText.Text + "\n\n" + path,
                    L("AboutUtil_ToolsTitle", "Tools"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        private void OpenFileInExplorer(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = "/select,\"" + path + "\"",
                        UseShellExecute = true
                    });
                    ToolsStatusText.Text = L("AboutUtil_OpenedFolder", "Opened: {0}", path);
                }
                else
                {
                    // Keep the "not found" note visible: OpenFolder would
                    // otherwise overwrite it with "Opened: <folder>".
                    string missing = L("AboutUtil_FileMissing", "Not found yet: {0}", path);
                    if (OpenFolder(Path.GetDirectoryName(path)))
                        ToolsStatusText.Text = missing + " / " + ToolsStatusText.Text;
                }
            }
            catch (Exception ex)
            {
                ToolsStatusText.Text = L("AboutUtil_OpenFailed", "Could not open: {0}", ex.Message);
            }
        }

        private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e) => OpenFolder(DataDirectory);
        private void OpenVersionsFolderButton_Click(object sender, RoutedEventArgs e) => OpenFolder(VersionsDirectory);
        private void OpenInstallationsFolderButton_Click(object sender, RoutedEventArgs e) => OpenFolder(InstallationsDirectory);
        private void OpenLogsFolderButton_Click(object sender, RoutedEventArgs e) => OpenFolder(LogsDirectory);
        private void OpenAutoUpdateLogButton_Click(object sender, RoutedEventArgs e) => OpenFileInExplorer(AutoUpdateLogPath);
        private void OpenSettingsFileButton_Click(object sender, RoutedEventArgs e)
            => OpenFileInExplorer(MainDataModel.Default.FilePaths.GetSettingsFilePath());

        private void CopyDiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var updater = MainDataModel.Updater;
                var sb = new StringBuilder();
                sb.AppendLine("BedrockLauncher diagnostics");
                sb.AppendLine("Version: " + App.Version);
                sb.AppendLine("Latest stable release: " + (updater?.LatestStableRelease?.tag_name ?? "(not checked)"));
                sb.AppendLine("Last update check: " + (_lastCheckedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "(never this session)"));
                sb.AppendLine("OS: " + RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")");
                sb.AppendLine(".NET: " + RuntimeInformation.FrameworkDescription);
                sb.AppendLine("Install folder: " + AppContext.BaseDirectory);
                sb.AppendLine("Data folder: " + DataDirectory);
                sb.AppendLine("Versions folder: " + VersionsDirectory);
                sb.AppendLine("Installations folder: " + InstallationsDirectory);
                sb.AppendLine("Portable mode: " + Properties.LauncherSettings.Default.PortableMode);
                sb.AppendLine("Auto-update: " + (Properties.LauncherSettings.Default.AutoUpdate ? "on" : "off"));
                sb.AppendLine("Language: " + (BedrockLauncher.Localization.Language.LanguageManager.SavedLanguage ?? "default"));
                sb.AppendLine("UI culture: " + System.Globalization.CultureInfo.CurrentUICulture.Name);
                Clipboard.SetText(sb.ToString());
                ToolsStatusText.Text = L("AboutUtil_DiagnosticsCopied", "Diagnostics copied to the clipboard.");
            }
            catch (Exception ex)
            {
                ToolsStatusText.Text = L("AboutUtil_CopyFailed", "Could not copy diagnostics: {0}", ex.Message);
                MessageBox.Show(ToolsStatusText.Text,
                    L("AboutUtil_ToolsTitle", "Tools"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static long DirectorySize(string path)
        {
            long total = 0;
            try
            {
                if (!Directory.Exists(path)) return 0;
                var stack = new System.Collections.Generic.Stack<string>();
                stack.Push(path);
                while (stack.Count > 0)
                {
                    string dir = stack.Pop();
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(dir))
                        {
                            try { total += new FileInfo(file).Length; } catch { }
                        }
                        foreach (string sub in Directory.EnumerateDirectories(dir))
                        {
                            try
                            {
                                // Do not follow links (save-data junctions etc.).
                                if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) == 0)
                                    stack.Push(sub);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return total;
        }

        private static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
            return size.ToString(unit == 0 ? "0" : "0.0") + " " + units[unit];
        }

        private async Task RefreshStorageAsync()
        {
            try
            {
                StorageStatusText.Text = L("AboutUtil_CalculatingSizes", "Calculating folder sizes…");
                string versions = VersionsDirectory;
                string installations = InstallationsDirectory;
                string cache = PackageCacheDirectory;
                var sizes = await Task.Run(() => new
                {
                    Versions = DirectorySize(versions),
                    Installations = DirectorySize(installations),
                    Cache = DirectorySize(cache)
                });
                _packageCacheBytes = sizes.Cache;
                StorageStatusText.Text =
                    L("AboutUtil_VersionsSize", "Versions folder: {0}", FormatBytes(sizes.Versions)) + "  /  " +
                    L("AboutUtil_InstallationsSize", "Installations folder: {0}", FormatBytes(sizes.Installations)) + "  /  " +
                    L("AboutUtil_PackageCacheSize", "Package cache: {0}", FormatBytes(sizes.Cache));
            }
            catch (Exception ex)
            {
                // Never leave "Calculating…" up forever (or crash the
                // async-void Loaded handler) when a path cannot be read.
                Trace.WriteLine("RefreshStorageAsync failed: " + ex);
                StorageStatusText.Text = L("AboutUtil_SizeFailed",
                    "Could not calculate folder sizes: {0}", ex.Message);
            }
        }

        private async void ClearCacheButton_Click(object sender, RoutedEventArgs e)
        {
            string cache = PackageCacheDirectory;
            if (_packageCacheBytes < 0) await RefreshStorageAsync();
            if (_packageCacheBytes == 0)
            {
                ToolsStatusText.Text = L("AboutUtil_CacheAlreadyEmpty", "The package cache is already empty.");
                return;
            }

            var answer = MessageBox.Show(
                L("AboutUtil_ClearCacheConfirm",
                    "Delete the downloaded package cache ({0})?\n\nInstalled versions and worlds are not touched. " +
                    "Cleared versions will be downloaded again when needed.",
                    FormatBytes(_packageCacheBytes)),
                L("AboutUtil_ClearPackageCache", "Clear package cache"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            ClearCacheButton.IsEnabled = false;
            try
            {
                long freed = await Task.Run(() =>
                {
                    long before = DirectorySize(cache);
                    if (Directory.Exists(cache))
                    {
                        foreach (string entry in Directory.EnumerateFileSystemEntries(cache))
                        {
                            try
                            {
                                if (Directory.Exists(entry) &&
                                    (new DirectoryInfo(entry).Attributes & FileAttributes.ReparsePoint) == 0)
                                    Directory.Delete(entry, true);
                                else
                                    File.Delete(entry);
                            }
                            catch (Exception ex)
                            {
                                Trace.WriteLine("Cache clear could not delete " + entry + ": " + ex.Message);
                            }
                        }
                    }
                    return before - DirectorySize(cache);
                });
                ToolsStatusText.Text = L("AboutUtil_CacheCleared", "Package cache cleared ({0} freed).", FormatBytes(Math.Max(0, freed)));
            }
            catch (Exception ex)
            {
                ToolsStatusText.Text = L("AboutUtil_ClearCacheFailed", "Could not clear the package cache: {0}", ex.Message);
                MessageBox.Show(ToolsStatusText.Text,
                    L("AboutUtil_ClearPackageCache", "Clear package cache"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                ClearCacheButton.IsEnabled = true;
                await RefreshStorageAsync();
            }
        }
    }
}
