using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
        private static bool SidebarJa => UiFeedback.IsJapanese;
        private static string ST(string ja, string en) => SidebarJa ? ja : en;

        private StackPanel _sidebarBody;
        private ScrollViewer _sidebarScroll;
        private TextBlock _sbLastPlayed, _sbLastPlayedDate, _sbPlayTime, _sbUpdate, _sbDisk, _sbEggs, _sbTip, _sbClock;
        private TextBlock _sbLastHeader, _sbTipHeader;
        private TextBlock _sbPlayTimeLabel, _sbDiskLabel, _sbEggsLabel;
        private Border _sbTipCard;
        private MenuItem _sbClearItem;
        private Grid _sbPlayTimeRow, _sbDiskRow, _sbEggsRow;
        private Button _sbPlayButton, _sbCollapseButton;
        private BLProfile _sbLastProfile;
        private BLInstallation _sbLastInstallation;
        private int _sbTipIndex = new Random().Next(Tips.Length);
        private bool _sbCollapsed;
        private bool _sbDiskBusy;
        private DateTime _sbDiskLastRefresh = DateTime.MinValue;
        private int _sbTickCount;
        private DispatcherTimer _sbTimer;

        private static string SidebarStatePath =>
            Path.Combine(AppContext.BaseDirectory, "data", "sidebar.json");

        private void InitSidebarPanel()
        {
            try
            {
                _sbCollapsed = LoadSidebarCollapsed();

                // Collapse row pinned, body scrolls: at minimum window
                // height with a seasonal toggle present the body used
                // to be clipped with no way to reach its bottom rows.
                var root = new Grid();
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                // Collapse row in the sidebar-button look: ButtonSide
                // background (#202020, same as the sidebar) with the
                // generic button template's #353535 hover.
                _sbCollapseButton = MakeSidebarButton(null);
                if (TryFindResource("ButtonSide.Static.Background") is Brush sideBg)
                    _sbCollapseButton.Background = sideBg;
                if (TryFindResource("ButtonSide.Static.Border") is Brush sideBorder)
                    _sbCollapseButton.BorderBrush = sideBorder;
                _sbCollapseButton.Height = 36;
                _sbCollapseButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                _sbCollapseButton.HorizontalContentAlignment = HorizontalAlignment.Left;
                _sbCollapseButton.FontSize = 13;
                _sbCollapseButton.FontWeight = FontWeights.Bold;
                _sbCollapseButton.Click += (s, e) =>
                {
                    _sbCollapsed = !_sbCollapsed;
                    ApplySidebarCollapsed();
                    SaveSidebarCollapsed();
                };
                Grid.SetRow(_sbCollapseButton, 0);
                root.Children.Add(_sbCollapseButton);

                _sidebarBody = new StackPanel { Margin = new Thickness(14, 2, 14, 8) };

                _sbClock = MakeSidebarText(11, false, secondary: true);
                _sidebarBody.Children.Add(_sbClock);
                _sidebarBody.Children.Add(MakeSidebarDivider());

                _sbLastHeader = MakeSidebarHeader(ST("最後に遊んだ", "Last played"));
                _sidebarBody.Children.Add(_sbLastHeader);
                _sbLastPlayed = MakeSidebarText(13, true);
                _sidebarBody.Children.Add(_sbLastPlayed);
                _sbLastPlayedDate = MakeSidebarText(11, false, secondary: true);
                _sidebarBody.Children.Add(_sbLastPlayedDate);
                // Right-click clears a wrong last-played record.
                var clearMenu = new ContextMenu();
                var clearItem = new MenuItem
                {
                    Header = ST("この記録を消す", "Clear this record"),
                };
                _sbClearItem = clearItem;
                clearItem.Click += (s, e) =>
                {
                    try
                    {
                        if (_sbLastInstallation == null) return;
                        _sbLastInstallation.LastPlayed = default(DateTime);
                        MainDataModel.Default.Config.Save();
                        RefreshSidebarLastPlayed();
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Clear last played failed: " + ex.Message);
                        UiFeedback.Warn(
                            "最後に遊んだ記録を消せなかったよ: " + ex.Message,
                            "Could not clear the last-played record: " + ex.Message);
                        RefreshSidebarLastPlayed();
                    }
                };
                clearMenu.Items.Add(clearItem);
                _sbLastPlayed.ContextMenu = clearMenu;
                _sbLastPlayedDate.ContextMenu = clearMenu;
                _sbLastPlayed.ToolTip = ST("右クリックで記録を消せるよ", "Right-click to clear this record");
                // The launcher's own green play button (image panels).
                _sbPlayButton = new Button
                {
                    Content = ST("プレイ", "Play"),
                    Height = 40,
                    FontSize = 18,
                    Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Cursor = Cursors.Hand,
                };
                if (TryFindResource("BigGreenButton") is Style playStyle)
                    _sbPlayButton.Style = playStyle;
                // Same gate as the main play button: without it the
                // sidebar could double-launch during an install/play.
                _sbPlayButton.SetBinding(UIElement.IsEnabledProperty,
                    new Binding("ProgressBarState.AllowPlaying")
                    {
                        Source = MainDataModel.Default,
                        Mode = BindingMode.OneWay,
                    });
                _sbPlayButton.Click += (s, e) => SidebarQuickPlay();
                _sidebarBody.Children.Add(_sbPlayButton);

                _sidebarBody.Children.Add(MakeSidebarDivider());
                _sbPlayTime = MakeSidebarText(12, false);
                _sbPlayTimeRow = MakeSidebarStatRow(ST("累計プレイ時間", "Total play time"), _sbPlayTime, out _sbPlayTimeLabel);
                _sidebarBody.Children.Add(_sbPlayTimeRow);
                _sbDisk = MakeSidebarText(12, false);
                _sbDiskRow = MakeSidebarStatRow(ST("使用量", "Disk usage"), _sbDisk, out _sbDiskLabel);
                _sidebarBody.Children.Add(_sbDiskRow);
                _sbEggs = MakeSidebarText(12, false);
                _sbEggsRow = MakeSidebarStatRow("EasterEgg", _sbEggs, out _sbEggsLabel);
                _sbEggsRow.Cursor = Cursors.Hand;
                _sbEggsRow.Background = Brushes.Transparent;
                _sbEggsRow.ToolTip = ST("クリックで実績一覧（Ctrl+Shift+Eでも開けるよ）",
                    "Click for achievements (Ctrl+Shift+E also works)");
                _sbEggsRow.MouseLeftButtonUp += (s, e) =>
                {
                    try
                    {
                        NavigateToSettings();
                        settingsScreenPage.ButtonManager_Base(
                            settingsScreenPage.AchievementsButton.Name);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Sidebar eggs navigation failed: " + ex.Message);
                    }
                };
                _sidebarBody.Children.Add(_sbEggsRow);

                _sidebarBody.Children.Add(MakeSidebarDivider());
                _sbUpdate = MakeSidebarText(11, false, secondary: true);
                _sbUpdate.LineHeight = 16;
                _sbUpdate.Cursor = Cursors.Hand;
                _sbUpdate.Background = Brushes.Transparent;
                _sbUpdate.ToolTip = ST("クリックでバージョン情報・更新を開く",
                    "Click to open version / update info");
                _sbUpdate.MouseLeftButtonUp += (s, e) =>
                {
                    try
                    {
                        NavigateToSettings();
                        settingsScreenPage.ButtonManager_Base(
                            settingsScreenPage.AboutButton.Name);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Sidebar update navigation failed: " + ex.Message);
                    }
                };
                _sidebarBody.Children.Add(_sbUpdate);

                _sbTipHeader = MakeSidebarHeader(ST("ヒント", "Tip"));
                _sidebarBody.Children.Add(_sbTipHeader);
                _sbTip = MakeSidebarText(11, false, secondary: true);
                _sbTip.LineHeight = 16;
                var tipCard = new Border
                {
                    Padding = new Thickness(10, 6, 10, 6),
                    Cursor = Cursors.Hand,
                    ToolTip = ST("クリックで次のヒント", "Click for the next tip"),
                    Child = _sbTip,
                };
                // CardListViewItem background (#131313) from base_values.xaml.
                if (TryFindResource("CardListViewItem.Static.Background") is Brush tipBrush)
                    tipCard.Background = tipBrush;
                tipCard.MouseLeftButtonUp += (s, e) =>
                {
                    _sbTipIndex = (_sbTipIndex + 1) % Tips.Length;
                    RefreshSidebarTip();
                };
                _sbTipCard = tipCard;
                _sidebarBody.Children.Add(tipCard);

                _sidebarScroll = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = _sidebarBody,
                };
                Grid.SetRow(_sidebarScroll, 1);
                root.Children.Add(_sidebarScroll);
                SidebarPanelHost.Child = root;
                ApplySidebarCollapsed();

                RefreshSidebarPanel();
                _sbTimer?.Stop();
                // 5s tick for the clock/eggs/update lines; the heavier
                // rows refresh every sixth tick (30s) and disk usage at
                // most every two minutes (full directory walk).
                _sbTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _sbTimer.Tick += (s, e) =>
                {
                    RefreshSidebarClock();
                    RefreshSidebarEggs();
                    RefreshSidebarUpdate();
                    if (++_sbTickCount % 6 == 0) RefreshSidebarPanel();
                };
                _sbTimer.Start();
                // Stop on unload, but restart on reload: the old code
                // stopped the timer forever after the first unload.
                Unloaded += (s, e) => _sbTimer?.Stop();
                Loaded += (s, e) =>
                {
                    RefreshSidebarPanel();
                    _sbTimer?.Start();
                };
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Sidebar panel init failed: " + ex.Message);
            }
        }

        private void ApplySidebarCollapsed()
        {
            if (_sidebarScroll != null)
                _sidebarScroll.Visibility = _sbCollapsed ? Visibility.Collapsed : Visibility.Visible;
            else if (_sidebarBody != null)
                _sidebarBody.Visibility = _sbCollapsed ? Visibility.Collapsed : Visibility.Visible;
            if (_sbCollapseButton != null)
                _sbCollapseButton.Content = new TextBlock
                {
                    Text = (_sbCollapsed ? "▸ " : "▾ ") + ST("情報", "Info"),
                    Margin = new Thickness(14, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
                };
        }

        private TextBlock MakeSidebarText(double size, bool bold, bool secondary = false)
        {
            var t = new TextBlock
            {
                FontSize = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
            };
            string key = secondary ? "SecondaryText.Foreground" : "PrimaryText.Foreground";
            if (TryFindResource(key) is Brush brush) t.Foreground = brush;
            else t.Foreground = Brushes.White;
            return t;
        }

        private TextBlock MakeSidebarHeader(string text)
        {
            var t = new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 3) };
            if (TryFindResource("HeaderTextblock") is Style style) t.Style = style;
            return t;
        }

        private Border MakeSidebarDivider()
        {
            var d = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 7, 0, 1),
            };
            if (TryFindResource("Seperator.Background") is Brush brush)
                d.BorderBrush = brush;
            return d;
        }

        // Label left (secondary), value right (white), like the official
        // launcher's settings rows.
        private Grid MakeSidebarStatRow(string label, TextBlock value,
            out TextBlock labelBlock)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            labelBlock = MakeSidebarText(11, false, secondary: true);
            labelBlock.Text = label;
            labelBlock.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(labelBlock, 0);
            row.Children.Add(labelBlock);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            return row;
        }

        private static Button MakeSidebarButton(string text) => new Button
        {
            Content = text,
            Foreground = Brushes.White,
            FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
            FontSize = 11,
            Cursor = Cursors.Hand,
        };

        private void RefreshSidebarPanel()
        {
            RefreshSidebarTexts();
            if (!_sbCollapsed) RefreshSidebarDiskAsync();
            RefreshSidebarClock();
            RefreshSidebarLastPlayed();
            RefreshSidebarPlayTime();
            RefreshSidebarUpdate();
            RefreshSidebarEggs();
            RefreshSidebarTip();
        }

        // Static labels are rebuilt in the current language so a
        // language switch does not leave the sidebar half-translated.
        private void RefreshSidebarTexts()
        {
            try
            {
                if (_sbLastHeader != null)
                    _sbLastHeader.Text = ST("最後に遊んだ", "Last played");
                if (_sbTipHeader != null)
                    _sbTipHeader.Text = ST("ヒント", "Tip");
                if (_sbPlayTimeLabel != null)
                    _sbPlayTimeLabel.Text = ST("累計プレイ時間", "Total play time");
                if (_sbDiskLabel != null)
                    _sbDiskLabel.Text = ST("使用量", "Disk usage");
                if (_sbPlayButton != null)
                    _sbPlayButton.Content = ST("プレイ", "Play");
                if (_sbClearItem != null)
                    _sbClearItem.Header = ST("この記録を消す", "Clear this record");
                if (_sbLastPlayed != null)
                    _sbLastPlayed.ToolTip = ST("右クリックで記録を消せるよ",
                        "Right-click to clear this record");
                if (_sbEggsRow != null)
                    _sbEggsRow.ToolTip = ST(
                        "クリックで実績一覧（Ctrl+Shift+Eでも開けるよ）",
                        "Click for achievements (Ctrl+Shift+E also works)");
                if (_sbUpdate != null)
                    _sbUpdate.ToolTip = ST("クリックでバージョン情報・更新を開く",
                        "Click to open version / update info");
                if (_sbTipCard != null)
                    _sbTipCard.ToolTip = ST("クリックで次のヒント",
                        "Click for the next tip");
                ApplySidebarCollapsed();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Sidebar text refresh failed: " + ex.Message);
            }
        }

        private void RefreshSidebarClock()
        {
            try
            {
                var now = DateTime.Now;
                bool day = now.Hour >= 6 && now.Hour < 18;
                _sbClock.Visibility = Visibility.Visible;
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
                var profiles = MainDataModel.Default.Config?.profiles;
                if (profiles == null)
                    throw new InvalidOperationException("profiles not loaded");
                foreach (var profile in profiles.Values)
                    foreach (var inst in profile.Installations ?? Enumerable.Empty<BLInstallation>())
                        if (inst.LastPlayed > DateTime.MinValue &&
                            (_sbLastInstallation == null || inst.LastPlayed > _sbLastInstallation.LastPlayed))
                        {
                            _sbLastProfile = profile;
                            _sbLastInstallation = inst;
                        }

                _sbLastPlayed.Visibility = Visibility.Visible;
                if (_sbLastHeader != null)
                    _sbLastHeader.Visibility = Visibility.Visible;
                if (_sbLastInstallation == null)
                {
                    _sbLastPlayed.Text = ST("まだありません", "Nothing yet");
                    _sbLastPlayedDate.Visibility = Visibility.Collapsed;
                    _sbPlayButton.Visibility = Visibility.Collapsed;
                    return;
                }
                _sbLastPlayed.Text = _sbLastInstallation.DisplayName_Full;
                _sbLastPlayedDate.Text =
                    _sbLastInstallation.LastPlayed.ToString("yyyy/MM/dd HH:mm");
                _sbLastPlayedDate.Visibility = Visibility.Visible;
                _sbPlayButton.Visibility = Visibility.Visible;
            }
            catch
            {
                // Hide the whole block, header included, so no empty
                // "Last played" heading is left behind. A later
                // successful refresh restores visibility above.
                _sbLastPlayed.Visibility = Visibility.Collapsed;
                if (_sbLastHeader != null) _sbLastHeader.Visibility = Visibility.Collapsed;
                if (_sbLastPlayedDate != null) _sbLastPlayedDate.Visibility = Visibility.Collapsed;
                _sbPlayButton.Visibility = Visibility.Collapsed;
            }
        }

        private void SidebarQuickPlay()
        {
            try
            {
                if (_sbLastProfile == null || _sbLastInstallation == null)
                {
                    RefreshSidebarLastPlayed();
                    return;
                }
                // Play() itself warns when the version is missing;
                // silently navigating away looked like a dead button.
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
                if (!File.Exists(path)) { _sbPlayTimeRow.Visibility = Visibility.Collapsed; return; }
                var root = JObject.Parse(File.ReadAllText(path));
                long seconds = (root["entries"] as JArray)?
                    .Sum(e => Math.Max(0, e.Value<long?>("totalSeconds") ?? 0)) ?? 0;
                if (seconds <= 0) { _sbPlayTimeRow.Visibility = Visibility.Collapsed; return; }
                var span = TimeSpan.FromSeconds(seconds);
                _sbPlayTimeRow.Visibility = Visibility.Visible;
                _sbPlayTime.Text =
                    (span.TotalHours >= 1
                        ? string.Format(ST("{0}時間{1}分", "{0}h {1}m"),
                            (int)span.TotalHours, span.Minutes)
                        : string.Format(ST("{0}分", "{0}m"), Math.Max(1, (int)span.TotalMinutes)));
            }
            catch { if (_sbPlayTimeRow != null) _sbPlayTimeRow.Visibility = Visibility.Collapsed; }
        }

        private void RefreshSidebarUpdate()
        {
            try
            {
                _sbUpdate.Visibility = Visibility.Visible;
                var updater = MainDataModel.Updater;
                string current = updater.CurrentVersion;
                string latest = updater.GetLatestTag();
                if (string.IsNullOrEmpty(latest))
                {
                    _sbUpdate.Text = ST("ビルド ", "Build ") + current + "\n" +
                        ST("本家最新: 未確認", "Latest release: unchecked");
                    if (TryFindResource("SecondaryText.Foreground") is Brush sb)
                        _sbUpdate.Foreground = sb;
                    _sbUpdate.FontWeight = FontWeights.Normal;
                }
                else if (AutoUpdatePlanner.IsNewer(current, latest))
                {
                    _sbUpdate.Text = "↑ " + ST("更新あり: ", "Update available: ") + latest +
                        "\n" + ST("現在 ", "Current ") + current;
                    if (TryFindResource("OptionMark.MouseOver.Checked.Background") is Brush gb)
                        _sbUpdate.Foreground = gb;
                    _sbUpdate.FontWeight = FontWeights.Bold;
                }
                else
                {
                    _sbUpdate.Text = ST("ビルド ", "Build ") + current + "\n" +
                        ST("本家最新: ", "Latest release: ") + latest;
                    if (TryFindResource("SecondaryText.Foreground") is Brush sb2)
                        _sbUpdate.Foreground = sb2;
                    _sbUpdate.FontWeight = FontWeights.Normal;
                }
            }
            catch { _sbUpdate.Visibility = Visibility.Collapsed; }
        }

        private async void RefreshSidebarDiskAsync()
        {
            if (_sbDiskBusy) return;
            if (DateTime.UtcNow - _sbDiskLastRefresh <
                TimeSpan.FromMinutes(2)) return;
            _sbDiskBusy = true;
            _sbDiskLastRefresh = DateTime.UtcNow;
            try
            {
                string versions = MainDataModel.Default.FilePaths.VersionsFolder;
                string installations = MainDataModel.Default.FilePaths.InstallersFolder;
                long bytes = await Task.Run(() =>
                    DirectorySizeNoLinks(versions) + DirectorySizeNoLinks(installations));
                _sbDisk.Text = FormatBytes(bytes);
                if (_sbDiskRow != null)
                    _sbDiskRow.Visibility = Visibility.Visible;
            }
            catch
            {
                // Hide the whole row, not just the value, so no empty
                // "Disk usage" label is left behind.
                if (_sbDiskRow != null)
                    _sbDiskRow.Visibility = Visibility.Collapsed;
                _sbDiskLastRefresh = DateTime.MinValue;
            }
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
            if (bytes >= 1024)
                return (bytes / 1024.0).ToString("0") + " KB";
            return Math.Max(0, bytes) + " B";
        }

        private void RefreshSidebarEggs()
        {
            try
            {
                // Read the live count, not the state file: the file
                // copy could lag, contain duplicate/unknown ids, or be
                // the mirror copy, all of which disagreed with the
                // achievements page.
                _sbEggs.Text = Handlers.EasterEggs.DiscoveredCount +
                    "/" + Handlers.EasterEggs.TotalCount;
                if (_sbEggsRow != null)
                    _sbEggsRow.Visibility = Visibility.Visible;
            }
            catch
            {
                if (_sbEggsRow != null)
                    _sbEggsRow.Visibility = Visibility.Collapsed;
            }
        }

        private void RefreshSidebarTip()
        {
            try
            {
                var tip = Tips[_sbTipIndex % Tips.Length];
                _sbTip.Text = SidebarJa ? tip.Item1 : tip.Item2;
                if (_sbTipCard != null)
                    _sbTipCard.Visibility = Visibility.Visible;
                if (_sbTipHeader != null)
                    _sbTipHeader.Visibility = Visibility.Visible;
            }
            catch
            {
                if (_sbTipCard != null)
                    _sbTipCard.Visibility = Visibility.Collapsed;
                if (_sbTipHeader != null)
                    _sbTipHeader.Visibility = Visibility.Collapsed;
            }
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
                UiFeedback.Warn(
                    "サイドバーの開閉状態を保存できなかったよ: " + ex.Message,
                    "Could not save the sidebar state: " + ex.Message);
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
