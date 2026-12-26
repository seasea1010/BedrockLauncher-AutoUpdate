using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BedrockLauncher.Classes;
using BedrockLauncher.Core;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Pages
{
    /// <summary>
    /// Sidebar information panel under the navigation buttons: last played
    /// installation with a quick-play button, total play time, update state,
    /// disk usage, EasterEgg count, rotating tips and a clock. Every row is
    /// isolated: a failure hides that row instead of breaking the sidebar.
    /// Strings are an in-code JA/EN dictionary (language files untouched).
    /// </summary>
    public partial class MainPage
    {
        private static bool SidebarJa =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
        private static string ST(string ja, string en) => SidebarJa ? ja : en;

        private StackPanel _sidebarBody;
        private TextBlock _sbLastPlayed, _sbPlayTime, _sbUpdate, _sbDisk, _sbEggs, _sbTip, _sbClock;
        private Button _sbPlayButton, _sbCollapseButton;
        private BLProfile _sbLastProfile;
        private BLInstallation _sbLastInstallation;
        private int _sbTipIndex = new Random().Next(Tips.Length);
        private bool _sbCollapsed;
        private bool _sbDiskBusy;
        private DispatcherTimer _sbTimer;

        private static string SidebarStatePath =>
            Path.Combine(AppContext.BaseDirectory, "data", "sidebar.json");

        private void InitSidebarPanel()
        {
            try
            {
                _sbCollapsed = LoadSidebarCollapsed();

                var root = new StackPanel { Margin = new Thickness(8, 4, 8, 8) };

                _sbCollapseButton = MakeSidebarButton(
                    _sbCollapsed ? "▸ " + ST("情報", "Info") : "▾ " + ST("情報", "Info"));
                _sbCollapseButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                _sbCollapseButton.Click += (s, e) =>
                {
                    _sbCollapsed = !_sbCollapsed;
                    ApplySidebarCollapsed();
                    SaveSidebarCollapsed();
                };
                root.Children.Add(_sbCollapseButton);

                _sidebarBody = new StackPanel();

                _sbClock = MakeSidebarText(12, true);
                _sidebarBody.Children.Add(_sbClock);

                _sidebarBody.Children.Add(MakeSidebarHeader(ST("最後に遊んだ", "Last played")));
                _sbLastPlayed = MakeSidebarText(11, false);
                _sidebarBody.Children.Add(_sbLastPlayed);
                _sbPlayButton = MakeSidebarButton("▶ " + ST("プレイ", "Play"));
                _sbPlayButton.Background = new SolidColorBrush(Color.FromRgb(0x3C, 0x85, 0x27));
                _sbPlayButton.Click += (s, e) => SidebarQuickPlay();
                _sidebarBody.Children.Add(_sbPlayButton);

                _sbPlayTime = MakeSidebarText(11, false);
                _sidebarBody.Children.Add(_sbPlayTime);

                _sbUpdate = MakeSidebarText(11, false);
                _sbUpdate.Cursor = Cursors.Hand;
                _sbUpdate.ToolTip = ST("設定を開く", "Open settings");
                _sbUpdate.MouseLeftButtonUp += (s, e) => { try { NavigateToSettings(); } catch { } };
                _sidebarBody.Children.Add(_sbUpdate);

                _sbDisk = MakeSidebarText(11, false);
                _sidebarBody.Children.Add(_sbDisk);

                _sbEggs = MakeSidebarText(11, false);
                _sbEggs.ToolTip = ST("Ctrl+Shift+E で一覧", "Ctrl+Shift+E for the list");
                _sidebarBody.Children.Add(_sbEggs);

                _sidebarBody.Children.Add(MakeSidebarHeader(ST("ヒント", "Tip")));
                _sbTip = MakeSidebarText(11, false);
                _sbTip.Cursor = Cursors.Hand;
                _sbTip.ToolTip = ST("クリックで次のヒント", "Click for the next tip");
                _sbTip.MouseLeftButtonUp += (s, e) =>
                {
                    _sbTipIndex = (_sbTipIndex + 1) % Tips.Length;
                    RefreshSidebarTip();
                };
                _sidebarBody.Children.Add(_sbTip);

                root.Children.Add(_sidebarBody);
                SidebarPanelHost.Child = root;
                ApplySidebarCollapsed();

                RefreshSidebarPanel();
                _sbTimer?.Stop();
                _sbTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                _sbTimer.Tick += (s, e) => RefreshSidebarPanel();
                _sbTimer.Start();
                // Do not leak the timer (and this page) after navigation.
                Unloaded += (s, e) => _sbTimer?.Stop();
                RefreshSidebarDiskAsync();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Sidebar panel init failed: " + ex.Message);
            }
        }

        private void ApplySidebarCollapsed()
        {
            if (_sidebarBody != null)
                _sidebarBody.Visibility = _sbCollapsed ? Visibility.Collapsed : Visibility.Visible;
            if (_sbCollapseButton != null)
                _sbCollapseButton.Content =
                    (_sbCollapsed ? "▸ " : "▾ ") + ST("情報", "Info");
        }

        private static TextBlock MakeSidebarText(double size, bool bold) => new TextBlock
        {
            FontSize = size,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 2, 2, 2),
            FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
        };

        private static TextBlock MakeSidebarHeader(string text)
        {
            var t = MakeSidebarText(10, true);
            t.Text = text;
            t.Foreground = new SolidColorBrush(Color.FromRgb(0xC1, 0xC8, 0xC8));
            t.Margin = new Thickness(2, 8, 2, 0);
            return t;
        }

        private static Button MakeSidebarButton(string text) => new Button
        {
            Content = text,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(2, 3, 2, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
            FontSize = 11,
            Cursor = Cursors.Hand,
        };

        private void RefreshSidebarPanel()
        {
            if (!_sbCollapsed) RefreshSidebarDiskAsync();
            RefreshSidebarClock();
            RefreshSidebarLastPlayed();
            RefreshSidebarPlayTime();
            RefreshSidebarUpdate();
            RefreshSidebarEggs();
            RefreshSidebarTip();
        }

        private void RefreshSidebarClock()
        {
            try
            {
                var now = DateTime.Now;
                bool day = now.Hour >= 6 && now.Hour < 18;
                _sbClock.Text = (day ? "☀ " : "☾ ") +
                    now.ToString(SidebarJa ? "M/d(ddd) HH:mm" : "MMM d (ddd) HH:mm",
                        CultureInfo.CurrentCulture);
            }
            catch { _sbClock.Visibility = Visibility.Collapsed; }
        }

        private void RefreshSidebarLastPlayed()
        {
            try
            {
                _sbLastProfile = null;
                _sbLastInstallation = null;
                foreach (var profile in MainDataModel.Default.Config.profiles.Values)
                    foreach (var inst in profile.Installations ?? Enumerable.Empty<BLInstallation>())
                        if (inst.LastPlayed > DateTime.MinValue &&
                            (_sbLastInstallation == null || inst.LastPlayed > _sbLastInstallation.LastPlayed))
                        {
                            _sbLastProfile = profile;
                            _sbLastInstallation = inst;
                        }

                if (_sbLastInstallation == null)
                {
                    _sbLastPlayed.Text = ST("まだありません", "Nothing yet");
                    _sbPlayButton.Visibility = Visibility.Collapsed;
                    return;
                }
                _sbLastPlayed.Text = _sbLastInstallation.DisplayName_Full + "\n" +
                    _sbLastInstallation.LastPlayed.ToString("yyyy/MM/dd HH:mm");
                _sbPlayButton.Visibility = Visibility.Visible;
            }
            catch
            {
                _sbLastPlayed.Visibility = Visibility.Collapsed;
                _sbPlayButton.Visibility = Visibility.Collapsed;
            }
        }

        private void SidebarQuickPlay()
        {
            try
            {
                if (_sbLastProfile == null || _sbLastInstallation == null) return;
                if (_sbLastInstallation.Version == null)
                {
                    NavigateToGamePage();
                    return;
                }
                MainDataModel.Default.Play(_sbLastProfile, _sbLastInstallation,
                    Properties.LauncherSettings.Default.KeepLauncherOpen, false);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Sidebar quick play failed: " + ex.Message);
                try { NavigateToGamePage(); } catch { }
            }
        }

        private void RefreshSidebarPlayTime()
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "data", "playtime.json");
                if (!File.Exists(path)) { _sbPlayTime.Visibility = Visibility.Collapsed; return; }
                var root = JObject.Parse(File.ReadAllText(path));
                long seconds = (root["entries"] as JArray)?
                    .Sum(e => e.Value<long?>("totalSeconds") ?? 0) ?? 0;
                if (seconds <= 0) { _sbPlayTime.Visibility = Visibility.Collapsed; return; }
                var span = TimeSpan.FromSeconds(seconds);
                _sbPlayTime.Visibility = Visibility.Visible;
                _sbPlayTime.Text = ST("累計プレイ時間: ", "Total play time: ") +
                    (span.TotalHours >= 1
                        ? string.Format(ST("{0}時間{1}分", "{0}h {1}m"),
                            (int)span.TotalHours, span.Minutes)
                        : string.Format(ST("{0}分", "{0}m"), Math.Max(1, (int)span.TotalMinutes)));
            }
            catch { _sbPlayTime.Visibility = Visibility.Collapsed; }
        }

        private void RefreshSidebarUpdate()
        {
            try
            {
                var updater = MainDataModel.Updater;
                string current = updater.CurrentVersion;
                string latest = updater.GetLatestTag();
                if (string.IsNullOrEmpty(latest))
                {
                    _sbUpdate.Text = ST("ビルド ", "Build ") + current + "\n" +
                        ST("本家最新: 未確認", "Latest release: unchecked");
                    _sbUpdate.Foreground = Brushes.White;
                }
                else if (AutoUpdatePlanner.IsNewer(current, latest))
                {
                    _sbUpdate.Text = "↑ " + ST("更新あり: ", "Update available: ") + latest +
                        "\n" + ST("現在 ", "Current ") + current;
                    _sbUpdate.Foreground = new SolidColorBrush(Color.FromRgb(0x0D, 0xD1, 0x66));
                    _sbUpdate.FontWeight = FontWeights.Bold;
                }
                else
                {
                    _sbUpdate.Text = ST("ビルド ", "Build ") + current + "\n" +
                        ST("本家最新: ", "Latest release: ") + latest;
                    _sbUpdate.Foreground = Brushes.White;
                    _sbUpdate.FontWeight = FontWeights.Normal;
                }
            }
            catch { _sbUpdate.Visibility = Visibility.Collapsed; }
        }

        private async void RefreshSidebarDiskAsync()
        {
            if (_sbDiskBusy) return;
            _sbDiskBusy = true;
            try
            {
                string versions = MainDataModel.Default.FilePaths.VersionsFolder;
                string installations = MainDataModel.Default.FilePaths.InstallersFolder;
                long bytes = await Task.Run(() =>
                    DirectorySizeNoLinks(versions) + DirectorySizeNoLinks(installations));
                _sbDisk.Text = ST("使用量: ", "Disk usage: ") + FormatBytes(bytes);
            }
            catch { _sbDisk.Visibility = Visibility.Collapsed; }
            finally { _sbDiskBusy = false; }
        }

        private static long DirectorySizeNoLinks(string path)
        {
            long total = 0;
            try
            {
                if (!Directory.Exists(path)) return 0;
                var stack = new Stack<string>();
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
                                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0)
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
            if (bytes >= 1024L * 1024 * 1024)
                return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0") + " GB";
            if (bytes >= 1024L * 1024)
                return (bytes / (1024.0 * 1024)).ToString("0") + " MB";
            return (bytes / 1024.0).ToString("0") + " KB";
        }

        private void RefreshSidebarEggs()
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "data", "eastereggs.json");
                int count = 0;
                if (File.Exists(path))
                {
                    var root = JObject.Parse(File.ReadAllText(path));
                    count = (root["discovered"] as JArray)?.Count ?? 0;
                }
                _sbEggs.Text = "EasterEgg " + Math.Min(count, Handlers.EasterEggs.TotalCount) + "/" + Handlers.EasterEggs.TotalCount;
            }
            catch { _sbEggs.Visibility = Visibility.Collapsed; }
        }

        private void RefreshSidebarTip()
        {
            try
            {
                var tip = Tips[_sbTipIndex % Tips.Length];
                _sbTip.Text = SidebarJa ? tip.Item1 : tip.Item2;
            }
            catch { _sbTip.Visibility = Visibility.Collapsed; }
        }

        private static bool LoadSidebarCollapsed()
        {
            try
            {
                if (!File.Exists(SidebarStatePath)) return false;
                return JObject.Parse(File.ReadAllText(SidebarStatePath))
                    .Value<bool?>("collapsed") ?? false;
            }
            catch { return false; }
        }

        private void SaveSidebarCollapsed()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SidebarStatePath));
                File.WriteAllText(SidebarStatePath,
                    new JObject { ["collapsed"] = _sbCollapsed }.ToString());
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Sidebar state save failed: " + ex.Message);
            }
        }

        private static readonly Tuple<string, string>[] Tips =
        {
            Tuple.Create("Ctrl+T でツールボックスが開くよ", "Ctrl+T opens the toolbox"),
            Tuple.Create("F5 で画面を更新できる", "F5 refreshes the view"),
            Tuple.Create(".mcpack を画面に落とすと導入できる", "Drop a .mcpack to install it"),
            Tuple.Create("Ctrl+Shift+E で EasterEgg 一覧", "Ctrl+Shift+E lists Easter eggs"),
            Tuple.Create("ベッドは夜をスキップできる", "Beds skip the night"),
            Tuple.Create("盾はクリーパーの爆発を防げる", "Shields block creeper blasts"),
            Tuple.Create("水バケツで落下ダメージを消せる", "A water bucket cancels fall damage"),
            Tuple.Create("松明はモンスターの湧きを防ぐ", "Torches prevent mob spawns"),
            Tuple.Create("ダイヤは Y=-59 付近が多い", "Diamonds are common near Y=-59"),
            Tuple.Create("ネザーではベッドが爆発する", "Beds explode in the Nether"),
            Tuple.Create("エンダーパールで瞬間移動できる", "Ender pearls teleport you"),
            Tuple.Create("村人は職業ブロックで就職する", "Villagers take jobs from workstations"),
            Tuple.Create("骨粉で作物を早く育てられる", "Bone meal grows crops fast"),
            Tuple.Create("コンパスは初期スポーンを指す", "Compasses point to world spawn"),
            Tuple.Create("時計で昼夜が分かる", "A clock shows day and night"),
            Tuple.Create("ホッパーはアイテムを自動で運ぶ", "Hoppers move items automatically"),
            Tuple.Create("エンチャントには本棚が効く", "Bookshelves boost enchanting"),
            Tuple.Create("金床で名前を付けられる", "Anvils rename items"),
            Tuple.Create("リードで動物を連れて行ける", "Leads let you pull animals"),
            Tuple.Create("ボートは氷の上だと速い", "Boats are fast on ice"),
            Tuple.Create("スニークで足場から落ちない", "Sneaking stops you falling off edges"),
            Tuple.Create("盾は斧で無効化されることがある", "Axes can disable shields"),
            Tuple.Create("トーテムは一度だけ死を防ぐ", "A totem prevents one death"),
            Tuple.Create("地図は額縁に貼れる", "Maps can go in item frames"),
        };
    }
}
