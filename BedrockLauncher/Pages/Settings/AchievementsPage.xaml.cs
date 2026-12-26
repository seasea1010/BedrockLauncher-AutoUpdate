using BedrockLauncher.Handlers;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BedrockLauncher.Pages.Settings
{
    /// <summary>
    /// Settings page listing every Easter egg achievement: unlocked ones
    /// with name, message and unlock date, locked ones as "???" plus a
    /// hint. Flat dark official-launcher styling, but the content (stars,
    /// categories, hints) stays BedrockLauncher's own.
    /// </summary>
    public partial class AchievementsPage : Page
    {
        private enum Filter { All, Unlocked, Locked }

        private Filter _filter = Filter.All;
        private bool _listening;

        private static bool IsJapanese => UiFeedback.IsJapanese;

        private static string L(string ja, string en) => IsJapanese ? ja : en;

        public AchievementsPage()
        {
            InitializeComponent();
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_listening)
            {
                EasterEggs.AchievementDiscovered += OnAchievementDiscovered;
                _listening = true;
            }
            Refresh();
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_listening)
            {
                EasterEggs.AchievementDiscovered -= OnAchievementDiscovered;
                _listening = false;
            }
        }

        private void OnAchievementDiscovered()
        {
            // Discovery can happen from timers; always hop to the UI
            // thread, and keep the reader's scroll position instead of
            // bouncing back to the top on every new egg.
            Dispatcher.BeginInvoke(new Action(() => Refresh(preserveScroll: true)));
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
            => RefreshList();

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Text = string.Empty;
            SearchBox.Focus();
        }

        private void FilterAll_Click(object sender, RoutedEventArgs e)
            => SetFilter(Filter.All);

        private void FilterUnlocked_Click(object sender, RoutedEventArgs e)
            => SetFilter(Filter.Unlocked);

        private void FilterLocked_Click(object sender, RoutedEventArgs e)
            => SetFilter(Filter.Locked);

        private void SetFilter(Filter filter)
        {
            _filter = filter;
            Refresh();
        }

        private void ExportJson_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = L("実績一覧をJSONで書き出す",
                          "Export achievements as JSON"),
                Filter = "JSON (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = "bedrocklauncher-achievements-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss",
                        CultureInfo.InvariantCulture) + ".json"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                var items = EasterEggs.GetAchievements();
                var root = new JObject
                {
                    ["exportedAt"] = DateTimeOffset.Now.ToString("o",
                        CultureInfo.InvariantCulture),
                    ["progress"] = new JObject
                    {
                        ["discovered"] = EasterEggs.DiscoveredCount,
                        ["total"] = EasterEggs.TotalCount
                    },
                    ["achievements"] = new JArray(items.Select(a =>
                        new JObject
                        {
                            ["id"] = a.Id,
                            ["name"] = new JObject
                            {
                                ["ja"] = a.NameJa,
                                ["en"] = a.NameEn
                            },
                            ["description"] = new JObject
                            {
                                ["ja"] = a.MessageJa,
                                ["en"] = a.MessageEn
                            },
                            ["hint"] = new JObject
                            {
                                ["ja"] = a.HintJa,
                                ["en"] = a.HintEn
                            },
                            ["category"] = new JObject
                            {
                                ["ja"] = a.CategoryJa,
                                ["en"] = a.CategoryEn
                            },
                            ["unlocked"] = a.IsDiscovered,
                            ["unlockedAt"] = a.DiscoveredAtUtc.HasValue
                                ? new JValue(new DateTimeOffset(
                                    DateTime.SpecifyKind(
                                        a.DiscoveredAtUtc.Value,
                                        DateTimeKind.Utc)).ToString("o",
                                    CultureInfo.InvariantCulture))
                                : JValue.CreateNull()
                        }))
                };
                File.WriteAllText(dialog.FileName,
                    root.ToString(Formatting.Indented) + Environment.NewLine,
                    new UTF8Encoding(false));
                UiFeedback.Info(
                    "実績一覧を書き出したよ:\n" + dialog.FileName,
                    "Achievements exported:\n" + dialog.FileName);
            }
            catch (Exception ex)
            {
                UiFeedback.Warn(
                    "JSONの書き出しに失敗したよ: " + ex.Message,
                    "Failed to export JSON: " + ex.Message);
            }
        }

        private void Refresh(bool preserveScroll = false)
        {
            double scrollOffset = preserveScroll && ListScroll != null
                ? ListScroll.VerticalOffset : 0;
            bool ja = IsJapanese;
            int total = EasterEggs.TotalCount;
            int found = EasterEggs.DiscoveredCount;

            TitleText.Text = L("実績", "Achievements");
            ProgressText.Text = found + " / " + total;
            ProgressFillColumn.Width =
                new GridLength(found, GridUnitType.Star);
            ProgressRestColumn.Width =
                new GridLength(Math.Max(0, total - found), GridUnitType.Star);
            ProgressSubText.Text = total > 0 && found >= total
                ? L("全部集めた！コンプリートおめでとう！",
                    "You found them all. Congratulations!")
                : L("あと " + (total - found) + " 個。ヒントを頼りに探してみてね",
                    (total - found) + " to go. Follow the hints!");

            SearchBox.Tag = L("実績を検索", "Search achievements");
            SetFilterButton(FilterAllButton, L("すべて", "All"),
                _filter == Filter.All);
            SetFilterButton(FilterUnlockedButton,
                L("解除済み", "Unlocked") + " (" + found + ")",
                _filter == Filter.Unlocked);
            SetFilterButton(FilterLockedButton,
                L("未解除", "Locked") + " (" + (total - found) + ")",
                _filter == Filter.Locked);
            ExportJsonButton.Content = L("JSONで書き出す", "Export JSON");
            ClearSearchButton.ToolTip = L("検索をクリア", "Clear search");
            ClearSearchButton.Visibility =
                string.IsNullOrEmpty(SearchBox.Text)
                    ? Visibility.Collapsed : Visibility.Visible;

            RefreshList();
            if (preserveScroll && scrollOffset > 0)
            {
                // Restore after layout so the offset is not clamped
                // against the just-rebuilt (not yet measured) list.
                Dispatcher.BeginInvoke(new Action(() =>
                    ListScroll.ScrollToVerticalOffset(scrollOffset)),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private void SetFilterButton(Button button, string text, bool active)
        {
            button.Content = text;
            // Active filter gets the green dialog button, the rest plain.
            if (TryFindResource(active
                    ? "DialogButton_Green" : "DialogButton") is Style style)
                button.Style = style;
        }

        private void RefreshList()
        {
            bool ja = IsJapanese;
            string query = (SearchBox.Text ?? string.Empty).Trim();
            if (ClearSearchButton != null)
                ClearSearchButton.Visibility = query.Length == 0
                    ? Visibility.Collapsed : Visibility.Visible;
            // Definition order interleaves categories (a second batch
            // was appended later), which repeated every category
            // header; group by category, keeping definition order
            // inside each group.
            string[] categoryOrderJa =
            {
                "キーワード", "キー操作", "日付", "時刻", "曜日",
                "起動回数", "ウィンドウ", "マイルストーン"
            };
            var items = EasterEggs.GetAchievements()
                .Select((a, index) => new { a, index })
                .Where(x => _filter == Filter.All ||
                            (_filter == Filter.Unlocked) == x.a.IsDiscovered)
                .Where(x => query.Length == 0 || Matches(x.a, query))
                .OrderBy(x =>
                {
                    int c = Array.IndexOf(categoryOrderJa, x.a.CategoryJa);
                    return c < 0 ? categoryOrderJa.Length : c;
                })
                .ThenBy(x => x.index)
                .Select(x => x.a)
                .ToList();

            ListRoot.Children.Clear();
            if (items.Count == 0)
            {
                ListRoot.Children.Add(new TextBlock
                {
                    Text = L("見つからなかったよ。検索や絞り込みを変えてみてね",
                             "Nothing here. Try a different search or filter."),
                    Margin = new Thickness(0, 18, 0, 0),
                    FontSize = 13,
                    Foreground = Brush("SecondaryText.Foreground"),
                    FontFamily = NotoSans,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            string currentCategory = null;
            foreach (var item in items)
            {
                string category = ja ? item.CategoryJa : item.CategoryEn;
                if (category != currentCategory)
                {
                    currentCategory = category;
                    var header = new TextBlock
                    {
                        Text = category,
                        Margin = new Thickness(0, 22, 0, 4),
                        FontWeight = FontWeights.Bold,
                        FontSize = 15,
                        Foreground = Brush("PrimaryText.Foreground"),
                        FontFamily = NotoSans
                    };
                    if (TryFindResource("SettingsSectionHeader") is Style hs)
                        header.Style = hs;
                    ListRoot.Children.Add(header);
                }
                ListRoot.Children.Add(BuildRow(item, ja));
            }
        }

        private static bool Matches(EasterEggs.AchievementInfo a, string query)
        {
            // Locked entries only match on their hint/category, so search
            // cannot be used to peek at hidden names.
            string[] fields = a.IsDiscovered
                ? new[]
                {
                    a.NameJa, a.NameEn, a.MessageJa, a.MessageEn,
                    a.HintJa, a.HintEn, a.CategoryJa, a.CategoryEn
                }
                : new[] { a.HintJa, a.HintEn, a.CategoryJa, a.CategoryEn };
            return fields.Any(f => f != null &&
                f.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private UIElement BuildRow(EasterEggs.AchievementInfo a, bool ja)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 0) };
            grid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(34) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = GridLength.Auto });

            // Star tile: green when unlocked, dark when still hidden.
            var tile = new Border
            {
                Width = 26,
                Height = 26,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 12, 0, 0),
                Background = new SolidColorBrush(a.IsDiscovered
                    ? Color.FromRgb(0x00, 0x85, 0x42)
                    : Color.FromRgb(0x13, 0x13, 0x13)),
                BorderBrush = Brush("Seperator.Background"),
                BorderThickness = new Thickness(a.IsDiscovered ? 0 : 1),
                Child = new TextBlock
                {
                    Text = a.IsDiscovered ? "★" : "?",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = a.IsDiscovered
                        ? Brushes.White
                        : Brush("TertiaryText.Foreground"),
                    FontFamily = NotoSans
                }
            };
            grid.Children.Add(tile);

            var texts = new StackPanel { Margin = new Thickness(2, 10, 12, 10) };
            texts.Children.Add(new TextBlock
            {
                Text = a.IsDiscovered ? (ja ? a.NameJa : a.NameEn) : "???",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = a.IsDiscovered
                    ? Brush("PrimaryText.Foreground")
                    : Brush("TertiaryText.Foreground"),
                FontFamily = NotoSans,
                TextWrapping = TextWrapping.Wrap
            });
            texts.Children.Add(new TextBlock
            {
                Text = a.IsDiscovered
                    ? (ja ? a.MessageJa : a.MessageEn)
                    : (ja ? "ヒント: " + a.HintJa : "Hint: " + a.HintEn),
                Margin = new Thickness(0, 2, 0, 0),
                FontSize = 12,
                Foreground = Brush("SecondaryText.Foreground"),
                FontFamily = NotoSans,
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            if (a.IsDiscovered && a.DiscoveredAtUtc.HasValue)
            {
                var date = new TextBlock
                {
                    Text = a.DiscoveredAtUtc.Value.ToLocalTime().ToString(
                        ja ? "yyyy/MM/dd HH:mm" : "yyyy-MM-dd HH:mm",
                        CultureInfo.InvariantCulture),
                    Margin = new Thickness(0, 12, 0, 0),
                    FontSize = 12,
                    Foreground = Brush("TertiaryText.Foreground"),
                    FontFamily = NotoSans,
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(date, 2);
                grid.Children.Add(date);
            }

            var border = new Border
            {
                BorderBrush = Brush("Seperator.Background"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = grid
            };
            // Separator colour at full strength is too loud for row lines.
            border.BorderBrush = new SolidColorBrush(
                Color.FromArgb(0x55, 0x5C, 0x5C, 0x5C));
            return border;
        }

        private static readonly FontFamily NotoSans = new FontFamily(
            "/BedrockLauncher;component/Resources/fonts/#Noto Sans");

        private Brush Brush(string key) =>
            TryFindResource(key) as Brush ?? Brushes.Gray;
    }
}
