using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BedrockLauncher.Handlers;
using BedrockLauncher.ViewModels;

namespace BedrockLauncher.Pages.Settings.General
{
    /// <summary>
    /// Server list overlay: register / edit / delete Bedrock servers,
    /// copy "address:port" for Minecraft's Add Server screen, and run a
    /// reachability check. Display order follows the toolbox pin/order
    /// state (data/server-pins.json); pinning itself stays in the
    /// toolbox. Strings come from ExtraL10n (no lang files).
    /// </summary>
    public partial class ServersPage : Page
    {
        private List<ServerEntry> _servers = new List<ServerEntry>();
        private string _editingId;
        // The exact entry being edited. Display order (pins) differs from
        // _servers file order, so editing must follow the object/Id, never
        // a row index.
        private ServerEntry _editingServer;
        private TextBox _nameBox;
        private TextBox _addressBox;
        private TextBox _portBox;
        private TextBlock _status;
        private StackPanel _listPanel;
        private Button _saveButton;
        private Button _cancelEditButton;
        // Ping results survive list rebuilds (add/edit/delete used to
        // wipe every row's result).
        private readonly Dictionary<string, (string Text, bool Ok)> _pingCache =
            new Dictionary<string, (string, bool)>();

        private static string T(string ja, string en) => ExtraL10n.T(ja, en);

        public ServersPage()
        {
            InitializeComponent();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) =>
            MainViewModel.Default.SetOverlayFrame(null);

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            Header.Text = T("サーバー一覧", "Servers");
            string loadError = null;
            try
            {
                _servers = ServerListStore.Load();
            }
            catch (Exception ex)
            {
                _servers = new List<ServerEntry>();
                loadError = T("サーバー一覧を読み込めなかった: ",
                              "Could not load servers: ") + ex.Message;
            }
            // Build once: rebuilding on every Loaded wiped the editor
            // input while _editingId survived, so the next save edited
            // a server the (reset) form no longer showed.
            if (_listPanel == null) BuildUi();
            RefreshList();
            // Show after building: before that _status did not exist and
            // the error became a modal MessageBox, then RefreshList
            // overwrote the status line anyway.
            if (loadError != null) ShowError(loadError);
        }

        private void BuildUi()
        {
            Root.Children.Clear();

            Root.Children.Add(new TextBlock
            {
                Text = T("よく使うサーバーを登録しておくと、マイクラの「サーバーを追加」に貼るアドレスをワンクリックでコピーできるよ。",
                         "Save your favorite servers and copy the address for Minecraft's Add Server screen in one click."),
                Foreground = Brushes.WhiteSmoke,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 16)
            });

            // --- editor row ---
            var editor = new Grid();
            editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _nameBox = MakeBox(T("名前", "Name"));
            _addressBox = MakeBox(T("アドレス（例: play.example.com）", "Address (e.g. play.example.com)"));
            _portBox = MakeBox(T("ポート", "Port"));
            _portBox.Text = "19132";

            AddLabeled(editor, 0, T("名前", "Name"), _nameBox);
            AddLabeled(editor, 1, T("アドレス", "Address"), _addressBox);
            AddLabeled(editor, 2, T("ポート", "Port"), _portBox);

            _saveButton = MakeButton(T("追加", "Add"), "DialogButton_Green");
            _saveButton.Margin = new Thickness(10, 22, 0, 0);
            _saveButton.Height = 32;
            _saveButton.Click += SaveButton_Click;
            Grid.SetColumn(_saveButton, 3);
            editor.Children.Add(_saveButton);
            Root.Children.Add(editor);

            _cancelEditButton = MakeButton(T("編集をやめる", "Cancel editing"), "DialogButton_Orange");
            _cancelEditButton.HorizontalAlignment = HorizontalAlignment.Left;
            _cancelEditButton.Margin = new Thickness(0, 8, 0, 0);
            // Only meaningful while editing; shown otherwise it just
            // silently wipes a half-typed new server.
            _cancelEditButton.Visibility = Visibility.Collapsed;
            _cancelEditButton.Click += (s, e) => ClearEditor();
            Root.Children.Add(_cancelEditButton);

            _status = new TextBlock
            {
                Foreground = Brushes.LightGreen,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Margin = new Thickness(0, 12, 0, 0)
            };
            Root.Children.Add(_status);

            Root.Children.Add(new TextBlock
            {
                Text = T("登録済みサーバー", "Saved servers"),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 16,
                Margin = new Thickness(0, 24, 0, 10)
            });

            _listPanel = new StackPanel();
            Root.Children.Add(_listPanel);

            Root.Children.Add(new TextBlock
            {
                Text = T("※ 到達確認は統合版のUDP ping（RakNet）で、MOTD・バージョン・人数まで取るよ。答えがないときだけTCP接続も試す。",
                         "Note: the check uses the Bedrock UDP ping (RakNet) and reads MOTD, version and player count. TCP is only a fallback."),
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 20, 0, 0)
            });
        }

        private TextBox MakeBox(string toolTip)
        {
            var box = new TextBox
            {
                FontSize = 14,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 4, 8, 0),
                ToolTip = toolTip
            };
            // Dark-friendly colors so text stays readable on the dialog.
            box.Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));
            box.Foreground = Brushes.White;
            box.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A));
            box.CaretBrush = Brushes.White;
            return box;
        }

        private void AddLabeled(Grid grid, int column, string label, TextBox box)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = Brushes.White,
                FontSize = 13
            });
            panel.Children.Add(box);
            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
        }

        private Button MakeButton(string text, string styleKey)
        {
            var button = new Button
            {
                Content = text,
                FontSize = 13,
                Padding = new Thickness(14, 5, 14, 5),
                MinHeight = 30
            };
            if (TryFindResource(styleKey) is Style style) button.Style = style;
            return button;
        }

        private void RefreshList()
        {
            _listPanel.Children.Clear();
            if (_servers.Count == 0)
            {
                _listPanel.Children.Add(new TextBlock
                {
                    Text = T("まだ登録がないよ。上の欄から追加してね。",
                             "No servers yet. Add one above."),
                    Foreground = Brushes.Gray,
                    FontSize = 13
                });
                return;
            }

            // Same pin/order rules as the toolbox "Pin & reorder servers"
            // screen (data/server-pins.json). This only changes display
            // order: _servers and servers.json keep file order, and every
            // row button below captures its own ServerEntry object, so
            // edit/delete/ping still act on the server shown in that row.
            List<ServerEntry> ordered;
            try
            {
                ordered = ToolboxFeatures5.OrderServersForDisplay(_servers);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ServersPage pin order failed: " + ex);
                ordered = _servers;
                if (string.IsNullOrEmpty(_status?.Text))
                    ShowError(T("ピン留め順を読めなかったので登録順で表示してるよ: ",
                                "Could not read the pin order, showing registration order: ")
                              + ex.Message);
            }

            foreach (var server in ordered)
            {
                var row = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x28, 0x28, 0x28)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var texts = new StackPanel();
                texts.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(server.Name)
                        ? server.HostPort : server.Name,
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.Bold,
                    FontSize = 15
                });
                texts.Children.Add(new TextBlock
                {
                    Text = server.HostPort,
                    Foreground = Brushes.LightGray,
                    FontSize = 13,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                var pingResult = new TextBlock
                {
                    Foreground = Brushes.Gray,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                if (server.Id != null &&
                    _pingCache.TryGetValue(server.Id, out var cachedPing))
                {
                    pingResult.Text = cachedPing.Text;
                    pingResult.Foreground = cachedPing.Ok
                        ? Brushes.LightGreen : Brushes.OrangeRed;
                }
                texts.Children.Add(pingResult);
                grid.Children.Add(texts);

                var buttons = new WrapPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var copy = MakeButton(T("アドレスをコピー", "Copy address"), "DialogButton_Green");
                copy.Margin = new Thickness(8, 0, 0, 0);
                copy.Click += (s, e) => CopyAddress(server);
                var ping = MakeButton(T("到達確認", "Check"), "DialogButton_Orange");
                ping.Margin = new Thickness(8, 0, 0, 0);
                ping.Click += async (s, e) =>
                {
                    ping.IsEnabled = false;
                    pingResult.Foreground = Brushes.Gray;
                    pingResult.Text = T("確認中…", "Checking...");
                    try
                    {
                        var result = await ServerListStore.PingAsync(server.Address, server.Port);
                        pingResult.Foreground = result.Ok ? Brushes.LightGreen : Brushes.OrangeRed;
                        if (result.Ok && result.ViaUdp)
                        {
                            pingResult.Text = T(
                                $"オンライン（{result.Ms}ms）{result.Motd} / バージョン {result.Version} / 人数 {result.Players}",
                                $"Online ({result.Ms} ms) {result.Motd} / version {result.Version} / players {result.Players}");
                        }
                        else if (result.Ok)
                        {
                            pingResult.Text = T(
                                $"UDP pingには答えなかったけどTCP接続はできた（{result.Ms}ms）",
                                $"No UDP ping reply, but TCP connect worked ({result.Ms} ms)");
                        }
                        else
                        {
                            pingResult.Text = T(
                                $"応答がなかった（{result.Error}）。サーバーが止まってるか、アドレス/ポート違いかも。",
                                $"No response ({result.Error}). The server may be down, or the address/port may be wrong.");
                        }
                    }
                    catch (Exception ex)
                    {
                        pingResult.Foreground = Brushes.OrangeRed;
                        pingResult.Text = T("確認に失敗した: ", "Check failed: ") + ex.Message;
                    }
                    if (server.Id != null && pingResult.Text.Length > 0 &&
                        pingResult.Text != T("確認中…", "Checking..."))
                        _pingCache[server.Id] = (pingResult.Text,
                            pingResult.Foreground == Brushes.LightGreen);
                    ping.IsEnabled = true;
                };
                var addToGame = MakeButton(T("マイクラに追加", "Add to Minecraft"), "DialogButton_Green");
                addToGame.Margin = new Thickness(8, 0, 0, 0);
                addToGame.ToolTip = T(
                    "マイクラを起動して、このサーバーを追加画面に開くよ",
                    "Launch Minecraft with this server pre-filled in Add Server");
                addToGame.Click += (s, e) => AddToMinecraft(server);
                var edit = MakeButton(T("編集", "Edit"), "DialogButton_Orange");
                edit.Margin = new Thickness(8, 0, 0, 0);
                edit.Click += (s, e) => StartEdit(server);
                var delete = MakeButton(T("削除", "Delete"), "DialogButton_Red");
                delete.Margin = new Thickness(8, 0, 0, 0);
                delete.Click += (s, e) => DeleteServer(server);

                buttons.Children.Add(copy);
                buttons.Children.Add(addToGame);
                buttons.Children.Add(ping);
                buttons.Children.Add(edit);
                buttons.Children.Add(delete);
                Grid.SetColumn(buttons, 1);
                grid.Children.Add(buttons);

                row.Child = grid;
                _listPanel.Children.Add(row);
            }
        }

        private void CopyAddress(ServerEntry server)
        {
            try
            {
                Clipboard.SetText(server.HostPort);
                ShowStatus(T($"コピーしたよ: {server.HostPort}（マイクラの「サーバーを追加」のアドレス欄に貼ってね）",
                             $"Copied: {server.HostPort} (paste it into Minecraft's Add Server address field)"));
            }
            catch (Exception ex)
            {
                ShowError(T("コピーできなかった: ", "Copy failed: ") + ex.Message);
            }
        }

        private void AddToMinecraft(ServerEntry server)
        {
            try
            {
                // Bedrock URI handler: opens Minecraft's Add Server screen
                // pre-filled with "name|address:port".
                // '|' is the field separator in this URI; a name containing
                // it would corrupt the pre-filled address.
                string safeName = (string.IsNullOrWhiteSpace(server.Name)
                    ? server.HostPort : server.Name).Replace("|", " ");
                string uri = "minecraft://?addExternalServer=" +
                    Uri.EscapeDataString(safeName + "|" + server.HostPort);
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                ShowStatus(T($"マイクラを開いたよ。「{safeName}」の追加画面が出るはず。",
                             $"Opened Minecraft; the Add Server screen for \"{safeName}\" should appear."));
            }
            catch (Exception ex)
            {
                ShowError(T("マイクラを開けなかった: ", "Could not open Minecraft: ") + ex.Message +
                    T("（アドレスをコピーして手動で追加してね）",
                      " (copy the address and add it manually)"));
            }
        }

        private void StartEdit(ServerEntry server)
        {
            _editingId = server.Id;
            _editingServer = server;
            _nameBox.Text = server.Name;
            _addressBox.Text = server.Address;
            _portBox.Text = server.Port.ToString();
            _saveButton.Content = T("保存", "Save");
            if (_cancelEditButton != null)
                _cancelEditButton.Visibility = Visibility.Visible;
            ShowStatus(T($"「{server.Name}」を編集中", $"Editing \"{server.Name}\""));
        }

        private void ClearEditor()
        {
            _editingId = null;
            _editingServer = null;
            _nameBox.Text = "";
            _addressBox.Text = "";
            _portBox.Text = "19132";
            _saveButton.Content = T("追加", "Add");
            if (_cancelEditButton != null)
                _cancelEditButton.Visibility = Visibility.Collapsed;
            ShowStatus("");
        }

        private void DeleteServer(ServerEntry server)
        {
            var answer = MessageBox.Show(
                T($"「{server.Name}」（{server.HostPort}）を削除する？",
                  $"Delete \"{server.Name}\" ({server.HostPort})?"),
                T("サーバー一覧", "Servers"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            // Remove by object identity: display order is not file order.
            _servers.Remove(server);
            if (ReferenceEquals(_editingServer, server)) ClearEditor();
            Persist(T($"「{server.Name}」を削除したよ", $"Deleted \"{server.Name}\""));
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            string name = (_nameBox.Text ?? "").Trim();
            string address = (_addressBox.Text ?? "").Trim();
            string portText = (_portBox.Text ?? "").Trim();

            if (name.Length == 0)
            {
                ShowError(T("名前を入れてね", "Please enter a name"));
                return;
            }
            if (address.Length == 0 || address.Contains(" ") || address.Contains("/") ||
                address.Contains("\t") || address.Contains("%") ||
                address.IndexOfAny(new[] { '\\', '?', '#', '@' }) >= 0)
            {
                ShowError(T("アドレスが変みたい。ホスト名かIPアドレスだけ入れてね（ポートは右の欄）",
                            "That address looks wrong. Enter just a host name or IP (port goes in its own field)"));
                return;
            }
            if (address.StartsWith("[") && address.Contains("]"))
            {
                // Bracketed IPv6, optionally with :port after the bracket.
                int close = address.IndexOf(']');
                string rest = address.Substring(close + 1);
                if (rest.StartsWith(":") && int.TryParse(rest.Substring(1), out int v6Port))
                    portText = v6Port.ToString();
                else if (rest.Length > 0)
                {
                    ShowError(T("アドレスが変みたい。IPv6は [::1]:19132 の形で入れてね",
                                "That address looks wrong. Use [::1]:19132 form for IPv6"));
                    return;
                }
                address = address.Substring(1, close - 1);
            }
            else if (address.Contains(":"))
            {
                // Bare IPv6 literal: keep as-is, port from its field.
                if (IPAddress.TryParse(address, out var ip) &&
                    ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                {
                    // address unchanged
                }
                else
                {
                    // Accept "host:port" pasted into the address field.
                    var parts = address.Split(':');
                    if (parts.Length == 2 && int.TryParse(parts[1], out int pastedPort))
                    {
                        address = parts[0];
                        portText = pastedPort.ToString();
                    }
                    else
                    {
                        ShowError(T("アドレスに「:」が入ってるよ。ポートは右の欄に入れてね",
                                    "The address contains ':'. Put the port in its own field"));
                        return;
                    }
                }
            }
            if (!int.TryParse(portText, out int port) || port < 1 || port > 65535)
            {
                ShowError(T("ポートは1〜65535の数字で入れてね（統合版の既定は19132）",
                            "Port must be a number from 1 to 65535 (Bedrock default is 19132)"));
                return;
            }

            bool duplicate = _servers.Exists(sv =>
                !ReferenceEquals(sv, _editingServer) &&
                string.Equals(sv.Address, address, StringComparison.OrdinalIgnoreCase) &&
                sv.Port == port);
            if (duplicate && MessageBox.Show(
                    T($"同じアドレス・ポートのサーバーが既に登録されてるよ。それでも追加する？",
                      "A server with the same address and port is already registered. Add anyway?"),
                    T("サーバー一覧", "Servers"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            if (_editingId != null)
            {
                // Prefer the exact object that was clicked (immune to
                // display reordering and even duplicate Ids in the file);
                // fall back to the Id if the list was reloaded meanwhile.
                var target = _editingServer != null &&
                             _servers.Contains(_editingServer)
                    ? _editingServer
                    : _servers.Find(s => s.Id == _editingId);
                if (target == null)
                {
                    ShowError(T("編集中のサーバーが見つからなかった", "The server being edited is gone"));
                    ClearEditor();
                    return;
                }
                target.Name = name;
                target.Address = address;
                target.Port = port;
                // Clear first: ClearEditor blanks the status line, so
                // persisting first erased the success message instantly.
                ClearEditor();
                Persist(T($"「{name}」を保存したよ", $"Saved \"{name}\""));
            }
            else
            {
                _servers.Add(new ServerEntry { Name = name, Address = address, Port = port });
                ClearEditor();
                Persist(T($"「{name}」を追加したよ", $"Added \"{name}\""));
            }
        }

        private void Persist(string okMessage)
        {
            try
            {
                ServerListStore.Save(_servers);
                ShowStatus(okMessage);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ServersPage save failed: " + ex);
                ShowError(T("保存できなかった: ", "Save failed: ") + ex.Message);
                try { _servers = ServerListStore.Load(); } catch { }
            }
            RefreshList();
        }

        private void ShowStatus(string text)
        {
            if (_status == null) return;
            _status.Foreground = Brushes.LightGreen;
            _status.Text = text;
        }

        private void ShowError(string text)
        {
            if (_status == null)
            {
                MessageBox.Show(text, T("サーバー一覧", "Servers"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _status.Foreground = Brushes.OrangeRed;
            _status.Text = text;
        }
    }
}
