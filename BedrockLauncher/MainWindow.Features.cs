using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BedrockLauncher.Enums;
using BedrockLauncher.Pages.Welcome;
using BedrockLauncher.ViewModels;

namespace BedrockLauncher
{
    /// <summary>
    /// Convenience features wired from MainWindow.xaml: drag &amp; drop package
    /// import and keyboard shortcuts. Kept in a partial class file so the
    /// original MainWindow code stays untouched.
    /// </summary>
    public partial class MainWindow
    {
        private static readonly string[] SupportedPackageExtensions =
            { ".appx", ".msix", ".appxbundle", ".msixbundle" };

        private bool _packageImportInProgress;
        private bool _refreshInProgress;

        private static string FeatureText(string key, string fallback) =>
            BedrockLauncher.Localization.Language.LanguageManager.GetResource(key) as string ?? fallback;

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.None;
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Any(IsSupportedPackageFile))
            {
                e.Effects = DragDropEffects.Copy;
            }
            e.Handled = true;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0)
                return;
            e.Handled = true;

            if (_packageImportInProgress)
            {
                MessageBox.Show(
                    FeatureText("Feature_Drop_AlreadyImporting_Text",
                        "A package import is already in progress. Wait for it to finish, then drop the file again."),
                    FeatureText("Feature_Drop_Title", "Import package"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var supported = files.Where(IsSupportedPackageFile).ToList();
            var unsupported = files.Where(f => !IsSupportedPackageFile(f)).ToList();

            if (unsupported.Count > 0)
            {
                MessageBox.Show(
                    string.Format(
                        FeatureText("Feature_Drop_Unsupported_Text",
                            "These files cannot be imported. Only .appx, .msix, .appxbundle and .msixbundle packages are supported:\n{0}"),
                        string.Join("\n", unsupported.Select(Path.GetFileName))),
                    FeatureText("Feature_Drop_Title", "Import package"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (supported.Count == 0) return;

            _packageImportInProgress = true;
            try
            {
                foreach (string file in supported)
                {
                    // Same route as Settings → Versions → Add. AddPackage
                    // reports its own errors (e.g. bundle rejection).
                    await MainDataModel.Default.PackageManager.AddPackage(file);
                }
                await Task.Run(Program.OnApplicationRefresh);
                foreach (var version in MainDataModel.Default.Versions)
                    version.UpdateFolderSize();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Drag & drop package import failed: " + ex);
                MessageBox.Show(
                    string.Format(
                        FeatureText("Feature_Drop_Failed_Text", "The package could not be imported: {0}"),
                        ex.Message),
                    FeatureText("Feature_Drop_Title", "Import package"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _packageImportInProgress = false;
            }
        }

        private static bool IsSupportedPackageFile(string path) =>
            !string.IsNullOrEmpty(path) && File.Exists(path) &&
            SupportedPackageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Never steal keys from text input.
            object focused = Keyboard.FocusedElement;
            if (focused is TextBoxBase || focused is PasswordBox)
                return;
            if (focused is ComboBox combo && combo.IsEditable)
                return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (ctrl && e.Key == Key.T)
            {
                e.Handled = true;
                MainViewModel.Default.SetOverlayFrame(new Pages.Toolbox.ToolboxPage());
                return;
            }

            if (e.Key == Key.F5 || (ctrl && e.Key == Key.R))
            {
                e.Handled = true;
                if (_refreshInProgress) return;
                _refreshInProgress = true;
                try { await Task.Run(Program.OnApplicationRefresh); }
                catch (Exception ex)
                {
                    Trace.WriteLine("Refresh shortcut failed: " + ex);
                    MessageBox.Show(ex.Message, "BedrockLauncher",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { _refreshInProgress = false; }
                return;
            }

            if (ctrl && e.Key >= Key.D1 && e.Key <= Key.D3)
            {
                e.Handled = true;
                switch (e.Key)
                {
                    case Key.D1: MainPage.NavigateToNewsPage(); break;
                    case Key.D2: MainPage.NavigateToGamePage(); break;
                    case Key.D3: MainPage.NavigateToSettings(); break;
                }
                return;
            }

            if (e.Key == Key.Escape)
            {
                // Close a plain overlay only. Error/waiting dialogs and the
                // first-launch Welcome flow keep their own handling.
                var overlay = MainViewModel.Default.OverlayFrame_Content;
                if (overlay != null && MainViewModel.Default.ErrorFrame_Content == null &&
                    !(overlay is WelcomePage))
                {
                    e.Handled = true;
                    MainViewModel.Default.SetOverlayFrame(null);
                }
            }
        }
    }

    /// <summary>
    /// Optional zip backup of an installation's data folder before playing
    /// (Settings → General, off by default). Failure never blocks play.
    /// </summary>
    internal static class AutoBackupBeforePlay
    {
        private static int KeepCount => Math.Clamp(Properties.LauncherSettings.Default.AutoBackupGenerations, 1, 10);

        public static async Task MaybeRunAsync(string installationDataPath)
        {
            if (!Properties.LauncherSettings.Default.AutoBackupBeforePlay)
            {
                Trace.WriteLine("Auto backup before play is off; skipping.");
                return;
            }
            if (string.IsNullOrEmpty(installationDataPath) ||
                !Directory.Exists(installationDataPath) ||
                !Directory.EnumerateFileSystemEntries(installationDataPath).Any())
                return; // Nothing saved yet; not a failure.

            var progress = MainDataModel.Default.ProgressBarState;
            string destination = null;
            try
            {
                string installationName = new DirectoryInfo(
                    Path.GetDirectoryName(installationDataPath.TrimEnd(
                        Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    ?? installationDataPath).Name;
                string prefix = SafeFileName(installationName) + "-";
                string folder = Path.Combine(
                    MainDataModel.Default.FilePaths.CurrentLocation, "backups", "auto");
                Directory.CreateDirectory(folder);
                destination = Path.Combine(folder,
                    prefix + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
                string temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");

                progress.SetProgressBarVisibility(true);
                progress.SetProgressBarState(LauncherState.isBackingUp);
                int skipped = 0;
                try
                {
                    skipped = await Task.Run(() => CreateZip(installationDataPath, temporary));
                    File.Move(temporary, destination, overwrite: true);
                }
                finally
                {
                    if (File.Exists(temporary))
                    {
                        try { File.Delete(temporary); } catch { }
                    }
                }

                PruneOldBackups(folder, prefix);
                Trace.WriteLine($"Auto backup before play saved to {destination}");

                if (skipped > 0)
                {
                    MessageBox.Show(
                        string.Format(
                            BedrockLauncher.Localization.Language.LanguageManager
                                .GetResource("Feature_AutoBackup_Skipped_Text") as string
                                ?? "The backup before playing finished, but {0} file(s) could not be read (they may be open in Minecraft) and were skipped. The game will start anyway.",
                            skipped),
                        BedrockLauncher.Localization.Language.LanguageManager
                            .GetResource("Feature_AutoBackup_Title") as string ?? "Auto backup",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Auto backup before play failed: " + ex);
                MessageBox.Show(
                    string.Format(
                        BedrockLauncher.Localization.Language.LanguageManager
                            .GetResource("Feature_AutoBackup_Failed_Text") as string
                            ?? "The backup before playing failed: {0}\nThe game will start anyway.",
                        ex.Message),
                    BedrockLauncher.Localization.Language.LanguageManager
                        .GetResource("Feature_AutoBackup_Title") as string ?? "Auto backup",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                progress.ResetProgressBarProgress();
                progress.SetProgressBarState(LauncherState.None);
                progress.SetProgressBarVisibility(false);
            }
        }

        private static int CreateZip(string source, string destination)
        {
            var files = new List<string>();
            var stack = new Stack<string>();
            stack.Push(source);
            int skippedDirs = 0;
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try { files.AddRange(Directory.GetFiles(dir)); }
                catch { skippedDirs++; continue; }
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                            {
                                skippedDirs++;
                                continue;
                            }
                            stack.Push(sub);
                        }
                        catch { skippedDirs++; }
                    }
                }
                catch { skippedDirs++; }
            }
            int skipped = skippedDirs;
            using (ZipArchive zip = ZipFile.Open(destination, ZipArchiveMode.Create))
            {
                for (int i = 0; i < files.Count; i++)
                {
                    string entryName = Path.GetRelativePath(source, files[i])
                        .Replace(Path.DirectorySeparatorChar, '/');
                    try
                    {
                        if ((File.GetAttributes(files[i]) & FileAttributes.ReparsePoint) != 0)
                        {
                            skipped++;
                            continue;
                        }
                        zip.CreateEntryFromFile(files[i], entryName, CompressionLevel.Optimal);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // Locked by the running game etc.: keep going and
                        // report the count afterwards.
                        skipped++;
                        Trace.WriteLine($"Auto backup skipped {files[i]}: {ex.Message}");
                    }
                    MainDataModel.Default.ProgressBarState.SetProgressBarProgress(i + 1, files.Count);
                }
            }
            return skipped;
        }

        private static void PruneOldBackups(string folder, string prefix)
        {
            try
            {
                // Prefix comes from a user-chosen name; never use it as a
                // wildcard pattern ([ ] * ? would match other backups).
                var backups = new DirectoryInfo(folder)
                    .EnumerateFiles("*.zip")
                    .Where(f => f.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ToList();
                var doomed = backups.Skip(KeepCount).ToList();
                long capMB = Properties.LauncherSettings.Default.AutoBackupMaxSizeMB;
                if (capMB > 0)
                {
                    long capBytes = capMB * 1024L * 1024L;
                    long total = backups.Where(f => !doomed.Contains(f)).Sum(f => f.Length);
                    // Oldest first, but always keep the newest backup even
                    // if it alone exceeds the cap.
                    foreach (var f in backups.Where(f => !doomed.Contains(f))
                                 .OrderBy(f => f.LastWriteTimeUtc))
                    {
                        if (total <= capBytes) break;
                        if (backups.Count - doomed.Count <= 1) break;
                        doomed.Add(f);
                        total -= f.Length;
                    }
                }
                foreach (var old in doomed)
                {
                    try { old.Delete(); }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"Could not delete old auto backup {old.FullName}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Auto backup pruning failed: " + ex.Message);
            }
        }

        private static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "installation";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.', ' ');
            return name.Length == 0 ? "installation" : name;
        }
    }
}
