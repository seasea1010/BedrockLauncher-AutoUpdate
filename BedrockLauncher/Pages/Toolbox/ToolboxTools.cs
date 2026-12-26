using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BedrockLauncher.Classes;
using BedrockLauncher.ViewModels;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Pages.Toolbox
{
    /// <summary>
    /// Built-in toolbox tools (17). Registered from a module initializer so
    /// the toolbox is populated without touching Program/MainWindow startup.
    /// </summary>
    internal static partial class ToolboxTools
    {
        private static string L(string ja, string en) => ToolboxText.L(ja, en);

        [ModuleInitializer]
        internal static void RegisterAll()
        {
            // ワールド
            Reg("ワールド", "Worlds", "ワールド容量ランキング", "World size ranking",
                "全起動構成のワールドを大きい順に表示します", "All worlds across installations, largest first",
                WorldRanking);
            Reg("ワールド", "Worlds", "ワールド検索", "Search worlds",
                "名前で全起動構成のワールドを検索します", "Find worlds by name across installations",
                WorldSearch);
            // 起動構成
            Reg("起動構成", "Installations", "起動構成の複製", "Duplicate installation",
                "データごとコピーして「〜のコピー」を作ります", "Copy an installation including its data",
                DuplicateInstallation);
            Reg("起動構成", "Installations", "起動構成エクスポート", "Export installation",
                "起動構成をzipに書き出します", "Write an installation to a zip file",
                ExportInstallation);
            Reg("起動構成", "Installations", "起動構成インポート", "Import installation",
                "zipから起動構成を復元します", "Restore an installation from a zip file",
                ImportInstallation);
            // バージョン・容量
            Reg("バージョン・容量", "Versions & storage", "バージョン容量一覧", "Version sizes",
                "versionsフォルダーの中身をサイズ順に表示します", "Contents of the versions folder by size",
                VersionSizes);
            Reg("バージョン・容量", "Versions & storage", "古いバージョン削除候補", "Old version cleanup",
                "最終更新が古い順に提示して、確認付きで削除します", "Oldest versions first, delete with confirmation",
                OldVersionCleanup);
            // メディア
            Reg("メディア", "Media", "スクリーンショット一括zip書き出し", "Export all screenshots",
                "全起動構成のスクリーンショットをzipにまとめます", "Zip screenshots from every installation",
                ExportScreenshots);
            Reg("メディア", "Media", "スキン一覧", "Skin packs",
                "起動構成内のスキンパックを表示します", "Skin packs inside installations",
                SkinList);
            // 情報
            Reg("情報", "Info", "ニュース検索", "Search news",
                "検索語をコピーしてニュース画面を開きます", "Copy a search term and open the news page",
                NewsSearch);
            Reg("情報", "Info", "キーボードショートカット一覧", "Keyboard shortcuts",
                "使えるショートカットキーの一覧です", "All available shortcut keys",
                ShortcutList);
            Reg("情報", "Info", "システム情報", "System information",
                "OS・CPU・メモリ・GPU・.NETを表示します", "OS, CPU, memory, GPU and .NET versions",
                SystemInfo);
            // メンテナンス
            Reg("メンテナンス", "Maintenance", "診断レポートzip書き出し", "Export diagnostic report",
                "ログと設定概要をzipにまとめます（トークン類は含みません）",
                "Logs and a settings summary in a zip (no tokens)",
                DiagnosticReport);
            Reg("メンテナンス", "Maintenance", "古いログの一括削除", "Delete old logs",
                "30日以上前のログを確認付きで削除します", "Delete logs older than 30 days, with confirmation",
                DeleteOldLogs);
            // 計算・メモ
            Reg("計算・メモ", "Calculators & notes", "チャンク計算機", "Chunk calculator",
                "座標からチャンク／リージョン座標を計算します", "Chunk and region coordinates from X/Z",
                ChunkCalculator);
            Reg("計算・メモ", "Calculators & notes", "経験値レベル計算機", "XP level calculator",
                "レベルと必要経験値を相互に計算します", "Convert between level and total XP",
                XpCalculator);
            Reg("計算・メモ", "Calculators & notes", "座標メモ", "Coordinate notes",
                "名前とXYZ座標を保存してコピーできます", "Save named XYZ coordinates and copy them",
                CoordinateNotes);
        }

        private static void Reg(string catJa, string catEn, string nameJa, string nameEn,
                                string descJa, string descEn, Action run) =>
            ToolboxRegistry.Register(catJa, catEn, nameJa, nameEn, descJa, descEn, run);

        // ---------- shared helpers ----------

        /// <summary>Runs long work behind a progress window; errors are shown, never swallowed.</summary>
        private static void RunWithProgress(string title, Func<Action<string>, string> work,
                                            Action onSuccess = null)
        {
            var window = ToolboxUi.MakeWindow(title, 480, 200);
            window.ResizeMode = ResizeMode.NoResize;
            var root = new StackPanel { Margin = new Thickness(16) };
            var status = ToolboxUi.Label(L("処理中…", "Working…"));
            root.Children.Add(status);
            root.Children.Add(ToolboxUi.Label(
                L("この窓を閉じても処理は続き、終わったら結果を表示します。",
                  "Closing this window does not stop the work; the result is shown when it finishes."),
                12, brush: ToolboxUi.MutedBrush));
            ToolboxUi.SuppressEscClose(window);
            root.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 18 });
            window.Content = root;
            window.Show();

            void SetStatus(string text) =>
                window.Dispatcher.BeginInvoke(new Action(() => status.Text = text));

            Task.Run(() =>
            {
                string result = null;
                Exception failure = null;
                try { result = work(SetStatus); }
                catch (Exception ex) { failure = ex; }
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    window.Close();
                    if (failure != null)
                        ToolboxUi.Error(L("処理に失敗しました。", "The operation failed."), failure, title);
                    else
                    {
                        if (!string.IsNullOrEmpty(result))
                            ToolboxUi.Info(result, title);
                        if (onSuccess != null)
                            ToolboxUi.Guard("表示に失敗しました。", "Failed to show the result.", onSuccess);
                    }
                }));
            });
        }

        /// <summary>Installation picker (current profile only for editing tools).</summary>
        private static void PickInstallation(string title, bool currentProfileOnly,
                                             Action<ToolboxUi.InstallationRef> onPicked)
        {
            var all = ToolboxUi.AllInstallations();
            if (currentProfileOnly)
            {
                string uuid = MainDataModel.Default.Config?.CurrentProfile?.UUID
                    ?? Properties.LauncherSettings.Default.CurrentProfileUUID;
                var filtered = all.Where(x => x.Profile?.UUID == uuid).ToList();
                // A stale saved UUID must not present as "no installations"
                // when installations clearly exist.
                if (filtered.Count > 0) all = filtered;
            }
            if (all.Count == 0)
            {
                ToolboxUi.Info(L("対象の起動構成がありません。", "No installations available."), title);
                return;
            }
            Window window = null;
            window = ToolboxUi.ShowList(title,
                L("起動構成を選んでください", "Choose an installation"),
                () => all.Select(x => new ToolboxUi.Row
                {
                    Title = x.Installation.DisplayName_Full,
                    Subtitle = x.Display + "\n" + x.Folder,
                    ButtonText = L("選択", "Select"),
                    CloseOnButton = true,
                    OnButton = () => onPicked(x),
                }).ToList());
        }

        private static List<ToolboxUi.Row> WorldRows(List<ToolboxUi.WorldRef> worlds) =>
            worlds.Select(w => new ToolboxUi.Row
            {
                Title = w.Name,
                Subtitle = string.Format(
                    L("{0} ／ {1} ／ 最終更新 {2:yyyy-MM-dd HH:mm}", "{0} / {1} / modified {2:yyyy-MM-dd HH:mm}"),
                    w.Owner.Display, ToolboxUi.FormatSize(w.Size), w.LastWrite) + "\n" + w.Folder,
                ButtonText = L("フォルダーを開く", "Open folder"),
                OnButton = () => ToolboxUi.OpenFolder(w.Folder),
            }).ToList();

        // ---------- 1-2: worlds ----------

        private static void WorldRanking()
        {
            string title = L("ワールド容量ランキング", "World size ranking");
            List<ToolboxUi.WorldRef> worlds = null;
            RunWithProgress(title, status =>
            {
                status(L("ワールドを集計中…", "Measuring worlds…"));
                worlds = ToolboxUi.AllWorlds(measureSize: true)
                    .OrderByDescending(w => w.Size).ToList();
                return null;
            }, () => ToolboxUi.ShowList(title,
                string.Format(L("全 {0} ワールド（大きい順）", "{0} worlds, largest first"), worlds.Count),
                () => WorldRows(worlds),
                "ワールドが見つかりませんでした。プレイしてワールドを作ると表示されます。",
                "No worlds found yet."));
        }

        private static void WorldSearch()
        {
            string title = L("ワールド検索", "Search worlds");
            string query = ToolboxUi.Prompt(title,
                L("ワールド名の一部を入力してください（空欄で全件）", "Part of a world name (empty = all)"));
            if (query == null) return;
            List<ToolboxUi.WorldRef> hits = null;
            RunWithProgress(title, status =>
            {
                status(L("検索中…", "Searching…"));
                hits = ToolboxUi.AllWorlds(measureSize: true)
                    .Where(w => string.IsNullOrWhiteSpace(query) ||
                                w.Name.IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(w => w.LastWrite).ToList();
                return null;
            }, () => ToolboxUi.ShowList(title,
                string.Format(L("「{0}」の検索結果: {1} 件", "Results for \"{0}\": {1}"), query, hits.Count),
                () => WorldRows(hits),
                "一致するワールドがありませんでした。", "No matching worlds."));
        }

        // ---------- 3-5: installations ----------

        private static string UniqueInstallationName(string desired)
        {
            var existing = MainDataModel.Default.Config.CurrentInstallations
                .Select(x => x.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!existing.Contains(desired)) return desired;
            for (int i = 2; ; i++)
            {
                string candidate = desired + " (" + i + ")";
                if (!existing.Contains(candidate)) return candidate;
            }
        }

        private static string UniqueDirectory(string desired)
        {
            string profilePath = MainDataModel.Default.FilePaths.GetProfilePath(
                Properties.LauncherSettings.Default.CurrentProfileUUID);
            string baseName = BLProfileList.ValidatePathName(desired);
            if (!Directory.Exists(Path.Combine(profilePath, baseName))) return baseName;
            for (int i = 2; ; i++)
            {
                string candidate = baseName + " (" + i + ")";
                if (!Directory.Exists(Path.Combine(profilePath, candidate))) return candidate;
            }
        }

        private static void DuplicateInstallation()
        {
            string title = L("起動構成の複製", "Duplicate installation");
            PickInstallation(title, currentProfileOnly: true, source =>
            {
                string newName = UniqueInstallationName(
                    source.Installation.DisplayName + L(" のコピー", " copy"));
                if (!ToolboxUi.Confirm(string.Format(
                        L("「{0}」をデータごと複製して「{1}」を作りますか？\nデータが大きいと時間がかかります。",
                          "Duplicate \"{0}\" including its data as \"{1}\"?\nLarge data takes a while."),
                        source.Installation.DisplayName_Full, newName), title))
                    return;

                RunWithProgress(title, status =>
                {
                    var clone = source.Installation.Clone(newName);
                    clone.ReadOnly = false;
                    clone.DirectoryName = UniqueDirectory(newName);
                    string destFolder = MainDataModel.Default.FilePaths.GetInstallationPath(
                        source.Profile.UUID, clone.DirectoryName);
                    if (Directory.Exists(destFolder) || File.Exists(destFolder))
                        throw new InvalidOperationException(
                            L("複製先フォルダーが既にあります: ", "Destination already exists: ") + destFolder);
                    status(L("データをコピー中…", "Copying data…"));
                    try
                    {
                        if (!Directory.Exists(source.Folder))
                            throw new DirectoryNotFoundException(
                                L("複製元のフォルダーが見つかりません: ",
                                  "Source folder not found: ") + source.Folder);
                        ToolboxUi.CopyDirectory(source.Folder, destFolder);
                        Application.Current.Dispatcher.Invoke(() =>
                            MainDataModel.Default.Config.Installation_Add(clone));
                    }
                    catch
                    {
                        try { if (Directory.Exists(destFolder)) Directory.Delete(destFolder, true); } catch { }
                        throw;
                    }
                    return string.Format(L("「{0}」を作成しました。", "Created \"{0}\"."), newName);
                });
            });
        }

        private const string ExportMetadataEntry = "toolbox-installation.json";

        private static void ExportInstallation()
        {
            string title = L("起動構成エクスポート", "Export installation");
            PickInstallation(title, currentProfileOnly: false, source =>
            {
                var dialog = new SaveFileDialog
                {
                    Title = title,
                    Filter = "Zip (*.zip)|*.zip",
                    FileName = ToolboxUi.SafeFileName(source.Installation.DisplayName_Full) + ".zip",
                };
                if (dialog.ShowDialog(ToolboxUi.OwnerWindow) != true) return;
                string target = dialog.FileName;

                string sourceFull = Path.GetFullPath(source.Folder)
                    .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (Path.GetFullPath(target).StartsWith(sourceFull, StringComparison.OrdinalIgnoreCase))
                {
                    ToolboxUi.Error(L("書き出し先が起動構成フォルダーの中です。別の場所を選んでください。",
                                      "Choose a destination outside the installation folder."), title: title);
                    return;
                }
                RunWithProgress(title, status =>
                {
                    if (!Directory.Exists(source.Folder) ||
                        !Directory.EnumerateFileSystemEntries(source.Folder).Any())
                        throw new InvalidOperationException(
                            L("起動構成のフォルダーが空か見つからないため、書き出せません: ",
                              "The installation folder is empty or missing, nothing to export: ")
                            + source.Folder);
                    status(L("zipに書き出し中…", "Writing zip…"));
                    // Unique temp name: a fixed ".tmp" truncated any user
                    // file that happened to share that name.
                    string temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
                    int skipped;
                    try
                    {
                        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
                        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                        {
                            var metadata = new JObject
                            {
                                ["displayName"] = source.Installation.DisplayName,
                                ["versionUUID"] = source.Installation.VersionUUID,
                                ["versioningMode"] = source.Installation.VersioningMode.ToString(),
                                ["exportedAt"] = DateTime.Now.ToString("o"),
                            };
                            var entry = zip.CreateEntry(ExportMetadataEntry);
                            using (var writer = new StreamWriter(entry.Open()))
                                writer.Write(metadata.ToString(Formatting.Indented));
                            skipped = ToolboxUi.AddDirectoryToZip(zip, source.Folder, string.Empty,
                                rel => rel.Equals(ExportMetadataEntry, StringComparison.OrdinalIgnoreCase));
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
                                          "\n({0} files were skipped, e.g. in use)"), skipped)
                        : string.Empty;
                    return L("書き出しました:\n", "Exported:\n") + target + note;
                });
            });
        }

        private static void ImportInstallation()
        {
            string title = L("起動構成インポート", "Import installation");
            var dialog = new OpenFileDialog
            {
                Title = title,
                Filter = "Zip (*.zip)|*.zip",
            };
            if (dialog.ShowDialog(ToolboxUi.OwnerWindow) != true) return;
            string zipPath = dialog.FileName;

            // Read metadata first so the confirmation shows what will be created.
            string displayName = Path.GetFileNameWithoutExtension(zipPath);
            string versionUUID = null;
            string versioningMode = null;
            try
            {
                using (var zip = ZipFile.OpenRead(zipPath))
                {
                    var entry = zip.GetEntry(ExportMetadataEntry);
                    if (entry != null)
                    {
                        using (var reader = new StreamReader(entry.Open()))
                        {
                            var metadata = JObject.Parse(reader.ReadToEnd());
                            displayName = metadata.Value<string>("displayName") ?? displayName;
                            versionUUID = metadata.Value<string>("versionUUID");
                            versioningMode = metadata.Value<string>("versioningMode");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ToolboxUi.Error(L("zipを読み取れませんでした。", "Could not read the zip file."), ex, title);
                return;
            }

            if (string.IsNullOrWhiteSpace(displayName))
                displayName = Path.GetFileNameWithoutExtension(zipPath);
            displayName = displayName.Trim();
            if (displayName.Length > 100) displayName = displayName.Substring(0, 100);
            string newName = UniqueInstallationName(displayName);
            if (!ToolboxUi.Confirm(string.Format(
                    L("現在のプロフィールに「{0}」としてインポートしますか？",
                      "Import into the current profile as \"{0}\"?"), newName), title))
                return;

            RunWithProgress(title, status =>
            {
                var installation = new BLInstallation
                {
                    DisplayName = newName,
                    DirectoryName = UniqueDirectory(newName),
                    ReadOnly = false,
                    IconPath = Constants.INSTALLATIONS_FALLBACK_ICONPATH,
                    VersionUUID = versionUUID ?? Constants.LATEST_RELEASE_UUID,
                };
                if (Enum.TryParse(versioningMode, out Enums.VersioningMode mode) &&
                    Enum.IsDefined(typeof(Enums.VersioningMode), mode))
                    installation.VersioningMode = mode;
                string destFolder = MainDataModel.Default.FilePaths.GetInstallationPath(
                    Properties.LauncherSettings.Default.CurrentProfileUUID, installation.DirectoryName);
                if (Directory.Exists(destFolder) || File.Exists(destFolder))
                    throw new InvalidOperationException(
                        L("インポート先フォルダーが既にあります: ", "Destination already exists: ") + destFolder);
                status(L("展開中…", "Extracting…"));
                int count;
                try
                {
                    // A zip whose entries all sit under one top folder
                    // (re-zipped by hand) would otherwise import with an
                    // extra nesting level and look empty to the game.
                    string stripPrefix = null;
                    using (var zip = ZipFile.OpenRead(zipPath))
                    {
                        var names = zip.Entries
                            .Select(e => e.FullName.Replace('\\', '/'))
                            .Where(n => n.Length > 0 &&
                                !n.Equals(ExportMetadataEntry, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        var roots = names
                            .Select(n => n.Split('/')[0])
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        if (names.Count > 0 && roots.Count == 1 &&
                            names.All(n => n.Contains("/")))
                            stripPrefix = roots[0] + "/";
                    }
                    count = ToolboxUi.ExtractZipSafely(zipPath, destFolder,
                        entryName => entryName.Equals(ExportMetadataEntry, StringComparison.OrdinalIgnoreCase),
                        stripPrefix);
                    if (count == 0)
                        throw new InvalidOperationException(
                            L("zipの中にファイルがありませんでした。",
                              "The zip contained no files."));
                }
                catch
                {
                    // Do not leave a half-imported folder behind.
                    try { if (Directory.Exists(destFolder)) Directory.Delete(destFolder, true); } catch { }
                    throw;
                }
                Application.Current.Dispatcher.Invoke(() =>
                    MainDataModel.Default.Config.Installation_Add(installation));
                return string.Format(
                    L("「{0}」をインポートしました（{1} ファイル）。",
                      "Imported \"{0}\" ({1} files)."), newName, count);
            });
        }

        // ---------- 6-7: versions ----------

        private sealed class VersionFolder
        {
            public string Name;
            public string Path;
            public long Size;
            public DateTime LastWrite;
        }

        private static List<VersionFolder> ScanVersionFolders()
        {
            string root = MainDataModel.Default.FilePaths.VersionsFolder;
            var result = new List<VersionFolder>();
            if (!Directory.Exists(root)) return result;
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                result.Add(new VersionFolder
                {
                    Name = Path.GetFileName(dir),
                    Path = dir,
                    Size = ToolboxUi.DirectorySize(dir),
                    LastWrite = Directory.GetLastWriteTime(dir),
                });
            }
            // Files directly in versions/ count toward the total too;
            // ignoring them made the header total disagree with disk.
            foreach (string file in Directory.EnumerateFiles(root))
            {
                var info = new FileInfo(file);
                result.Add(new VersionFolder
                {
                    Name = info.Name,
                    Path = file,
                    Size = info.Length,
                    LastWrite = info.LastWriteTime,
                });
            }
            return result;
        }

        private static void VersionSizes()
        {
            string title = L("バージョン容量一覧", "Version sizes");
            List<VersionFolder> folders = null;
            RunWithProgress(title, status =>
            {
                status(L("集計中…", "Measuring…"));
                folders = ScanVersionFolders().OrderByDescending(f => f.Size).ToList();
                return null;
            }, () => ToolboxUi.ShowList(title,
                        string.Format(L("合計 {0}（{1} フォルダー）", "Total {0} ({1} folders)"),
                            ToolboxUi.FormatSize(folders.Sum(f => f.Size)), folders.Count),
                        () => folders.Select(f => new ToolboxUi.Row
                        {
                            Title = f.Name,
                            Subtitle = string.Format(L("{0} ／ 最終更新 {1:yyyy-MM-dd HH:mm}",
                                                       "{0} / modified {1:yyyy-MM-dd HH:mm}"),
                                ToolboxUi.FormatSize(f.Size), f.LastWrite) + "\n" + f.Path,
                            ButtonText = L("フォルダーを開く", "Open folder"),
                            OnButton = () => ToolboxUi.OpenFolder(f.Path),
                        }).ToList(),
                        "versionsフォルダーが空です。", "The versions folder is empty."));
        }

        private static void OldVersionCleanup()
        {
            string title = L("古いバージョン削除候補", "Old version cleanup");
            List<VersionFolder> folders = null;
            RunWithProgress(title, status =>
            {
                status(L("集計中…", "Measuring…"));
                folders = ScanVersionFolders().OrderBy(f => f.LastWrite).ToList();
                return null;
            }, () => ToolboxUi.ShowList(title,
                        L("最終更新が古い順です。削除は元に戻せません。必要なバージョンは残してください。",
                          "Oldest first. Deletion cannot be undone; keep versions you still need."),
                        () => folders.Select(f => new ToolboxUi.Row
                        {
                            Title = f.Name,
                            Subtitle = string.Format(L("{0} ／ 最終更新 {1:yyyy-MM-dd HH:mm}",
                                                       "{0} / modified {1:yyyy-MM-dd HH:mm}"),
                                ToolboxUi.FormatSize(f.Size), f.LastWrite) + "\n" + f.Path,
                            ButtonText = L("削除", "Delete"),
                            OnButton = () =>
                            {
                                string versionsRoot = Path.GetFullPath(
                                    MainDataModel.Default.FilePaths.VersionsFolder)
                                    .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                                string target = Path.GetFullPath(f.Path);
                                bool isReparse = false;
                                try { isReparse = (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0; }
                                catch { }
                                string parent = Path.GetDirectoryName(target.TrimEnd(Path.DirectorySeparatorChar));
                                if (isReparse ||
                                    !string.Equals(parent + Path.DirectorySeparatorChar, versionsRoot,
                                        StringComparison.OrdinalIgnoreCase) ||
                                    !target.StartsWith(versionsRoot, StringComparison.OrdinalIgnoreCase) ||
                                    target.TrimEnd(Path.DirectorySeparatorChar).Equals(
                                        versionsRoot.TrimEnd(Path.DirectorySeparatorChar),
                                        StringComparison.OrdinalIgnoreCase))
                                {
                                    ToolboxUi.Error(L("versionsフォルダーの外は削除できません。",
                                                      "Refusing to delete outside the versions folder."), title: title);
                                    return;
                                }
                                if (!ToolboxUi.Confirm(string.Format(
                                        L("「{0}」（{1}）を完全に削除しますか？\nこの操作は元に戻せません。",
                                          "Permanently delete \"{0}\" ({1})?\nThis cannot be undone."),
                                        f.Name, ToolboxUi.FormatSize(f.Size)), title))
                                    return;
                                if (Directory.Exists(target))
                                    Directory.Delete(target, true);
                                else
                                    File.Delete(target);
                                folders.Remove(f);
                                ToolboxUi.Info(string.Format(L("「{0}」を削除しました。", "Deleted \"{0}\"."), f.Name), title);
                            },
                        }).ToList(),
                        "versionsフォルダーが空です。", "The versions folder is empty."));
        }

        // ---------- 8-9: media ----------

        private static void ExportScreenshots()
        {
            string title = L("スクリーンショット一括zip書き出し", "Export all screenshots");
            var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = "Zip (*.zip)|*.zip",
                FileName = "screenshots-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip",
            };
            if (dialog.ShowDialog(ToolboxUi.OwnerWindow) != true) return;
            string target = dialog.FileName;

            RunWithProgress(title, status =>
            {
                int total = 0, skipped = 0;
                string temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                    {
                        var usedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var owner in ToolboxUi.AllInstallations())
                        {
                            foreach (string comMojang in ToolboxUi.FindComMojangFolders(owner.PackageData))
                            {
                                string shots = Path.Combine(comMojang, "Screenshots");
                                if (!Directory.Exists(shots)) continue;
                                status(string.Format(L("{0} を追加中…", "Adding {0}…"), owner.Display));
                                string prefix = ToolboxUi.SafeFileName(owner.Display);
                                string unique = prefix;
                                for (int i = 2; !usedPrefixes.Add(unique); i++)
                                    unique = prefix + " (" + i + ")";
                                int before = zip.Entries.Count;
                                // Images only: the count was reported as
                                // "screenshots" while every stray file in
                                // the folder was zipped and counted.
                                skipped += ToolboxUi.AddDirectoryToZip(zip, shots, unique + "/",
                                    rel => !new[] { ".png", ".jpg", ".jpeg" }.Contains(
                                        Path.GetExtension(rel).ToLowerInvariant()));
                                total += zip.Entries.Count - before;
                            }
                        }
                    }
                    if (total == 0)
                    {
                        try { File.Delete(temp); } catch { }
                        return L("スクリーンショットが見つかりませんでした。ゲーム内で撮影すると Screenshots フォルダーに保存されます。",
                                 "No screenshots found. Take some in-game first; they land in the Screenshots folder.");
                    }
                    if (File.Exists(target)) File.Replace(temp, target, null);
                    else File.Move(temp, target);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                }
                string note = skipped > 0
                    ? string.Format(L("\n（{0} ファイルをスキップしました）", "\n({0} files skipped)"), skipped)
                    : string.Empty;
                return string.Format(L("{0} 枚を書き出しました:\n{1}", "Exported {0} screenshots:\n{1}"),
                    total, target) + note;
            });
        }

        private static void SkinList()
        {
            string title = L("スキン一覧", "Skin packs");
            var rows = new List<ToolboxUi.Row>();
            RunWithProgress(title, status =>
            {
            status(L("スキンパックを検索中…", "Searching skin packs…"));
            foreach (var owner in ToolboxUi.AllInstallations())
            {
                foreach (string comMojang in ToolboxUi.FindComMojangFolders(owner.PackageData))
                {
                    foreach (string folderName in new[] { "skin_packs", "custom_skins" })
                    {
                        string dir = Path.Combine(comMojang, folderName);
                        if (!Directory.Exists(dir)) continue;
                        string[] packs;
                        try { packs = Directory.GetDirectories(dir); }
                        catch { continue; }
                        foreach (string pack in packs)
                        {
                            string packName = Path.GetFileName(pack);
                            try
                            {
                                string manifest = Path.Combine(pack, "manifest.json");
                                if (File.Exists(manifest))
                                {
                                    var json = JObject.Parse(File.ReadAllText(manifest));
                                    string name = json["header"]?.Value<string>("name");
                                    if (!string.IsNullOrWhiteSpace(name) &&
                                        !(name.Contains(".") && !name.Contains(" ")))
                                        packName = name;
                                }
                            }
                            catch { /* keep folder name */ }
                            string captured = pack;
                            rows.Add(new ToolboxUi.Row
                            {
                                Title = packName,
                                Subtitle = owner.Display + " ／ " + folderName + "\n" + pack,
                                ButtonText = L("フォルダーを開く", "Open folder"),
                                OnButton = () => ToolboxUi.OpenFolder(captured),
                            });
                        }
                    }
                }
            }
            return null;
            }, () => ToolboxUi.ShowList(title,
                L("起動構成内のスキンパックです", "Skin packs inside your installations"),
                () => rows,
                "スキンパックが見つかりませんでした。skin_packs フォルダーにパックを入れると表示されます。マーケットプレイスのスキンはゲーム内でのみ管理できます。",
                "No skin packs found. Packs placed in the skin_packs folder appear here; Marketplace skins are managed in-game only."));
        }
    }
}
