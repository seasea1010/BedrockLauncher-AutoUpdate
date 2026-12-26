using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using BedrockLauncher.Classes;
using BedrockLauncher.Enums;
using BedrockLauncher.Pages.Toolbox;
using BedrockLauncher.Properties;
using BedrockLauncher.UpdateProcessor.Enums;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Toolbox features set 6: per-installation launch options, new-version
    /// download reservation, bandwidth limit + resumable download, proxy,
    /// offline mode, translation progress/export, accessibility,
    /// self-diagnosis, installation share codes, screenshot notes and a
    /// weekly play-time graph.
    ///
    /// Honest limits (also shown in the UI): this file cannot edit the
    /// existing download/update pipelines, so a few settings apply only
    /// where a hook exists from new code (environment variables for the
    /// proxy and launch options, in-memory AutoUpdate for offline mode,
    /// throttling for this file's own downloader). The UI says so.
    /// </summary>
    public static class ToolboxFeatures6
    {
        private static bool Ja => ExtraL10n.Ja;
        private static string L(string ja, string en) => Ja ? ja : en;
        private static LauncherSettings S => LauncherSettings.Default;
        private static string DataDir => Path.Combine(AppContext.BaseDirectory, "data");

        [ModuleInitializer]
        internal static void Init()
        {
            try { RegisterAll(); }
            catch (Exception ex) { Trace.WriteLine("ToolboxFeatures6 register failed: " + ex); }
            try { ApplyEarlyEnvironment(); }
            catch (Exception ex) { Trace.WriteLine("ToolboxFeatures6 early env failed: " + ex); }
            var thread = new Thread(() =>
            {
                for (int i = 0; i < 600; i++)
                {
                    var app = Application.Current;
                    if (app != null)
                    {
                        app.Dispatcher.BeginInvoke(new Action(OnAppReady));
                        return;
                    }
                    Thread.Sleep(100);
                }
            })
            { IsBackground = true, Name = "ToolboxFeatures6-Startup" };
            thread.Start();
        }

        private static bool _registered;
        public static void RegisterAll()
        {
            if (_registered) return;
            _registered = true;
            const string catJa = "ランチャー設定", catEn = "Launcher";
            void Add(string nJa, string nEn, string dJa, string dEn, Action run) =>
                ToolboxRegistry.Register(catJa, catEn, nJa, nEn, dJa, dEn, () =>
                    ToolboxUi.Guard(nJa + "に失敗しました", "Failed: " + nEn, run));

            Add("起動引数・環境変数", "Launch args & env vars",
                "起動構成ごとに起動引数と環境変数を保存",
                "Per-installation launch arguments and environment variables",
                ShowLaunchOptions);
            Add("新バージョン自動ダウンロード予約", "New-version download reservation",
                "新正式版が出たら通知してワンクリックでダウンロード",
                "Notify on a new release and download it in one click",
                ShowAutoDownloadSetting);
            Add("ダウンロード帯域制限・再開", "Bandwidth limit & resume",
                "帯域上限の設定と、一時停止/再開できるダウンロード",
                "Bandwidth cap plus a pausable/resumable downloader",
                ShowBandwidth);
            Add("プロキシ設定", "Proxy settings",
                "HTTPプロキシの設定と接続テスト",
                "HTTP proxy settings with a connection test",
                ShowProxy);
            Add("オフライン起動モード", "Offline mode",
                "ネットワーク確認をできる範囲でスキップ",
                "Skip network checks where possible",
                ShowOffline);
            Add("翻訳進捗・言語ファイル書き出し", "Translation progress & export",
                "言語ごとの翻訳率と xaml の書き出し",
                "Per-language translation coverage and xaml export",
                ShowTranslationProgress);
            Add("アクセシビリティ", "Accessibility",
                "文字拡大率・高コントラスト・キーボード操作一覧",
                "Text scale, high contrast, keyboard shortcuts",
                ShowAccessibility);
            Add("起動時自己診断", "Self-diagnosis",
                "書き込み可否・ランタイム・空き容量などを一括チェック",
                "Check writability, runtime, free space and more",
                ShowDiagnosis);
            Add("起動構成の共有コード", "Installation share code",
                "構成設定を文字列コードで共有（データ本体は含まない）",
                "Share installation settings as a text code (no save data)",
                ShowShareCode);
            Add("スクリーンショット整理", "Screenshot notes",
                "スクショにワールド名・座標メモを付けて一覧",
                "Attach world/coordinate notes to screenshots",
                ShowScreenshotNotes);
            Add("プレイ時間の週間グラフ", "Weekly play-time graph",
                "直近7日のプレイ時間を棒グラフで表示",
                "Bar graph of the last 7 days of play time",
                ShowWeeklyGraph);
        }

        // ---------------- shared helpers ----------------

        private static JObject LoadJson(string name)
        {
            string path = Path.Combine(DataDir, name);
            try
            {
                if (!File.Exists(path)) return new JObject();
                return JObject.Parse(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"ToolboxFeatures6: {name} unreadable: {ex.Message}");
                try
                {
                    string aside = path + ".corrupt-" +
                        DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    for (int i = 2; File.Exists(aside); i++) aside += "-" + i;
                    File.Move(path, aside);
                }
                catch { }
                // LoadJson can run on a timer thread; marshal the dialog.
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                    dispatcher.BeginInvoke(new Action(() => ToolboxUi.Error(L(
                        $"{name} が壊れていたので退避して作り直します。",
                        $"{name} was corrupt; kept aside and recreated."))));
                else
                    ToolboxUi.Error(L($"{name} が壊れていたので退避して作り直します。",
                                      $"{name} was corrupt; kept aside and recreated."));
                return new JObject();
            }
        }

        private static void SaveJson(string name, JObject obj)
        {
            Directory.CreateDirectory(DataDir);
            string path = Path.Combine(DataDir, name);
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, obj.ToString(Formatting.Indented));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            }
        }

        /// <summary>Read settings.json raw (module-init safe, no singleton).</summary>
        private static JObject ReadRawSettings()
        {
            try
            {
                string path = Path.Combine(DataDir, "settings.json");
                if (File.Exists(path)) return JObject.Parse(File.ReadAllText(path));
            }
            catch (Exception ex) { Trace.WriteLine("ToolboxFeatures6 raw settings: " + ex.Message); }
            return new JObject();
        }

        private static Window MakeWindow(string title, double w = 680, double h = 560) =>
            ToolboxUi.MakeWindow(title, w, h);

        private static StackPanel Root(Window window)
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            var panel = new StackPanel { Margin = new Thickness(16) };
            scroll.Content = panel;
            window.Content = scroll;
            return panel;
        }

        private static void AddToggle(StackPanel panel, string label, string note,
                                      Func<bool> get, Action<bool> set)
        {
            var check = new CheckBox
            {
                Content = label,
                IsChecked = get(),
                Foreground = ToolboxUi.TextBrush,
                FontSize = 14,
                Margin = new Thickness(0, 8, 0, 2),
            };
            check.Checked += (s, e) => GuardSet(() => set(true));
            check.Unchecked += (s, e) => GuardSet(() => set(false));
            panel.Children.Add(check);
            if (!string.IsNullOrEmpty(note))
                panel.Children.Add(ToolboxUi.Label(note, 12, brush: ToolboxUi.MutedBrush));
        }

        private static void GuardSet(Action work)
        {
            try { work(); }
            catch (Exception ex) { ToolboxUi.Error(L("保存に失敗しました。", "Failed to save."), ex); }
        }

        private static List<ToolboxUi.InstallationRef> Installations() =>
            ToolboxUi.AllInstallations();

        // ---------------- early environment (proxy / launch env / offline) ----------------

        private static void ApplyEarlyEnvironment()
        {
            var raw = ReadRawSettings();
            // Proxy via environment: .NET's default HttpClient handler reads
            // HTTP_PROXY/HTTPS_PROXY, so clients created after this point
            // (including SharedHttpClient on first use) pick it up.
            if ((bool?)raw["ProxyEnabled"] == true)
            {
                string host = (string)raw["ProxyHost"];
                int port = (int?)raw["ProxyPort"] ?? 8080;
                if (!string.IsNullOrWhiteSpace(host) && port > 0 && port <= 65535)
                {
                    string proxy = $"http://{host.Trim()}:{port}";
                    Environment.SetEnvironmentVariable("HTTP_PROXY", proxy);
                    Environment.SetEnvironmentVariable("HTTPS_PROXY", proxy);
                    Environment.SetEnvironmentVariable("http_proxy", proxy);
                    Environment.SetEnvironmentVariable("https_proxy", proxy);
                }
            }
            // Per-installation env vars for the currently selected installation.
            string currentUuid = (string)raw["CurrentInstallationUUID"];
            if (!string.IsNullOrEmpty(currentUuid))
            {
                var root = LoadJsonQuiet("launch-options.json");
                var entry = root[currentUuid] as JObject;
                var env = entry?["env"] as JObject;
                if (env != null)
                    foreach (var prop in env.Properties())
                        Environment.SetEnvironmentVariable(prop.Name, (string)prop.Value ?? string.Empty);
            }
        }

        private static JObject LoadJsonQuiet(string name)
        {
            try
            {
                string path = Path.Combine(DataDir, name);
                if (File.Exists(path)) return JObject.Parse(File.ReadAllText(path));
            }
            catch { }
            return new JObject();
        }

        private static bool? _savedAutoUpdate;

        private static void OnAppReady()
        {
            try
            {
                if (S.OfflineMode)
                {
                    // In-memory only: stops auto-install on this run without
                    // rewriting the user's saved AutoUpdate preference.
                    // Any later S.Save() would persist false, so restore the
                    // saved value on exit.
                    _savedAutoUpdate = S.AutoUpdate;
                    S.AutoUpdate = false;
                    if (Application.Current != null)
                        Application.Current.Exit += (s2, e2) =>
                        {
                            try
                            {
                                if (_savedAutoUpdate.HasValue && S.OfflineMode)
                                {
                                    S.AutoUpdate = _savedAutoUpdate.Value;
                                    S.Save();
                                }
                            }
                            catch { /* best effort */ }
                        };
                }
                ApplyTextScale();
                ApplyHighContrast();
                WatchForNewRelease();
            }
            catch (Exception ex) { Trace.WriteLine("ToolboxFeatures6 OnAppReady: " + ex); }
        }

        // ---------------- 1: launch options ----------------

        private static void ShowLaunchOptions()
        {
            var installs = Installations();
            if (installs.Count == 0)
            {
                ToolboxUi.Info(L("起動構成がありません。", "No installations found."));
                return;
            }
            ToolboxUi.ShowList(
                L("起動引数・環境変数", "Launch args & env vars"),
                L("起動構成を選んで編集。環境変数はランチャーのプロセス環境に反映され、子プロセス（GDK等）に引き継がれます。起動引数は保存とコピーのみで、UWPのアクティベーションには渡せません（本家の起動経路に引数の口がありません）。",
                  "Pick an installation. Env vars are applied to the launcher process and inherited by child processes (e.g. GDK). Arguments are stored/copied only: UWP activation cannot receive them."),
                () => installs.Select(r => new ToolboxUi.Row
                {
                    Title = r.Installation.DisplayName_Full,
                    Subtitle = (r.Profile?.Name ?? string.Empty) + "  " +
                               DescribeLaunchOptions(r.Installation.InstallationUUID),
                    ButtonText = L("編集", "Edit"),
                    OnButton = () => EditLaunchOptions(r),
                }).ToList());
        }

        private static string DescribeLaunchOptions(string uuid)
        {
            var entry = LoadJsonQuiet("launch-options.json")[uuid] as JObject;
            if (entry == null) return L("未設定", "not set");
            string args = (string)entry["args"] ?? string.Empty;
            int envCount = (entry["env"] as JObject)?.Count ?? 0;
            return L($"引数: {(string.IsNullOrWhiteSpace(args) ? "なし" : args)} / 環境変数 {envCount} 件",
                     $"args: {(string.IsNullOrWhiteSpace(args) ? "none" : args)} / {envCount} env vars");
        }

        private static void EditLaunchOptions(ToolboxUi.InstallationRef r)
        {
            string uuid = r.Installation.InstallationUUID;
            var root = LoadJson("launch-options.json");
            var entry = root[uuid] as JObject ?? new JObject();
            var window = MakeWindow(L("起動オプション: ", "Launch options: ") +
                                    r.Installation.DisplayName_Full, 620, 520);
            var panel = Root(window);
            panel.Children.Add(ToolboxUi.Label(L("起動引数（保存・コピー用）", "Launch arguments (stored / copyable)"), 14, bold: true));
            var argsBox = ToolboxUi.MakeTextBox((string)entry["args"] ?? string.Empty);
            panel.Children.Add(argsBox);
            panel.Children.Add(ToolboxUi.Label(
                L("環境変数（1行に KEY=VALUE）", "Environment variables (KEY=VALUE per line)"), 14, bold: true));
            var envObj = entry["env"] as JObject ?? new JObject();
            var envBox = ToolboxUi.MakeTextBox(string.Join("\n",
                envObj.Properties().Select(p => p.Name + "=" + (string)p.Value)));
            envBox.AcceptsReturn = true;
            envBox.Height = 140;
            envBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            panel.Children.Add(envBox);
            var status = ToolboxUi.Label(string.Empty, 12, brush: ToolboxUi.MutedBrush);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(ToolboxUi.MakeButton(L("保存して今すぐ反映", "Save & apply now"), () =>
            {
                try
                {
                    var env = new JObject();
                    foreach (string line in envBox.Text.Split('\n'))
                    {
                        string t = line.Trim();
                        if (t.Length == 0) continue;
                        int eq = t.IndexOf('=');
                        if (eq <= 0) throw new FormatException(
                            L($"環境変数の形式が違います: {t}", $"Bad env var line: {t}"));
                        string key = t.Substring(0, eq).Trim();
                        if (key.Any(char.IsWhiteSpace) || key.Contains("="))
                            throw new FormatException(
                                L($"環境変数名が不正です: {key}", $"Bad env var name: {key}"));
                        env[key] = t.Substring(eq + 1);
                    }
                    entry["args"] = argsBox.Text.Trim();
                    entry["env"] = env;
                    entry["displayName"] = r.Installation.DisplayName_Full;
                    root[uuid] = entry;
                    SaveJson("launch-options.json", root);
                    bool isCurrent = string.Equals(uuid,
                        MainDataModel.Default.Config?.CurrentInstallation?.InstallationUUID,
                        StringComparison.OrdinalIgnoreCase);
                    if (isCurrent)
                    {
                        foreach (var prop in env.Properties())
                            Environment.SetEnvironmentVariable(prop.Name, (string)prop.Value);
                        // Keys the user deleted must leave this process too,
                        // or the game keeps inheriting them until restart.
                        foreach (var old in envObj.Properties())
                            if (env[old.Name] == null)
                                Environment.SetEnvironmentVariable(old.Name, null);
                        status.Text = L("保存しました。環境変数はこのプロセスに反映済みです。次回起動時も、選択中の起動構成の分が自動で入ります。",
                                        "Saved. Env vars applied to this process; on next launch the selected installation's vars load automatically.");
                    }
                    else
                    {
                        // Applying a non-selected installation's vars to the
                        // process would leak them into the selected one's game.
                        status.Text = L("保存しました。この起動構成を選んでプレイするときに反映されます（今のプロセスには入れていません）。",
                                        "Saved. These apply when this installation is selected (not applied to the current process).");
                    }
                }
                catch (Exception ex) { ToolboxUi.Error(L("保存に失敗しました。", "Failed to save."), ex); }
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("引数をコピー", "Copy args"), () =>
                ToolboxUi.CopyToClipboard(argsBox.Text)));
            buttons.Children.Add(ToolboxUi.MakeButton(L("削除", "Delete"), () =>
            {
                if (!ToolboxUi.Confirm(L("この起動構成の起動オプションを削除しますか？",
                                         "Delete launch options for this installation?"))) return;
                root.Remove(uuid);
                SaveJson("launch-options.json", root);
                foreach (var old in envObj.Properties())
                    Environment.SetEnvironmentVariable(old.Name, null);
                window.Close();
            }));
            panel.Children.Add(buttons);
            panel.Children.Add(status);
            window.ShowDialog();
        }

        // ---------------- 2: new-version download reservation ----------------

        private static Timer _releaseDebounce;
        private static bool _watching;

        private static void WatchForNewRelease()
        {
            if (_watching) return;
            _watching = true;
            try
            {
                MainDataModel.Default.Versions.CollectionChanged += (s, e) =>
                {
                    _releaseDebounce?.Dispose();
                    _releaseDebounce = new Timer(_ => CheckNewRelease(),
                        null, TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
                };
            }
            catch (Exception ex) { Trace.WriteLine("ToolboxFeatures6 watch: " + ex.Message); }
        }

        private static MCVersion LatestReleaseVersion()
        {
            MCVersion best = null;
            Version bestParsed = null;
            foreach (var v in MainDataModel.Default.Versions.ToList())
            {
                if (v == null || v.Type != VersionType.Release) continue;
                var parsed = VersionWatch.ParseVersion(v.Name);
                if (parsed == null) continue;
                if (bestParsed == null || parsed > bestParsed) { bestParsed = parsed; best = v; }
            }
            return best;
        }

        private static void CheckNewRelease()
        {
            try
            {
                if (!S.AutoDownloadNewVersion || S.OfflineMode) return;
                var latest = LatestReleaseVersion();
                if (latest == null) return;
                var root = LoadJsonQuiet("download-reservation.json");
                string seen = (string)root["lastSeenRelease"];
                if (seen == null)
                {
                    root["lastSeenRelease"] = latest.Name;
                    SaveJson("download-reservation.json", root);
                    return; // first run: record only
                }
                var seenParsed = VersionWatch.ParseVersion(seen);
                var latestParsed = VersionWatch.ParseVersion(latest.Name);
                if (seenParsed == null || latestParsed == null || latestParsed <= seenParsed) return;
                // Do not mark seen yet: if there is no installation to
                // download into, or the download fails, the offer must
                // not be silently consumed.
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    OfferDownload(latest)));
            }
            catch (Exception ex) { Trace.WriteLine("ToolboxFeatures6 CheckNewRelease: " + ex); }
        }

        private static void MarkReleaseSeen(string name)
        {
            try
            {
                var root = LoadJsonQuiet("download-reservation.json");
                root["lastSeenRelease"] = name;
                SaveJson("download-reservation.json", root);
            }
            catch (Exception ex) { Trace.WriteLine("MarkReleaseSeen: " + ex.Message); }
        }

        private static void OfferDownload(MCVersion version)
        {
            bool installed = false;
            try { installed = version.IsInstalled; } catch { }
            if (installed)
            {
                MarkReleaseSeen(version.Name);
                ToolboxUi.Info(L($"新しい正式版 {version.Name} は既にダウンロード済みです。",
                                 $"Release {version.Name} is already downloaded."));
                return;
            }
            if (!ToolboxUi.Confirm(L(
                    $"新しい正式版 {version.Name} が出ました。今すぐダウンロードしますか？\n（ダウンロード後はプレイ画面からそのまま遊べます）",
                    $"Release {version.Name} is out. Download it now?")))
            {
                MarkReleaseSeen(version.Name);
                return;
            }
            _ = DownloadVersionNowAsync(version, markSeenOnSuccess: true);
        }

        private static async Task DownloadVersionNowAsync(MCVersion version,
                                                          bool markSeenOnSuccess = false)
        {
            try
            {
                var target = Installations().FirstOrDefault(r =>
                    r.Installation.VersioningMode == VersioningMode.LatestRelease)
                    ?? Installations().FirstOrDefault();
                if (target == null)
                {
                    ToolboxUi.Error(L("ダウンロード先の起動構成がありません。",
                                      "No installation to download into."));
                    return;
                }
                string dirPath = MainDataModel.Default.FilePaths
                    .GetInstallationPackageDataPath(target.Profile.UUID,
                        target.Installation.DirectoryName_Full);
                ToolboxUi.Info(L($"{version.Name} のダウンロードを開始します。進捗はプレイ画面の表示に従ってください。",
                                 $"Downloading {version.Name}. Watch progress on the play screen."));
                // Same dispatch as MainDataModel.Install: the latest
                // release is a GDK package, and InstallPackage is the
                // UWP-only pipeline, so sending it there always failed.
                bool ok;
                if (version.PackageType == PackageType.GDK)
                {
                    await MainDataModel.Default.PackageManager
                        .InstallGdkPackage(version, dirPath);
                    // InstallGdkPackage reports failures through its own
                    // error dialog and returns no bool; the downloaded
                    // package / validated install record is the success
                    // signal (same IsInstalled the offer check uses).
                    ok = SafeInstalled(version);
                }
                else
                {
                    ok = await MainDataModel.Default.PackageManager
                        .InstallPackage(version, dirPath);
                }
                if (ok && markSeenOnSuccess) MarkReleaseSeen(version.Name);
                ToolboxUi.Info(ok
                    ? L($"{version.Name} のダウンロードが完了しました。",
                        $"{version.Name} downloaded.")
                    : L($"{version.Name} のダウンロードに失敗しました。ログを確認してください。",
                        $"Downloading {version.Name} failed. Check the logs."));
            }
            catch (Exception ex)
            {
                ToolboxUi.Error(L("ダウンロードに失敗しました。", "Download failed."), ex);
            }
        }

        private static void ShowAutoDownloadSetting()
        {
            var window = MakeWindow(L("新バージョン自動ダウンロード予約", "New-version download reservation"), 600, 420);
            var panel = Root(window);
            var latest = LatestReleaseVersion();
            panel.Children.Add(ToolboxUi.Label(latest == null
                ? L("バージョン一覧がまだ読み込まれていません。", "Version list not loaded yet.")
                : L($"現在の最新正式版: {latest.Name}（{(SafeInstalled(latest) ? "ダウンロード済み" : "未ダウンロード")}）",
                    $"Latest release: {latest.Name} ({(SafeInstalled(latest) ? "downloaded" : "not downloaded")})")));
            AddToggle(panel,
                L("新正式版が出たら通知してダウンロードを提案する", "Notify and offer download on a new release"),
                L("既定OFF。勝手にダウンロードはせず、確認ダイアログで「はい」を押したときだけ既存のインストール経路で落とします。",
                  "Off by default. Never downloads silently; only after you confirm, via the existing install pipeline."),
                () => S.AutoDownloadNewVersion,
                v => { S.AutoDownloadNewVersion = v; S.Save(); if (v) CheckNewRelease(); });
            if (latest != null && !SafeInstalled(latest))
                panel.Children.Add(ToolboxUi.MakeButton(
                    L($"今すぐ {latest.Name} をダウンロード", $"Download {latest.Name} now"),
                    () => { window.Close(); _ = DownloadVersionNowAsync(latest); }, accent: true));
            window.ShowDialog();
        }

        private static bool SafeInstalled(MCVersion v)
        {
            try { return v.IsInstalled; } catch { return false; }
        }

        // ---------------- 3: bandwidth limit + resumable download ----------------

        private static void ShowBandwidth()
        {
            var window = MakeWindow(L("ダウンロード帯域制限・再開", "Bandwidth limit & resume"), 640, 560);
            var panel = Root(window);
            panel.Children.Add(ToolboxUi.Label(L("帯域上限（KB/s、0=無制限）", "Bandwidth cap (KB/s, 0 = unlimited)"), 14, bold: true));
            var limitBox = ToolboxUi.MakeTextBox(S.DownloadBandwidthLimitKBps.ToString(CultureInfo.InvariantCulture));
            panel.Children.Add(limitBox);
            panel.Children.Add(ToolboxUi.Label(
                L("正直な制限: マイクラ本体のダウンロードは別モジュール（UpdateProcessor）のHttpClientを使うため、この上限はそちらには効きません。下の汎用ダウンロードには効きます。本体側に効かせるにはメイン側でVersionManagerへの配線が必要です。",
                  "Honest limit: game downloads use a separate module's HttpClient, so this cap does not affect them. It does apply to the downloader below."),
                12, brush: ToolboxUi.MutedBrush));
            panel.Children.Add(ToolboxUi.MakeButton(L("上限を保存", "Save cap"), () =>
            {
                if (!int.TryParse(limitBox.Text.Trim(), out int kbps) || kbps < 0)
                {
                    ToolboxUi.Error(L("0以上の数値を入れてください。", "Enter a number >= 0."));
                    return;
                }
                S.DownloadBandwidthLimitKBps = kbps;
                S.Save();
                ToolboxUi.Info(L("保存しました。", "Saved."));
            }, accent: true));

            panel.Children.Add(ToolboxUi.Label(L("汎用ダウンロード（一時停止/再開・帯域制限付き）", "Downloader (pause/resume, throttled)"), 14, bold: true));
            var urlBox = ToolboxUi.MakeTextBox("https://");
            panel.Children.Add(urlBox);
            var status = ToolboxUi.Label(string.Empty, 12, brush: ToolboxUi.MutedBrush);
            var bar = new ProgressBar { Height = 18, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 0, 0, 8) };
            panel.Children.Add(bar);
            panel.Children.Add(status);
            CancellationTokenSource cts = null;
            bool paused = false;
            string currentDestination = null;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("ダウンロード開始/再開", "Start / resume"), () =>
            {
                if (cts != null) { ToolboxUi.Info(L("既に実行中です。", "Already running.")); return; }
                string url = urlBox.Text.Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != "https" && uri.Scheme != "http"))
                {
                    ToolboxUi.Error(L("http/httpsのURLを入れてください。", "Enter an http/https URL."));
                    return;
                }
                var save = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = Path.GetFileName(uri.AbsolutePath) is string n && n.Length > 0 ? n : "download.bin",
                };
                if (save.ShowDialog() != true) return;
                cts = new CancellationTokenSource();
                paused = false;
                currentDestination = save.FileName;
                var token = cts.Token;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await DownloadWithResumeAsync(uri, save.FileName,
                            (done, total) => window.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                bar.Value = total > 0 ? done * 100.0 / total : 0;
                                status.Text = total > 0
                                    ? $"{ToolboxUi.FormatSize(done)} / {ToolboxUi.FormatSize(total)}"
                                    : ToolboxUi.FormatSize(done);
                            })), token);
                        window.Dispatcher.BeginInvoke(new Action(() =>
                            status.Text = L("完了: ", "Done: ") + save.FileName));
                    }
                    catch (OperationCanceledException)
                    {
                        if (!paused && currentDestination != null)
                        {
                            try { File.Delete(currentDestination + ".part"); }
                            catch { /* best effort */ }
                            try { File.Delete(currentDestination + ".part.url"); }
                            catch { /* best effort */ }
                        }
                        window.Dispatcher.BeginInvoke(new Action(() =>
                            status.Text = paused
                                ? L("一時停止しました。再開すると続きから落とします（.partファイル保持）。",
                                    "Paused. Resume continues from the .part file.")
                                : L("キャンセルしました。", "Cancelled.")));
                    }
                    catch (Exception ex)
                    {
                        window.Dispatcher.BeginInvoke(new Action(() =>
                            ToolboxUi.Error(L("ダウンロードに失敗しました。", "Download failed."), ex)));
                    }
                    finally { cts?.Dispose(); cts = null; }
                });
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("一時停止", "Pause"), () =>
            {
                if (cts == null)
                {
                    status.Text = L("ダウンロードは実行されていません。",
                                    "No download is running.");
                    return;
                }
                paused = true;
                status.Text = L("一時停止しています…", "Pausing…");
                cts.Cancel();
            }));
            buttons.Children.Add(ToolboxUi.MakeButton(L("キャンセル（部分ファイル削除）", "Cancel (delete partial)"), () =>
            {
                if (cts == null)
                {
                    status.Text = L("ダウンロードは実行されていません。",
                                    "No download is running.");
                    return;
                }
                paused = false;
                status.Text = L("キャンセルしています…", "Cancelling…");
                cts.Cancel();
            }));
            panel.Children.Add(buttons);
            window.Closing += (s, e) =>
            {
                if (cts == null) return;
                if (!ToolboxUi.Confirm(L(
                        "ダウンロードが実行中です。窓を閉じると一時停止扱いになり、.partファイルが残ります。閉じますか？",
                        "A download is running. Closing pauses it and keeps the .part file. Close anyway?")))
                {
                    e.Cancel = true;
                    return;
                }
                paused = true;
                cts.Cancel();
            };
            window.ShowDialog();
        }

        private static async Task DownloadWithResumeAsync(Uri uri, string destination,
            Action<long, long> progress, CancellationToken token)
        {
            string part = destination + ".part";
            string partUrlFile = part + ".url";
            long existing = File.Exists(part) ? new FileInfo(part).Length : 0;
            // A .part left by a different URL must not be resumed into.
            if (existing > 0)
            {
                string recorded = null;
                try { recorded = File.ReadAllText(partUrlFile).Trim(); } catch { }
                if (!string.Equals(recorded, uri.ToString(), StringComparison.Ordinal))
                {
                    File.Delete(part);
                    existing = 0;
                }
            }
            File.WriteAllText(partUrlFile, uri.ToString());
            using var handler = new HttpClientHandler();
            ApplyProxyToHandler(handler);
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (existing > 0)
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            using var response = await client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable &&
                existing > 0)
            {
                // 416 alone does not prove completeness (the .part could
                // be longer than the real file). Verify against the total
                // the server reports when it provides one.
                long? total416 = response.Content.Headers.ContentRange?.Length;
                if (total416.HasValue && total416.Value != existing)
                    throw new InvalidOperationException(L(
                        "途中ファイルのサイズがサーバーの合計と合いません。キャンセル（部分ファイル削除）して最初から落とし直してください。",
                        "Partial file size does not match the server total. Cancel (delete partial) and download from scratch."));
                FinishDownload(part, destination);
                progress(existing, existing);
                return;
            }
            bool resumed = response.StatusCode == HttpStatusCode.PartialContent;
            if (resumed)
            {
                long? rangeStart = response.Content.Headers.ContentRange?.From;
                if (rangeStart.HasValue && rangeStart.Value != existing)
                    throw new InvalidOperationException(L(
                        "サーバーの再開位置が部分ファイルと合いません。一時停止ではなくキャンセルして最初から落とし直してください。",
                        "Server resume offset does not match the partial file. Cancel (not pause) and download from scratch."));
            }
            if (!resumed) existing = 0;
            response.EnsureSuccessStatusCode();
            long total = (response.Content.Headers.ContentLength ?? 0) + existing;
            long done = existing;
            long capBytesPerSec = (long)S.DownloadBandwidthLimitKBps * 1024;
            var sw = Stopwatch.StartNew();
            long sessionBytes = 0;
            using (var input = await response.Content.ReadAsStreamAsync())
            using (var output = new FileStream(part,
                       resumed ? FileMode.Append : FileMode.Create,
                       FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await input.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
                {
                    await output.WriteAsync(buffer, 0, read, token);
                    done += read;
                    sessionBytes += read;
                    progress(done, total);
                    if (capBytesPerSec > 0)
                    {
                        double expectedMs = sessionBytes * 1000.0 / capBytesPerSec;
                        double wait = expectedMs - sw.ElapsedMilliseconds;
                        if (wait > 5) await Task.Delay((int)wait, token);
                    }
                }
            }
            FinishDownload(part, destination);
        }

        private static void FinishDownload(string part, string destination)
        {
            if (File.Exists(destination))
                File.Replace(part, destination, null);
            else
                File.Move(part, destination);
            try { File.Delete(part + ".url"); } catch { /* best effort */ }
        }

        // ---------------- 4: proxy ----------------

        private static void ApplyProxyToHandler(HttpClientHandler handler)
        {
            if (S.ProxyEnabled && !string.IsNullOrWhiteSpace(S.ProxyHost) &&
                S.ProxyPort > 0 && S.ProxyPort <= 65535)
            {
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(S.ProxyHost.Trim(), S.ProxyPort);
            }
        }

        private static void ShowProxy()
        {
            var window = MakeWindow(L("プロキシ設定", "Proxy settings"), 600, 520);
            var panel = Root(window);
            AddToggle(panel, L("HTTPプロキシを使う", "Use HTTP proxy"),
                L("環境変数 HTTP_PROXY/HTTPS_PROXY に反映します。ランチャー内の多くの通信（更新確認・ニュース等）は次回起動時から効きます。既に作られた接続には効かない場合があります。",
                  "Applied via HTTP_PROXY/HTTPS_PROXY env vars; most launcher traffic picks it up from next launch."),
                () => S.ProxyEnabled,
                v => { S.ProxyEnabled = v; S.Save(); ApplyProxyEnvironment(); });
            panel.Children.Add(ToolboxUi.Label(L("ホスト", "Host"), 14, bold: true));
            var hostBox = ToolboxUi.MakeTextBox(S.ProxyHost ?? string.Empty);
            panel.Children.Add(hostBox);
            panel.Children.Add(ToolboxUi.Label(L("ポート", "Port"), 14, bold: true));
            var portBox = ToolboxUi.MakeTextBox(S.ProxyPort.ToString(CultureInfo.InvariantCulture));
            panel.Children.Add(portBox);
            var status = ToolboxUi.Label(string.Empty, 12, brush: ToolboxUi.MutedBrush);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("保存", "Save"), () =>
            {
                if (!int.TryParse(portBox.Text.Trim(), out int port) || port <= 0 || port > 65535)
                {
                    ToolboxUi.Error(L("ポートは1〜65535で入れてください。", "Port must be 1-65535."));
                    return;
                }
                string host = hostBox.Text.Trim();
                bool bracketedV6 = host.StartsWith("[") && host.EndsWith("]") &&
                                   host.Contains(":");
                if (host.Length > 0 && (host.Contains("://") || host.Contains("/") ||
                                        host.Any(char.IsWhiteSpace) ||
                                        (host.Contains(":") && !bracketedV6)))
                {
                    ToolboxUi.Error(L("ホストは名前かIPアドレスだけを入れてください（http:// やポートは不要。IPv6は [::1] の形）。",
                                      "Host must be a bare name or IP (no scheme, port, or spaces; IPv6 as [::1])."));
                    return;
                }
                S.ProxyHost = host;
                S.ProxyPort = port;
                S.Save();
                ApplyProxyEnvironment();
                status.Text = L("保存しました。完全に効かせるにはランチャーを再起動してください。",
                                "Saved. Restart the launcher for full effect.");
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("接続テスト", "Test connection"), () =>
            {
                // Test the values in the fields, not the last saved ones:
                // testing stale settings after editing lied about the result.
                string testHost = hostBox.Text.Trim();
                if (testHost.Length == 0 ||
                    !int.TryParse(portBox.Text.Trim(), out int testPort) ||
                    testPort <= 0 || testPort > 65535)
                {
                    status.Text = L("ホストとポート（1〜65535）を入力してください。",
                                    "Enter a host and a port (1-65535).");
                    return;
                }
                status.Text = L("テスト中…（入力中の値でテストします）",
                                "Testing… (using the values in the fields)");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var handler = new HttpClientHandler
                        {
                            UseProxy = true,
                            Proxy = new WebProxy(testHost, testPort),
                        };
                        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                        var sw = Stopwatch.StartNew();
                        using var resp = await client.GetAsync("https://github.com",
                            HttpCompletionOption.ResponseHeadersRead);
                        window.Dispatcher.BeginInvoke(new Action(() =>
                            status.Text = L($"接続OK（HTTP {(int)resp.StatusCode}、{sw.ElapsedMilliseconds}ms）",
                                            $"OK (HTTP {(int)resp.StatusCode}, {sw.ElapsedMilliseconds}ms)")));
                    }
                    catch (Exception ex)
                    {
                        window.Dispatcher.BeginInvoke(new Action(() =>
                            status.Text = L("接続失敗: ", "Failed: ") + ex.Message));
                    }
                });
            }));
            panel.Children.Add(buttons);
            panel.Children.Add(status);
            window.ShowDialog();
        }

        private static Dictionary<string, string> _originalProxyEnv;

        private static void ApplyProxyEnvironment()
        {
            string[] keys = { "HTTP_PROXY", "HTTPS_PROXY", "http_proxy", "https_proxy" };
            // Remember whatever the process started with, so disabling the
            // proxy restores it instead of deleting the user's own vars.
            _originalProxyEnv ??= keys.ToDictionary(
                k => k, k => Environment.GetEnvironmentVariable(k));
            if (S.ProxyEnabled && !string.IsNullOrWhiteSpace(S.ProxyHost))
            {
                string proxy = $"http://{S.ProxyHost.Trim()}:{S.ProxyPort}";
                foreach (string key in keys)
                    Environment.SetEnvironmentVariable(key, proxy);
            }
            else
            {
                foreach (string key in keys)
                    Environment.SetEnvironmentVariable(key, _originalProxyEnv[key]);
            }
        }

        // ---------------- 5: offline mode ----------------

        private static void ShowOffline()
        {
            var window = MakeWindow(L("オフライン起動モード", "Offline mode"), 600, 420);
            var panel = Root(window);
            AddToggle(panel, L("オフライン起動モード", "Offline mode"),
                L("ONのとき: ランチャーの自動更新インストールを止め、新バージョン予約チェックも止めます。正直な制限: ニュース取得と更新「確認」自体は本家経路のため止められません（失敗しても静かに終わります）。完全に遮断したい場合はプロキシ設定で到達不能なプロキシを指定してください。",
                  "When on: blocks launcher auto-update installs and the new-version reservation check. Honest limit: news fetch and the update check itself use upstream paths and cannot be stopped from here."),
                () => S.OfflineMode,
                v =>
                {
                    if (v && !_savedAutoUpdate.HasValue) _savedAutoUpdate = S.AutoUpdate;
                    S.OfflineMode = v;
                    if (v)
                    {
                        S.AutoUpdate = false; // in-memory; restored on exit (see OnAppReady)
                        S.Save();
                    }
                    else
                    {
                        // Restore now, before Save: saving while AutoUpdate
                        // is still the in-memory false would persist it and
                        // permanently lose the user's preference.
                        if (_savedAutoUpdate.HasValue)
                        {
                            S.AutoUpdate = _savedAutoUpdate.Value;
                            _savedAutoUpdate = null;
                        }
                        S.Save();
                    }
                    ToolboxUi.Info(v
                        ? L("オフラインにしました。次回起動時からも有効です。自動更新の保存設定自体は変えていません。",
                            "Offline on. Your saved auto-update preference is unchanged.")
                        : L("オフラインを解除しました。自動更新は元の設定に戻りました。",
                            "Offline off. Auto-update is back to your saved setting."));
                });
            window.ShowDialog();
        }

        // ---------------- 6: translation progress / export ----------------

        private static Dictionary<string, string> LoadLangResource(string locale)
        {
            var uri = new Uri(
                $"pack://application:,,,/BedrockLauncher.Localization;component/Resources/lang/lang.{locale}.xaml",
                UriKind.Absolute);
            var info = Application.GetResourceStream(uri);
            if (info == null) return null;
            using var stream = info.Stream;
            var doc = XDocument.Load(stream);
            var result = new Dictionary<string, string>();
            foreach (var el in doc.Descendants())
            {
                var key = el.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
                if (!string.IsNullOrEmpty(key)) result[key] = el.Value ?? string.Empty;
            }
            return result;
        }

        private static void ShowTranslationProgress()
        {
            var locales = BedrockLauncher.Localization.Language.AvaliableLanuages.GetAll();
            ToolboxUi.ShowList(
                L("翻訳進捗・言語ファイル書き出し", "Translation progress & export"),
                L("en-USを基準に、キー数と「英語と違う訳が入っている割合」を表示します。ボタンでその言語のxamlを書き出せます（翻訳協力用）。",
                  "Coverage vs en-US: key count and share of values differing from English. Export writes the xaml for translators."),
                () =>
                {
                    var baseLang = LoadLangResource("en-US") ?? new Dictionary<string, string>();
                    var scored = new List<(double Pct, ToolboxUi.Row Row)>();
                    var rows = new List<ToolboxUi.Row>();
                    foreach (string locale in locales)
                    {
                        var dict = LoadLangResource(locale);
                        if (dict == null)
                        {
                            rows.Add(new ToolboxUi.Row
                            {
                                Title = locale,
                                Subtitle = L("読み込めませんでした", "could not load"),
                            });
                            continue;
                        }
                        int total = baseLang.Count;
                        int present = baseLang.Keys.Count(k => dict.ContainsKey(k));
                        int translated = baseLang.Count(kv =>
                            dict.TryGetValue(kv.Key, out var v) &&
                            !string.IsNullOrWhiteSpace(v) && v != kv.Value);
                        double pct = total == 0 ? 0 : translated * 100.0 / total;
                        string name = dict.TryGetValue("LanguageString", out var n) ? n : locale;
                        string captured = locale;
                        scored.Add((pct, new ToolboxUi.Row
                        {
                            Title = $"{name} ({locale})",
                            Subtitle = L($"キー {present}/{total}、翻訳済み {translated}（{pct:F1}%）",
                                         $"keys {present}/{total}, translated {translated} ({pct:F1}%)"),
                            ButtonText = L("書き出し", "Export"),
                            NoRefresh = true,
                            OnButton = () => ExportLang(captured),
                        }));
                    }
                    // Unreadable languages go last, not first.
                    var result = scored.OrderByDescending(x => x.Pct)
                        .Select(x => x.Row).ToList();
                    result.AddRange(rows);
                    return result;
                });
        }

        private static void ExportLang(string locale)
        {
            var save = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"lang.{locale}.xaml",
                Filter = "XAML (*.xaml)|*.xaml",
            };
            if (save.ShowDialog() != true) return;
            var uri = new Uri(
                $"pack://application:,,,/BedrockLauncher.Localization;component/Resources/lang/lang.{locale}.xaml",
                UriKind.Absolute);
            var info = Application.GetResourceStream(uri)
                ?? throw new FileNotFoundException(locale);
            using (var input = info.Stream)
            using (var output = File.Create(save.FileName))
                input.CopyTo(output);
            ToolboxUi.Info(L($"書き出しました: {save.FileName}\n編集したファイルは data/lang/lang.{locale}.xaml に置くと読み込まれます。",
                             $"Exported: {save.FileName}\nPut an edited copy at data/lang/lang.{locale}.xaml to use it."));
        }

        // ---------------- 7: accessibility ----------------

        private static ResourceDictionary _contrastDict;

        internal static void ApplyTextScale()
        {
            var win = Application.Current?.MainWindow;
            if (win?.Content is FrameworkElement content)
            {
                double scale = Math.Clamp(S.TextScalePercent, 80, 150) / 100.0;
                if (S.CompactDisplay) scale *= 0.92;
                content.LayoutTransform = Math.Abs(scale - 1.0) < 0.001
                    ? null
                    : new ScaleTransform(scale, scale);
            }
        }

        private static void ApplyHighContrast()
        {
            var merged = Application.Current?.Resources?.MergedDictionaries;
            if (merged == null) return;
            if (_contrastDict != null)
            {
                merged.Remove(_contrastDict);
                _contrastDict = null;
            }
            if (!S.HighContrastMode) return;
            var black = new SolidColorBrush(Colors.Black);
            var white = new SolidColorBrush(Colors.White);
            var yellow = new SolidColorBrush(Colors.Yellow);
            _contrastDict = new ResourceDictionary
            {
                ["Background.Primary"] = black,
                ["Background.Secondary"] = black,
                ["Background.Dialog"] = black,
                ["Background.Tertiary"] = black,
                ["PrimaryText.Foreground"] = white,
                ["SecondaryText.Foreground"] = white,
                ["TertiaryText.Foreground"] = white,
                ["Button.Static.Background"] = black,
                ["Button.Static.Border"] = white,
                ["Button.Static.Foreground"] = white,
                ["Button.MouseOver.Background"] = yellow,
                ["Button.Pressed.Background"] = yellow,
                ["OptionMark.Static.Checked.Background"] = yellow,
                ["OptionMark.Static.Checked.Glyph"] = black,
                ["Seperator.Background"] = white,
            };
            merged.Add(_contrastDict);
        }

        private static void ShowAccessibility()
        {
            var window = MakeWindow(L("アクセシビリティ", "Accessibility"), 620, 560);
            var panel = Root(window);
            panel.Children.Add(ToolboxUi.Label(
                L($"文字拡大率: {S.TextScalePercent}%（80〜150）", $"Text scale: {S.TextScalePercent}% (80-150)"),
                14, bold: true));
            var slider = new Slider
            {
                Minimum = 80, Maximum = 150, Value = S.TextScalePercent,
                TickFrequency = 5, IsSnapToTickEnabled = true,
                Margin = new Thickness(0, 0, 0, 8),
            };
            var scaleLabel = ToolboxUi.Label(
                Math.Clamp(S.TextScalePercent, 80, 150) + "%", 12,
                brush: ToolboxUi.MutedBrush);
            slider.ValueChanged += (s, e) =>
            {
                S.TextScalePercent = (int)Math.Round(slider.Value);
                scaleLabel.Text = S.TextScalePercent + "%";
                ApplyTextScale();
            };
            slider.LostMouseCapture += (s, e) => GuardSet(() => S.Save());
            // Keyboard adjustment never raises mouse capture loss.
            slider.LostKeyboardFocus += (s, e) => GuardSet(() => S.Save());
            slider.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) GuardSet(() => S.Save());
            };
            panel.Children.Add(slider);
            panel.Children.Add(scaleLabel);
            panel.Children.Add(ToolboxUi.Label(
                L("画面全体の拡大です。コンパクト表示（0.92倍）と重ねて効きます。フォントサイズ設定（小/標準/大）とは別物です。",
                  "Scales the whole UI; combines with compact display (0.92x). Separate from the font-size setting."),
                12, brush: ToolboxUi.MutedBrush));
            AddToggle(panel, L("高コントラストテーマ", "High-contrast theme"),
                L("背景を黒、文字を白、強調を黄に上書きします。画像ボタン等の一部は変わりません。",
                  "Overrides backgrounds to black, text to white, accents to yellow. Image buttons are unaffected."),
                () => S.HighContrastMode,
                v => { S.HighContrastMode = v; S.Save(); ApplyHighContrast(); });
            panel.Children.Add(ToolboxUi.Label(L("キーボード操作", "Keyboard"), 14, bold: true));
            panel.Children.Add(ToolboxUi.Label(
                "Ctrl+T: " + L("ツールボックス", "Toolbox") + "\n" +
                "F5 / Ctrl+R: " + L("再読み込み", "Refresh") + "\n" +
                "Ctrl+1: " + L("ニュース", "News") + " / Ctrl+2: " + L("プレイ", "Play") +
                " / Ctrl+3: " + L("設定", "Settings") + "\n" +
                "Esc: " + L("オーバーレイを閉じる", "Close overlay") + "\n" +
                "Ctrl+Shift+E: EasterEgg" + L("一覧", " list"),
                13));
            window.ShowDialog();
            GuardSet(() => S.Save());
        }

        // ---------------- 8: self-diagnosis ----------------

        private static void ShowDiagnosis()
        {
            var window = MakeWindow(L("起動時自己診断", "Self-diagnosis"), 680, 560);
            var panel = Root(window);
            var status = ToolboxUi.Label(L("診断中…", "Running…"), 13);
            panel.Children.Add(status);
            var results = new StackPanel();
            panel.Children.Add(results);
            var copyButton = ToolboxUi.MakeButton(L("結果をコピー", "Copy results"), () =>
            {
                var sb = new StringBuilder();
                foreach (var child in results.Children.OfType<TextBlock>())
                    sb.AppendLine(child.Text);
                ToolboxUi.CopyToClipboard(sb.ToString());
            });
            copyButton.IsEnabled = false;
            panel.Children.Add(copyButton);
            _ = Task.Run(() =>
            {
                var lines = RunDiagnosis();
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    status.Text = L("診断完了", "Done");
                    copyButton.IsEnabled = true;
                    foreach (string line in lines)
                        results.Children.Add(ToolboxUi.Label(line, 13));
                }));
            });
            window.ShowDialog();
        }

        private static List<string> RunDiagnosis()
        {
            var lines = new List<string>();
            string Ok(bool ok) => ok ? "OK" : L("NG", "FAIL");
            // data writability
            try
            {
                Directory.CreateDirectory(DataDir);
                string probe = Path.Combine(DataDir, ".diag-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                string read = File.ReadAllText(probe);
                File.Delete(probe);
                lines.Add($"[{Ok(read == "ok")}] " + L($"dataフォルダー書き込み: {DataDir}", $"data folder writable: {DataDir}"));
            }
            catch (Exception ex)
            {
                lines.Add($"[{Ok(false)}] " + L("dataフォルダー書き込み: ", "data folder writable: ") + ex.Message);
            }
            // runtime
            lines.Add($"[OK] .NET: {Environment.Version} / OS: {Environment.OSVersion}");
            // free space
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(AppContext.BaseDirectory));
                lines.Add($"[{Ok(drive.AvailableFreeSpace > 1024L * 1024 * 1024)}] " +
                    L($"空き容量: {ToolboxUi.FormatSize(drive.AvailableFreeSpace)}（{drive.Name}）",
                      $"Free space: {ToolboxUi.FormatSize(drive.AvailableFreeSpace)} ({drive.Name})"));
            }
            catch (Exception ex)
            {
                lines.Add($"[{Ok(false)}] " + L("空き容量: ", "Free space: ") + ex.Message);
            }
            // settings validity
            try
            {
                string path = Path.Combine(DataDir, "settings.json");
                if (!File.Exists(path))
                    lines.Add($"[{Ok(true)}] " + L("設定ファイル: まだありません（初回）", "Settings file: none yet (first run)"));
                else
                {
                    JObject.Parse(File.ReadAllText(path));
                    lines.Add($"[{Ok(true)}] " + L("設定ファイル: 正常なJSON", "Settings file: valid JSON"));
                }
            }
            catch (Exception ex)
            {
                lines.Add($"[{Ok(false)}] " + L("設定ファイル: ", "Settings file: ") + ex.Message);
            }
            // profiles file
            try
            {
                string path = MainDataModel.Default.FilePaths.GetProfilesFilePath();
                if (File.Exists(path))
                {
                    JObject.Parse(File.ReadAllText(path));
                    lines.Add($"[{Ok(true)}] " + L("プロフィールファイル: 正常なJSON", "Profiles file: valid JSON"));
                }
                else lines.Add($"[{Ok(true)}] " + L("プロフィールファイル: まだありません", "Profiles file: none yet"));
            }
            catch (Exception ex)
            {
                lines.Add($"[{Ok(false)}] " + L("プロフィールファイル: ", "Profiles file: ") + ex.Message);
            }
            // auto-update task
            try
            {
                var psi = new ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"),
                    "/Query /TN \"BedrockLauncher AutoUpdate\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using var proc = Process.Start(psi);
                var stdout = proc.StandardOutput.ReadToEndAsync();
                var stderr = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(10000))
                {
                    try { proc.Kill(); } catch { /* best effort */ }
                    throw new TimeoutException("schtasks /Query timed out.");
                }
                Task.WaitAll(new Task[] { stdout, stderr }, 2000);
                bool exists = proc.ExitCode == 0;
                lines.Add($"[{Ok(exists || !S.AutoUpdate)}] " +
                    L($"自動更新タスク: {(exists ? "登録あり" : "登録なし")}（自動更新設定: {(S.AutoUpdate ? "ON" : "OFF")}）",
                      $"Auto-update task: {(exists ? "registered" : "not registered")} (auto-update {(S.AutoUpdate ? "on" : "off")})"));
            }
            catch (Exception ex)
            {
                lines.Add($"[{Ok(false)}] " + L("自動更新タスク確認: ", "Auto-update task check: ") + ex.Message);
            }
            // offline / proxy state
            lines.Add($"[OK] " + L($"オフライン: {(S.OfflineMode ? "ON" : "OFF")} / プロキシ: {(S.ProxyEnabled ? S.ProxyHost + ":" + S.ProxyPort : "OFF")}",
                                   $"Offline: {(S.OfflineMode ? "on" : "off")} / Proxy: {(S.ProxyEnabled ? S.ProxyHost + ":" + S.ProxyPort : "off")}"));
            // installations
            try
            {
                int count = Installations().Count;
                lines.Add($"[{Ok(count > 0)}] " + L($"起動構成: {count} 件", $"Installations: {count}"));
            }
            catch (Exception ex)
            {
                lines.Add($"[{Ok(false)}] " + L("起動構成: ", "Installations: ") + ex.Message);
            }
            return lines;
        }

        // ---------------- 9: installation share code ----------------

        private const string SharePrefix = "BLINST1:";

        private static string MakeShareCode(ToolboxUi.InstallationRef r)
        {
            var obj = new JObject
            {
                ["name"] = r.Installation.DisplayName,
                ["versionUUID"] = r.Installation.VersionUUID,
                ["versioningMode"] = (int)r.Installation.VersioningMode,
                ["versionName"] = r.Installation.Version?.Name,
                ["iconPath"] = r.Installation.IsCustomIcon ? null : r.Installation.IconPath,
            };
            byte[] bytes = Encoding.UTF8.GetBytes(obj.ToString(Formatting.None));
            using var sha = SHA256.Create();
            string check = Convert.ToHexString(sha.ComputeHash(bytes)).Substring(0, 8).ToLowerInvariant();
            return SharePrefix + Convert.ToBase64String(bytes) + "." + check;
        }

        private static void ShowShareCode()
        {
            var window = MakeWindow(L("起動構成の共有コード", "Installation share code"), 640, 560);
            var panel = Root(window);
            panel.Children.Add(ToolboxUi.Label(
                L("構成設定（名前・バージョン・モード）だけをコード化します。ワールド等のデータ本体は含みません。",
                  "Encodes settings only (name, version, mode). No save data included."),
                12, brush: ToolboxUi.MutedBrush));
            panel.Children.Add(ToolboxUi.Label(L("コードを作る", "Create a code"), 14, bold: true));
            var shareable = Installations()
                .Where(x => !x.Installation.ReadOnly).ToList();
            if (shareable.Count == 0)
                panel.Children.Add(ToolboxUi.Label(
                    L("コードを作れる起動構成がありません。",
                      "No installations available to create a code from."),
                    13, brush: ToolboxUi.MutedBrush));
            if (shareable.Count > 30)
                panel.Children.Add(ToolboxUi.Label(
                    L($"起動構成が多いため先頭30件だけ表示しています（全{shareable.Count}件）。",
                      $"Showing the first 30 of {shareable.Count} installations."),
                    12, brush: ToolboxUi.MutedBrush));
            foreach (var r in shareable.Take(30))
            {
                var captured = r;
                panel.Children.Add(ToolboxUi.MakeButton(
                    L($"「{r.Installation.DisplayName_Full}」のコードをコピー",
                      $"Copy code for \"{r.Installation.DisplayName_Full}\""),
                    () => ToolboxUi.CopyToClipboard(MakeShareCode(captured))));
            }
            panel.Children.Add(ToolboxUi.Label(L("コードから取り込む", "Import from code"), 14, bold: true));
            var codeBox = ToolboxUi.MakeTextBox(string.Empty);
            codeBox.AcceptsReturn = true;
            codeBox.Height = 70;
            panel.Children.Add(codeBox);
            panel.Children.Add(ToolboxUi.MakeButton(L("取り込む", "Import"), () =>
            {
                try
                {
                    ImportShareCode(codeBox.Text.Trim());
                    ToolboxUi.Info(L("取り込みました。プレイ画面の一覧に増えているはずです（見えなければ再読み込み）。",
                                     "Imported. It should appear in the play list (refresh if not)."));
                    window.Close();
                }
                catch (Exception ex)
                {
                    ToolboxUi.Error(L("取り込みに失敗しました。コードを確認してください。",
                                      "Import failed. Check the code."), ex);
                }
            }, accent: true));
            window.ShowDialog();
        }

        private static string ValidIconPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" &&
                ext != ".bmp" && ext != ".ico")
                return null;
            return File.Exists(path) ? path : null;
        }

        private static void ImportShareCode(string code)
        {
            if (!code.StartsWith(SharePrefix, StringComparison.Ordinal))
                throw new FormatException(L("コードの先頭が違います。", "Bad code prefix."));
            string body = code.Substring(SharePrefix.Length);
            int dot = body.LastIndexOf('.');
            if (dot <= 0) throw new FormatException(L("チェックサムがありません。", "Missing checksum."));
            byte[] bytes = Convert.FromBase64String(body.Substring(0, dot));
            using var sha = SHA256.Create();
            string check = Convert.ToHexString(sha.ComputeHash(bytes)).Substring(0, 8).ToLowerInvariant();
            if (!string.Equals(check, body.Substring(dot + 1), StringComparison.OrdinalIgnoreCase))
                throw new FormatException(L("チェックサム不一致（コードが壊れています）。", "Checksum mismatch."));
            var obj = JObject.Parse(Encoding.UTF8.GetString(bytes));
            string name = (string)obj["name"];
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException(L("名前がありません。", "No name in code."));
            var config = MainDataModel.Default.Config
                ?? throw new InvalidOperationException(L("プロフィールが読み込まれていません。", "Profiles not loaded."));
            var profile = config.CurrentProfile
                ?? throw new InvalidOperationException(L("現在のプロフィールがありません。", "No current profile."));
            string dirName = BLProfileList.ValidatePathName(name);
            string uniqueDir = dirName;
            int suffix = 2;
            while (profile.Installations.Any(x =>
                       string.Equals(x.DirectoryName_Full, uniqueDir, StringComparison.OrdinalIgnoreCase)))
                uniqueDir = dirName + " (" + suffix++ + ")";
            var installation = new BLInstallation
            {
                DisplayName = name,
                DirectoryName = uniqueDir,
                VersionUUID = (string)obj["versionUUID"] ?? string.Empty,
                VersioningMode = Enum.IsDefined(typeof(VersioningMode), (int?)obj["versioningMode"] ?? 3)
                    ? (VersioningMode)((int?)obj["versioningMode"] ?? 3)
                    : VersioningMode.None,
                // Only accept an icon path that exists and looks like an
                // image; a crafted code must not point the launcher at
                // arbitrary files.
                IconPath = ValidIconPath((string)obj["iconPath"]),
                IsCustomIcon = false,
                ReadOnly = false,
                InstallationUUID = Guid.NewGuid().ToString(),
            };
            profile.Installations.Add(installation);
            if (!config.Save())
            {
                profile.Installations.Remove(installation);
                throw new IOException(L("プロフィールの保存に失敗しました。", "Failed to save profiles."));
            }
        }

        // ---------------- 10: screenshot notes ----------------

        private static List<string> AllScreenshotFiles()
        {
            var files = new List<string>();
            foreach (var r in Installations())
            {
                foreach (string comMojang in ToolboxUi.FindComMojangFolders(r.PackageData))
                {
                    string dir = Path.Combine(comMojang, "Screenshots");
                    if (!Directory.Exists(dir)) continue;
                    try
                    {
                        files.AddRange(Directory
                            .EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                        f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                        f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)));
                    }
                    catch (Exception ex) { Trace.WriteLine("screenshot scan: " + ex.Message); }
                }
            }
            return files.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(f =>
            {
                try { return File.GetLastWriteTime(f); } catch { return DateTime.MinValue; }
            }).ToList();
        }

        private static void ShowScreenshotNotes()
        {
            int totalShots = AllScreenshotFiles().Count;
            string subtitle = L("スクショを選んでワールド名・座標メモを付けられます。メモは data/screenshot-notes.json に保存されます。",
                                "Pick a screenshot to attach a world/coordinate note. Saved to data/screenshot-notes.json.");
            if (totalShots > 200)
                subtitle += L($" 新しい順に200件だけ表示しています（全{totalShots}件）。",
                              $" Showing the newest 200 of {totalShots}.");
            ToolboxUi.ShowList(
                L("スクリーンショット整理", "Screenshot notes"),
                subtitle,
                () =>
                {
                    var notes = LoadJsonQuiet("screenshot-notes.json");
                    var files = AllScreenshotFiles();
                    if (files.Count == 0)
                        return new List<ToolboxUi.Row>
                        {
                            new ToolboxUi.Row
                            {
                                Title = L("スクリーンショットが見つかりません", "No screenshots found"),
                                Subtitle = L("ゲーム内でスクショを撮ると、ここに出ます。",
                                             "Take a screenshot in game and it will appear here."),
                            },
                        };
                    return files.Take(200).Select(f =>
                    {
                        string note = (string)notes[f] ?? string.Empty;
                        string captured = f;
                        return new ToolboxUi.Row
                        {
                            Title = Path.GetFileName(f),
                            Subtitle = (string.IsNullOrEmpty(note) ? L("メモなし", "no note") : note) +
                                       "  " + SafeFileTime(f),
                            ButtonText = L("メモ編集", "Edit note"),
                            OnButton = () =>
                            {
                                string input = ToolboxUi.Prompt(
                                    L("スクショメモ", "Screenshot note"),
                                    L("ワールド名 / 座標など", "World name / coordinates"),
                                    note);
                                if (input == null) return;
                                var root = LoadJson("screenshot-notes.json");
                                if (string.IsNullOrWhiteSpace(input)) root.Remove(captured);
                                else root[captured] = input.Trim();
                                SaveJson("screenshot-notes.json", root);
                            },
                        };
                    }).ToList();
                });
        }

        private static string SafeFileTime(string path)
        {
            try { return File.GetLastWriteTime(path).ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture); }
            catch { return string.Empty; }
        }

        // ---------------- 11: weekly play-time graph ----------------

        private static void ShowWeeklyGraph()
        {
            var window = MakeWindow(L("プレイ時間の週間グラフ", "Weekly play-time graph"), 640, 520);
            var panel = Root(window);
            // playtime.json holds cumulative totals + last-played only (no
            // per-day history), so attribute each installation's total to
            // its last-played day and say so honestly. If a future version
            // writes a "daily" object, prefer it.
            var daily = new Dictionary<DateTime, long>();
            long totalSeconds = 0;
            var root = LoadJsonQuiet("playtime.json");
            var dailyObj = root["daily"] as JObject;
            if (dailyObj != null)
            {
                foreach (var prop in dailyObj.Properties())
                    if (DateTime.TryParse(prop.Name, CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var day))
                        daily[day.Date] = Math.Max(0, (long?)prop.Value ?? 0);
            }
            var entries = root["entries"] as JArray ?? root["Entries"] as JArray;
            if (entries == null && root.Type == JTokenType.Object)
            {
                // PlayTimeTracker may store a bare array in some builds.
                try
                {
                    string path = Path.Combine(DataDir, "playtime.json");
                    if (File.Exists(path))
                        entries = JToken.Parse(File.ReadAllText(path)) as JArray;
                }
                catch { }
            }
            if (entries != null)
            {
                foreach (var token in entries.OfType<JObject>())
                {
                    long seconds = Math.Max(0,
                        (long?)token["TotalSeconds"] ?? (long?)token["totalSeconds"] ?? 0);
                    totalSeconds += seconds;
                    if (dailyObj == null)
                    {
                        var last = (DateTime?)token["LastPlayed"] ?? (DateTime?)token["lastPlayed"];
                        if (last.HasValue)
                        {
                            var day = last.Value.Date;
                            daily[day] = (daily.TryGetValue(day, out var cur) ? cur : 0) + seconds;
                        }
                    }
                }
            }
            // Daily-only records must not report a zero total.
            totalSeconds = Math.Max(totalSeconds, daily.Values.Sum());
            if (totalSeconds == 0 && daily.Count == 0)
            {
                panel.Children.Add(ToolboxUi.Label(
                    L("プレイ時間の記録がまだありません。プレイ時間記録が有効な状態で遊ぶと、ここに表示されます。",
                      "No play-time records yet. Play with play-time tracking on and it will show here.")));
                window.ShowDialog();
                return;
            }
            panel.Children.Add(ToolboxUi.Label(
                L($"累計プレイ時間: {FormatDuration(totalSeconds)}", $"Total play time: {FormatDuration(totalSeconds)}"),
                15, bold: true));
            if (dailyObj == null)
                panel.Children.Add(ToolboxUi.Label(
                    L("注意: 記録は累計＋最終プレイ日のみのため、各起動構成の累計を最終プレイ日に寄せて表示しています（日別の実測ではありません）。",
                      "Note: records hold totals + last-played day only, so each total is attributed to its last-played day (not true daily data)."),
                    12, brush: ToolboxUi.MutedBrush));
            var today = DateTime.Today;
            long max = 1;
            for (int i = 6; i >= 0; i--)
                if (daily.TryGetValue(today.AddDays(-i), out var v)) max = Math.Max(max, v);
            for (int i = 6; i >= 0; i--)
            {
                var day = today.AddDays(-i);
                long seconds = daily.TryGetValue(day, out var v) ? v : 0;
                var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
                var dayLabel = ToolboxUi.Label(
                    day.ToString("MM/dd (ddd)", CultureInfo.CurrentCulture), 12);
                Grid.SetColumn(dayLabel, 0);
                grid.Children.Add(dayLabel);
                var barHost = new Grid();
                var bar = new Border
                {
                    Background = ToolboxUi.AccentBrush,
                    Height = 16,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    CornerRadius = new CornerRadius(2),
                };
                barHost.Children.Add(bar);
                barHost.SizeChanged += (s, e) =>
                    bar.Width = Math.Max(0, barHost.ActualWidth * seconds / max);
                Grid.SetColumn(barHost, 1);
                grid.Children.Add(barHost);
                var valueLabel = ToolboxUi.Label(FormatDuration(seconds), 12);
                Grid.SetColumn(valueLabel, 2);
                grid.Children.Add(valueLabel);
                panel.Children.Add(grid);
            }
            window.ShowDialog();
        }

        private static string FormatDuration(long seconds)
        {
            if (seconds < 60) return seconds + L("秒", "s");
            if (seconds < 3600) return (seconds / 60) + L("分", "m");
            return L($"{seconds / 3600}時間{seconds % 3600 / 60}分",
                     $"{seconds / 3600}h {seconds % 3600 / 60}m");
        }
    }
}
