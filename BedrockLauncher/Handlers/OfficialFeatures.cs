using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BedrockLauncher.Pages.Toolbox;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Official-launcher features that are actually useful/fun, kept light:
    /// What's New (once per version), FAQ, Inbox, skin library,
    /// magnified mode and controller navigation. No new tabs; the rest lives
    /// in the toolbox so the plain look stays.
    /// </summary>
    public static class OfficialFeatures
    {
        private static string L(string ja, string en) => ExtraL10n.T(ja, en);
        private const string Store = "official-features.json";
        private static JObject _state;
        private static JObject State => _state ??= ExtraJsonStore.Load(Store);
        private static void SaveState() { try { ExtraJsonStore.Save(Store, State); } catch (Exception ex) { ToolboxUi.Error(L("設定の保存に失敗しました。", "Could not save settings."), ex); } }
        private static bool GetBool(string key, bool def) => (bool?)State[key] ?? def;
        private static void SetBool(string key, bool value) { State[key] = value; SaveState(); }

        public static bool Magnified { get => GetBool("magnified", false); set => SetBool("magnified", value); }
        public static bool ControllerNav { get => GetBool("controllerNav", false); set => SetBool("controllerNav", value); }

        [ModuleInitializer]
        internal static void Register()
        {
            void Reg(string ja, string en, string dja, string den, Action run) =>
                ToolboxRegistry.Register("本家機能", "Official launcher", ja, en, dja, den, run);
            Reg("新着情報（What's New）", "What's New", "このバージョンの変更点", "Changes in this version", () => ShowWhatsNew(true));
            Reg("よくある質問", "FAQ", "困ったときの案内", "Help and answers", ShowFaq);
            Reg("受信トレイ", "Inbox", "お知らせ一覧", "Notifications", ShowInbox);
            Reg("スキンライブラリ", "Skin library", "スキンパック一覧と取り込み", "Skin packs and import", ShowSkinLibrary);
            Reg("本家風の設定", "Official-style settings", "拡大表示/コントローラー等", "Magnified mode, controller, etc.", ShowSettings);
        }

        private static Grid _root;

        public static void Attach(Page page, Grid root)
        {
            _root = root;
            ApplyMagnified();
            page.Loaded += (_, __) =>
            {
                MaybeShowWhatsNew();
                StartController();
            };
        }

        // ---------- What's New / FAQ / Inbox ----------
        private static readonly string[] Splashes = { "Also try Terraria!", "100% bug-free*", "Now with icicles!", "Punch trees, get wood!", "Hello, seasea!" };

        private static void MaybeShowWhatsNew()
        {
            string seen = (string)State["whatsNewSeen"] ?? "";
            if (seen == App.Version) return;
            State["whatsNewSeen"] = App.Version; SaveState();
            if (seen == "") return; // first run: don't nag
            ShowWhatsNew(false);
        }

        private static void ShowWhatsNew(bool manual)
        {
            var splash = Splashes[new Random().Next(Splashes.Length)];
            ToolboxUi.Info(
                L($"BedrockLauncher {App.Version}\n{splash}\n\n・Minecraft Launcher本家寄りのUI\n・実績ページ（設定）\n・Winter / Tricks / エイプリルフール / 周年などの季節機能\n・言語メニュー「日本語 - 日本」\n\n詳しくは情報画面とツールボックス（Ctrl+T）から。",
                  $"BedrockLauncher {App.Version}\n{splash}\n\n- Official-launcher-style UI\n- Achievements page (Settings)\n- Seasonal fun: Winter / Tricks / April Fools / Anniversary\n- Language menu\n\nSee About and the toolbox (Ctrl+T)."),
                L("新着情報", "What's New"));
        }

        private static void ShowFaq()
        {
            var qa = new[]
            {
                (L("更新したら機能が消えた？", "Did an update remove features?"), L("本家版で上書きすると追加機能が消えます。入手ボタンは警告付き確認を挟むので、通常は「いいえ」で大丈夫。", "Installing the upstream build replaces this fork. The Get button asks with a warning; usually choose No.")),
                (L("データはどこ？", "Where is my data?"), L("インストール先の data フォルダー。実績は %LocalAppData%\\BedrockLauncher にも二重保存されます。", "In the data folder next to the launcher. Achievements are also mirrored to %LocalAppData%\\BedrockLauncher.")),
                (L("Realmsに入れる？", "Can I join Realms?"), L("外部APIが無いためランチャーからは参加できません。ゲーム内か公式サイトからどうぞ（ツールボックスに案内リンク集）。", "No external API exists, so joining happens in-game or on the official site (links in the toolbox).")),
                (L("季節機能が出ない", "Seasonal features missing"), L("期間限定です。Winterは12〜2月、Tricksは10月下旬〜11月初旬、エイプリルフールは4/1前後、周年は5/15〜29。", "They are seasonal: Winter Dec-Feb, Tricks late Oct-early Nov, April Fools around Apr 1, Anniversary May 15-29.")),
                (L("困ったら", "Still stuck?"), L("ツールボックス（Ctrl+T）の診断レポートやクラッシュログ解析を使ってね。", "Try the toolbox (Ctrl+T) diagnostics and crash-log analyzer.")),
            };
            ToolboxUi.ShowList(L("よくある質問", "FAQ"), L("よくある質問", "Frequently asked questions"),
                () => qa.Select(x => new ToolboxUi.Row { Title = x.Item1, Subtitle = x.Item2 }).ToList());
        }

        private static void ShowInbox()
        {
            var rows = new List<ToolboxUi.Row>();
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "data", "notifications.json");
                if (File.Exists(path))
                {
                    var root = JToken.Parse(File.ReadAllText(path));
                    var items = (root as JArray) ?? (root["items"] as JArray) ?? new JArray();
                    foreach (var item in items.OfType<JObject>().Take(50))
                        rows.Add(new ToolboxUi.Row
                        {
                            Title = (string)item["title"] ?? (string)item["text"] ?? (string)item["message"] ?? "—",
                            Subtitle = (string)item["time"] ?? (string)item["date"] ?? (string)item["body"] ?? "",
                        });
                }
            }
            catch (Exception ex) { ToolboxUi.Error(L("受信トレイの読み込みに失敗しました。", "Could not load the inbox."), ex); return; }
            ToolboxUi.ShowList(L("受信トレイ", "Inbox"), L("お知らせ（通知センターの履歴）", "Notifications (notification-centre history)"),
                () => rows, "お知らせはまだありません。", "No notifications yet.");
        }

        // ---------- Skin library ----------
        private static void ShowSkinLibrary()
        {
            var rows = new List<ToolboxUi.Row>();
            try
            {
                foreach (var owner in ToolboxUi.AllInstallations())
                foreach (var com in ToolboxUi.FindComMojangFolders(owner.PackageData))
                {
                    string dir = Path.Combine(com, "skin_packs");
                    if (!Directory.Exists(dir)) continue;
                    foreach (string pack in Directory.GetDirectories(dir))
                    {
                        string name = Path.GetFileName(pack);
                        try
                        {
                            string manifest = Path.Combine(pack, "manifest.json");
                            if (File.Exists(manifest))
                            {
                                var j = JObject.Parse(File.ReadAllText(manifest));
                                name = (string)j["header"]?["name"] ?? name;
                            }
                        }
                        catch { }
                        string captured = pack;
                        rows.Add(new ToolboxUi.Row
                        {
                            Title = name,
                            Subtitle = owner.Display,
                            ButtonText = L("フォルダーを開く", "Open folder"),
                            OnButton = () => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + captured + "\"") { UseShellExecute = true }),
                        });
                    }
                }
            }
            catch (Exception ex) { ToolboxUi.Error(L("スキンライブラリの読み込みに失敗しました。", "Could not load the skin library."), ex); return; }
            ToolboxUi.ShowList(L("スキンライブラリ", "Skin library"),
                L("導入済みスキンパック。着替えはゲーム内の更衣室から（Bedrockの仕様）。プレビューと取り込みはツールボックスにもあります。",
                  "Installed skin packs. Changing skins happens in-game (Bedrock limitation). Preview/import are also in the toolbox."),
                () => rows, "スキンパックが見つかりません。", "No skin packs found.");
        }

        // ---------- Settings / magnified / controller ----------
        private static void ApplyMagnified()
        {
            if (_root == null) return;
            _root.LayoutTransform = Magnified ? new ScaleTransform(1.25, 1.25) : Transform.Identity;
        }

        private static void ShowSettings()
        {
            var s = Properties.LauncherSettings.Default;
            ToolboxUi.ShowList(L("本家風の設定", "Official-style settings"), L("押すたびに切り替わります", "Click to toggle"),
                () => new List<ToolboxUi.Row>
                {
                    Toggle(L("拡大表示モード", "Magnified mode"), Magnified, v => { Magnified = v; ApplyMagnified(); }),
                    Toggle(L("コントローラー操作", "Controller navigation"), ControllerNav, v => { ControllerNav = v; StartController(); }),
                    Toggle(L("ゲーム実行中もランチャーを開いたまま", "Keep launcher open while playing"), s.KeepLauncherOpen, v => { s.KeepLauncherOpen = v; s.Save(); }),
                    Toggle(L("アニメーション", "Animations"), !s.DisableAnimations, v => { s.DisableAnimations = !v; s.AnimatePageTransitions = v; s.Save(); }),
                    new ToolboxUi.Row { Title = L("ハードウェアアクセラレーション", "Hardware acceleration"), Subtitle = L("切替は再起動後。描画が乱れる時だけオフに。", "Applies after restart. Turn off only if rendering glitches."), ButtonText = GetBool("hwAccel", true) ? "ON" : "OFF",
                        OnButton = () => { bool v = !GetBool("hwAccel", true); SetBool("hwAccel", v); RenderOptions.ProcessRenderMode = v ? RenderMode.Default : RenderMode.SoftwareOnly; ToolboxUi.Info(L("次回起動から反映されます。", "Applies on next launch.")); } },
                });
        }

        private static ToolboxUi.Row Toggle(string title, bool value, Action<bool> set) => new ToolboxUi.Row
        {
            Title = title,
            Subtitle = value ? "ON" : "OFF",
            ButtonText = value ? L("オフにする", "Turn off") : L("オンにする", "Turn on"),
            OnButton = () => { set(!value); ShowSettings(); },
        };

        // XInput polling: D-pad/stick = focus move, A = activate, B = Esc.
        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
        [DllImport("xinput1_4.dll")] private static extern uint XInputGetState(uint index, out XInputState state);
        private static DispatcherTimer _padTimer;
        private static ushort _prevButtons;
        private static DateTime _lastMove = DateTime.MinValue;

        private static void StartController()
        {
            if (_padTimer == null)
            {
                _padTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
                _padTimer.Tick += (_, __) => PollPad();
            }
            if (ControllerNav) _padTimer.Start(); else _padTimer.Stop();
        }

        private static void PollPad()
        {
            try
            {
                if (XInputGetState(0, out var st) != 0) return;
                ushort pressed = (ushort)(st.Buttons & ~_prevButtons);
                _prevButtons = st.Buttons;
                var focused = Keyboard.FocusedElement as UIElement;
                void Move(FocusNavigationDirection dir)
                {
                    if ((DateTime.Now - _lastMove).TotalMilliseconds < 180) return;
                    _lastMove = DateTime.Now;
                    if (focused != null) focused.MoveFocus(new TraversalRequest(dir));
                    else _root?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                }
                if ((pressed & 0x0001) != 0 || st.LY > 16000) Move(FocusNavigationDirection.Up);
                if ((pressed & 0x0002) != 0 || st.LY < -16000) Move(FocusNavigationDirection.Down);
                if ((pressed & 0x0004) != 0 || st.LX < -16000) Move(FocusNavigationDirection.Left);
                if ((pressed & 0x0008) != 0 || st.LX > 16000) Move(FocusNavigationDirection.Right);
                if ((pressed & 0x1000) != 0) // A
                {
                    if (focused is Button b) b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else if (focused is System.Windows.Controls.Primitives.ToggleButton t) t.IsChecked = !(t.IsChecked ?? false);
                }
                if ((pressed & 0x2000) != 0) // B
                    Keyboard.Focus(_root);
            }
            catch (DllNotFoundException) { _padTimer.Stop(); }
            catch (Exception ex) { Trace.WriteLine("Controller poll failed: " + ex.Message); }
        }
    }
}
