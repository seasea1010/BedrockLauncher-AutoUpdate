using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BedrockLauncher.Pages.Toolbox;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Convenience toolbox tools (batch 7): quick launch, cross search,
    /// folder shortcuts, copy sets, cleanup candidates, settings search,
    /// setup wizard, bulk backup, recovery kit, keyboard guide and a
    /// notification centre. Registered from a module initializer; all
    /// strings are an in-code ja/en dictionary. No silent failures.
    /// </summary>
    internal static class ToolboxFeatures7
    {
        private static string L(string ja, string en) => ToolboxText.L(ja, en);
        // Same folder as PathHandler.ExecutableDataDirectory, spelled out
        // so recording a notification also works from the crash-watcher
        // process, which runs before WPF / MainDataModel exist.
        private static string DataDir =>
            Path.Combine(AppContext.BaseDirectory, "data");
        private static string NotifyPath => Path.Combine(DataDir, "notifications.json");

        [ModuleInitializer]
        internal static void RegisterAll()
        {
            try
            {
                string catJa = "便利", catEn = "Convenience";
                void Reg(string nJa, string nEn, string dJa, string dEn, Action run) =>
                    ToolboxRegistry.Register(catJa, catEn, nJa, nEn, dJa, dEn, () =>
                        ToolboxUi.Guard("処理に失敗しました。", "The operation failed.", run));

                Reg("クイック起動", "Quick launch",
                    "最近遊んだ起動構成を一覧・数字キーで即プレイ",
                    "Play a recent installation from a list or number keys", QuickLaunch);
                Reg("起動構成を横断検索", "Search installations",
                    "名前・バージョン・タグ・プロフィールで絞り込み",
                    "Filter by name, version, tag or profile", SearchInstallations);
                Reg("よく使うフォルダー", "Favourite folders",
                    "data・versions・ログ等をワンクリックで開く",
                    "Open data, versions, logs and more in one click", FolderShortcuts);
                Reg("情報コピー集", "Copy info set",
                    "パスやバージョン情報をワンクリックでコピー",
                    "Copy paths and version info in one click", CopyInfoSet);
                Reg("ワールド・パック・スクショ横断検索", "Search everything",
                    "ワールド・パック・スクリーンショットをまとめて検索",
                    "Search worlds, packs and screenshots together", CrossSearch);
                Reg("お掃除候補", "Cleanup candidates",
                    "古いログ・バックアップ・キャッシュを一括提示して確認付き削除",
                    "Old logs, backups and caches, deleted with confirmation", CleanupCandidates);
                Reg("設定を検索", "Search settings",
                    "設定項目名で探して、どこにあるか案内",
                    "Find a setting by name and see where it lives", SettingsSearch);
                Reg("セットアップ診断", "Setup check",
                    "ランタイム・data・バージョン・構成を順に確認して不足を案内",
                    "Check runtime, data, versions and installations step by step", SetupWizard);
                Reg("全構成バックアップ", "Back up everything",
                    "全起動構成のデータをまとめてzip化（進捗付き）",
                    "Zip every installation's data with progress", BackupAll);
                Reg("復旧キット作成", "Recovery kit",
                    "設定・プロフィール・構成一覧・ログをzip化",
                    "Zip settings, profiles, installation list and logs", RecoveryKit);
                Reg("キーボードでプレイまで", "Keyboard-only guide",
                    "マウス無しでプレイまで行く手順の案内",
                    "How to reach Play without a mouse", KeyboardGuide);
                Reg("通知センター", "Notification centre",
                    "更新・バックアップ等の履歴一覧",
                    "History of updates, backups and other events", NotificationCentre);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ToolboxFeatures7 registration failed: " + ex);
            }
        }

        // ---------- notifications ----------

        private sealed class Notice
        {
            public string Time;
            public string Text;
            // Optional de-duplication key (e.g. one entry per launcher
            // update version). Older history files simply lack it.
            public string Key;
        }

        private static readonly object NotifyGate = new object();

        /// <summary>
        /// Records one event in the notification centre
        /// (data/notifications.json, newest first, capped at 200).
        /// This is the shared recording API: toolbox tools, the
        /// new-version / server-back toasts (ExtraToast), crash reports
        /// and launcher-update notices all land here. Safe to call from
        /// any thread and from the crash-watcher process. Never throws:
        /// a recording failure must not take the caller down, but it is
        /// not silent either (Trace + data/notifications-error.log +
        /// an in-app toast when a window exists). Pass
        /// <paramref name="dedupeKey"/> to record an event only once
        /// while an entry with that key is still in the history.
        /// Returns true when a new entry was written.
        /// </summary>
        internal static bool Notify(string text, string dedupeKey = null)
        {
            string clean = (text ?? "")
                .Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ')
                .Trim();
            if (clean.Length == 0)
            {
                Trace.WriteLine("Notify skipped: empty text.");
                return false;
            }
            string tmp = null;
            try
            {
                lock (NotifyGate)
                {
                    var list = LoadNotices(interactive: false);
                    if (!string.IsNullOrEmpty(dedupeKey) &&
                        list.Any(n => n.Key == dedupeKey))
                        return false; // already recorded
                    list.Insert(0, new Notice
                    {
                        Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                        Text = clean,
                        Key = dedupeKey,
                    });
                    if (list.Count > 200)
                        list.RemoveRange(200, list.Count - 200);
                    Directory.CreateDirectory(DataDir);
                    // Unique tmp name: the crash watcher is another
                    // process and must not collide with this one.
                    tmp = NotifyPath + ".tmp-" + Guid.NewGuid().ToString("N");
                    File.WriteAllText(tmp,
                        JsonConvert.SerializeObject(list, Formatting.Indented));
                    if (File.Exists(NotifyPath)) File.Replace(tmp, NotifyPath, null);
                    else File.Move(tmp, NotifyPath);
                }
                return true;
            }
            catch (Exception ex)
            {
                ReportNotifyFailure(clean, ex);
                return false;
            }
            finally
            {
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); }
                catch { /* leftover tmp is harmless; failure already logged */ }
            }
        }

        private static void ReportNotifyFailure(string text, Exception ex)
        {
            Trace.WriteLine("Notification centre record failed for '" +
                            text + "': " + ex);
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(
                    Path.Combine(DataDir, "notifications-error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " +
                    text + Environment.NewLine + ex + Environment.NewLine);
            }
            catch (Exception logEx)
            {
                Trace.WriteLine("notifications-error.log write failed: " +
                                logEx.Message);
            }
            try
            {
                // Direct InAppToast, not ExtraToast: ExtraToast records
                // to the notification centre and would recurse here.
                // No-ops in the crash watcher (no window); the log file
                // above is the record there.
                InAppToast.Show(
                    L("通知履歴に記録できなかったよ",
                      "Could not record to the notification history"),
                    ex.Message, seconds: 8, iconGlyph: "!");
            }
            catch (Exception toastEx)
            {
                Trace.WriteLine("Notify failure toast failed: " +
                                toastEx.Message);
            }
        }

        private static List<Notice> LoadNotices(bool interactive)
        {
            if (!File.Exists(NotifyPath)) return new List<Notice>();
            try
            {
                var list = JsonConvert.DeserializeObject<List<Notice>>(
                    File.ReadAllText(NotifyPath));
                return list?.Where(n => n != null).ToList()
                       ?? new List<Notice>();
            }
            catch (JsonException ex)
            {
                // Really corrupt: keep a copy aside, then start fresh.
                // A transient IO error must NOT land here, or a healthy
                // history would be replaced by a single new entry.
                string bak = NotifyPath + ".corrupt-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string message;
                try
                {
                    File.Copy(NotifyPath, bak, overwrite: false);
                    message = L("通知履歴が壊れていたため退避しました: ",
                                "Notification history was corrupt and has been backed up: ")
                              + bak;
                }
                catch (Exception copyEx)
                {
                    message = L("通知履歴が壊れていて、退避もできなかったよ: ",
                                "Notification history was corrupt and could not be backed up: ")
                              + copyEx.Message;
                }
                Trace.WriteLine("LoadNotices corrupt history: " + ex.Message +
                                " / " + message);
                if (interactive) ToolboxUi.Info(message);
                else
                {
                    try
                    {
                        InAppToast.Show(
                            L("通知履歴が壊れていたよ",
                              "Notification history was corrupt"),
                            message, seconds: 8, iconGlyph: "!");
                    }
                    catch (Exception toastEx)
                    {
                        Trace.WriteLine("Corrupt-history toast failed: " +
                                        toastEx.Message);
                    }
                }
                return new List<Notice>();
            }
            // Other exceptions (locked file, permissions, ...) propagate:
            // Notify reports them without overwriting the history, and
            // the centre window shows the load failure in its list.
        }

        private static void NotificationCentre()
        {
            ToolboxUi.ShowList(L("通知センター", "Notification centre"),
                L("最近の出来事（新しい順）。新しいマイクラ・サーバー復活・クラッシュ・ランチャー更新や、この画面の機能の記録がここに残ります。",
                  "Recent events, newest first: new Minecraft versions, servers coming back, crashes, launcher updates, and tools on this page."),
                () =>
                {
                    // interactive:false - a modal dialog while the list
                    // is being generated blocks the window oddly; the
                    // corrupt-history case reports via toast instead.
                    var rows = LoadNotices(interactive: false)
                        .Where(n => !string.IsNullOrWhiteSpace(n.Text))
                        .Select(n => new ToolboxUi.Row
                        {
                            Title = n.Text ?? "",
                            Subtitle = n.Time,
                        }).ToList();
                    if (rows.Count == 0) return rows;
                    rows.Add(new ToolboxUi.Row
                    {
                        Title = L("履歴を消す", "Clear history"),
                        Subtitle = L("確認してから全件削除します", "Deletes everything after confirmation"),
                        ButtonText = L("消す", "Clear"),
                        OnButton = () =>
                        {
                            if (!ToolboxUi.Confirm(L("通知履歴を全部消しますか？", "Clear all notifications?")))
                                return;
                            // Same lock as Notify, so a background event
                            // cannot resurrect the file mid-clear.
                            try
                            {
                                lock (NotifyGate)
                                {
                                    if (File.Exists(NotifyPath))
                                        File.Delete(NotifyPath);
                                }
                            }
                            catch (Exception ex) { ToolboxUi.Error(L("削除に失敗しました。", "Delete failed."), ex); }
                        },
                    });
                    return rows;
                },
                "まだ通知はありません。", "No notifications yet.");
        }

        // ---------- 1. quick launch ----------

        private static void QuickLaunch()
        {
            var recent = ToolboxUi.AllInstallations()
                .OrderByDescending(r => r.Installation.LastPlayed)
                .Take(9).ToList();
            if (recent.Count == 0)
            {
                ToolboxUi.Info(L("起動構成がまだありません。プレイ画面で作成してください。",
                                 "No installations yet. Create one on the Play page."));
                return;
            }
            var window = ToolboxUi.MakeWindow(L("クイック起動", "Quick launch"), 640, 520);
            var root = new DockPanel { Margin = new Thickness(16) };
            var header = ToolboxUi.Label(
                L("数字キー 1〜9 でも起動できます。", "Number keys 1-9 also launch."), 13, bold: true);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            var panel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel,
            });
            window.Content = root;

            void Launch(ToolboxUi.InstallationRef r)
            {
                if (r.Installation.Version == null)
                {
                    ToolboxUi.Error(L("この起動構成のバージョンが見つかりません。プレイ画面でバージョンを選び直してください。",
                                      "This installation's version is missing. Pick a version on the Play page."));
                    return;
                }
                window.Close();
                try
                {
                    MainDataModel.Default.Play(r.Profile, r.Installation,
                        Properties.LauncherSettings.Default.KeepLauncherOpen, LaunchEditor: false);
                    Notify(L("クイック起動: ", "Quick launch: ") + r.Display);
                }
                catch (Exception ex)
                {
                    ToolboxUi.Error(L("プレイを開始できませんでした。",
                                      "Could not start playing."), ex);
                }
            }

            for (int i = 0; i < recent.Count; i++)
            {
                var r = recent[i];
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                texts.Children.Add(ToolboxUi.Label((i + 1) + ". " + r.Display, 14, bold: true));
                texts.Children.Add(ToolboxUi.Label(
                    (r.Installation.VersionName ?? "?") + " / " +
                    (r.Installation.LastPlayed == default
                        ? L("未プレイ", "Never played")
                        : L("最終プレイ ", "Last played ") + r.Installation.LastPlayed.ToString("yyyy-MM-dd HH:mm")),
                    12, brush: ToolboxUi.MutedBrush));
                grid.Children.Add(texts);
                var button = ToolboxUi.MakeButton(L("▶ プレイ", "▶ Play"), () => Launch(r), accent: true);
                button.VerticalAlignment = VerticalAlignment.Center;
                button.Margin = new Thickness(0, 6, 10, 6);
                Grid.SetColumn(button, 1);
                grid.Children.Add(button);
                panel.Children.Add(new Border
                {
                    Background = ToolboxUi.RowBrush,
                    CornerRadius = new CornerRadius(4),
                    Child = grid,
                });
            }
            window.PreviewKeyDown += (_, e) =>
            {
                int index = e.Key switch
                {
                    Key.D1 or Key.NumPad1 => 0,
                    Key.D2 or Key.NumPad2 => 1,
                    Key.D3 or Key.NumPad3 => 2,
                    Key.D4 or Key.NumPad4 => 3,
                    Key.D5 or Key.NumPad5 => 4,
                    Key.D6 or Key.NumPad6 => 5,
                    Key.D7 or Key.NumPad7 => 6,
                    Key.D8 or Key.NumPad8 => 7,
                    Key.D9 or Key.NumPad9 => 8,
                    _ => -1,
                };
                if (index >= 0 && index < recent.Count)
                {
                    e.Handled = true;
                    Launch(recent[index]);
                }
            };
            window.Show();
            window.Focus();
        }

        // ---------- 2. installation search ----------

        private static Dictionary<string, List<string>> LoadTags()
        {
            try
            {
                string path = Path.Combine(DataDir, "toolbox-features2.json");
                if (!File.Exists(path)) return new Dictionary<string, List<string>>();
                var root = JObject.Parse(File.ReadAllText(path));
                var tags = root["Tags"] as JObject;
                var result = new Dictionary<string, List<string>>();
                if (tags != null)
                    foreach (var prop in tags.Properties())
                        result[prop.Name] = (prop.Value as JArray)?.Select(v => v.ToString()).ToList()
                                            ?? new List<string>();
                return result;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("LoadTags failed: " + ex.Message);
                return null; // caller tells the user tag search is off
            }
        }

        private static void SearchInstallations()
        {
            string term = ToolboxUi.Prompt(L("起動構成を横断検索", "Search installations"),
                L("名前・バージョン・タグ・プロフィール名の一部（空欄で全件）",
                  "Part of a name, version, tag or profile (empty = all)"));
            if (term == null) return;
            term = term.Trim();
            var tags = LoadTags();
            bool tagsFailed = tags == null;
            tags ??= new Dictionary<string, List<string>>();
            var hits = ToolboxUi.AllInstallations().Where(r =>
            {
                if (term.Length == 0) return true;
                string hay = r.Display + " " + (r.Profile?.Name ?? "") + " " +
                             (r.Installation.VersionName ?? "") + " " +
                             string.Join(" ", tags.TryGetValue(r.Installation.InstallationUUID ?? "", out var t)
                                 ? t : new List<string>());
                return hay.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
            }).OrderBy(r => r.Display).ToList();
            ToolboxUi.ShowList(L("検索結果", "Results"),
                L($"「{term}」の検索結果: {hits.Count} 件", $"{hits.Count} result(s) for \"{term}\"") +
                (tagsFailed
                    ? L("（タグの読み込みに失敗したため、タグ検索は効いていません）",
                        " (tags could not be loaded, so tag search is inactive)")
                    : ""),
                () => hits.Select(r => new ToolboxUi.Row
                {
                    Title = r.Display,
                    Subtitle = (r.Installation.VersionName ?? "?") +
                               (tags.TryGetValue(r.Installation.InstallationUUID ?? "", out var t) && t.Count > 0
                                   ? " / #" + string.Join(" #", t) : "") +
                               "\n" + r.Folder,
                    ButtonText = L("フォルダーを開く", "Open folder"),
                    OnButton = () => ToolboxUi.OpenFolder(r.Folder),
                }).ToList(),
                "一致する起動構成がありません。", "No matching installations.");
        }

        // ---------- 3. folder shortcuts ----------

        private static void FolderShortcuts()
        {
            var fp = MainDataModel.Default.FilePaths;
            var items = new List<(string ja, string en, string path)>
            {
                ("data フォルダー", "data folder", fp.ExecutableDataDirectory),
                ("現在のデータ置き場", "Current data location", fp.CurrentLocation),
                ("versions（バージョン）", "versions", fp.VersionsFolder),
                ("installations（起動構成）", "installations", fp.InstallersFolder),
                ("themes（テーマ）", "themes", fp.ThemesFolder),
                ("logs（ログ）", "logs", Path.Combine(fp.ExecutableDataDirectory, "logs")),
                ("backups（バックアップ）", "backups", Path.Combine(fp.CurrentLocation, "backups")),
                ("autoupdate（自動更新）", "autoupdate", Path.Combine(fp.ExecutableDataDirectory, "autoupdate")),
            };
            ToolboxUi.ShowList(L("よく使うフォルダー", "Favourite folders"),
                L("クリックでエクスプローラーで開きます。無いフォルダーは作成してから開きます。",
                  "Click to open in Explorer. Missing folders are created first."),
                () => items.Select(i => new ToolboxUi.Row
                {
                    Title = L(i.ja, i.en),
                    Subtitle = i.path + (Directory.Exists(i.path) ? "" : L("（未作成）", " (not created yet)")),
                    ButtonText = L("開く", "Open"),
                    OnButton = () =>
                    {
                        try
                        {
                            Directory.CreateDirectory(i.path);
                            ToolboxUi.OpenFolder(i.path);
                        }
                        catch (Exception ex)
                        {
                            ToolboxUi.Error(L("フォルダーを開けませんでした: ", "Could not open folder: ") + i.path, ex);
                        }
                    },
                }).ToList());
        }

        // ---------- 4. copy info set ----------

        private static void CopyInfoSet()
        {
            var fp = MainDataModel.Default.FilePaths;
            var items = new List<(string ja, string en, string value)>
            {
                ("ランチャーのバージョン", "Launcher version", App.Version),
                ("data フォルダーのパス", "data folder path", fp.ExecutableDataDirectory),
                ("現在のデータ置き場", "Current data location", fp.CurrentLocation),
                ("versions のパス", "versions path", fp.VersionsFolder),
                ("installations のパス", "installations path", fp.InstallersFolder),
                ("設定ファイルのパス", "Settings file path", fp.GetSettingsFilePath()),
                ("プロフィールファイルのパス", "Profiles file path", fp.GetProfilesFilePath()),
                (".NET バージョン", ".NET version", Environment.Version.ToString()),
                ("OS", "OS", Environment.OSVersion.ToString()),
                ("Portable モード", "Portable mode",
                    Properties.LauncherSettings.Default.PortableMode ? "ON" : "OFF"),
                ("自動更新", "Auto update",
                    Properties.LauncherSettings.Default.AutoUpdate ? "ON" : "OFF"),
                ("自動バックアップ（プレイ前）", "Auto backup before play",
                    Properties.LauncherSettings.Default.AutoBackupBeforePlay ? "ON" : "OFF"),
            };
            ToolboxUi.ShowList(L("情報コピー集", "Copy info set"),
                L("ボタンでその値をコピーします。", "Each button copies that value."),
                () =>
                {
                    // Re-read live values on every refresh instead of
                    // showing the snapshot from when the window opened.
                    items[9] = (items[9].ja, items[9].en,
                        Properties.LauncherSettings.Default.PortableMode ? "ON" : "OFF");
                    items[10] = (items[10].ja, items[10].en,
                        Properties.LauncherSettings.Default.AutoUpdate ? "ON" : "OFF");
                    items[11] = (items[11].ja, items[11].en,
                        Properties.LauncherSettings.Default.AutoBackupBeforePlay ? "ON" : "OFF");
                    var rows = items.Select(i => new ToolboxUi.Row
                    {
                        Title = L(i.ja, i.en),
                        Subtitle = i.value,
                        ButtonText = L("コピー", "Copy"),
                        OnButton = () => ToolboxUi.CopyToClipboard(i.value),
                    }).ToList();
                    rows.Add(new ToolboxUi.Row
                    {
                        Title = L("全部まとめてコピー", "Copy everything"),
                        Subtitle = L("問い合わせ・報告用に一括コピー", "One block for reports"),
                        ButtonText = L("コピー", "Copy"),
                        OnButton = () => ToolboxUi.CopyToClipboard(string.Join("\n",
                            items.Select(i => L(i.ja, i.en) + ": " + i.value))),
                    });
                    return rows;
                });
        }

        // ---------- 5. cross search ----------

        private static void CrossSearch()
        {
            string term = ToolboxUi.Prompt(L("横断検索", "Search everything"),
                L("ワールド名・パック名・スクショファイル名の一部",
                  "Part of a world, pack or screenshot name"));
            if (string.IsNullOrWhiteSpace(term)) return;
            term = term.Trim();
            var rows = new List<ToolboxUi.Row>();

            foreach (var w in ToolboxUi.AllWorlds(measureSize: false))
            {
                if (w.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var captured = w;
                rows.Add(new ToolboxUi.Row
                {
                    Title = L("ワールド: ", "World: ") + w.Name,
                    Subtitle = w.Owner.Display + "\n" + w.Folder,
                    ButtonText = L("開く", "Open"),
                    OnButton = () => ToolboxUi.OpenFolder(captured.Folder),
                });
            }

            foreach (var owner in ToolboxUi.AllInstallations())
            {
                foreach (string comMojang in ToolboxUi.FindComMojangFolders(owner.PackageData))
                {
                    foreach (string sub in new[] { "resource_packs", "behavior_packs", "skin_packs" })
                    {
                        string dir = Path.Combine(comMojang, sub);
                        if (!Directory.Exists(dir)) continue;
                        string[] packs;
                        try { packs = Directory.GetDirectories(dir); } catch { continue; }
                        foreach (string pack in packs)
                        {
                            string name = Path.GetFileName(pack);
                            // Also match the manifest display name, or packs
                            // whose folder differs from their name are
                            // unfindable by the name users see in game.
                            string manifestName = null;
                            try
                            {
                                string manifest = Path.Combine(pack, "manifest.json");
                                if (File.Exists(manifest))
                                {
                                    var header = JObject.Parse(File.ReadAllText(manifest))["header"] as JObject;
                                    manifestName = (string)header?["name"];
                                    if (manifestName != null && manifestName.StartsWith("pack."))
                                        manifestName = null;
                                }
                            }
                            catch { /* folder name still searchable */ }
                            bool hit = name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       (manifestName != null &&
                                        manifestName.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
                            if (!hit) continue;
                            var captured = pack;
                            rows.Add(new ToolboxUi.Row
                            {
                                Title = L("パック: ", "Pack: ") +
                                        (manifestName ?? name) +
                                        (manifestName != null && manifestName != name
                                            ? " (" + name + ")" : ""),
                                Subtitle = owner.Display + " / " + sub + "\n" + pack,
                                ButtonText = L("開く", "Open"),
                                OnButton = () => ToolboxUi.OpenFolder(captured),
                            });
                        }
                    }
                    string shots = Path.Combine(comMojang, "Screenshots");
                    if (!Directory.Exists(shots)) continue;
                    string[] files;
                    try { files = Directory.GetFiles(shots, "*", SearchOption.AllDirectories); } catch { continue; }
                    foreach (string file in files)
                    {
                        string name = Path.GetFileName(file);
                        if (name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var captured = file;
                        rows.Add(new ToolboxUi.Row
                        {
                            Title = L("スクショ: ", "Screenshot: ") + name,
                            Subtitle = owner.Display + "\n" + file,
                            ButtonText = L("画像を開く", "Open image"),
                            OnButton = () =>
                            {
                                try
                                {
                                    Process.Start(new ProcessStartInfo(captured) { UseShellExecute = true });
                                }
                                catch (Exception ex)
                                {
                                    ToolboxUi.Error(L("画像を開けませんでした。", "Could not open the image."), ex);
                                }
                            },
                        });
                    }
                }
            }

            // Same world/pack can appear via several data roots.
            rows = rows.GroupBy(r => r.Subtitle).Select(g => g.First()).ToList();
            int totalHits = rows.Count;
            if (rows.Count > 300) rows = rows.Take(300).ToList();
            ToolboxUi.ShowList(L("横断検索の結果", "Search results"),
                L($"「{term}」: {totalHits} 件", $"{totalHits} result(s) for \"{term}\"") +
                (totalHits > 300
                    ? L("（先頭300件だけ表示）", " (showing first 300)")
                    : ""),
                () => rows,
                "一致するものがありませんでした。", "Nothing matched.");
        }

        // ---------- 6. cleanup candidates ----------

        private sealed class CleanupItem
        {
            public string Title;
            public string Path;
            public long Size;
            public bool IsDirectory;
        }

        private static List<CleanupItem> CollectCleanup()
        {
            var fp = MainDataModel.Default.FilePaths;
            var items = new List<CleanupItem>();
            void AddFile(string title, string path)
            {
                try
                {
                    if (!File.Exists(path)) return;
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                    items.Add(new CleanupItem
                    {
                        Title = title, Path = path, Size = new FileInfo(path).Length,
                    });
                }
                catch { /* vanished */ }
            }
            void AddDir(string title, string path)
            {
                try
                {
                    if (!Directory.Exists(path)) return;
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                    items.Add(new CleanupItem
                    {
                        Title = title, Path = path,
                        Size = ToolboxUi.DirectorySize(path), IsDirectory = true,
                    });
                }
                catch { /* vanished */ }
            }

            string logs = Path.Combine(fp.ExecutableDataDirectory, "logs");
            if (Directory.Exists(logs))
                foreach (string f in Directory.GetFiles(logs))
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-30))
                        AddFile(L("古いログ", "Old log"), f);

            // Backups beyond the configured generations, per prefix.
            int keep = Math.Clamp(Properties.LauncherSettings.Default.AutoBackupGenerations, 1, 10);
            string auto = Path.Combine(fp.CurrentLocation, "backups", "auto");
            if (Directory.Exists(auto))
            {
                // Real names: <prefix>-yyyyMMdd-HHmmss-fff-<6hex>.zip.
                // Grouping by "before the last dash" put the timestamp in
                // the key, so every file was its own group and nothing
                // was ever beyond generations.
                var groups = Directory.GetFiles(auto, "*.zip")
                    .GroupBy(f =>
                    {
                        string name = Path.GetFileNameWithoutExtension(f);
                        var m = System.Text.RegularExpressions.Regex.Match(
                            name, @"^(.*)-\d{8}-\d{6}-\d{3}-[0-9a-fA-F]{6}$");
                        return m.Success ? m.Groups[1].Value : name;
                    });
                foreach (var group in groups)
                    foreach (string f in group.OrderByDescending(File.GetLastWriteTime).Skip(keep))
                        AddFile(L("世代超過の自動バックアップ", "Auto backup beyond generations"), f);
            }

            string versions = fp.VersionsFolder;
            if (Directory.Exists(versions))
            {
                // Quarantined packages are files named
                // <package>.rejected-yyyyMMdd-HHmmss inside version folders.
                try
                {
                    foreach (string f in Directory.EnumerateFiles(
                                 versions, "*.rejected-*", SearchOption.AllDirectories))
                        AddFile(L("配置拒否で隔離されたパッケージ",
                                  "Quarantined rejected package"), f);
                }
                catch { /* unreadable subtree */ }
                foreach (string d in Directory.GetDirectories(versions, ".rejected-*"))
                    AddDir(L("配置拒否で隔離されたパッケージ", "Quarantined rejected package"), d);
            }

            // The real cache lives under CurrentLocation (same path
            // ToolboxFeatures3 clears and BLInstallation reads from);
            // ExecutableDataDirectory only coincides in portable mode.
            string iconCache = fp.GetCacheFolderPath();
            if (Directory.Exists(iconCache))
            {
                // Never offer icons an installation still references.
                // IconPath is a bare file name inside the cache folder
                // for custom icons (see BLInstallation.IconPath_Full).
                var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var r in ToolboxUi.AllInstallations())
                        if (r.Installation.IsCustomIcon &&
                            !string.IsNullOrEmpty(r.Installation.IconPath))
                        {
                            try
                            {
                                referenced.Add(Path.GetFullPath(
                                    Path.Combine(iconCache, r.Installation.IconPath)));
                            }
                            catch { }
                        }
                }
                catch { /* if unknown, age rule alone decides */ }
                foreach (string f in Directory.GetFiles(iconCache))
                {
                    if (File.GetLastWriteTime(f) >= DateTime.Now.AddDays(-90)) continue;
                    try
                    {
                        if (referenced.Contains(Path.GetFullPath(f))) continue;
                    }
                    catch { }
                    AddFile(L("古いアイコンキャッシュ", "Old icon cache"), f);
                }
            }

            return items.OrderByDescending(i => i.Size).ToList();
        }

        private static void CleanupCandidates()
        {
            ToolboxUi.ShowList(L("お掃除候補", "Cleanup candidates"),
                L("大きい順。削除は確認付きで、元に戻せません。パッケージキャッシュ本体は唯一のコピーの可能性があるため対象外です。",
                  "Largest first. Deletion asks first and cannot be undone. The package cache itself is excluded: it may hold the only copy."),
                () =>
                {
                    var items = CollectCleanup();
                    var rows = items.Select(i => new ToolboxUi.Row
                    {
                        Title = i.Title + "  (" + ToolboxUi.FormatSize(i.Size) + ")",
                        Subtitle = i.Path,
                        ButtonText = L("削除", "Delete"),
                        OnButton = () => DeleteCleanup(i),
                    }).ToList();
                    if (items.Count > 0)
                    {
                        long total = items.Sum(i => i.Size);
                        rows.Insert(0, new ToolboxUi.Row
                        {
                            Title = L($"全部削除（{items.Count} 件 / {ToolboxUi.FormatSize(total)}）",
                                      $"Delete all ({items.Count} items / {ToolboxUi.FormatSize(total)})"),
                            Subtitle = L("確認してから一括削除します", "Deletes everything after confirmation"),
                            ButtonText = L("全部削除", "Delete all"),
                            OnButton = () =>
                            {
                                if (!ToolboxUi.Confirm(L(
                                        $"{items.Count} 件（{ToolboxUi.FormatSize(total)}）を削除します。元に戻せません。よろしいですか？",
                                        $"Delete {items.Count} items ({ToolboxUi.FormatSize(total)})? This cannot be undone.")))
                                    return;
                                int ok = 0, fail = 0;
                                foreach (var i in items)
                                {
                                    try { DeletePath(i); ok++; }
                                    catch (Exception ex) { fail++; Trace.WriteLine("Cleanup delete failed: " + ex.Message); }
                                }
                                Notify(L($"お掃除: {ok} 件削除", $"Cleanup: deleted {ok} items"));
                                ToolboxUi.Info(L($"削除 {ok} 件、失敗 {fail} 件でした。",
                                                 $"Deleted {ok}, failed {fail}."));
                            },
                        });
                    }
                    return rows;
                },
                "お掃除候補はありません。きれいです。", "Nothing to clean up.");
        }

        private static void DeletePath(CleanupItem item)
        {
            if (item.IsDirectory)
            {
                if ((File.GetAttributes(item.Path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("reparse point");
                Directory.Delete(item.Path, recursive: true);
            }
            else File.Delete(item.Path);
        }

        private static void DeleteCleanup(CleanupItem item)
        {
            if (!ToolboxUi.Confirm(L($"削除しますか？\n{item.Path}\n（{ToolboxUi.FormatSize(item.Size)}、元に戻せません）",
                                     $"Delete?\n{item.Path}\n({ToolboxUi.FormatSize(item.Size)}, cannot be undone)")))
                return;
            try
            {
                DeletePath(item);
                Notify(L("お掃除で削除: ", "Cleanup deleted: ") + Path.GetFileName(item.Path));
            }
            catch (Exception ex)
            {
                ToolboxUi.Error(L("削除に失敗しました: ", "Delete failed: ") + item.Path, ex);
            }
        }

        // ---------- 7. settings search ----------

        private static void SettingsSearch()
        {
            // name ja/en, where ja/en, keywords
            var catalog = new List<(string ja, string en, string whereJa, string whereEn, string keys)>
            {
                ("言語", "Language", "設定 → 一般 → 言語", "Settings → General → Language", "language 日本語 英語 locale"),
                ("Portableモード・保存場所", "Portable mode / data location", "設定 → 一般", "Settings → General", "portable path folder 保存先"),
                ("プレイ前自動バックアップ", "Auto backup before play", "設定 → 一般（既定OFF）", "Settings → General (off by default)", "backup バックアップ"),
                ("自動更新", "Auto update", "設定 → 情報 → 自動更新", "Settings → About → Auto update", "update アップデート 更新"),
                ("アップデートを確認・入手", "Check / get updates", "設定 → 情報", "Settings → About", "update github"),
                ("サーバー一覧", "Server list", "設定 → 一般 → 便利機能", "Settings → General → Convenience", "server サーバー address"),
                ("プレイ時間", "Play time", "設定 → 一般 → 便利機能", "Settings → General → Convenience", "playtime 時間"),
                ("新バージョン通知", "New version notification", "設定 → 一般 → 便利機能", "Settings → General → Convenience", "version notify 通知"),
                ("テーマ", "Theme", "設定 → 情報 → ツール、またはプレイ画面", "Settings → About → Tools, or the Play page", "theme 背景 画像"),
                ("バージョン一覧・削除", "Versions list / removal", "設定 → バージョン", "Settings → Versions", "version バージョン 削除"),
                ("診断情報コピー・キャッシュクリア", "Diagnostics copy / clear cache", "設定 → 情報 → ツール", "Settings → About → Tools", "diagnostic cache 診断"),
                ("ツールボックス", "Toolbox", "Ctrl+T", "Ctrl+T", "toolbox ツール 便利"),
                ("EasterEgg一覧", "EasterEgg list", "Ctrl+Shift+E", "Ctrl+Shift+E", "easteregg イースターエッグ"),
                ("起動構成の作成・編集", "Create / edit installation", "プレイ画面の＋、または右クリック", "Play page + button, or right-click", "installation 起動構成 作成"),
                ("ワールド・パック管理", "Worlds / packs", "起動構成を右クリック", "Right-click an installation", "world pack ワールド パック"),
            };
            string term = ToolboxUi.Prompt(L("設定を検索", "Search settings"),
                L("設定の名前やキーワード（空欄で全件）", "Setting name or keyword (empty = all)"));
            if (term == null) return;
            term = term.Trim();
            var hits = catalog.Where(c => term.Length == 0 ||
                (c.ja + " " + c.en + " " + c.keys).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            ToolboxUi.ShowList(L("設定の検索結果", "Settings results"),
                L($"{hits.Count} 件。ボタンで場所をコピーします。", $"{hits.Count} result(s). Buttons copy the location."),
                () => hits.Select(c => new ToolboxUi.Row
                {
                    Title = L(c.ja, c.en),
                    Subtitle = L(c.whereJa, c.whereEn),
                    ButtonText = L("場所をコピー", "Copy location"),
                    OnButton = () => ToolboxUi.CopyToClipboard(L(c.whereJa, c.whereEn)),
                }).ToList(),
                "一致する設定がありません。別の言葉で試してください。",
                "No matching settings. Try another word.");
        }

        // ---------- 8. setup wizard ----------

        private static void SetupWizard()
        {
            ToolboxUi.ShowList(L("セットアップ診断", "Setup check"),
                L("上から順に確認しました。✗ の項目に直し方を書いてあります。再読み込みで再診断します。",
                  "Checked top to bottom. Fixes are written under each ✗. Refresh re-runs the check."),
                BuildSetupRows);
            Notify(L("セットアップ診断を実行", "Ran the setup check"));
        }

        private static List<ToolboxUi.Row> BuildSetupRows()
        {
            var fp = MainDataModel.Default.FilePaths;
            var rows = new List<ToolboxUi.Row>();
            void Add(bool ok, string titleJa, string titleEn, string detail, string fixJa = null, string fixEn = null)
            {
                rows.Add(new ToolboxUi.Row
                {
                    Title = (ok ? "✓ " : "✗ ") + L(titleJa, titleEn),
                    Subtitle = detail + (ok || fixJa == null ? "" : "\n→ " + L(fixJa, fixEn)),
                });
            }
            void AddNeutral(string titleJa, string titleEn, string detail)
            {
                rows.Add(new ToolboxUi.Row
                {
                    Title = "○ " + L(titleJa, titleEn),
                    Subtitle = detail,
                });
            }

            Add(true, ".NET ランタイム", ".NET runtime",
                ".NET " + Environment.Version + " / " + Environment.OSVersion);

            bool dataWritable = false;
            string dataDetail = fp.ExecutableDataDirectory;
            try
            {
                Directory.CreateDirectory(fp.ExecutableDataDirectory);
                string probe = Path.Combine(fp.ExecutableDataDirectory, ".setup-probe-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                dataWritable = File.ReadAllText(probe) == "ok";
                File.Delete(probe);
            }
            catch (Exception ex) { dataDetail += "\n" + ex.Message; }
            Add(dataWritable, "data フォルダーへ書き込める", "data folder is writable", dataDetail,
                "インストール先の権限を確認するか、書き込める場所へ移してください。",
                "Check permissions on the install folder, or move it somewhere writable.");

            long free = -1;
            try { free = new DriveInfo(Path.GetPathRoot(fp.CurrentLocation)).AvailableFreeSpace; }
            catch { /* probe only */ }
            Add(free < 0 || free > 2L * 1024 * 1024 * 1024, "空き容量", "Free space",
                free < 0 ? L("不明", "Unknown") : ToolboxUi.FormatSize(free),
                "マイクラ本体のダウンロードに数GB必要です。空きを増やしてください。",
                "Downloading Minecraft needs a few GB. Free up space.");

            int versionCount = 0;
            try
            {
                if (Directory.Exists(fp.VersionsFolder))
                    versionCount = Directory.GetDirectories(fp.VersionsFolder)
                        .Count(d => !Path.GetFileName(d).StartsWith("."));
            }
            catch { /* counted as zero */ }
            Add(versionCount > 0, "ダウンロード済みバージョン", "Downloaded versions",
                L($"{versionCount} 件", $"{versionCount}"),
                "プレイ画面で起動構成を作ると、必要なバージョンがダウンロードされます。",
                "Create an installation on the Play page and the needed version will download.");

            var installations = ToolboxUi.AllInstallations();
            Add(installations.Count > 0, "起動構成", "Installations",
                L($"{installations.Count} 件", $"{installations.Count}"),
                "プレイ画面の＋から起動構成を作成してください。",
                "Create an installation with the + button on the Play page.");
            Add(installations.Any(r => r.Installation.Version != null),
                "遊べる起動構成（バージョン選択済み）", "Playable installation (version selected)",
                L($"{installations.Count(r => r.Installation.Version != null)} 件",
                  $"{installations.Count(r => r.Installation.Version != null)}"),
                "起動構成を編集してバージョンを選んでください。",
                "Edit an installation and pick a version.");

            bool settingsOk = false;
            try
            {
                string path = fp.GetSettingsFilePath();
                settingsOk = !File.Exists(path) || JObject.Parse(File.ReadAllText(path)) != null;
            }
            catch { settingsOk = false; }
            Add(settingsOk, "設定ファイル", "Settings file", fp.GetSettingsFilePath(),
                "壊れている場合は data フォルダーの settings.json を退避して再起動してください。",
                "If corrupt, move settings.json aside and restart.");

            // Optional setting: OFF is a choice, not a failure (✗).
            AddNeutral("自動更新（任意）", "Auto update (optional)",
                (Properties.LauncherSettings.Default.AutoUpdate ? "ON" : "OFF") +
                L("（設定 → 情報で変更できます）",
                  " (change it in Settings → About)"));

            return rows;
        }

        // ---------- 9 & 10. bulk backup / recovery kit ----------

        private static async Task ZipWithProgressAsync(string title, string destination,
            Func<ZipArchive, int> fill)
        {
            var window = ToolboxUi.MakeWindow(title, 520, 220);
            window.ResizeMode = ResizeMode.NoResize;
            var root = new StackPanel { Margin = new Thickness(16) };
            var status = ToolboxUi.Label(L("作成中…（この窓を閉じても処理は続きます）",
                                           "Creating… (closing this window does not stop it)"));
            root.Children.Add(status);
            ToolboxUi.SuppressEscClose(window);
            root.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 18 });
            window.Content = root;
            window.Show();
            string tmp = destination + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                int skipped = await Task.Run(() =>
                {
                    int s;
                    using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
                        s = fill(zip);
                    if (File.Exists(destination))
                        File.Replace(tmp, destination, null);
                    else
                        File.Move(tmp, destination);
                    return s;
                });
                window.Close();
                Notify(title + ": " + Path.GetFileName(destination));
                ToolboxUi.Info(L($"作成しました:\n{destination}\n（{ToolboxUi.FormatSize(new FileInfo(destination).Length)}、スキップ {skipped} 件）",
                                 $"Created:\n{destination}\n({ToolboxUi.FormatSize(new FileInfo(destination).Length)}, {skipped} skipped)"));
            }
            catch (Exception ex)
            {
                window.Close();
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
                ToolboxUi.Error(L("zipの作成に失敗しました。", "Failed to create the zip."), ex);
            }
        }

        private static string PickSavePath(string defaultName)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = defaultName,
                Filter = "zip (*.zip)|*.zip",
                DefaultExt = ".zip",
            };
            return dialog.ShowDialog(ToolboxUi.OwnerWindow) == true ? dialog.FileName : null;
        }

        private static void BackupAll()
        {
            var installations = ToolboxUi.AllInstallations();
            if (installations.Count == 0)
            {
                ToolboxUi.Info(L("起動構成がありません。", "No installations."));
                return;
            }
            long total = installations.Sum(r => ToolboxUi.DirectorySize(r.Folder));
            if (!ToolboxUi.Confirm(L(
                    $"{installations.Count} 件の起動構成（合計 {ToolboxUi.FormatSize(total)}）をzipにまとめます。時間がかかる場合があります。続けますか？",
                    $"Zip {installations.Count} installations ({ToolboxUi.FormatSize(total)} total). This may take a while. Continue?")))
                return;
            string destination = PickSavePath(
                "BedrockLauncher-all-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
            if (destination == null) return;
            string destFull = Path.GetFullPath(destination);
            if (installations.Any(r => destFull.StartsWith(
                    Path.GetFullPath(r.Folder).TrimEnd(
                        Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)))
            {
                ToolboxUi.Error(L(
                    "保存先が起動構成フォルダーの中です。zipが自分自身を含んでしまうため、別の場所を選んでください。",
                    "The destination is inside an installation folder; the zip would contain itself. Pick another location."));
                return;
            }
            _ = ZipWithProgressAsync(L("全構成バックアップ", "Back up everything"), destination, zip =>
            {
                int skipped = 0;
                var usedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in installations)
                {
                    string prefix = ToolboxUi.SafeFileName(r.Profile.Name) + "/" +
                                    ToolboxUi.SafeFileName(r.Installation.DisplayName_Full);
                    // Same profile+display name would merge two
                    // installations into one folder inside the zip.
                    string unique = prefix;
                    int suffix = 2;
                    while (!usedPrefixes.Add(unique))
                        unique = prefix + " (" + suffix++ + ")";
                    skipped += ToolboxUi.AddDirectoryToZip(zip, r.Folder, unique + "/");
                }
                return skipped;
            });
        }

        private static void RecoveryKit()
        {
            var fp = MainDataModel.Default.FilePaths;
            string destination = PickSavePath(
                "BedrockLauncher-recovery-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
            if (destination == null) return;
            _ = ZipWithProgressAsync(L("復旧キット作成", "Recovery kit"), destination, zip =>
            {
                int skipped = 0;
                var skippedNames = new List<string>();
                void AddFile(string path, string entry)
                {
                    try
                    {
                        if (File.Exists(path)) zip.CreateEntryFromFile(path, entry);
                        else { skipped++; skippedNames.Add(entry); }
                    }
                    catch { skipped++; skippedNames.Add(entry); }
                }
                AddFile(fp.GetSettingsFilePath(), "settings.json");
                AddFile(Path.Combine(fp.ExecutableDataDirectory, "language.txt"), "language.txt");
                AddFile(fp.GetProfilesFilePath(), "user_profile.json");
                // Installation inventory (no tokens, no world data).
                var inventory = ToolboxUi.AllInstallations().Select(r => new
                {
                    profile = r.Profile.Name,
                    name = r.Installation.DisplayName_Full,
                    version = r.Installation.VersionName,
                    folder = r.Folder,
                    lastPlayed = r.Installation.LastPlayed.ToString("yyyy-MM-dd HH:mm"),
                }).ToList();
                var entry = zip.CreateEntry("installations.json");
                using (var writer = new StreamWriter(entry.Open()))
                    writer.Write(JsonConvert.SerializeObject(inventory, Formatting.Indented));
                skipped += ToolboxUi.AddDirectoryToZip(zip,
                    Path.Combine(fp.ExecutableDataDirectory, "logs"), "logs/");
                skipped += ToolboxUi.AddDirectoryToZip(zip,
                    Path.Combine(fp.ExecutableDataDirectory, "autoupdate"), "autoupdate/",
                    rel => rel.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                           rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
                var readme = zip.CreateEntry("README.txt");
                using (var writer = new StreamWriter(readme.Open()))
                    writer.Write(L(
                        "BedrockLauncher 復旧キット\nsettings.json と language.txt は data フォルダーへ、user_profile.json はデータ置き場へ戻してください。ワールド等のデータ本体は含まれていません（全構成バックアップを使ってください）。ログイン用トークン類は含めていませんが、設定ファイル自体は入っているので公開の場には出さないでください。",
                        "BedrockLauncher recovery kit\nPut settings.json and language.txt back into the data folder, user_profile.json into the data location. World data is not included (use Back up everything). No login tokens are included, but the settings file itself is, so do not share this kit publicly.") +
                        (skippedNames.Count > 0
                            ? L("\n含まれなかったファイル: ", "\nFiles not included: ") +
                              string.Join(", ", skippedNames)
                            : ""));
                return skipped;
            });
        }

        // ---------- 11. keyboard guide ----------

        private static void KeyboardGuide()
        {
            var lines = new List<(string ja, string en)>
            {
                ("1. Tab / Shift+Tab でボタンや項目を移動、Enter / Space で決定",
                 "1. Tab / Shift+Tab moves between controls, Enter / Space activates"),
                ("2. Ctrl+2 でプレイ画面、Ctrl+1 でニュース、Ctrl+3 で設定",
                 "2. Ctrl+2 Play page, Ctrl+1 News, Ctrl+3 Settings"),
                ("3. Ctrl+T でツールボックス →「クイック起動」→ 数字キー1〜9で即プレイ",
                 "3. Ctrl+T Toolbox → Quick launch → number keys 1-9 to play"),
                ("4. F5 / Ctrl+R で画面を更新", "4. F5 / Ctrl+R refreshes"),
                ("5. Esc でオーバーレイ画面を閉じる", "5. Esc closes overlay pages"),
                ("6. Ctrl+Shift+E でEasterEgg一覧", "6. Ctrl+Shift+E opens the EasterEgg list"),
                ("テキスト入力欄にフォーカスがある間は、ほとんどのショートカットは効きません（入力を邪魔しないため）。Ctrl+Shift+E だけは入力中でも効きます",
                 "Most shortcuts are disabled while typing in a text field, so they never eat input. Ctrl+Shift+E still works while typing"),
            };
            ToolboxUi.ShowList(L("キーボードでプレイまで", "Keyboard-only guide"),
                L("マウス無しで遊び始めるまでの最短手順です。",
                  "The shortest mouse-free route into the game."),
                () => lines.Select(x => new ToolboxUi.Row { Title = L(x.ja, x.en) }).ToList());
        }
    }
}
