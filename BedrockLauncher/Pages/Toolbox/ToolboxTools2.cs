using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using BedrockLauncher.ViewModels;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Pages.Toolbox
{
    /// <summary>Built-in toolbox tools, part 2 (info / maintenance / calculators).</summary>
    internal static partial class ToolboxTools
    {
        // ---------- 10-12: info ----------

        private static void NewsSearch()
        {
            string title = L("ニュース検索", "Search news");
            string query = ToolboxUi.Prompt(title,
                L("検索語を入力してください（コピーしてニュース画面を開きます）",
                  "Search term (copied, then the news page opens)"));
            if (query == null) return;
            if (string.IsNullOrWhiteSpace(query))
            {
                ToolboxUi.Info(L("検索語が空です。", "The search term is empty."), title);
                return;
            }
            // Honest limitation: news items live inside the news page's own
            // view models and are not exposed for filtering from outside, so
            // this copies the term and jumps to the news page instead of
            // pretending to filter.
            try { Clipboard.SetText(query.Trim()); }
            catch (Exception ex)
            {
                ToolboxUi.Error(L("コピーに失敗しました。", "Copy failed."), ex, title);
                return;
            }
            var mainWindow = Application.Current.MainWindow as MainWindow;
            if (mainWindow?.MainPage == null)
            {
                ToolboxUi.Info(L("検索語をコピーしました。ニュースタブを開いて貼り付けてください。",
                                 "Copied. Open the News tab and paste it."), title);
                return;
            }
            MainViewModel.Default.SetOverlayFrame(null);
            mainWindow.MainPage.NavigateToNewsPage();
            ToolboxUi.Info(string.Format(
                L("「{0}」をコピーしてニュース画面を開きました。\n※ニュース一覧への絞り込みは本体側の仕組み上できないため、貼り付けて検索してください。",
                  "Copied \"{0}\" and opened the news page.\nNote: the news list cannot be filtered from outside, so paste to search."),
                query.Trim()), title);
        }

        private static void ShortcutList()
        {
            string title = L("キーボードショートカット一覧", "Keyboard shortcuts");
            var rows = new[]
            {
                ("Ctrl+T", "ツールボックスを開く", "Open the toolbox"),
                ("F5 / Ctrl+R", "画面を更新する", "Refresh"),
                ("Ctrl+1", "ニュースタブへ", "Go to News"),
                ("Ctrl+2", "プレイタブへ", "Go to Play"),
                ("Ctrl+3", "設定タブへ", "Go to Settings"),
                ("Esc", "オーバーレイ画面を閉じる", "Close the overlay"),
                ("Ctrl+Shift+E", "EasterEgg一覧を開く", "Open the Easter egg list"),
                ("Ctrl+Shift+8", "EasterEgg（隠し）", "Easter egg (hidden)"),
            }.Select(x => new ToolboxUi.Row
            {
                Title = x.Item1,
                Subtitle = L(x.Item2, x.Item3),
            }).ToList();
            ToolboxUi.ShowList(title,
                L("テキスト入力中はショートカットは効きません", "Shortcuts are inactive while typing"),
                () => rows);
        }

        private static string RegistryString(string keyPath, string valueName)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(keyPath))
                    return key?.GetValue(valueName)?.ToString();
            }
            catch { return null; }
        }

        private static void SystemInfo()
        {
            string title = L("システム情報", "System information");
            string cpu = RegistryString(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
            string gpu = null;
            for (int i = 0; i < 4 && string.IsNullOrEmpty(gpu); i++)
            {
                gpu = RegistryString(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\" +
                    i.ToString("D4"), "DriverDesc");
            }
            long totalMemory = 0;
            try { totalMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes; } catch { }

            var lines = new List<(string, string)>
            {
                (L("OS", "OS"), Environment.OSVersion.ToString() +
                    (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)")),
                ("CPU", (cpu ?? L("不明", "Unknown")) +
                    string.Format(L(" ／ {0} スレッド", " / {0} threads"), Environment.ProcessorCount)),
                (L("メモリ", "Memory"), totalMemory > 0
                    ? ToolboxUi.FormatSize(totalMemory) +
                      L("（.NETが使える上限の目安）", " (.NET memory limit, approx.)")
                    : L("不明", "Unknown")),
                ("GPU", gpu ?? L("不明", "Unknown")),
                (".NET", Environment.Version.ToString()),
                (L("ランチャー", "Launcher"), App.Version),
                (L("データフォルダー", "Data folder"),
                    MainDataModel.Default.FilePaths.CurrentLocation),
                (L("バージョン置き場", "Versions folder"),
                    MainDataModel.Default.FilePaths.VersionsFolder),
                (L("Portableモード", "Portable mode"),
                    Properties.LauncherSettings.Default.PortableMode ? "ON" : "OFF"),
            };
            string text = string.Join("\n", lines.Select(x => x.Item1 + ": " + x.Item2));

            var window = ToolboxUi.MakeWindow(title, 640, 460);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(ToolboxUi.Label(title, 18, bold: true));
            root.Children.Add(new TextBox
            {
                Text = text,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                Background = ToolboxUi.PanelBrush,
                Foreground = ToolboxUi.TextBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10),
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("コピー", "Copy"),
                () => ToolboxUi.CopyToClipboard(text), accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("閉じる", "Close"), () => window.Close()));
            root.Children.Add(buttons);
            window.Content = root;
            window.Show();
        }

        // ---------- 13-14: maintenance ----------

        private static string LogsFolder =>
            Path.Combine(MainDataModel.Default.FilePaths.ExecutableDataDirectory, "logs");

        private static void DiagnosticReport()
        {
            string title = L("診断レポートzip書き出し", "Export diagnostic report");
            var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = "Zip (*.zip)|*.zip",
                FileName = "bedrocklauncher-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip",
            };
            if (dialog.ShowDialog(ToolboxUi.OwnerWindow) != true) return;
            string target = dialog.FileName;

            RunWithProgress(title, status =>
            {
                status(L("レポートを作成中…", "Building report…"));
                var summary = new StringBuilder();
                summary.AppendLine("BedrockLauncher diagnostic report");
                summary.AppendLine("Created: " + DateTime.Now.ToString("o"));
                summary.AppendLine("Launcher version: " +
                    Assembly.GetExecutingAssembly().GetName().Version);
                summary.AppendLine("OS: " + Environment.OSVersion);
                summary.AppendLine(".NET: " + Environment.Version);
                summary.AppendLine("Portable mode: " + Properties.LauncherSettings.Default.PortableMode);
                summary.AppendLine("Auto update: " + Properties.LauncherSettings.Default.AutoUpdate);
                summary.AppendLine("Data folder: " + MainDataModel.Default.FilePaths.CurrentLocation);
                summary.AppendLine("Versions folder: " + MainDataModel.Default.FilePaths.VersionsFolder);
                summary.AppendLine("Profiles: " +
                    (MainDataModel.Default.Config?.profiles?.Count ?? 0));
                summary.AppendLine("Installations: " + ToolboxUi.AllInstallations().Count);
                summary.AppendLine();
                summary.AppendLine("Note: settings.json itself and any tokens are intentionally excluded.");

                string temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
                int skipped = 0, files = 0;
                try
                {
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                    {
                        var entry = zip.CreateEntry("summary.txt");
                        using (var writer = new StreamWriter(entry.Open()))
                            writer.Write(summary.ToString());
                        files++;
                        skipped += ToolboxUi.AddDirectoryToZip(zip, LogsFolder, "logs/");
                        files = zip.Entries.Count;
                        string autoUpdateLog = Path.Combine(
                            MainDataModel.Default.FilePaths.ExecutableDataDirectory,
                            "autoupdate", "autoupdate.log");
                        if (File.Exists(autoUpdateLog))
                        {
                            try
                            {
                                zip.CreateEntryFromFile(autoUpdateLog, "autoupdate.log");
                                files++;
                            }
                            catch { skipped++; }
                        }
                    }
                    if (File.Exists(target)) File.Replace(temp, target, null);
                    else File.Move(temp, target);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                }
                string note = skipped > 0
                    ? string.Format(L("\n（使用中などで {0} ファイルをスキップしました）",
                                      "\n({0} files skipped, e.g. in use)"), skipped)
                    : string.Empty;
                return string.Format(L("{0} ファイルを書き出しました:\n{1}", "Exported {0} files:\n{1}"),
                    files, target) + note;
            });
        }

        private static void DeleteOldLogs()
        {
            string title = L("古いログの一括削除", "Delete old logs");
            string folder = LogsFolder;
            if (!Directory.Exists(folder))
            {
                ToolboxUi.Info(L("ログフォルダーがありません。", "No log folder yet."), title);
                return;
            }
            var cutoff = DateTime.Now.AddDays(-30);
            var targets = new List<FileInfo>();
            foreach (string path in Directory.EnumerateFiles(
                         folder, "*.log", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(path);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (info.LastWriteTime < cutoff) targets.Add(info);
                }
                catch { /* vanished/unreadable: skip */ }
            }
            if (targets.Count == 0)
            {
                ToolboxUi.Info(L("30日以上前のログはありません。", "No logs older than 30 days."), title);
                return;
            }
            long total = 0;
            foreach (var f in targets) { try { total += f.Length; } catch { } }
            if (!ToolboxUi.Confirm(string.Format(
                    L("30日以上前のログ {0} 件（{1}）を削除しますか？\n新しいログは残ります。",
                      "Delete {0} logs older than 30 days ({1})?\nNewer logs are kept."),
                    targets.Count, ToolboxUi.FormatSize(total)), title))
                return;
            int deleted = 0, failed = 0;
            foreach (var file in targets)
            {
                try { file.Delete(); deleted++; }
                catch { failed++; }
            }
            ToolboxUi.Info(string.Format(
                L("{0} 件削除しました。", "Deleted {0} logs."), deleted) +
                (failed > 0
                    ? string.Format(L("\n{0} 件は使用中などで削除できませんでした。",
                                      "\n{0} could not be deleted (in use?)."), failed)
                    : string.Empty), title);
        }

        // ---------- 15-17: calculators & notes ----------

        private static long FloorDiv(long value, long divisor)
        {
            long quotient = value / divisor;
            if ((value % divisor != 0) && ((value < 0) != (divisor < 0))) quotient--;
            return quotient;
        }

        private static bool TryParseLong(string text, out long value) =>
            long.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value);

        private static void ChunkCalculator()
        {
            string title = L("チャンク計算機", "Chunk calculator");
            var window = ToolboxUi.MakeWindow(title, 480, 420);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(ToolboxUi.Label(title, 18, bold: true));
            root.Children.Add(ToolboxUi.Label("X"));
            var xBox = ToolboxUi.MakeTextBox("0");
            root.Children.Add(xBox);
            root.Children.Add(ToolboxUi.Label("Z"));
            var zBox = ToolboxUi.MakeTextBox("0");
            root.Children.Add(zBox);
            var result = ToolboxUi.Label(string.Empty);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("計算", "Calculate"), () =>
            {
                // Player coordinates are decimal; accept them and floor.
                if (!double.TryParse((xBox.Text ?? "").Trim(),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out double xd) ||
                    !double.TryParse((zBox.Text ?? "").Trim(),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out double zd) ||
                    double.IsNaN(xd) || double.IsNaN(zd) ||
                    double.IsInfinity(xd) || double.IsInfinity(zd))
                {
                    result.Text = L("XとZに数値を入力してください。", "Enter numbers for X and Z.");
                    return;
                }
                long x = (long)Math.Floor(xd), z = (long)Math.Floor(zd);
                long chunkX = FloorDiv(x, 16), chunkZ = FloorDiv(z, 16);
                long regionX = FloorDiv(x, 512), regionZ = FloorDiv(z, 512);
                result.Text = string.Format(
                    L("チャンク座標: ({0}, {1})\nチャンク内位置: ({2}, {3})\nリージョン座標（512ブロック単位）: ({4}, {5})\n※統合版はLevelDB保存で、Java版の r.{4}.{5}.mca ファイルはありません",
                      "Chunk: ({0}, {1})\nPosition in chunk: ({2}, {3})\nRegion (512-block units): ({4}, {5})\nBedrock uses LevelDB; there is no Java-style r.{4}.{5}.mca file"),
                    chunkX, chunkZ, x - chunkX * 16, z - chunkZ * 16, regionX, regionZ);
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("結果をコピー", "Copy result"), () =>
            {
                if (string.IsNullOrEmpty(result.Text))
                {
                    result.Text = L("先に計算してください。", "Calculate first.");
                    return;
                }
                ToolboxUi.CopyToClipboard(result.Text);
            }));
            buttons.Children.Add(ToolboxUi.MakeButton(L("閉じる", "Close"), () => window.Close()));
            root.Children.Add(buttons);
            root.Children.Add(result);
            window.Content = root;
            window.Show();
        }

        // Bedrock/Java share these formulas.
        private static long TotalXpForLevel(long level)
        {
            if (level <= 0) return 0;
            if (level <= 16) return level * level + 6 * level;
            if (level <= 31) return (long)(2.5 * level * level - 40.5 * level + 360);
            return (long)(4.5 * level * level - 162.5 * level + 2220);
        }

        private static long XpToNextLevel(long level)
        {
            if (level < 0) return 0;
            if (level <= 15) return 2 * level + 7;
            if (level <= 30) return 5 * level - 38;
            return 9 * level - 158;
        }

        private static void XpCalculator()
        {
            string title = L("経験値レベル計算機", "XP level calculator");
            var window = ToolboxUi.MakeWindow(title, 480, 460);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(ToolboxUi.Label(title, 18, bold: true));
            root.Children.Add(ToolboxUi.Label(L("レベル", "Level")));
            var levelBox = ToolboxUi.MakeTextBox("30");
            root.Children.Add(levelBox);
            root.Children.Add(ToolboxUi.Label(L("累計経験値（逆算用）", "Total XP (for reverse)")));
            var xpBox = ToolboxUi.MakeTextBox("1395");
            root.Children.Add(xpBox);
            var result = ToolboxUi.Label(string.Empty);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("レベル→経験値", "Level → XP"), () =>
            {
                if (!TryParseLong(levelBox.Text, out long level) || level < 0 || level > 100000)
                {
                    result.Text = L("0〜100000のレベルを入力してください。", "Enter a level from 0 to 100000.");
                    return;
                }
                result.Text = string.Format(
                    L("レベル {0} までの累計: {1} XP\n次のレベルまで: {2} XP",
                      "Total XP to level {0}: {1}\nXP to next level: {2}"),
                    level, TotalXpForLevel(level), XpToNextLevel(level));
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("経験値→レベル", "XP → Level"), () =>
            {
                if (!TryParseLong(xpBox.Text, out long xp) || xp < 0 || xp > TotalXpForLevel(100000))
                {
                    result.Text = L("0以上、レベル100000相当までの経験値を入力してください。",
                                    "Enter XP from 0 up to the level-100000 total.");
                    return;
                }
                long lo = 0, hi = 100000;
                while (lo < hi)
                {
                    long mid = lo + (hi - lo + 1) / 2;
                    if (TotalXpForLevel(mid) <= xp) lo = mid; else hi = mid - 1;
                }
                long level = lo;
                long into = xp - TotalXpForLevel(level);
                result.Text = string.Format(
                    L("累計 {0} XP はレベル {1}（次のレベルまであと {2} XP）",
                      "{0} total XP is level {1} ({2} XP to the next level)"),
                    xp, level, XpToNextLevel(level) - into);
            }));
            buttons.Children.Add(ToolboxUi.MakeButton(L("閉じる", "Close"), () => window.Close()));
            root.Children.Add(buttons);
            root.Children.Add(result);
            window.Content = root;
            window.Show();
        }

        private sealed class CoordNote
        {
            public string Name { get; set; }
            public double X { get; set; }
            public double Y { get; set; }
            public double Z { get; set; }
            public string Note { get; set; }
        }

        private static string CoordsFile =>
            Path.Combine(MainDataModel.Default.FilePaths.ExecutableDataDirectory, "coords.json");

        // Returns null when the file exists but cannot be read, so callers
        // never overwrite a corrupt file with an empty list.
        private static List<CoordNote> LoadCoords()
        {
            try
            {
                if (!File.Exists(CoordsFile)) return new List<CoordNote>();
                return JsonConvert.DeserializeObject<List<CoordNote>>(File.ReadAllText(CoordsFile))
                       ?? new List<CoordNote>();
            }
            catch (Exception ex)
            {
                ToolboxUi.Error(L("座標メモを読み取れませんでした。壊れている可能性があるため、上書きしません。\n",
                                  "Could not read coordinate notes; refusing to overwrite the file.\n") + CoordsFile, ex);
                return null;
            }
        }

        private static void SaveCoords(List<CoordNote> notes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CoordsFile));
            string temp = CoordsFile + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, JsonConvert.SerializeObject(notes, Formatting.Indented));
                if (File.Exists(CoordsFile)) File.Replace(temp, CoordsFile, null);
                else File.Move(temp, CoordsFile);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private static void CoordinateNotes()
        {
            string title = L("座標メモ", "Coordinate notes");
            var window = ToolboxUi.MakeWindow(title, 680, 560);
            var root = new DockPanel { Margin = new Thickness(16) };

            var form = new StackPanel();
            DockPanel.SetDock(form, Dock.Top);
            form.Children.Add(ToolboxUi.Label(title, 18, bold: true));
            var nameBox = ToolboxUi.MakeTextBox();
            nameBox.ToolTip = L("名前（例: 拠点）", "Name (e.g. Base)");
            form.Children.Add(ToolboxUi.Label(L("名前", "Name")));
            form.Children.Add(nameBox);
            var xyz = new Grid();
            xyz.ColumnDefinitions.Add(new ColumnDefinition());
            xyz.ColumnDefinitions.Add(new ColumnDefinition());
            xyz.ColumnDefinitions.Add(new ColumnDefinition());
            var xBox = ToolboxUi.MakeTextBox("0");
            var yBox = ToolboxUi.MakeTextBox("64");
            var zBox = ToolboxUi.MakeTextBox("0");
            foreach (var (box, label, column) in new[] { (xBox, "X", 0), (yBox, "Y", 1), (zBox, "Z", 2) })
            {
                var cell = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
                cell.Children.Add(ToolboxUi.Label(label));
                cell.Children.Add(box);
                Grid.SetColumn(cell, column);
                xyz.Children.Add(cell);
            }
            form.Children.Add(xyz);
            var addButton = ToolboxUi.MakeButton(L("追加", "Add"), () => { }, accent: true);
            form.Children.Add(addButton);
            root.Children.Add(form);

            var listPanel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listPanel,
            });
            window.Content = root;

            void Refresh()
            {
                listPanel.Children.Clear();
                var notes = LoadCoords();
                if (notes == null) return;
                if (notes.Count == 0)
                {
                    listPanel.Children.Add(ToolboxUi.Label(
                        L("まだメモがありません。名前と座標を入れて追加してください。",
                          "No notes yet. Add a name and coordinates above."),
                        brush: ToolboxUi.MutedBrush));
                    return;
                }
                foreach (var note in notes)
                {
                    var captured = note;
                    var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                    texts.Children.Add(ToolboxUi.Label(captured.Name, 14, bold: true));
                    texts.Children.Add(ToolboxUi.Label(
                        string.Format(CultureInfo.InvariantCulture,
                            "X {0} / Y {1} / Z {2}", captured.X, captured.Y, captured.Z),
                        12, brush: ToolboxUi.MutedBrush));
                    grid.Children.Add(texts);
                    var actions = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    actions.Children.Add(ToolboxUi.MakeButton(L("座標コピー", "Copy XYZ"),
                        () => ToolboxUi.CopyToClipboard(string.Format(
                            CultureInfo.InvariantCulture, "{0} {1} {2}",
                            captured.X, captured.Y, captured.Z))));
                    actions.Children.Add(ToolboxUi.MakeButton("/tp", () => ToolboxUi.CopyToClipboard(
                        string.Format(CultureInfo.InvariantCulture,
                            "/tp @s {0} {1} {2}", captured.X, captured.Y, captured.Z))));
                    actions.Children.Add(ToolboxUi.MakeButton(L("削除", "Delete"), () =>
                    {
                        if (!ToolboxUi.Confirm(string.Format(
                                L("「{0}」を削除しますか？", "Delete \"{0}\"?"), captured.Name), title))
                            return;
                        var current = LoadCoords();
                        if (current == null) return;
                        // Remove only this one: identical duplicate notes
                        // must not all vanish from one Delete click.
                        int at = current.FindIndex(n => n.Name == captured.Name &&
                            n.X == captured.X && n.Y == captured.Y && n.Z == captured.Z);
                        if (at >= 0) current.RemoveAt(at);
                        SaveCoords(current);
                        Refresh();
                    }));
                    Grid.SetColumn(actions, 1);
                    grid.Children.Add(actions);
                    listPanel.Children.Add(new Border
                    {
                        Background = ToolboxUi.RowBrush,
                        CornerRadius = new CornerRadius(4),
                        Child = grid,
                    });
                }
            }

            addButton.Click += (_, __) => ToolboxUi.Guard(
                "座標メモの追加に失敗しました。", "Failed to add the coordinate note.", () =>
                {
                    string name = nameBox.Text.Trim();
                    if (string.IsNullOrEmpty(name))
                    {
                        ToolboxUi.Info(L("名前を入力してください。", "Enter a name."), title);
                        return;
                    }
                    bool Parse(string text, out double value)
                    {
                        bool ok = double.TryParse((text ?? string.Empty).Trim(),
                            NumberStyles.Float, CultureInfo.InvariantCulture,
                            out value);
                        return ok && !double.IsNaN(value) &&
                               !double.IsInfinity(value);
                    }
                    if (!Parse(xBox.Text, out double x) || !Parse(yBox.Text, out double y) ||
                        !Parse(zBox.Text, out double z))
                    {
                        ToolboxUi.Info(L("X・Y・Zには数値を入力してください。",
                                         "Enter numbers for X, Y and Z."), title);
                        return;
                    }
                    var notes = LoadCoords();
                    if (notes == null) return;
                    notes.Add(new CoordNote { Name = name, X = x, Y = y, Z = z });
                    SaveCoords(notes);
                    nameBox.Text = string.Empty;
                    Refresh();
                });

            Refresh();
            window.Show();
        }
    }
}
