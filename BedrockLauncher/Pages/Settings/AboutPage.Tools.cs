using BedrockLauncher.Classes;
using BedrockLauncher.ViewModels;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace BedrockLauncher.Pages.Settings
{
    /// <summary>
    /// Extra tools in the About page tools section: auto-backup generation
    /// manager, one-click theme switcher, disk-usage breakdown, settings
    /// export/import and a crash-log viewer. Strings live here (ja/en by
    /// CurrentUICulture) so the language files stay untouched. Every
    /// failure is shown on screen; nothing fails silently.
    /// </summary>
    public partial class AboutPage
    {
        private static bool IsJapanese =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        private static string T(string ja, string en) => IsJapanese ? ja : en;

        private bool _extraToolsBusy;
        private StackPanel _autoBackupListPanel;
        private TextBlock _autoBackupStatus;
        private UniformGrid _themePanel;
        private StackPanel _currentSection;
        private TextBlock _themeStatus;
        private StackPanel _diskUsagePanel;
        private TextBlock _diskUsageStatus;
        private ComboBox _logCombo;
        private TextBox _logTextBox;
        private TextBlock _logStatus;

        private string AutoBackupDirectory =>
            Path.Combine(MainDataModel.Default.FilePaths.CurrentLocation, "backups", "auto");

        private bool _extraToolsInitialized;

        private void InitExtraTools()
        {
            try
            {
                if (_extraToolsInitialized)
                {
                    // Loaded fires on every visit: refresh the live lists
                    // but keep built sections (disk-usage results, log
                    // selection) instead of resetting them each time.
                    RefreshAutoBackupList();
                    RefreshThemeButtons();
                    RefreshLogList();
                    return;
                }
                ToolsExtraPanel.Children.Clear();
                BuildAutoBackupSection();
                BuildThemeSection();
                BuildDiskUsageSection();
                BuildSettingsTransferSection();
                BuildLogViewerSection();
                RefreshAutoBackupList();
                RefreshThemeButtons();
                RefreshLogList();
                _extraToolsInitialized = true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("InitExtraTools failed: " + ex);
                ToolsStatusText.Text = T("追加ツールの初期化に失敗しました: ", "Could not initialise the extra tools: ") + ex.Message;
            }
        }

        // ---------- shared UI helpers ----------

        // Each extra-tools section is its own card in the same look as the
        // rest of the launcher: AboutCard (#282828 + #4A4A4A, from the
        // General settings title card) with a HeaderTextblock heading.
        // Section builders add their controls to _currentSection.
        private TextBlock SectionHeader(string text)
        {
            var header = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 10) };
            if (TryFindResource("SettingsSectionHeader") is Style headerStyle)
                header.Style = headerStyle;

            _currentSection = new StackPanel();
            var cardContent = new StackPanel();
            cardContent.Children.Add(header);
            cardContent.Children.Add(_currentSection);

            var card = new Border
            {
                Padding = new Thickness(0, 18, 0, 0),
                Margin = new Thickness(0, 22, 0, 0),
                Child = cardContent
            };
            if (TryFindResource("AboutCard") is Style cardStyle) card.Style = cardStyle;
            ToolsExtraPanel.Children.Add(card);
            return header;
        }

        private Button ToolButton(string text, RoutedEventHandler onClick, bool primary = false)
        {
            var button = new Button { Content = text };
            string key = primary ? "AboutPrimaryButton" : "AboutActionButton";
            if (TryFindResource(key) is Style style) button.Style = style;
            button.Click += onClick;
            return button;
        }

        private TextBlock StatusLine()
        {
            var line = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            // SecondaryText.Foreground (#C1C8C8) from base_values.xaml.
            if (TryFindResource("SecondaryText.Foreground") is Brush brush)
                line.Foreground = brush;
            return line;
        }

        // A list row in the CardListViewItem look (#131313, square).
        private Border ListRow(UIElement child)
        {
            var row = new Border
            {
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 4),
                Child = child
            };
            if (TryFindResource("CardListViewItem.Static.Background") is Brush brush)
                row.Background = brush;
            return row;
        }

        private void ShowError(TextBlock status, string title, Exception ex)
        {
            Trace.WriteLine(title + ": " + ex);
            string message = title + ": " + ex.Message;
            if (status != null) status.Text = message;
            MessageBox.Show(message, T("ツール", "Tools"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private static string SafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        // ================================================================
        // 1. Auto-backup generation manager
        //    Backups live in <CurrentLocation>/backups/auto and are named
        //    <installation folder>-yyyyMMdd-HHmmss.zip (see
        //    AutoBackupBeforePlay in MainWindow.Features.cs); the zip holds
        //    the contents of that installation's packageData folder.
        // ================================================================

        private void BuildAutoBackupSection()
        {
            SectionHeader(T("自動バックアップの世代管理", "Auto-backup generations"));
            var buttons = new WrapPanel();
            buttons.Children.Add(ToolButton(T("一覧を更新", "Refresh list"),
                (s, e) => RefreshAutoBackupList()));
            buttons.Children.Add(ToolButton(T("フォルダーを開く", "Open folder"),
                (s, e) => OpenFolder(AutoBackupDirectory)));
            _currentSection.Children.Add(buttons);
            _autoBackupStatus = StatusLine();
            _currentSection.Children.Add(_autoBackupStatus);
            _autoBackupListPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            _currentSection.Children.Add(_autoBackupListPanel);
        }

        private sealed class AutoBackupEntry
        {
            public string FullPath;
            public string FileName;
            public string InstallationPrefix;
            public DateTime LastWriteTime;
            public long Size;
        }

        private List<AutoBackupEntry> ListAutoBackups()
        {
            var result = new List<AutoBackupEntry>();
            string dir = AutoBackupDirectory;
            if (!Directory.Exists(dir)) return result;
            foreach (string file in Directory.EnumerateFiles(dir, "*.zip"))
            {
                try
                {
                    var info = new FileInfo(file);
                    string name = Path.GetFileNameWithoutExtension(file);
                    var match = Regex.Match(name, @"^(.+)-\d{8}-\d{6}$");
                    result.Add(new AutoBackupEntry
                    {
                        FullPath = file,
                        FileName = Path.GetFileName(file),
                        InstallationPrefix = match.Success ? match.Groups[1].Value : null,
                        LastWriteTime = info.LastWriteTime,
                        Size = info.Length
                    });
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Could not read auto backup " + file + ": " + ex.Message);
                }
            }
            return result.OrderByDescending(x => x.LastWriteTime).ToList();
        }

        private void RefreshAutoBackupList()
        {
            if (_autoBackupListPanel == null) return;
            _autoBackupListPanel.Children.Clear();
            try
            {
                var entries = ListAutoBackups();
                if (entries.Count == 0)
                {
                    _autoBackupStatus.Text = T(
                        "自動バックアップはまだありません（一般設定の「プレイ前に自動バックアップ」をオンにすると、プレイのたびにここへ保存されます）。保存先: ",
                        "No auto backups yet (turn on \"back up before playing\" in General settings and one is saved here on every play). Folder: ")
                        + AutoBackupDirectory;
                    return;
                }
                _autoBackupStatus.Text = T(
                    $"{entries.Count} 件の自動バックアップがあります。保存先: ",
                    $"{entries.Count} auto backup(s). Folder: ") + AutoBackupDirectory;

                foreach (var entry in entries)
                {
                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var labelPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    labelPanel.Children.Add(new TextBlock
                    {
                        Text = entry.FileName,
                        Foreground = Brushes.White,
                        FontSize = 13,
                        TextWrapping = TextWrapping.Wrap
                    });
                    var meta = StatusLine();
                    meta.Text = entry.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") +
                                "   " + FormatBytes(entry.Size);
                    labelPanel.Children.Add(meta);
                    Grid.SetColumn(labelPanel, 0);
                    row.Children.Add(labelPanel);

                    var restore = ToolButton(T("復元", "Restore"),
                        async (s, e) => await RestoreAutoBackupAsync(entry), primary: true);
                    restore.Margin = new Thickness(8, 0, 0, 0);
                    Grid.SetColumn(restore, 1);
                    row.Children.Add(restore);

                    var delete = ToolButton(T("削除", "Delete"),
                        (s, e) => DeleteAutoBackup(entry));
                    delete.Margin = new Thickness(6, 0, 0, 0);
                    Grid.SetColumn(delete, 2);
                    row.Children.Add(delete);

                    _autoBackupListPanel.Children.Add(ListRow(row));
                }
            }
            catch (Exception ex)
            {
                ShowError(_autoBackupStatus,
                    T("自動バックアップ一覧の取得に失敗しました", "Could not list auto backups"), ex);
            }
        }

        private void DeleteAutoBackup(AutoBackupEntry entry)
        {
            var answer = MessageBox.Show(
                T($"自動バックアップ「{entry.FileName}」を削除しますか？この操作は元に戻せません。",
                  $"Delete the auto backup \"{entry.FileName}\"? This cannot be undone."),
                T("自動バックアップの削除", "Delete auto backup"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            try
            {
                File.Delete(entry.FullPath);
                // Refresh first: it rewrites the status line with the
                // count, which would erase the deletion confirmation.
                RefreshAutoBackupList();
                _autoBackupStatus.Text = T("削除しました: ", "Deleted: ") + entry.FileName;
            }
            catch (Exception ex)
            {
                ShowError(_autoBackupStatus,
                    T("自動バックアップを削除できませんでした", "Could not delete the auto backup"), ex);
            }
        }

        /// <summary>
        /// Finds the installation an auto backup belongs to by matching the
        /// file-name prefix against every profile's installations. Returns
        /// null (with a reason) when it cannot be identified uniquely.
        /// </summary>
        private (BLProfile Profile, BLInstallation Installation, string Reason)
            ResolveAutoBackupTarget(AutoBackupEntry entry)
        {
            if (string.IsNullOrEmpty(entry.InstallationPrefix))
                return (null, null, T(
                    "ファイル名から対応する起動構成を特定できません（自動バックアップの命名形式ではありません）。",
                    "The file name does not follow the auto-backup naming pattern, so its installation cannot be identified."));

            var matches = new List<(BLProfile, BLInstallation)>();
            var profiles = MainDataModel.Default.Config?.profiles;
            if (profiles != null)
            {
                foreach (var profile in profiles.Values)
                {
                    if (profile?.Installations == null) continue;
                    foreach (var installation in profile.Installations)
                    {
                        if (installation == null) continue;
                        string folder = installation.DirectoryName_Full;
                        if (string.Equals(folder, entry.InstallationPrefix, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(SafeFileName(folder), entry.InstallationPrefix, StringComparison.OrdinalIgnoreCase))
                            matches.Add((profile, installation));
                    }
                }
            }

            if (matches.Count == 0)
                return (null, null, T(
                    $"フォルダー名「{entry.InstallationPrefix}」に一致する起動構成が見つかりません。起動構成が削除・改名された可能性があります。",
                    $"No installation with folder name \"{entry.InstallationPrefix}\" exists. It may have been deleted or renamed."));
            if (matches.Count > 1)
                return (null, null, T(
                    $"フォルダー名「{entry.InstallationPrefix}」の起動構成が複数プロフィールにあり、復元先を一意に決められません。",
                    $"Several profiles have an installation folder named \"{entry.InstallationPrefix}\", so the restore target is ambiguous."));
            return (matches[0].Item1, matches[0].Item2, null);
        }

        private async Task RestoreAutoBackupAsync(AutoBackupEntry entry)
        {
            if (_extraToolsBusy) return;

            if (Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME).Length > 0)
            {
                MessageBox.Show(
                    T("Minecraft が起動中です。ファイルを掴んでいるため、閉じてからもう一度お試しください。",
                      "Minecraft is running and holds its files open. Close it and try again."),
                    T("自動バックアップの復元", "Restore auto backup"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var (profile, installation, reason) = ResolveAutoBackupTarget(entry);
            if (installation == null)
            {
                _autoBackupStatus.Text = reason;
                MessageBox.Show(reason, T("自動バックアップの復元", "Restore auto backup"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string target = MainDataModel.Default.FilePaths.GetInstallationPackageDataPath(
                profile.UUID, installation.DirectoryName_Full);
            if (string.IsNullOrEmpty(target))
            {
                string message = T("復元先フォルダーを特定できませんでした。",
                    "Could not determine the restore destination folder.");
                _autoBackupStatus.Text = message;
                MessageBox.Show(message, T("自動バックアップの復元", "Restore auto backup"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var answer = MessageBox.Show(
                T($"「{entry.FileName}」を起動構成「{installation.DisplayName_Full}」（プロフィール: {profile.Name}）へ復元しますか？\n\n" +
                  "復元前に現在のデータは自動バックアップフォルダーの pre-restore へ退避されます。",
                  $"Restore \"{entry.FileName}\" into installation \"{installation.DisplayName_Full}\" (profile: {profile.Name})?\n\n" +
                  "The current data is first saved into the pre-restore folder inside the auto-backup folder."),
                T("自動バックアップの復元", "Restore auto backup"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            _extraToolsBusy = true;
            _autoBackupStatus.Text = T("復元中…", "Restoring…");
            try
            {
                string safetyZip = await Task.Run(() =>
                    RestoreAutoBackupCore(entry.FullPath, target, entry.InstallationPrefix));
                // Refresh first so its count line does not erase the
                // restore-completion message (incl. the safety-zip path).
                RefreshAutoBackupList();
                _autoBackupStatus.Text = T(
                    $"復元が完了しました（{installation.DisplayName_Full}）。" +
                    (safetyZip != null ? $" 復元前のデータ: {safetyZip}" : " 復元前のデータはありませんでした。"),
                    $"Restore complete ({installation.DisplayName_Full})." +
                    (safetyZip != null ? $" Previous data saved to: {safetyZip}" : " There was no previous data."));
            }
            catch (Exception ex)
            {
                ShowError(_autoBackupStatus,
                    T("自動バックアップの復元に失敗しました（現在のデータは可能な限り元に戻してあります）",
                      "Restoring the auto backup failed (the current data was put back where possible)"), ex);
            }
            finally
            {
                _extraToolsBusy = false;
            }
        }

        /// <summary>
        /// Saves the current packageData as a safety zip, extracts the backup
        /// into a staging folder, then swaps it into place. On failure the
        /// previous data is moved back. Returns the safety zip path, or null
        /// when there was no current data to save.
        /// </summary>
        private string RestoreAutoBackupCore(string archivePath, string target, string prefix)
        {
            string safetyZip = null;
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            {
                string safetyFolder = Path.Combine(AutoBackupDirectory, "pre-restore");
                Directory.CreateDirectory(safetyFolder);
                safetyZip = Path.Combine(safetyFolder,
                    SafeFileName(prefix) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
                string temporary = safetyZip + ".tmp";
                try
                {
                    CreateZipSkippingLocked(target, temporary);
                    File.Move(temporary, safetyZip, overwrite: true);
                }
                finally
                {
                    if (File.Exists(temporary)) { try { File.Delete(temporary); } catch { } }
                }
            }

            string parent = Path.GetDirectoryName(target.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Directory.CreateDirectory(parent);
            string staging = Path.Combine(parent, "packageData.restore-" + Guid.NewGuid().ToString("N"));
            string previous = Path.Combine(parent,
                "packageData.before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            bool movedAside = false;
            try
            {
                ExtractZipSafely(archivePath, staging);
                if (Directory.Exists(target))
                {
                    Directory.Move(target, previous);
                    movedAside = true;
                }
                Directory.Move(staging, target);
            }
            catch
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                if (movedAside)
                {
                    try
                    {
                        if (Directory.Exists(target)) Directory.Delete(target, true);
                        Directory.Move(previous, target);
                    }
                    catch (Exception rollbackEx)
                    {
                        throw new IOException(
                            "Restore failed and rolling back also failed. Previous data is still in: " +
                            previous + " (" + rollbackEx.Message + ")");
                    }
                }
                throw;
            }

            // The safety zip above is the kept copy of the previous data.
            if (movedAside)
            {
                try { Directory.Delete(previous, true); }
                catch (Exception ex)
                {
                    Trace.WriteLine("Could not delete moved-aside data " + previous + ": " + ex.Message);
                }
            }
            return safetyZip;
        }

        private static void CreateZipSkippingLocked(string source, string destination)
        {
            string[] files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
            int skipped = 0;
            using (ZipArchive zip = ZipFile.Open(destination, ZipArchiveMode.Create))
            {
                foreach (string file in files)
                {
                    string entryName = Path.GetRelativePath(source, file)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    try
                    {
                        zip.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        skipped++;
                        Trace.WriteLine("Safety backup skipped " + file + ": " + ex.Message);
                    }
                }
            }
            // The moved-aside previous data is deleted after a successful
            // restore, so an incomplete safety zip must abort the restore
            // instead of silently losing the skipped files.
            if (skipped > 0)
                throw new IOException(T(
                    $"現在のデータの退避で {skipped} 件のファイルを読めなかったため、復元を中止しました（現在のデータはそのままです）。",
                    $"Could not read {skipped} file(s) while saving the current data, so the restore was aborted (current data untouched)."));
        }

        private static void ExtractZipSafely(string archivePath, string target)
        {
            string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(target);
            using ZipArchive zip = ZipFile.OpenRead(archivePath);
            if (zip.Entries.Count > 200000)
                throw new InvalidDataException("The backup contains too many entries.");
            long totalBytes = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                totalBytes += entry.Length;
                if (totalBytes > 64L * 1024 * 1024 * 1024)
                    throw new InvalidDataException("The backup is too large when extracted.");
                if (entry.FullName.Contains(':'))
                    throw new InvalidDataException(
                        "The backup contains an entry with an invalid name: " + entry.FullName);
                string destination = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "The backup contains an entry outside the installation folder: " + entry.FullName);
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destination);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    entry.ExtractToFile(destination, overwrite: true);
                }
            }
        }

        // ================================================================
        // 2. One-click theme switcher.
        //    A "theme" here is the play-screen background image: the
        //    CurrentTheme setting holds "LatestUpdate", a Constants.Themes
        //    key, or "[+] <file>" for a custom image in the themes folder
        //    (same scheme as ThemeCombobox). PlayScreenPage reads it on
        //    load, so switching takes effect on the Play screen.
        // ================================================================

        private void BuildThemeSection()
        {
            SectionHeader(T("テーマのワンクリック切替（プレイ画面の背景）",
                "One-click theme switch (play-screen background)"));
            _themePanel = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -8, 0) };
            _currentSection.Children.Add(_themePanel);
            _themeStatus = StatusLine();
            _currentSection.Children.Add(_themeStatus);
        }

        private void RefreshThemeButtons()
        {
            if (_themePanel == null) return;
            _themePanel.Children.Clear();
            try
            {
                string current = Properties.LauncherSettings.Default.CurrentTheme;
                bool currentFound = current == "LatestUpdate" ||
                                    Constants.Themes.ContainsKey(current ?? "");
                AddThemeButton("LatestUpdate",
                    ThemeLabel("LatestUpdate", T("最新アップデート", "Latest update")), current);
                foreach (string key in Constants.Themes.Keys)
                    AddThemeButton(key, ThemeLabel(key, key), current);

                string themesFolder = MainDataModel.Default.FilePaths.ThemesFolder;
                if (Directory.Exists(themesFolder))
                {
                    foreach (string file in Directory.EnumerateFiles(themesFolder)
                                 .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                             f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                             f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                                 .OrderBy(f => f))
                    {
                        string name = Path.GetFileName(file);
                        if (string.Equals(Constants.ThemesCustomPrefix + name,
                                current, StringComparison.Ordinal))
                            currentFound = true;
                        AddThemeButton(Constants.ThemesCustomPrefix + name,
                            T("カスタム - ", "Custom - ") + name, current);
                    }
                }
                _themeStatus.Text = T("現在のテーマ: ", "Current theme: ") + current +
                    (currentFound
                        ? T("（切り替えはプレイ画面を開いたときに反映されます）",
                            " (applies when the Play screen is opened)")
                        : T("（このテーマは見つかりません。別のテーマを選んでね）",
                            " (this theme no longer exists; please pick another)"));
            }
            catch (Exception ex)
            {
                ShowError(_themeStatus,
                    T("テーマ一覧の取得に失敗しました", "Could not list themes"), ex);
            }
        }

        private string ThemeLabel(string key, string fallback)
        {
            // Reuse the existing localized theme names when present.
            object resource = Application.Current?.TryFindResource("ThemeEntries_" + key);
            return resource as string ?? fallback;
        }

        private void AddThemeButton(string tag, string label, string current)
        {
            bool isCurrent = string.Equals(tag, current, StringComparison.Ordinal);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (isCurrent)
            {
                var dot = new TextBlock
                {
                    Text = "● ",
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center
                };
                // DialogButton green (#0DD166 hover / checked green family).
                if (TryFindResource("OptionMark.MouseOver.Checked.Background") is Brush green)
                    dot.Foreground = green;
                content.Children.Add(dot);
            }
            content.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            var button = new Button { Content = content, ToolTip = label };
            if (TryFindResource("AboutThemeButton") is Style themeStyle)
                button.Style = themeStyle;
            if (isCurrent)
            {
                // CardListViewItem selected look: #262626 + white border.
                if (TryFindResource("CardListViewItem.SelectedActive.Background") is Brush bg)
                    button.Background = bg;
                button.BorderBrush = Brushes.White;
            }
            button.Click += (s, e) =>
            {
                try
                {
                    Properties.LauncherSettings.Default.CurrentTheme = tag;
                    Properties.LauncherSettings.Default.Save();
                    RefreshThemeButtons();
                    _themeStatus.Text = T("テーマを切り替えました: ", "Theme switched to: ") + label +
                        T("（プレイ画面を開くと反映されます）", " (open the Play screen to see it)");
                }
                catch (Exception ex)
                {
                    ShowError(_themeStatus,
                        T("テーマの切り替えに失敗しました", "Could not switch the theme"), ex);
                }
            };
            _themePanel.Children.Add(button);
        }

        // ================================================================
        // 3. Disk-usage breakdown (per version / per installation)
        // ================================================================

        private void BuildDiskUsageSection()
        {
            SectionHeader(T("ディスク使用量の内訳", "Disk usage breakdown"));
            var buttons = new WrapPanel();
            buttons.Children.Add(ToolButton(T("使用量を計算", "Calculate usage"),
                async (s, e) => await RefreshDiskUsageAsync(), primary: true));
            _currentSection.Children.Add(buttons);
            _diskUsageStatus = StatusLine();
            _diskUsageStatus.Text = T("「使用量を計算」を押すと、バージョン別・起動構成別に集計します。",
                "Press \"Calculate usage\" to total sizes per version and per installation.");
            _currentSection.Children.Add(_diskUsageStatus);
            _diskUsagePanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            _currentSection.Children.Add(_diskUsagePanel);
        }

        private async Task RefreshDiskUsageAsync()
        {
            if (_extraToolsBusy) return;
            _extraToolsBusy = true;
            _diskUsageStatus.Text = T("計算中…", "Calculating…");
            try
            {
                string versionsDir = VersionsDirectory;
                string installationsDir = InstallationsDirectory;
                string cacheDir = PackageCacheDirectory;
                string versionsLabel = T("バージョン", "Version");
                string installationsLabel = T("起動構成", "Installation");
                string cacheLabel = T("パッケージキャッシュ", "Package cache");

                var rows = await Task.Run(() =>
                {
                    var list = new List<(string Label, long Bytes)>();
                    if (Directory.Exists(versionsDir))
                    {
                        foreach (string dir in Directory.EnumerateDirectories(versionsDir))
                        {
                            string name = new DirectoryInfo(dir).Name;
                            if (string.Equals(name, "AppxBackups", StringComparison.OrdinalIgnoreCase))
                                continue; // shown separately below
                            list.Add((versionsLabel + ": " + name, DirectorySize(dir)));
                        }
                    }
                    long cache = DirectorySize(cacheDir);
                    if (cache > 0) list.Add((cacheLabel, cache));
                    if (Directory.Exists(installationsDir))
                    {
                        foreach (string profileDir in Directory.EnumerateDirectories(installationsDir))
                        {
                            string profileName = new DirectoryInfo(profileDir).Name;
                            foreach (string instDir in Directory.EnumerateDirectories(profileDir))
                            {
                                string instName = new DirectoryInfo(instDir).Name;
                                list.Add((installationsLabel + ": " + profileName + " / " + instName,
                                    DirectorySize(instDir)));
                            }
                        }
                    }
                    return list.OrderByDescending(x => x.Bytes).ToList();
                });

                _diskUsagePanel.Children.Clear();
                if (rows.Count == 0)
                {
                    _diskUsageStatus.Text = T("集計対象がありませんでした。",
                        "Nothing to measure yet.");
                    return;
                }
                long max = Math.Max(1, rows.Max(x => x.Bytes));
                long total = rows.Sum(x => x.Bytes);
                foreach (var (label, bytes) in rows)
                {
                    var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });

                    var name = new TextBlock
                    {
                        Text = label,
                        Foreground = Brushes.White,
                        FontSize = 13,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        ToolTip = label,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(name, 0);
                    row.Children.Add(name);

                    var barHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
                    var track = new Border { Height = 14 };
                    if (TryFindResource("CardListViewItem.Static.Background") is Brush trackBrush)
                        track.Background = trackBrush;
                    barHost.Children.Add(track);
                    var bar = new Border
                    {
                        Height = 14,
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    // Checked-option green (#008542) from base_values.xaml.
                    if (TryFindResource("OptionMark.Static.Checked.Background") is Brush fillBrush)
                        bar.Background = fillBrush;
                    // Width follows the host width once laid out.
                    barHost.SizeChanged += (s, e) =>
                    {
                        double available = Math.Max(0, e.NewSize.Width);
                        bar.Width = Math.Max(bytes > 0 ? 2 : 0, available * bytes / max);
                    };
                    barHost.Children.Add(bar);
                    Grid.SetColumn(barHost, 1);
                    row.Children.Add(barHost);

                    var size = new TextBlock
                    {
                        Text = FormatBytes(bytes),
                        FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    if (TryFindResource("SecondaryText.Foreground") is Brush sizeBrush)
                        size.Foreground = sizeBrush;
                    Grid.SetColumn(size, 2);
                    row.Children.Add(size);

                    _diskUsagePanel.Children.Add(row);
                }
                _diskUsageStatus.Text = T($"合計 {FormatBytes(total)}（{rows.Count} 件）",
                    $"Total {FormatBytes(total)} ({rows.Count} entries)");
            }
            catch (Exception ex)
            {
                ShowError(_diskUsageStatus,
                    T("ディスク使用量の計算に失敗しました", "Could not calculate disk usage"), ex);
            }
            finally
            {
                _extraToolsBusy = false;
            }
        }

        // ================================================================
        // 4. Settings export / import.
        //    Files: data/settings.json (LauncherSettings; no tokens in it),
        //    data/language.txt, and user_profile.json (profiles and
        //    installations) from CurrentLocation. Nothing else is included.
        // ================================================================

        private (string EntryName, string FullPath)[] SettingsFiles()
        {
            var paths = MainDataModel.Default.FilePaths;
            return new[]
            {
                ("settings.json", paths.GetSettingsFilePath()),
                ("language.txt", Path.Combine(paths.ExecutableDataDirectory, "language.txt")),
                ("user_profile.json", paths.GetProfilesFilePath())
            };
        }

        private void BuildSettingsTransferSection()
        {
            SectionHeader(T("設定のエクスポート／インポート", "Export / import settings"));
            var buttons = new WrapPanel();
            buttons.Children.Add(ToolButton(T("設定をエクスポート", "Export settings"),
                (s, e) => ExportSettings(), primary: true));
            buttons.Children.Add(ToolButton(T("設定をインポート", "Import settings"),
                (s, e) => ImportSettings()));
            _currentSection.Children.Add(buttons);
            var note = StatusLine();
            note.Text = T(
                "settings.json・言語設定・プロフィール一覧（user_profile.json）だけを zip に入れます。トークン類は含まれません。",
                "The zip contains only settings.json, the language choice and the profile list (user_profile.json). No tokens are included.");
            _currentSection.Children.Add(note);
        }

        private void ExportSettings()
        {
            try
            {
                // Make sure the on-disk settings match the current state.
                Properties.LauncherSettings.Default.Save();

                var dialog = new SaveFileDialog
                {
                    Title = T("設定をエクスポート", "Export settings"),
                    Filter = "Zip (*.zip)|*.zip",
                    FileName = "BedrockLauncher-settings-" +
                               DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip"
                };
                if (dialog.ShowDialog() != true) return;

                // Decide what exists before touching the destination:
                // exporting nothing must not delete the chosen file and
                // then report success with a manifest-only zip.
                var present = SettingsFiles().Where(f => File.Exists(f.FullPath)).ToList();
                if (present.Count == 0)
                {
                    ShowError(ToolsStatusText,
                        T("設定のエクスポートに失敗しました", "Exporting settings failed"),
                        new InvalidOperationException(T(
                            "エクスポートできる設定ファイルがありませんでした。",
                            "No settings files were found to export.")));
                    return;
                }

                var included = new List<string>();
                var missing = new List<string>();
                if (File.Exists(dialog.FileName)) File.Delete(dialog.FileName);
                using (ZipArchive zip = ZipFile.Open(dialog.FileName, ZipArchiveMode.Create))
                {
                    foreach (var (entryName, fullPath) in SettingsFiles())
                    {
                        if (File.Exists(fullPath))
                        {
                            zip.CreateEntryFromFile(fullPath, entryName, CompressionLevel.Optimal);
                            included.Add(entryName);
                        }
                        else missing.Add(entryName);
                    }
                    var manifest = zip.CreateEntry("manifest.txt");
                    using (var writer = new StreamWriter(manifest.Open(), Encoding.UTF8))
                    {
                        writer.WriteLine("BedrockLauncher settings export");
                        writer.WriteLine("Version: " + App.Version);
                        writer.WriteLine("Exported: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                        writer.WriteLine("Files: " + string.Join(", ", included));
                    }
                }

                ToolsStatusText.Text = T("設定をエクスポートしました: ", "Settings exported to: ") +
                    dialog.FileName +
                    (missing.Count > 0
                        ? T("（無かったため除外: ", " (skipped, not present: ") +
                          string.Join(", ", missing) + ")"
                        : "");
            }
            catch (Exception ex)
            {
                ShowError(ToolsStatusText,
                    T("設定のエクスポートに失敗しました", "Exporting settings failed"), ex);
            }
        }

        private void ImportSettings()
        {
            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = T("設定をインポート", "Import settings"),
                    Filter = "Zip (*.zip)|*.zip"
                };
                if (dialog.ShowDialog() != true) return;

                // Read and validate everything before touching current files.
                var allowed = SettingsFiles().ToDictionary(x => x.EntryName, x => x.FullPath);
                var payloads = new Dictionary<string, byte[]>();
                using (ZipArchive zip = ZipFile.OpenRead(dialog.FileName))
                {
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        string name = Path.GetFileName(entry.FullName);
                        if (name == "manifest.txt" || string.IsNullOrEmpty(entry.Name)) continue;
                        if (!allowed.ContainsKey(name) ||
                            !string.Equals(entry.FullName, name, StringComparison.Ordinal))
                            throw new InvalidDataException(T(
                                $"想定外のファイルが含まれています: {entry.FullName}",
                                $"Unexpected file in the archive: {entry.FullName}"));
                        if (payloads.ContainsKey(name))
                            throw new InvalidDataException(T(
                                $"同じファイルが複数入っています: {name}",
                                $"Duplicate file in the archive: {name}"));
                        if (entry.Length > 10L * 1024 * 1024)
                            throw new InvalidDataException(T(
                                $"{name} が大きすぎます。",
                                $"{name} is too large."));
                        using var stream = entry.Open();
                        using var memory = new MemoryStream();
                        stream.CopyTo(memory);
                        if (memory.Length > 10L * 1024 * 1024)
                            throw new InvalidDataException(T(
                                $"{name} が大きすぎます。",
                                $"{name} is too large."));
                        payloads[name] = memory.ToArray();
                    }
                }
                if (payloads.Count == 0)
                    throw new InvalidDataException(T(
                        "インポートできる設定ファイルが入っていませんでした。",
                        "The archive contains no importable settings files."));

                if (payloads.TryGetValue("language.txt", out byte[] languageBytes))
                {
                    string locale = Encoding.UTF8.GetString(languageBytes).Trim();
                    if (!Regex.IsMatch(locale, @"^(default|[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*)$"))
                        throw new InvalidDataException(T(
                            "language.txt の内容が言語コードとして不正です。",
                            "language.txt does not contain a valid locale code."));
                }
                foreach (string jsonName in new[] { "settings.json", "user_profile.json" })
                {
                    if (!payloads.TryGetValue(jsonName, out byte[] bytes)) continue;
                    try
                    {
                        using JsonDocument doc = JsonDocument.Parse(bytes);
                        if (doc.RootElement.ValueKind != JsonValueKind.Object)
                            throw new InvalidDataException(jsonName + " is not a JSON object.");
                    }
                    catch (JsonException ex)
                    {
                        throw new InvalidDataException(T(
                            $"{jsonName} が壊れています: {ex.Message}",
                            $"{jsonName} is not valid JSON: {ex.Message}"));
                    }
                }

                var answer = MessageBox.Show(
                    T("次の設定を上書きインポートしますか？\n\n" +
                      string.Join("\n", payloads.Keys) +
                      "\n\n現在の設定は data フォルダー内の settings-backup-日時 フォルダーへ退避されます。インポート後は再起動が必要です。",
                      "Import and overwrite these settings?\n\n" +
                      string.Join("\n", payloads.Keys) +
                      "\n\nCurrent settings are first saved into a settings-backup-<date> folder inside data. A restart is required afterwards."),
                    T("設定のインポート", "Import settings"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) return;

                string backupFolder = Path.Combine(DataDirectory,
                    "settings-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(backupFolder);
                foreach (var (entryName, fullPath) in SettingsFiles())
                {
                    if (File.Exists(fullPath))
                        File.Copy(fullPath, Path.Combine(backupFolder, entryName), overwrite: true);
                }

                try
                {
                    foreach (var pair in payloads)
                    {
                        string destination = allowed[pair.Key];
                        Directory.CreateDirectory(Path.GetDirectoryName(destination));
                        string temporary = destination + ".import-tmp";
                        File.WriteAllBytes(temporary, pair.Value);
                        File.Move(temporary, destination, overwrite: true);
                    }
                }
                catch (Exception ex)
                {
                    // A partial import must say where the previous
                    // settings were saved, not just "failed".
                    throw new IOException(T(
                        $"インポートの途中で失敗しました（一部だけ上書きされた可能性があります）。元の設定は {backupFolder} に退避してあります: {ex.Message}",
                        $"Import failed partway (some files may already be overwritten). Previous settings are in {backupFolder}: {ex.Message}"), ex);
                }

                ToolsStatusText.Text = T(
                    $"設定をインポートしました。退避先: {backupFolder}。反映には再起動が必要です。",
                    $"Settings imported. Previous settings saved to: {backupFolder}. Restart to apply.");

                var restart = MessageBox.Show(
                    T("インポートした設定を反映するために、今すぐ再起動しますか？",
                      "Restart now to apply the imported settings?"),
                    T("設定のインポート", "Import settings"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (restart == MessageBoxResult.Yes)
                {
                    // The import already succeeded; a relaunch failure
                    // must not be reported as an import failure, and we
                    // must not shut down into nothing.
                    try
                    {
                        string exe = Environment.ProcessPath;
                        if (string.IsNullOrEmpty(exe))
                            throw new InvalidOperationException("Process path is unknown.");
                        Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        ToolsStatusText.Text = T(
                            $"設定をインポートしました（退避先: {backupFolder}）。再起動できなかったので、手動で再起動してね: {ex.Message}",
                            $"Settings imported (previous settings in {backupFolder}). Could not restart; please restart manually: {ex.Message}");
                        return;
                    }
                    Application.Current.Shutdown();
                }
            }
            catch (Exception ex)
            {
                ShowError(ToolsStatusText,
                    T("設定のインポートに失敗しました", "Importing settings failed"), ex);
            }
        }

        // ================================================================
        // 5. Crash-log viewer (data/logs, newest first, tail shown)
        // ================================================================

        private void BuildLogViewerSection()
        {
            SectionHeader(T("クラッシュログビューア", "Crash log viewer"));
            var buttons = new WrapPanel();
            _logCombo = new ComboBox
            {
                Style = TryFindResource("GenericComboBoxStyle") as Style,
                ItemContainerStyle = TryFindResource("GenericComboBoxItemStyle") as Style,
                Foreground = Brushes.White,
                MinWidth = 340,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 8),
                VerticalAlignment = VerticalAlignment.Center
            };
            _logCombo.SelectionChanged += (s, e) => ShowSelectedLog();
            buttons.Children.Add(_logCombo);
            buttons.Children.Add(ToolButton(T("一覧を更新", "Refresh list"),
                (s, e) => RefreshLogList()));
            buttons.Children.Add(ToolButton(T("内容をコピー", "Copy contents"),
                (s, e) => CopyLogContents()));
            buttons.Children.Add(ToolButton(T("フォルダーを開く", "Open folder"),
                (s, e) => OpenFolder(LogsDirectory)));
            _currentSection.Children.Add(buttons);

            _logTextBox = new TextBox
            {
                IsReadOnly = true,
                Height = 220,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Padding = new Thickness(10, 8, 10, 8),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap,
                AcceptsReturn = true
            };
            if (TryFindResource("TextBox.Static.Background") is Brush logBg)
                _logTextBox.Background = logBg;
            if (TryFindResource("PrimaryText.Foreground") is Brush logFg)
                _logTextBox.Foreground = logFg;
            _logTextBox.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A));
            _logTextBox.BorderThickness = new Thickness(1);
            _currentSection.Children.Add(_logTextBox);
            _logStatus = StatusLine();
            _currentSection.Children.Add(_logStatus);
        }

        private void RefreshLogList()
        {
            if (_logCombo == null) return;
            try
            {
                // Keep the user's selected log across refreshes/revisits
                // instead of always snapping back to the newest.
                string selectedPath = (_logCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                _logCombo.Items.Clear();
                if (Directory.Exists(LogsDirectory))
                {
                    foreach (var file in new DirectoryInfo(LogsDirectory)
                                 .EnumerateFiles("*.log")
                                 .OrderByDescending(f => f.LastWriteTimeUtc))
                    {
                        _logCombo.Items.Add(new ComboBoxItem
                        {
                            Content = file.Name + "  (" + FormatBytes(file.Length) + ")",
                            Tag = file.FullName
                        });
                    }
                }
                if (_logCombo.Items.Count > 0)
                {
                    int restore = 0;
                    if (selectedPath != null)
                    {
                        for (int i = 0; i < _logCombo.Items.Count; i++)
                        {
                            if (string.Equals((_logCombo.Items[i] as ComboBoxItem)?.Tag as string,
                                    selectedPath, StringComparison.OrdinalIgnoreCase))
                            { restore = i; break; }
                        }
                    }
                    _logCombo.SelectedIndex = restore; // triggers ShowSelectedLog
                }
                else
                {
                    _logTextBox.Text = "";
                    _logStatus.Text = T("ログはまだありません。保存先: ",
                        "No logs yet. Folder: ") + LogsDirectory;
                }
            }
            catch (Exception ex)
            {
                ShowError(_logStatus,
                    T("ログ一覧の取得に失敗しました", "Could not list logs"), ex);
            }
        }

        private int _logRequestSeq;
        private async void ShowSelectedLog()
        {
            var item = _logCombo?.SelectedItem as ComboBoxItem;
            string path = item?.Tag as string;
            if (string.IsNullOrEmpty(path)) return;
            int seq = ++_logRequestSeq;
            try
            {
                const int tailBytes = 256 * 1024;
                var (text, truncated, totalBytes) = await Task.Run(() =>
                {
                    using var stream = new FileStream(path, FileMode.Open,
                        FileAccess.Read, FileShare.ReadWrite);
                    long length = stream.Length;
                    bool cut = length > tailBytes;
                    if (cut) stream.Seek(length - tailBytes, SeekOrigin.Begin);
                    using var reader = new StreamReader(stream, Encoding.UTF8,
                        detectEncodingFromByteOrderMarks: true);
                    string content = reader.ReadToEnd();
                    if (cut)
                    {
                        int firstNewline = content.IndexOf('\n');
                        if (firstNewline >= 0) content = content.Substring(firstNewline + 1);
                    }
                    return (content, cut, length);
                });
                if (seq != _logRequestSeq) return; // a newer selection won
                _logTextBox.Text = text;
                _logTextBox.ScrollToEnd();
                _logStatus.Text = Path.GetFileName(path) + "  (" + FormatBytes(totalBytes) + ")" +
                    (truncated
                        ? T(" ※大きいため末尾のみ表示しています", " (showing the tail only, the file is large)")
                        : "");
            }
            catch (Exception ex)
            {
                ShowError(_logStatus,
                    T("ログの読み込みに失敗しました", "Could not read the log"), ex);
            }
        }

        private void CopyLogContents()
        {
            try
            {
                if (string.IsNullOrEmpty(_logTextBox.Text))
                {
                    _logStatus.Text = T("コピーできるログ内容がありません。",
                        "There is no log content to copy.");
                    return;
                }
                Clipboard.SetText(_logTextBox.Text);
                _logStatus.Text = T("表示中のログ内容をコピーしました。",
                    "Copied the displayed log contents.");
            }
            catch (Exception ex)
            {
                ShowError(_logStatus,
                    T("ログのコピーに失敗しました", "Could not copy the log"), ex);
            }
        }
    }
}
