using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BedrockLauncher.Classes;
using BedrockLauncher.Handlers;
using BedrockLauncher.ViewModels;

namespace BedrockLauncher.Pages.Toolbox
{
    /// <summary>Shared dark-styled UI + file helpers for toolbox tools.</summary>
    internal static class ToolboxUi
    {
        public static readonly Brush BackgroundBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
        public static readonly Brush PanelBrush = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26));
        public static readonly Brush RowBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));
        public static readonly Brush TextBrush = Brushes.White;
        public static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0xBB, 0xBB, 0xBB));
        public static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(0x3C, 0x85, 0x27));

        private static string L(string ja, string en) => ToolboxText.L(ja, en);

        public static Window OwnerWindow => Application.Current?.MainWindow;

        public static void Info(string message, string title = null) =>
            MessageBox.Show(OwnerWindow, message, title ?? L("ツールボックス", "Toolbox"),
                MessageBoxButton.OK, MessageBoxImage.Information);

        public static void Error(string message, Exception ex = null, string title = null)
        {
            string text = ex == null ? message : message + "\n\n" + ex.Message;
            Trace.WriteLine("Toolbox error: " + message + " " + ex);
            MessageBox.Show(OwnerWindow, text, title ?? L("ツールボックス", "Toolbox"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        public static bool Confirm(string message, string title = null) =>
            MessageBox.Show(OwnerWindow, message, title ?? L("確認", "Confirm"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        /// <summary>Runs work, surfacing any failure instead of failing silently.</summary>
        public static async Task GuardAsync(string failureJa, string failureEn, Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex) { Error(L(failureJa, failureEn), ex); }
        }

        public static void Guard(string failureJa, string failureEn, Action work)
        {
            try { work(); }
            catch (Exception ex) { Error(L(failureJa, failureEn), ex); }
        }

        public static Window MakeWindow(string title, double width = 640, double height = 520)
        {
            var window = new Window
            {
                Title = title,
                Width = width,
                Height = height,
                MinWidth = 420,
                MinHeight = 320,
                Background = BackgroundBrush,
                Foreground = TextBrush,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = OwnerWindow,
            };
            if (OwnerWindow != null) window.Icon = OwnerWindow.Icon;
            // Esc closes toolbox windows (the main window handler only
            // covers overlays). Progress windows opt out via
            // SuppressEscClose so Esc cannot hide running work.
            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape &&
                    !Equals(window.Tag, "no-esc-close"))
                {
                    e.Handled = true;
                    window.Close();
                }
            };
            return window;
        }

        public static void SuppressEscClose(Window window)
        {
            if (window != null) window.Tag = "no-esc-close";
        }

        public static TextBlock Label(string text, double size = 14, bool bold = false, Brush brush = null) =>
            new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Foreground = brush ?? TextBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6),
            };

        public static Button MakeButton(string text, Action onClick, bool accent = false)
        {
            var button = new Button
            {
                Content = text,
                Padding = new Thickness(14, 7, 14, 7),
                Margin = new Thickness(0, 0, 8, 8),
                Background = accent ? AccentBrush : RowBrush,
                Foreground = TextBrush,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            button.Click += (_, __) => Guard("処理に失敗しました。", "The operation failed.", onClick);
            return button;
        }

        public static TextBox MakeTextBox(string initial = "")
        {
            return new TextBox
            {
                Text = initial,
                Background = PanelBrush,
                Foreground = TextBrush,
                CaretBrush = TextBrush,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 0, 8),
            };
        }

        /// <summary>One row in a list window: title, subtitle and an optional action button.</summary>
        public sealed class Row
        {
            public string Title;
            public string Subtitle;
            public string ButtonText;
            public Action OnButton;
            /// <summary>Close the list window before running OnButton
            /// (pickers: leaving the picker open behind the next window
            /// let the same choice be fired repeatedly).</summary>
            public bool CloseOnButton;
            /// <summary>Do not rebuild the list after OnButton (rows whose
            /// factory is expensive and whose content cannot have changed,
            /// e.g. opening a details window).</summary>
            public bool NoRefresh;
        }

        /// <summary>Shows a scrollable dark list window. Returns the window so callers can refresh it.</summary>
        public static Window ShowList(string title, string header, Func<List<Row>> rowsFactory,
                                      string emptyJa = "項目がありません。", string emptyEn = "Nothing here.")
        {
            var window = MakeWindow(title, 720, 560);
            var root = new DockPanel { Margin = new Thickness(16) };
            var headerBlock = Label(header, 15, bold: true);
            DockPanel.SetDock(headerBlock, Dock.Top);
            root.Children.Add(headerBlock);

            var panel = new StackPanel();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel,
            };
            root.Children.Add(scroll);
            window.Content = root;

            void Refresh()
            {
                panel.Children.Clear();
                List<Row> rows;
                try { rows = rowsFactory() ?? new List<Row>(); }
                catch (Exception ex)
                {
                    panel.Children.Add(Label(L("一覧の取得に失敗しました: ", "Failed to load the list: ") + ex.Message));
                    return;
                }
                if (rows.Count == 0)
                {
                    panel.Children.Add(Label(L(emptyJa, emptyEn), brush: MutedBrush));
                    return;
                }
                foreach (var row in rows)
                {
                    var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                    texts.Children.Add(Label(row.Title ?? string.Empty, 14, bold: true));
                    if (!string.IsNullOrEmpty(row.Subtitle))
                        texts.Children.Add(Label(row.Subtitle, 12, brush: MutedBrush));
                    var border = new Border
                    {
                        Background = RowBrush,
                        CornerRadius = new CornerRadius(4),
                        Child = grid,
                    };
                    grid.Children.Add(texts);
                    if (row.OnButton != null)
                    {
                        var captured = row;
                        var button = MakeButton(row.ButtonText ?? L("開く", "Open"), () =>
                        {
                            if (captured.CloseOnButton)
                            {
                                window.Close();
                                captured.OnButton();
                                return;
                            }
                            captured.OnButton();
                            if (!captured.NoRefresh && window.IsVisible)
                                Refresh();
                        });
                        button.VerticalAlignment = VerticalAlignment.Center;
                        button.Margin = new Thickness(0, 6, 10, 6);
                        Grid.SetColumn(button, 1);
                        grid.Children.Add(button);
                    }
                    panel.Children.Add(border);
                }
            }

            Refresh();
            window.Show();
            return window;
        }

        /// <summary>Simple modal text-input dialog. Returns null when cancelled.</summary>
        public static string Prompt(string title, string label, string initial = "")
        {
            var window = MakeWindow(title, 460, 220);
            window.ResizeMode = ResizeMode.NoResize;
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(Label(label));
            var box = MakeTextBox(initial);
            root.Children.Add(box);
            string result = null;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var ok = MakeButton(L("OK", "OK"), () => { result = box.Text; window.Close(); }, accent: true);
            ok.IsDefault = true; // Enter confirms
            var cancel = MakeButton(L("キャンセル", "Cancel"), () => window.Close());
            cancel.IsCancel = true; // Esc cancels
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            root.Children.Add(buttons);
            window.Content = root;
            box.Focus();
            box.SelectAll();
            window.ShowDialog();
            return result;
        }

        public static void OpenFolder(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe",
                    "/select,\"" + path + "\"") { UseShellExecute = true });
                return;
            }
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                Error(L("フォルダーが見つかりません: ", "Folder not found: ") + path);
                return;
            }
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }

        public static void CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                Info(L("コピーする内容がありません。", "Nothing to copy."));
                return;
            }
            try
            {
                Clipboard.SetText(text);
                Info(L("コピーしました:\n", "Copied:\n") + text);
            }
            catch (Exception ex) { Error(L("コピーに失敗しました。", "Copy failed."), ex); }
        }

        // ---------- file helpers ----------

        public static long DirectorySize(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return 0;
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        try
                        {
                            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                            total += new FileInfo(file).Length;
                        }
                        catch { /* locked/vanished file */ }
                    }
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                            stack.Push(sub);
                        }
                        catch { /* unreadable subtree */ }
                    }
                }
                catch { /* unreadable subtree: report what we could measure */ }
            }
            return total;
        }

        public static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
        }

        /// <summary>Copies a directory tree. Reparse points (junctions/links) are skipped, never followed.</summary>
        public static void CopyDirectory(string source, string destination)
        {
            string srcFull = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string dstFull = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (dstFull.StartsWith(srcFull, StringComparison.OrdinalIgnoreCase) ||
                srcFull.StartsWith(dstFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    L("コピー元とコピー先が重なっています: ", "Source and destination overlap: ") + destination);
            Directory.CreateDirectory(destination);
            foreach (string dir in Directory.EnumerateDirectories(source))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
            }
            foreach (string file in Directory.EnumerateFiles(source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
            }
        }

        /// <summary>Adds a directory tree to a zip under a prefix. Returns skipped (locked) file count.</summary>
        public static int AddDirectoryToZip(ZipArchive zip, string source, string prefix,
                                            Func<string, bool> skipRelative = null)
        {
            int skipped = 0;
            if (!Directory.Exists(source)) return 0;
            string root = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var stack = new Stack<string>();
            stack.Push(source);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { skipped++; continue; }
                foreach (string file in files)
                {
                    try
                    {
                        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                        string relative = Path.GetFullPath(file).Substring(root.Length).Replace('\\', '/');
                        if (skipRelative != null && skipRelative(relative)) continue;
                        zip.CreateEntryFromFile(file, prefix + relative, CompressionLevel.Optimal);
                    }
                    catch { skipped++; }
                }
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                            stack.Push(sub);
                        }
                        catch { skipped++; }
                    }
                }
                catch { skipped++; }
            }
            return skipped;
        }

        /// <summary>Extracts a zip with zip-slip protection. Returns extracted file count.</summary>
        public static int ExtractZipSafely(string zipPath, string destination, Func<string, bool> skipEntry = null,
                                           string stripPrefix = null)
        {
            string destFull = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(destination);
            int count = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                if (zip.Entries.Count > 200000)
                    throw new InvalidOperationException(
                        L("zip内のファイル数が多すぎます。", "The zip contains too many files."));
                long totalBytes = 0;
                foreach (var entry in zip.Entries) totalBytes += Math.Max(0, entry.Length);
                try
                {
                    string root = Path.GetPathRoot(destFull);
                    long free = new DriveInfo(root).AvailableFreeSpace;
                    if (totalBytes > free)
                        throw new InvalidOperationException(
                            L("展開先の空き容量が足りません。", "Not enough free space to extract."));
                }
                catch (InvalidOperationException) { throw; }
                catch { /* free-space probe is best effort */ }
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                    if (skipEntry != null && skipEntry(entry.FullName)) continue;
                    // Reject ADS (colon), reserved device names and trailing
                    // dots/spaces in any path segment.
                    foreach (string segment in entry.FullName.Split('/', '\\'))
                    {
                        if (segment.Length == 0 || segment == "." || segment == "..") continue;
                        string stem = segment.Split('.')[0];
                        if (segment.IndexOf(':') >= 0 ||
                            segment.EndsWith(".") || segment.EndsWith(" ") ||
                            ReservedNames.Contains(stem))
                            throw new InvalidOperationException(
                                L("zip内に安全でない名前の項目があります: ", "The zip contains an unsafe entry name: ") + entry.FullName);
                    }
                    string entryName = entry.FullName;
                    if (!string.IsNullOrEmpty(stripPrefix) &&
                        entryName.Replace('\\', '/').StartsWith(
                            stripPrefix.Replace('\\', '/'),
                            StringComparison.OrdinalIgnoreCase))
                        entryName = entryName.Substring(stripPrefix.Length);
                    if (string.IsNullOrEmpty(entryName)) continue;
                    string target = Path.GetFullPath(Path.Combine(destination, entryName));
                    if (!target.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            L("zip内に展開先の外を指す項目があります: ", "The zip contains an entry outside the destination: ") + entry.FullName);
                    if (!seen.Add(target))
                        throw new InvalidOperationException(
                            L("zip内に重複した項目があります: ", "The zip contains a duplicate entry: ") + entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, overwrite: true);
                    count++;
                }
            }
            return count;
        }

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
            { "CON", "PRN", "AUX", "NUL",
              "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
              "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        public static string SafeFileName(string name)
        {
            name = name ?? string.Empty;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.', ' ');
            if (name.Length == 0 || ReservedNames.Contains(name.Split('.')[0])) return "item";
            return name;
        }

        // ---------- launcher data helpers ----------

        public sealed class InstallationRef
        {
            public BLProfile Profile;
            public BLInstallation Installation;
            public string Folder;       // installations/<profile>/<dir>
            public string PackageData;  // Folder/packageData
            public string Display => (Profile?.Name ?? "?") + " / " + (Installation?.DisplayName_Full ?? "?");
        }

        public static List<InstallationRef> AllInstallations()
        {
            var result = new List<InstallationRef>();
            var config = MainDataModel.Default.Config;
            if (config?.profiles == null) return result;
            foreach (var profile in config.profiles.Values)
            {
                if (profile?.Installations == null) continue;
                foreach (var installation in profile.Installations)
                {
                    string folder = MainDataModel.Default.FilePaths
                        .GetInstallationPath(profile.UUID, installation.DirectoryName_Full);
                    result.Add(new InstallationRef
                    {
                        Profile = profile,
                        Installation = installation,
                        Folder = folder,
                        PackageData = string.IsNullOrEmpty(folder)
                            ? string.Empty
                            : Path.Combine(folder, MainDataModel.Default.FilePaths.PackageDataFolderName),
                    });
                }
            }
            return result;
        }

        /// <summary>
        /// Finds every com.mojang root inside an installation's packageData:
        /// GDK account roots (Users\<id>\games\com.mojang, one per signed-in
        /// account) and Users\Shared, the UWP layout (packageData itself),
        /// and legacy nested layouts. See InstallationDataPaths; scanning
        /// only one root misses worlds/screenshots of signed-in accounts.
        /// </summary>
        public static List<string> FindComMojangFolders(string packageData) =>
            InstallationDataPaths.FindComMojangFolders(packageData);

        public sealed class WorldRef
        {
            public InstallationRef Owner;
            public string Folder;
            public string Name;
            public long Size;
            public DateTime LastWrite;
        }

        public static List<WorldRef> AllWorlds(bool measureSize)
        {
            var worlds = new List<WorldRef>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var owner in AllInstallations())
            {
                foreach (string comMojang in FindComMojangFolders(owner.PackageData))
                {
                    string worldsDir = Path.Combine(comMojang, "minecraftWorlds");
                    if (!Directory.Exists(worldsDir)) continue;
                    string[] worldDirs;
                    try { worldDirs = Directory.GetDirectories(worldsDir); }
                    catch { continue; }
                    foreach (string worldDir in worldDirs)
                    {
                        if (!seen.Add(worldDir)) continue;
                        string name = Path.GetFileName(worldDir);
                        // Restore/import staging folders live inside
                        // minecraftWorlds briefly (or after a crash); they
                        // are not worlds and must not be listed as such.
                        if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                        try
                        {
                            string levelName = Path.Combine(worldDir, "levelname.txt");
                            if (File.Exists(levelName))
                            {
                                string text = File.ReadAllText(levelName).Trim().Trim('\uFEFF').Trim();
                                if (!string.IsNullOrEmpty(text)) name = text;
                            }
                        }
                        catch { /* keep folder name */ }
                        worlds.Add(new WorldRef
                        {
                            Owner = owner,
                            Folder = worldDir,
                            Name = name,
                            Size = measureSize ? DirectorySize(worldDir) : 0,
                            LastWrite = Directory.GetLastWriteTime(worldDir),
                        });
                    }
                }
            }
            return worlds;
        }
    }
}
