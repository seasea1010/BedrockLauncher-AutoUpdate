using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BedrockLauncher.Classes;
using BedrockLauncher.Pages.Toolbox;
using BedrockLauncher.Properties;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json.Linq;
using Forms = System.Windows.Forms;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Toolbox features set 3: startup behaviour, tray, appearance, backup
    /// limits, cache, process monitor and play history.
    ///
    /// Registration: entries are collected in <see cref="Entries"/> and, when
    /// the toolbox registry exists, forwarded to the assumed API
    ///   BedrockLauncher.Pages.Toolbox.ToolboxRegistry.Register(
    ///       string category, string name, string description, Action action)
    /// via reflection, so this file compiles whether or not the registry has
    /// landed yet. The main side can also call <see cref="RegisterAll"/>
    /// directly and read <see cref="Entries"/>.
    /// </summary>
    public static class ToolboxFeatures3
    {
        public sealed class Entry
        {
            public string Category;
            public string CategoryEn;
            public string Name;
            public string NameEn;
            public string Description;
            public string DescriptionEn;
            public Action Action;
        }

        public static readonly List<Entry> Entries = new List<Entry>();
        private static bool _registered;
        private static bool _startupDone;
        private static Forms.NotifyIcon _trayIcon;
        private static DispatcherTimer _gameWatcher;
        private static bool _gameWasRunning;
        private static Window _hookedWindow;
        private static bool _hiddenToTray;

        private static bool Ja => ExtraL10n.Ja;
        private static string L(string ja, string en) => Ja ? ja : en;
        private static LauncherSettings S => LauncherSettings.Default;

        [ModuleInitializer]
        internal static void Init()
        {
            try { RegisterAll(); } catch (Exception ex) { Trace.WriteLine("ToolboxFeatures3 register failed: " + ex); }
            // Module initializers run before the WPF Application exists, so
            // wait for it on a background thread, then apply startup options.
            var thread = new Thread(() =>
            {
                for (int i = 0; i < 600; i++)
                {
                    var app = Application.Current;
                    if (app != null)
                    {
                        try
                        {
                            if (!app.Dispatcher.HasShutdownStarted)
                                app.Dispatcher.BeginInvoke(new Action(OnAppReady));
                        }
                        catch { /* shutting down */ }
                        return;
                    }
                    Thread.Sleep(100);
                }
            })
            { IsBackground = true, Name = "ToolboxFeatures3-Startup" };
            thread.Start();
        }

        public static void RegisterAll()
        {
            if (_registered) return;
            _registered = true;
            // Register bilingually: the old single-language registration
            // froze these entries in whatever language the OS reported at
            // module-init time, ignoring the in-app language choice.
            var cat = ("起動・表示", "Startup & display");
            var cat2 = ("バックアップ・監視", "Backup & monitor");

            Add(cat, "最後の起動構成を自動選択", "Auto-select last installation", "起動時に最後に遊んだ起動構成を選ぶ", "Select the most recently played installation on startup",
                () => ShowToggle(L("最後の起動構成を自動選択", "Auto-select last installation"),
                    () => S.RestoreLastInstallation,
                    v => { S.RestoreLastInstallation = v; S.Save(); if (v) ApplyRestoreLastInstallation(showResult: true); }));
            Add(cat, "起動時自動プレイ", "Auto-play on startup", "起動後にカウントダウンして自動でプレイ（キャンセル可）", "Play automatically after a cancellable countdown",
                () => ShowToggle(L("起動時自動プレイ", "Auto-play on startup"),
                    () => S.AutoPlayOnStartup,
                    v => { S.AutoPlayOnStartup = v; S.Save(); }));
            Add(cat, "ゲーム起動時に最小化", "Minimize on game start", "Minecraftが起動したらランチャーを最小化", "Minimize the launcher when Minecraft starts",
                () => ShowToggle(L("ゲーム起動時に最小化", "Minimize on game start"),
                    () => S.MinimizeOnGameStart, v => { S.MinimizeOnGameStart = v; S.Save(); }));
            Add(cat, "ゲーム終了時に前面へ", "Restore on game exit", "Minecraftが終了したらランチャーを前面に出す", "Bring the launcher to front when Minecraft exits",
                () => ShowToggle(L("ゲーム終了時に前面へ", "Restore on game exit"),
                    () => S.RestoreOnGameExit, v => { S.RestoreOnGameExit = v; S.Save(); }));
            Add(cat, "トレイ常駐", "Tray resident", "最小化でタスクトレイに入る。ダブルクリックで復帰", "Minimize to the system tray; double-click to restore",
                () => ShowToggle(L("トレイ常駐", "Tray resident"),
                    () => S.TrayResident,
                    v => { S.TrayResident = v; S.Save(); ApplyTray(); }));
            Add(cat, "起動時最小化", "Start minimized", "ランチャーを最小化した状態で起動", "Start the launcher minimized",
                () => ShowToggle(L("起動時最小化", "Start minimized"),
                    () => S.StartMinimized, v => { S.StartMinimized = v; S.Save(); }));
            Add(cat, "アニメーション無効化", "Disable animations", "ページ遷移アニメーションを切る", "Turn off page transition animations",
                () => ShowToggle(L("アニメーション無効化", "Disable animations"),
                    () => S.DisableAnimations,
                    v => { S.DisableAnimations = v; S.AnimatePageTransitions = !v; S.Save(); }));
            Add(cat, "フォントサイズ", "Font size", "小 / 標準 / 大", "Small / standard / large",
                () => ShowChoice(L("フォントサイズ", "Font size"),
                    new[] { L("小", "Small"), L("標準", "Standard"), L("大", "Large") },
                    S.FontSizeMode,
                    i => { S.FontSizeMode = i; S.Save(); ApplyFontSize(); }));
            Add(cat, "コンパクト表示", "Compact display", "画面全体を少し縮小して表示", "Scale the whole UI down slightly",
                () => ShowToggle(L("コンパクト表示", "Compact display"),
                    () => S.CompactDisplay,
                    v => { S.CompactDisplay = v; S.Save(); ApplyCompact(); }));
            Add(cat, "背景画像カスタム", "Custom background", "プレイ画面の背景画像を選ぶ", "Choose the play screen background image",
                ChooseBackground);
            Add(cat, "起動音", "Startup sound", "起動時の音のON/OFFと種類", "Startup sound on/off and kind",
                ShowStartupSound);
            Add(cat2, "自動バックアップ世代数", "Auto-backup generations", "プレイ前自動バックアップを何世代残すか（1〜10）", "How many pre-play backups to keep (1-10)",
                () => ShowNumber(L("自動バックアップ世代数", "Auto-backup generations"),
                    L("1〜10。プレイ前自動バックアップ自体は既定OFFのままです。", "1-10. The pre-play backup itself stays off by default."),
                    S.AutoBackupGenerations, 1, 10,
                    v => { S.AutoBackupGenerations = v; S.Save(); }));
            Add(cat2, "バックアップ容量上限", "Backup size cap", "自動バックアップの合計容量と上限（MB、0=無制限）", "Auto-backup total size and cap (MB, 0 = unlimited)",
                ShowBackupSize);
            Add(cat2, "キャッシュ自動クリア", "Auto-clear old cache", "起動時に30日より古いアイコンキャッシュ等を消す", "Delete icon cache etc. older than 30 days on startup",
                () => ShowToggle(L("キャッシュ自動クリア", "Auto-clear old cache"),
                    () => S.AutoClearOldCache,
                    v => { S.AutoClearOldCache = v; S.Save(); if (v) ClearOldCache(showResult: true); }));
            Add(cat2, "Minecraftプロセス監視", "Minecraft process monitor", "実行中ならCPU/メモリを表示", "Show CPU/memory while Minecraft is running",
                ShowProcessMonitor);
            Add(cat2, "プレイ履歴", "Play history", "いつ何を遊んだかの一覧", "When you played what",
                ShowPlayHistory);

            ForwardToRegistry();
        }

        private static void Add((string Ja, string En) category,
                                string nameJa, string nameEn,
                                string descriptionJa, string descriptionEn,
                                Action action) =>
            Entries.Add(new Entry
            {
                Category = category.Ja, CategoryEn = category.En,
                Name = nameJa, NameEn = nameEn,
                Description = descriptionJa, DescriptionEn = descriptionEn,
                Action = action,
            });

        private static void ForwardToRegistry()
        {
            foreach (var e in Entries)
                ToolboxRegistry.Register(e.Category, e.CategoryEn,
                    e.Name, e.NameEn, e.Description, e.DescriptionEn, e.Action);
        }

        // ---------------- startup ----------------

        private static void OnAppReady()
        {
            if (_startupDone) return;
            _startupDone = true;
            try
            {
                StartGameWatcher();
                if (S.DisableAnimations) S.AnimatePageTransitions = false;
                if (S.StartupSoundEnabled) PlayStartupSound();
                if (S.AutoClearOldCache)
                    Task.Run(() => ClearOldCache(showResult: false));

                // Application.Current can exist before MainWindow is
                // created/loaded, and config/versions load asynchronously
                // after the waiting dialog. Retry until both are ready:
                // applying font/compact/tray once against a null window
                // silently lost those settings for the whole session, and
                // StartMinimized was gated on having an installation.
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                int tries = 0;
                bool windowApplied = false, minimized = false, configApplied = false;
                timer.Tick += (s, e) =>
                {
                    tries++;
                    bool windowReady = MainWin != null && MainWin.IsLoaded;
                    if (windowReady && !windowApplied)
                    {
                        windowApplied = true;
                        HookMainWindow();
                        ApplyFontSize();
                        ApplyCompact();
                        ApplyTray();
                    }
                    if (windowReady && !minimized)
                    {
                        minimized = true;
                        if (S.StartMinimized) MinimizeMainWindow();
                    }
                    bool ready = MainDataModel.Default.Config?.CurrentProfile != null
                                 && MainDataModel.Default.Config.CurrentInstallation != null;
                    if (ready && windowReady && !configApplied)
                    {
                        configApplied = true;
                        if (S.RestoreLastInstallation) ApplyRestoreLastInstallation(showResult: false);
                        if (S.AutoPlayOnStartup) StartAutoPlayCountdown();
                    }
                    if ((windowApplied && configApplied) || tries >= 30)
                        timer.Stop();
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ToolboxFeatures3 startup failed: " + ex);
            }
        }

        private static Window MainWin => Application.Current?.MainWindow;

        private static void HookMainWindow()
        {
            var win = MainWin;
            if (win == null || ReferenceEquals(win, _hookedWindow)) return;
            _hookedWindow = win;
            win.StateChanged += (s, e) =>
            {
                if (S.TrayResident && win.WindowState == WindowState.Minimized)
                {
                    _hiddenToTray = true;
                    win.Hide();
                    _trayIcon?.ShowBalloonTip(2000, "BedrockLauncher",
                        L("トレイに常駐しています。ダブルクリックで開きます。",
                          "Running in the tray. Double-click to open."),
                        Forms.ToolTipIcon.Info);
                }
            };
            win.Closed += (s, e) => { try { _trayIcon?.Dispose(); } catch { } };
        }

        private static void MinimizeMainWindow()
        {
            var win = MainWin;
            if (win == null) return;
            win.WindowState = WindowState.Minimized;
            if (S.TrayResident) { _hiddenToTray = true; win.Hide(); }
        }

        private static void RestoreMainWindow()
        {
            var win = MainWin;
            if (win == null) return;
            _hiddenToTray = false;
            win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
            win.Topmost = true;
            win.Topmost = false;
            win.Focus();
        }

        // ---------------- 1: restore last installation ----------------

        private static void ApplyRestoreLastInstallation(bool showResult)
        {
            try
            {
                var config = MainDataModel.Default.Config;
                var profile = config?.CurrentProfile;
                var installations = profile?.Installations;
                if (installations == null || installations.Count == 0)
                {
                    if (showResult) Info(L("起動構成がまだありません。", "No installations yet."));
                    return;
                }
                var last = installations
                    .Where(i => i.LastPlayed != default(DateTime))
                    .OrderByDescending(i => i.LastPlayed)
                    .FirstOrDefault() ?? config.CurrentInstallation ?? installations[0];
                config.CurrentInstallationUUID = last.InstallationUUID;
                S.CurrentInstallationUUID = last.InstallationUUID;
                S.Save();
                if (showResult)
                    Info(string.Format(L("「{0}」を選択しました。", "Selected \"{0}\"."), last.DisplayName_Full));
            }
            catch (Exception ex)
            {
                if (showResult) Error(ex);
                else Trace.WriteLine("RestoreLastInstallation failed: " + ex);
            }
        }

        // ---------------- 2: auto-play ----------------

        private static void StartAutoPlayCountdown()
        {
            var config = MainDataModel.Default.Config;
            var profile = config?.CurrentProfile;
            var installation = config?.CurrentInstallation;
            if (profile == null || installation == null || installation.Version == null)
            {
                Info(L("自動プレイ: 遊べる起動構成が選ばれていないので中止しました。",
                       "Auto-play cancelled: no playable installation is selected."));
                return;
            }
            var running = GameProcesses();
            bool alreadyRunning = running.Length > 0;
            foreach (var proc in running) proc.Dispose();
            if (alreadyRunning)
            {
                Info(L("自動プレイ: Minecraftが既に起動しているので中止しました。",
                       "Auto-play cancelled: Minecraft is already running."));
                return;
            }
            int remaining = 5;
            var label = new TextBlock { FontSize = 15, TextWrapping = TextWrapping.Wrap };
            var win = MakeDialog(L("起動時自動プレイ", "Auto-play on startup"), label,
                (L("今すぐプレイ", "Play now"), () => { }),
                (L("キャンセル", "Cancel"), () => { }));
            bool cancelled = false, launched = false;
            var buttons = ((StackPanel)((Grid)win.Content).Children[1]).Children.OfType<Button>().ToList();
            void Update() => label.Text = string.Format(
                L("「{0}」を {1} 秒後に自動でプレイします。", "Playing \"{0}\" automatically in {1} seconds."),
                installation.DisplayName_Full, remaining);
            Update();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            void Launch()
            {
                if (launched || cancelled) return;
                launched = true;
                timer.Stop();
                win.Close();
                try
                {
                    MainDataModel.Default.Play(profile, installation, S.KeepLauncherOpen, false);
                }
                catch (Exception ex) { Error(ex); }
            }
            buttons[0].Click += (s, e) => Launch();
            buttons[1].Click += (s, e) => { cancelled = true; timer.Stop(); win.Close(); };
            win.Closed += (s, e) => timer.Stop();
            timer.Tick += (s, e) =>
            {
                remaining--;
                if (remaining <= 0) Launch();
                else Update();
            };
            win.Show();
            timer.Start();
        }

        // ---------------- 3/4/15: game watcher & monitor ----------------

        private static Process[] GameProcesses()
        {
            try { return Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME); }
            catch { return Array.Empty<Process>(); }
        }

        private static void StartGameWatcher()
        {
            if (_gameWatcher != null) return;
            var initial = GameProcesses();
            _gameWasRunning = initial.Length > 0;
            foreach (var proc in initial) proc.Dispose();
            _gameWatcher = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _gameWatcher.Tick += (s, e) =>
            {
                var procs = GameProcesses();
                bool running = procs.Length > 0;
                foreach (var proc in procs) proc.Dispose();
                if (running && !_gameWasRunning && S.MinimizeOnGameStart)
                    MinimizeMainWindow();
                if (!running && _gameWasRunning && S.RestoreOnGameExit)
                    RestoreMainWindow();
                _gameWasRunning = running;
            };
            _gameWatcher.Start();
        }

        private static async void ShowProcessMonitor()
        {
            var label = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Text = L("確認中…", "Checking…") };
            var win = MakeDialog(L("Minecraftプロセス監視", "Minecraft process monitor"), label,
                (L("更新", "Refresh"), () => { }),
                (L("閉じる", "Close"), () => { }));
            var buttons = ((StackPanel)((Grid)win.Content).Children[1]).Children.OfType<Button>().ToList();
            buttons[1].Click += (s, e) => win.Close();
            async Task Refresh()
            {
                buttons[0].IsEnabled = false;
                try
                {
                    label.Text = await Task.Run(() =>
                    {
                        var procs = GameProcesses();
                        if (procs.Length == 0)
                            return L("Minecraftは実行されていません。", "Minecraft is not running.");
                        var lines = new List<string>();
                        foreach (var p in procs)
                        {
                            try
                            {
                                var cpu1 = p.TotalProcessorTime;
                                var t1 = DateTime.UtcNow;
                                Thread.Sleep(500);
                                p.Refresh();
                                double cpu = (p.TotalProcessorTime - cpu1).TotalMilliseconds
                                             / (DateTime.UtcNow - t1).TotalMilliseconds
                                             / Environment.ProcessorCount * 100.0;
                                lines.Add(string.Format(
                                    L("{0} (PID {1})\nCPU: {2:F1}% / メモリ: {3:F0} MB / 起動: {4}",
                                      "{0} (PID {1})\nCPU: {2:F1}% / Memory: {3:F0} MB / Started: {4}"),
                                    p.ProcessName, p.Id, cpu,
                                    p.WorkingSet64 / 1024.0 / 1024.0,
                                    p.StartTime.ToString("yyyy-MM-dd HH:mm:ss")));
                            }
                            catch (Exception ex)
                            {
                                lines.Add(p.ProcessName + ": " + ex.Message);
                            }
                        }
                        foreach (var proc in procs) proc.Dispose();
                        return string.Join("\n\n", lines);
                    });
                }
                catch (Exception ex) { label.Text = ex.Message; }
                finally { buttons[0].IsEnabled = true; }
            }
            buttons[0].Click += async (s, e) => await Refresh();
            win.Show();
            await Refresh();
        }

        // ---------------- 5: tray ----------------

        private static void ApplyTray()
        {
            try
            {
                if (!S.TrayResident)
                {
                    if (_trayIcon != null)
                    {
                        _trayIcon.ContextMenuStrip?.Dispose();
                        _trayIcon.Dispose();
                        _trayIcon = null;
                    }
                    // Never leave the window hidden with no way back,
                    // but do not resurrect a window hidden for another
                    // reason (e.g. while the game is running).
                    if (_hiddenToTray && MainWin != null && !MainWin.IsVisible)
                        RestoreMainWindow();
                    return;
                }
                HookMainWindow();
                if (_trayIcon != null) return;
                var icon = System.Drawing.SystemIcons.Application;
                try
                {
                    string exe = Process.GetCurrentProcess().MainModule?.FileName;
                    if (!string.IsNullOrEmpty(exe))
                        icon = System.Drawing.Icon.ExtractAssociatedIcon(exe) ?? icon;
                }
                catch { }
                _trayIcon = new Forms.NotifyIcon
                {
                    Icon = icon,
                    Text = "BedrockLauncher",
                    Visible = true,
                };
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add(L("開く", "Open"), null, (s, e) =>
                    Application.Current?.Dispatcher.BeginInvoke(new Action(RestoreMainWindow)));
                menu.Items.Add(L("プレイ", "Play"), null, (s, e) =>
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var config = MainDataModel.Default.Config;
                        if (config?.CurrentProfile != null && config.CurrentInstallation?.Version != null)
                            MainDataModel.Default.Play(config.CurrentProfile, config.CurrentInstallation,
                                S.KeepLauncherOpen, false);
                        else
                            Info(L("遊べる起動構成が選ばれていません。", "No playable installation is selected."));
                    })));
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add(L("終了", "Exit"), null, (s, e) =>
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { _trayIcon?.Dispose(); } catch { }
                        Application.Current?.Shutdown();
                    })));
                _trayIcon.ContextMenuStrip = menu;
                _trayIcon.DoubleClick += (s, e) =>
                    Application.Current?.Dispatcher.BeginInvoke(new Action(RestoreMainWindow));
            }
            catch (Exception ex) { Error(ex); }
        }

        // ---------------- 8/9: font size & compact ----------------

        private static void ApplyFontSize()
        {
            var win = MainWin;
            if (win == null) return;
            win.FontSize = S.FontSizeMode == 0 ? 12 : S.FontSizeMode == 2 ? 16 : 14;
        }

        private static void ApplyCompact()
        {
            // Compact and text scale share the same LayoutTransform;
            // applying compact alone wiped the text scale (and vice
            // versa). The combined calculation lives in TF6.
            ToolboxFeatures6.ApplyTextScale();
        }

        // ---------------- 10: custom background ----------------

        private static void ChooseBackground()
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = L("画像|*.png;*.jpg;*.jpeg;*.bmp", "Images|*.png;*.jpg;*.jpeg;*.bmp"),
                    Title = L("背景画像を選ぶ", "Choose background image"),
                };
                if (dialog.ShowDialog() != true) return;

                string dataDir = Path.Combine(
                    MainDataModel.Default.FilePaths.ExecutableDataDirectory, "background");
                Directory.CreateDirectory(dataDir);
                string fileName = "custom" + Path.GetExtension(dialog.FileName).ToLowerInvariant();
                string saved = Path.Combine(dataDir, fileName);
                if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(saved),
                        StringComparison.OrdinalIgnoreCase))
                    File.Copy(dialog.FileName, saved, overwrite: true);

                // The play screen reads custom themes from the themes folder
                // with the "[+] " prefix (PlayScreenPage.Grid_Loaded), so put
                // a copy there and point CurrentTheme at it.
                string themesDir = MainDataModel.Default.FilePaths.ThemesFolder;
                Directory.CreateDirectory(themesDir);
                string themeCopy = Path.Combine(themesDir, fileName);
                if (!string.Equals(Path.GetFullPath(saved), Path.GetFullPath(themeCopy),
                        StringComparison.OrdinalIgnoreCase))
                    File.Copy(saved, themeCopy, overwrite: true);
                S.CustomBackgroundPath = saved;
                S.CurrentTheme = Constants.ThemesCustomPrefix + fileName;
                S.Save();
                Info(L("背景画像を設定しました。プレイ画面を開き直すと反映されます。",
                       "Background set. Reopen the play screen to see it."));
            }
            catch (Exception ex) { Error(ex); }
        }

        // ---------------- 11: startup sound ----------------

        private static void ShowStartupSound()
        {
            var panel = new StackPanel();
            var check = new CheckBox
            {
                Content = L("起動音を鳴らす", "Play a startup sound"),
                IsChecked = S.StartupSoundEnabled,
                Margin = new Thickness(0, 0, 0, 10),
                FontSize = 14,
                Foreground = Brushes.White,
            };
            panel.Children.Add(check);
            var kinds = new[]
            {
                L("ビープ", "Beep"), L("システム音（情報）", "System asterisk"),
                L("システム音（警告）", "System exclamation"), L("メロディ", "Melody"),
            };
            var radios = new List<RadioButton>();
            for (int i = 0; i < kinds.Length; i++)
            {
                var radio = new RadioButton
                {
                    Content = kinds[i],
                    IsChecked = (S.StartupSoundKind >= 0 &&
                                 S.StartupSoundKind < kinds.Length
                                     ? S.StartupSoundKind : 0) == i,
                    Margin = new Thickness(0, 2, 0, 2),
                    FontSize = 14,
                    Foreground = Brushes.White,
                };
                radios.Add(radio);
                panel.Children.Add(radio);
            }
            var win = MakeDialog(L("起動音", "Startup sound"), panel,
                (L("試聴", "Preview"), () => { }),
                (L("保存", "Save"), () => { }),
                (L("キャンセル", "Cancel"), () => { }));
            var buttons = ((StackPanel)((Grid)win.Content).Children[1]).Children.OfType<Button>().ToList();
            buttons[0].Click += (s, e) =>
                PlaySoundKind(radios.FindIndex(r => r.IsChecked == true));
            buttons[1].Click += (s, e) =>
            {
                S.StartupSoundEnabled = check.IsChecked == true;
                int kind = radios.FindIndex(r => r.IsChecked == true);
                S.StartupSoundKind = kind < 0 ? 0 : kind;
                S.Save();
                win.Close();
            };
            buttons[2].Click += (s, e) => win.Close();
            win.ShowDialog();
        }

        private static void PlayStartupSound() => PlaySoundKind(S.StartupSoundKind);

        private static void PlaySoundKind(int kind)
        {
            Task.Run(() =>
            {
                try
                {
                    switch (kind)
                    {
                        case 1: System.Media.SystemSounds.Asterisk.Play(); break;
                        case 2: System.Media.SystemSounds.Exclamation.Play(); break;
                        case 3:
                            foreach (int freq in new[] { 523, 659, 784, 1047 })
                                Console.Beep(freq, 140);
                            break;
                        default: Console.Beep(880, 160); break;
                    }
                }
                catch (Exception ex) { Trace.WriteLine("Startup sound failed: " + ex.Message); }
            });
        }

        // ---------------- 13: backup size ----------------

        private static string AutoBackupFolder => Path.Combine(
            MainDataModel.Default.FilePaths.CurrentLocation, "backups", "auto");

        private static long DirectorySize(string path)
        {
            if (!Directory.Exists(path)) return 0;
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
                        catch { }
                    }
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                            stack.Push(sub);
                        }
                        catch { }
                    }
                }
                catch { /* unreadable subtree: report what we could measure */ }
            }
            return total;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024 / 1024).ToString("F2") + " GB";
            if (bytes >= 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("F1") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            return bytes + " B";
        }

        private static void ShowBackupSize()
        {
            try
            {
                long size = DirectorySize(AutoBackupFolder);
                int count = 0;
                if (Directory.Exists(AutoBackupFolder))
                {
                    try
                    {
                        count = Directory.GetFiles(AutoBackupFolder, "*.zip",
                            SearchOption.AllDirectories).Length;
                    }
                    catch { count = Directory.GetFiles(AutoBackupFolder, "*.zip").Length; }
                }
                ShowNumber(
                    L("バックアップ容量上限", "Backup size cap"),
                    string.Format(
                        L("現在の自動バックアップ: {0}（{1} 件）\n上限をMBで入力（0=無制限）。上限を超えた分は次回バックアップ時に古いものから整理する想定です。",
                          "Current auto-backups: {0} ({1} files)\nEnter the cap in MB (0 = unlimited)."),
                        FormatSize(size), count),
                    S.AutoBackupMaxSizeMB, 0, 102400,
                    v => { S.AutoBackupMaxSizeMB = v; S.Save(); });
            }
            catch (Exception ex) { Error(ex); }
        }

        // ---------------- 14: cache clear ----------------

        private static void ClearOldCache(bool showResult)
        {
            int deleted = 0;
            long freed = 0;
            var errors = new List<string>();
            try
            {
                var cutoff = DateTime.Now.AddDays(-30);
                var targets = new List<string>();
                string iconCache = MainDataModel.Default.FilePaths.GetCacheFolderPath();
                // Custom installation icons live in the cache folder; never
                // delete ones still referenced, however old they are.
                var referencedIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var profiles = MainDataModel.Default.Config?.profiles;
                    if (profiles != null)
                        foreach (var profile in profiles.Values)
                            if (profile?.Installations != null)
                                foreach (var inst in profile.Installations)
                                    if (inst != null && inst.IsCustomIcon &&
                                        !string.IsNullOrEmpty(inst.IconPath))
                                        referencedIcons.Add(Path.GetFullPath(
                                            Path.Combine(iconCache, inst.IconPath)));
                }
                catch { /* if unsure, the age check still applies */ }
                // At startup this can run before profiles are loaded;
                // with no referenced-icon knowledge, deleting "old"
                // icons would delete custom icons still in use.
                bool configLoaded = MainDataModel.Default.Config?.profiles != null &&
                                    MainDataModel.Default.Config.profiles.Count > 0;
                if (configLoaded && Directory.Exists(iconCache))
                {
                    try
                    {
                        targets.AddRange(Directory.EnumerateFiles(iconCache, "*", SearchOption.AllDirectories)
                            .Where(f => !referencedIcons.Contains(Path.GetFullPath(f))));
                    }
                    catch (Exception ex) { errors.Add(iconCache + ": " + ex.Message); }
                }
                string versions = MainDataModel.Default.FilePaths.VersionsFolder;
                if (Directory.Exists(versions))
                {
                    // Quarantined packages live inside version folders
                    // (<package>.rejected-<stamp>), not at the top level.
                    try
                    {
                        targets.AddRange(Directory.EnumerateFiles(
                            versions, "*.rejected-*", SearchOption.AllDirectories));
                    }
                    catch (Exception ex) { errors.Add(versions + ": " + ex.Message); }
                }
                foreach (string file in targets)
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (info.LastWriteTime >= cutoff) continue;
                        long len = info.Length;
                        info.Delete();
                        deleted++;
                        freed += len;
                    }
                    catch (Exception ex) { errors.Add(Path.GetFileName(file) + ": " + ex.Message); }
                }
                string message = string.Format(
                    L("古いキャッシュを {0} 件（{1}）削除しました。", "Deleted {0} old cache file(s) ({1})."),
                    deleted, FormatSize(freed));
                if (errors.Count > 0)
                    message += "\n" + string.Format(L("{0} 件は削除できませんでした。", "{0} file(s) could not be deleted."), errors.Count);
                Trace.WriteLine("ToolboxFeatures3 cache clear: " + message);
                if (showResult)
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => Info(message)));
            }
            catch (Exception ex)
            {
                if (showResult)
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => Error(ex)));
                else Trace.WriteLine("Cache clear failed: " + ex);
            }
        }

        // ---------------- 16: play history ----------------

        private static void ShowPlayHistory()
        {
            try
            {
                var lines = new List<string>();
                string[] candidates =
                {
                    Path.Combine(MainDataModel.Default.FilePaths.ExecutableDataDirectory, "playtime.json"),
                    Path.Combine(MainDataModel.Default.FilePaths.CurrentLocation, "playtime.json"),
                };
                string found = candidates.FirstOrDefault(File.Exists);
                if (found != null)
                {
                    var root = JToken.Parse(File.ReadAllText(found));
                    CollectHistory(root, lines);
                }
                if (lines.Count == 0)
                {
                    // Fall back to each installation's last-played stamp.
                    var profile = MainDataModel.Default.Config?.CurrentProfile;
                    if (profile?.Installations != null)
                    {
                        foreach (var i in profile.Installations
                                     .Where(x => x.LastPlayed != default(DateTime))
                                     .OrderByDescending(x => x.LastPlayed))
                            lines.Add(string.Format("{0}  {1}",
                                i.LastPlayed.ToString("yyyy-MM-dd HH:mm"), i.DisplayName_Full));
                    }
                }
                lines.Sort((a, b) => string.Compare(b, a, StringComparison.Ordinal));
                string text = lines.Count > 0
                    ? string.Join("\n", lines.Take(100))
                    : L("プレイ履歴はまだありません。", "No play history yet.");
                var box = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontSize = 13,
                    MinHeight = 200,
                };
                var win = MakeDialog(L("プレイ履歴", "Play history"), box,
                    (L("閉じる", "Close"), () => { }));
                var buttons = ((StackPanel)((Grid)win.Content).Children[1]).Children.OfType<Button>().ToList();
                buttons[0].Click += (s, e) => win.Close();
                win.ShowDialog();
            }
            catch (Exception ex) { Error(ex); }
        }

        private static void CollectHistory(JToken token, List<string> lines)
        {
            // Accept several plausible shapes from the playtime recorder:
            // arrays of {name/installation, startedAt/date, seconds/duration},
            // or objects keyed by installation name.
            if (token is JArray array)
            {
                foreach (var item in array) CollectHistory(item, lines);
            }
            else if (token is JObject obj)
            {
                string name = (string)(obj["name"] ?? obj["installation"] ?? obj["installationName"] ?? obj["displayName"]);
                string when = (string)(obj["startedAt"] ?? obj["date"] ?? obj["lastPlayed"] ?? obj["time"]);
                var seconds = obj["seconds"] ?? obj["durationSeconds"] ?? obj["totalSeconds"];
                if (name != null || when != null)
                {
                    string whenText = when ?? "";
                    if (DateTime.TryParse(whenText, CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var parsedWhen))
                        whenText = parsedWhen.ToString("yyyy-MM-dd HH:mm",
                            CultureInfo.InvariantCulture);
                    string line = (whenText + "  " + (name ?? "")).Trim();
                    if (seconds != null && double.TryParse(seconds.ToString(), out double sec))
                        line += string.Format(L("（{0:F0} 分）", " ({0:F0} min)"), sec / 60.0);
                    lines.Add(line);
                }
                else
                {
                    foreach (var prop in obj.Properties())
                    {
                        if (prop.Value is JObject || prop.Value is JArray)
                        {
                            int before = lines.Count;
                            CollectHistory(prop.Value, lines);
                            if (lines.Count == before) lines.Add(prop.Name);
                        }
                    }
                }
            }
        }

        // ---------------- small dialog helpers ----------------

        private static Window MakeDialog(string title, UIElement body,
            params (string text, Action onClick)[] buttons)
        {
            var grid = new Grid { Margin = new Thickness(16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(body, 0);
            grid.Children.Add(body);
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0),
            };
            for (int i = 0; i < buttons.Length; i++)
            {
                row.Children.Add(new Button
                {
                    Content = buttons[i].text,
                    MinWidth = 90,
                    Margin = new Thickness(8, 0, 0, 0),
                    Padding = new Thickness(10, 5, 10, 5),
                    // Enter = first button, Esc = last (cancel/close):
                    // keyboard users previously got no reaction from
                    // either key in these dialogs.
                    IsDefault = i == 0,
                    IsCancel = buttons.Length > 1 && i == buttons.Length - 1,
                });
            }
            Grid.SetRow(row, 1);
            grid.Children.Add(row);
            var win = new Window
            {
                Title = title,
                Content = grid,
                Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
                Foreground = Brushes.White,
            };
            if (MainWin != null && MainWin.IsVisible) win.Owner = MainWin;
            return win;
        }

        private static void ShowToggle(string title, Func<bool> get, Action<bool> set)
        {
            try
            {
                var check = new CheckBox
                {
                    Content = title,
                    IsChecked = get(),
                    FontSize = 15,
                    Foreground = Brushes.White,
                };
                var win = MakeDialog(title, check,
                    (L("保存", "Save"), () => { }),
                    (L("キャンセル", "Cancel"), () => { }));
                var buttons = ((StackPanel)((Grid)win.Content).Children[1]).Children.OfType<Button>().ToList();
                buttons[0].Click += (s, e) =>
                {
                    try { set(check.IsChecked == true); win.Close(); }
                    catch (Exception ex) { Error(ex); }
                };
                buttons[1].Click += (s, e) => win.Close();
                win.ShowDialog();
            }
            catch (Exception ex) { Error(ex); }
        }

        private static void ShowChoice(string title, string[] options, int current, Action<int> set)
        {
            try
            {
                var panel = new StackPanel();
                var radios = new List<RadioButton>();
                int selected = current >= 0 && current < options.Length
                    ? current : Math.Min(1, options.Length - 1);
                for (int i = 0; i < options.Length; i++)
                {
                    var radio = new RadioButton
                    {
                        Content = options[i],
                        IsChecked = i == selected,
                        FontSize = 15,
                        Foreground = Brushes.White,
                        Margin = new Thickness(0, 3, 0, 3),
                    };
                    radios.Add(radio);
                    panel.Children.Add(radio);
                }
                var win = MakeDialog(title, panel,
                    (L("保存", "Save"), () => { }),
                    (L("キャンセル", "Cancel"), () => { }));
                var buttons = ((StackPanel)((Grid)win.Content).Children[1]).Children.OfType<Button>().ToList();
                buttons[0].Click += (s, e) =>
                {
                    try
                    {
                        int index = radios.FindIndex(r => r.IsChecked == true);
                        if (index < 0)
                        {
                            Info(L("項目を選んでください。", "Select an item first."));
                            return;
                        }
                        set(index);
                        win.Close();
                    }
                    catch (Exception ex) { Error(ex); }
                };
                buttons[1].Click += (s, e) => win.Close();
                win.ShowDialog();
            }
            catch (Exception ex) { Error(ex); }
        }

        private static void ShowNumber(string title, string description, int current,
            int min, int max, Action<int> set)
        {
            try
            {
                var panel = new StackPanel();
                panel.Children.Add(new TextBlock
                {
                    Text = description,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Margin = new Thickness(0, 0, 0, 10),
                });
                var box = new TextBox { Text = current.ToString(), FontSize = 15, Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
                panel.Children.Add(box);
                var win = MakeDialog(title, panel,
                    (L("保存", "Save"), () => { }),
                    (L("キャンセル", "Cancel"), () => { }));
                var buttons = ((StackPanel)((Grid)win.Content).Children[1]).Children.OfType<Button>().ToList();
                buttons[0].Click += (s, e) =>
                {
                    if (!int.TryParse(box.Text.Trim(), out int value) || value < min || value > max)
                    {
                        Info(string.Format(L("{0}〜{1} の数字を入れてください。", "Enter a number from {0} to {1}."), min, max));
                        return;
                    }
                    try { set(value); win.Close(); }
                    catch (Exception ex) { Error(ex); }
                };
                buttons[1].Click += (s, e) => win.Close();
                win.ShowDialog();
            }
            catch (Exception ex) { Error(ex); }
        }

        private static void Info(string message) =>
            MessageBox.Show(message, "BedrockLauncher", MessageBoxButton.OK, MessageBoxImage.Information);

        private static void Error(Exception ex) =>
            MessageBox.Show(ex.Message, L("エラー", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
