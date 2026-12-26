using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using BedrockLauncher.ViewModels;

namespace BedrockLauncher.Pages.Toolbox
{
    /// <summary>
    /// Toolbox overlay (Ctrl+T): searchable, categorized list rendered from
    /// <see cref="ToolboxRegistry"/>. Other features register entries there.
    /// </summary>
    public class ToolboxPage : Page
    {
        private readonly TextBox _search;
        private readonly StackPanel _list;
        private readonly TextBlock _count;

        private static string L(string ja, string en) => ToolboxText.L(ja, en);

        public ToolboxPage()
        {
            Background = ToolboxUi.BackgroundBrush;
            Foreground = ToolboxUi.TextBrush;

            var root = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };

            var header = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            var close = ToolboxUi.MakeButton(L("閉じる (Esc)", "Close (Esc)"),
                () => MainViewModel.Default.SetOverlayFrame(null));
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
            var titles = new StackPanel();
            titles.Children.Add(ToolboxUi.Label(L("ツールボックス", "Toolbox"), 24, bold: true));
            _count = ToolboxUi.Label(string.Empty, 12, brush: ToolboxUi.MutedBrush);
            titles.Children.Add(_count);
            header.Children.Add(titles);
            root.Children.Add(header);

            _search = ToolboxUi.MakeTextBox();
            _search.FontSize = 15;
            DockPanel.SetDock(_search, Dock.Top);
            // Placeholder text via a watermark label would need extra plumbing;
            // the accessible name + tooltip carry the hint instead.
            _search.ToolTip = L("ツール名・説明・カテゴリで検索", "Search by name, description or category");
            System.Windows.Automation.AutomationProperties.SetName(_search,
                L("ツール検索", "Search tools"));
            _search.TextChanged += (_, __) => Render();
            root.Children.Add(_search);

            _list = new StackPanel();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _list,
            };
            root.Children.Add(scroll);
            Content = root;

            ToolboxRegistry.Changed += OnRegistryChanged;
            Unloaded += (_, __) => ToolboxRegistry.Changed -= OnRegistryChanged;
            Loaded += (_, __) => { Render(); _search.Focus(); };
        }

        private void OnRegistryChanged() =>
            Dispatcher.BeginInvoke(new Action(Render));

        private void Render()
        {
            string query = _search.Text;
            var items = ToolboxRegistry.Items.Where(x => x.Matches(query)).ToList();
            _count.Text = string.Format(
                L("{0} 個のツール（Ctrl+T で開く）", "{0} tools (open with Ctrl+T)"),
                ToolboxRegistry.Items.Count);

            _list.Children.Clear();
            if (items.Count == 0)
            {
                _list.Children.Add(ToolboxUi.Label(
                    L("該当するツールがありません。検索語を変えてみてください。",
                      "No tools match. Try a different search."),
                    brush: ToolboxUi.MutedBrush));
                return;
            }

            foreach (var group in items.GroupBy(x => x.Category))
            {
                _list.Children.Add(new TextBlock
                {
                    Text = group.Key,
                    FontSize = 16,
                    FontWeight = FontWeights.Bold,
                    Foreground = ToolboxUi.TextBrush,
                    Margin = new Thickness(0, 14, 0, 8),
                });
                foreach (var item in group)
                {
                    var captured = item;
                    var button = new Button
                    {
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Background = ToolboxUi.RowBrush,
                        Foreground = ToolboxUi.TextBrush,
                        BorderBrush = new System.Windows.Media.SolidColorBrush(
                            System.Windows.Media.Color.FromRgb(0x55, 0x55, 0x55)),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 0, 0, 6),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        Content = new StackPanel
                        {
                            Children =
                            {
                                ToolboxUi.Label(captured.Name, 15, bold: true),
                                ToolboxUi.Label(captured.Description, 12, brush: ToolboxUi.MutedBrush),
                            },
                        },
                    };
                    button.Click += (_, __) => ToolboxUi.Guard(
                        "ツールの実行に失敗しました。", "The tool failed to run.", captured.Run);
                    _list.Children.Add(button);
                }
            }
        }
    }
}
