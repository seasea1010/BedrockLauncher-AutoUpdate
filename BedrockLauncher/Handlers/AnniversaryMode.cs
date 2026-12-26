using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BedrockLauncher.Pages;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Anniversary mode, modelled on the official Minecraft Launcher's
    /// 15th-anniversary decoration (May 15-29): bunting garlands across
    /// the top, gentle confetti, a decorated sidebar toggle row and a
    /// daily box that can be opened once a day for a small treat
    /// (an achievement hint or a bit of trivia; nothing external).
    /// Seasonal like Winter/Tricks/April Fools: only May 15-29, toggle
    /// hidden out of season, state in data/anniversary.json.
    /// </summary>
    internal static class AnniversaryMode
    {
        private static bool Ja => UiFeedback.IsJapanese;
        private static string T(string ja, string en) => Ja ? ja : en;

        private static string StatePath =>
            Path.Combine(AppContext.BaseDirectory, "data", "anniversary.json");

        private static AnniversaryOverlay _overlay;
        private static TextBlock _toggleState;
        private static Button _toggleButton;
        private static Page _page;
        private static Border _toggleHost;
        private static DispatcherTimer _seasonTimer;
        private static bool? _hostInSeason;
        private static Button _boxButton;
        private static TextBlock _boxText;
        private static bool _enabled = true;
        private static string _lastOpenedDate = "";
        private static bool _attached;

        public static bool InSeason
        {
            get
            {
                var now = DateTime.Now;
                return now.Month == 5 && now.Day >= 15 && now.Day <= 29;
            }
        }

        public static bool Enabled => InSeason && _enabled;

        private static bool BoxOpenedToday =>
            _lastOpenedDate == DateTime.Now.ToString("yyyy-MM-dd");

        public static void Attach(Page page, Grid rootGrid, Border toggleHost)
        {
            if (page == null || rootGrid == null) return;
            if (_attached && ReferenceEquals(page, _page)) return;
            try
            {
                if (_attached)
                {
                    if (_overlay?.Parent is Panel oldParent)
                        oldParent.Children.Remove(_overlay);
                    if (_toggleHost != null)
                    {
                        _toggleHost.Child = null;
                        _toggleHost.Visibility = Visibility.Visible;
                    }
                    _seasonTimer?.Stop();
                    _attached = false;
                }
                _page = page;
                _toggleHost = toggleHost;
                _hostInSeason = null;
                LoadState();

                _overlay = new AnniversaryOverlay { IsHitTestVisible = false };
                // Content column only: garlands/confetti must not cover
                // the sidebar profile/navigation buttons.
                Grid.SetColumn(_overlay,
                    Math.Max(0, rootGrid.ColumnDefinitions.Count - 1));
                Panel.SetZIndex(_overlay, 897);
                rootGrid.Children.Add(_overlay);

                page.Loaded += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page)) return;
                    ApplySeasonState(forceOverlay: true);
                    _seasonTimer?.Start();
                };
                page.Unloaded += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page)) return;
                    _overlay.Stop();
                    _seasonTimer?.Stop();
                };
                // Season end/start and the daily box rolling over at
                // midnight both need a periodic refresh while the
                // launcher stays open.
                _seasonTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(5)
                };
                _seasonTimer.Tick += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page)) return;
                    ApplySeasonState();
                    if (Enabled) _overlay.InvalidateVisual();
                };
                _seasonTimer.Start();

                ApplySeasonState(forceOverlay: true);
                _attached = true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("AnniversaryMode attach failed: " + ex);
            }
        }

        private static void ApplySeasonState(bool forceOverlay = false)
        {
            if (_toggleHost != null && _hostInSeason != InSeason)
            {
                _hostInSeason = InSeason;
                if (InSeason)
                {
                    _toggleHost.Visibility = Visibility.Visible;
                    var stack = new StackPanel();
                    stack.Children.Add(BuildToggleButton(_page));
                    stack.Children.Add(BuildBoxButton(_page));
                    _toggleHost.Child = stack;
                }
                else
                {
                    _toggleHost.Child = null;
                    _toggleButton = null;
                    _toggleState = null;
                    _boxButton = null;
                    _boxText = null;
                    _toggleHost.Visibility = Visibility.Collapsed;
                }
            }
            if (_overlay != null &&
                (forceOverlay || _overlay.EnabledState != Enabled))
                _overlay.SetEnabled(Enabled, _page);
            RefreshTexts();
        }

        private static Button BuildToggleButton(Page page)
        {
            var grid = new Grid { Margin = new Thickness(14, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new SeasonalIcon(SeasonalIcon.Kind.Cake);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = "ANNIVERSARY",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
            };
            if (page.TryFindResource("PrimaryText.Foreground") is Brush primary)
                title.Foreground = primary;
            else title.Foreground = Brushes.White;
            _toggleState = new TextBlock
            {
                FontSize = 12,
                FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
            };
            if (page.TryFindResource("SecondaryText.Foreground") is Brush secondary)
                _toggleState.Foreground = secondary;
            else _toggleState.Foreground = Brushes.LightGray;
            labels.Children.Add(title);
            labels.Children.Add(_toggleState);
            Grid.SetColumn(labels, 1);
            grid.Children.Add(labels);

            var button = new Button
            {
                Content = grid,
                Height = 59,
                Margin = new Thickness(1, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                ToolTip = T("周年装飾（ガーランドと紙吹雪）。5/15〜5/29だけ",
                            "Anniversary decorations (garlands and confetti). May 15-29 only"),
            };
            if (page.TryFindResource("ButtonSide.Static.Background") is Brush bg)
                button.Background = bg;
            if (page.TryFindResource("ButtonSide.Static.Border") is Brush border)
                button.BorderBrush = border;
            button.Click += (s, e) =>
            {
                if (!InSeason) { ApplySeasonState(); return; }
                _enabled = !_enabled;
                if (!SaveState()) _enabled = !_enabled;
                _overlay.SetEnabled(Enabled, page);
                RefreshTexts();
            };
            _toggleButton = button;
            return button;
        }

        private static Button BuildBoxButton(Page page)
        {
            _boxText = new TextBlock
            {
                FontSize = 12,
                Margin = new Thickness(16, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
            };
            if (page.TryFindResource("SecondaryText.Foreground") is Brush secondary)
                _boxText.Foreground = secondary;
            else _boxText.Foreground = Brushes.LightGray;

            _boxButton = new Button
            {
                Content = _boxText,
                Height = 34,
                Margin = new Thickness(1, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                ToolTip = T("1日1回開けられる日替わりボックス",
                            "A daily box you can open once a day"),
            };
            if (page.TryFindResource("ButtonSide.Static.Background") is Brush bg)
                _boxButton.Background = bg;
            if (page.TryFindResource("ButtonSide.Static.Border") is Brush border)
                _boxButton.BorderBrush = border;
            _boxButton.Click += (s, e) => OpenBox();
            return _boxButton;
        }

        private static void OpenBox()
        {
            if (!InSeason) { ApplySeasonState(); return; }
            var treat = DailyTreats[
                DateTime.Now.DayOfYear % DailyTreats.Length];
            if (BoxOpenedToday)
            {
                UiFeedback.Info(
                    "今日のボックスはもう開けたよ。また明日ね。\n\n" + treat.Item1,
                    "Today's box is already open. See you tomorrow.\n\n" + treat.Item2);
                return;
            }
            _lastOpenedDate = DateTime.Now.ToString("yyyy-MM-dd");
            bool saved = SaveState(warn: false);
            RefreshTexts();
            _overlay.BurstConfetti();
            // One dialog even when saving failed: the box stays open
            // for this session, and the note says it may reopen after
            // a restart instead of stacking a warning under the treat.
            UiFeedback.Info(
                "日替わりボックスを開けた！\n\n" + treat.Item1 +
                (saved ? "" : "\n\n（開封状態を保存できなかったので、再起動するとまた開けられるかも）"),
                "You opened the daily box!\n\n" + treat.Item2 +
                (saved ? "" : "\n\n(Could not save the opened state, so it may be openable again after a restart.)"));
        }

        private static void RefreshTexts()
        {
            if (_toggleState != null)
                _toggleState.Text = _enabled ? T("オン", "On") : T("オフ", "Off");
            if (_toggleButton != null)
                _toggleButton.ToolTip = T(
                    "周年装飾（ガーランドと紙吹雪）。5/15〜5/29だけ。オフでも日替わりボックスは開けられるよ",
                    "Anniversary decorations (garlands and confetti). May 15-29 only. The daily box stays available while decorations are off");
            if (_boxText != null)
                _boxText.Text = BoxOpenedToday
                    ? T("今日のボックス（開封済み）", "Today's box (opened)")
                    : T("今日のボックスを開ける", "Open today's box");
            // The daily box is separate from the decorations: turning
            // the garlands off must not silently take the box away.
            if (_boxButton != null)
            {
                _boxButton.Visibility = Visibility.Visible;
                _boxButton.ToolTip = T(
                    "1日1回開けられる日替わりボックス",
                    "A daily box you can open once a day");
            }
        }

        // Small daily treats: achievement hints and trivia, JA/EN.
        private static readonly (string, string)[] DailyTreats =
        {
            ("実績ヒント: キーワード系は単語そのまま入力すると発動するよ。「party」とか試してみて。",
             "Achievement hint: keyword eggs trigger when you type the word itself. Try \"party\"."),
            ("豆知識: クリーパーは豚のモデルを間違えて作ったのが始まり、という話があるよ。",
             "Trivia: the creeper reportedly began as a botched pig model."),
            ("実績ヒント: 時刻系の実績はぞろ目の時間にランチャーを開いていると取れるよ。",
             "Achievement hint: time eggs unlock while the launcher is open at repeating-digit times."),
            ("豆知識: Minecraftの最初の公開は2009年5月17日。だから周年は5月なんだね。",
             "Trivia: Minecraft first went public on May 17, 2009 - hence the May anniversary."),
            ("実績ヒント: Ctrl+Shift+Eで実績一覧が見られるよ。設定の実績タブでもOK。",
             "Achievement hint: Ctrl+Shift+E shows the achievement list; so does the settings tab."),
            ("豆知識: エンダーマンの声は英語の挨拶を逆再生・加工したものと言われているよ。",
             "Trivia: enderman sounds are said to be processed, reversed English greetings."),
            ("実績ヒント: ウィンドウを小さくしたり大きくしたりすると取れる実績もあるよ。",
             "Achievement hint: some eggs unlock by resizing the window very small or very large."),
            ("豆知識: ダイヤモンドは現実でもマイクラでも、深いところほど見つけやすい。",
             "Trivia: diamonds hide deep, in Minecraft and in real life alike."),
            ("実績ヒント: 起動回数系の実績は、毎日少しずつ開くのが近道だよ。",
             "Achievement hint: launch-count eggs reward opening the launcher a little every day."),
            ("豆知識: ジャック・オ・ランタンはマイクラでは光源になるけど、現実ではただのカボチャ。",
             "Trivia: a jack-o'-lantern is a light source in Minecraft, just a pumpkin in real life."),
            ("実績ヒント: コナミコマンドを知ってる？ 上上下下左右左右BAだよ。",
             "Achievement hint: know the Konami code? Up up down down left right left right B A."),
            ("豆知識: ネザーの1ブロックは現実世界の8ブロック分。移動の近道になるよ。",
             "Trivia: one Nether block equals eight overworld blocks - a handy shortcut."),
            ("実績ヒント: 日付系の実績は季節の行事日に開くと取れるものが多いよ。",
             "Achievement hint: many date eggs unlock on seasonal event days."),
            ("豆知識: オオカミは骨でなつくけど、現実の犬に骨だけあげるのはおすすめしない。",
             "Trivia: wolves tame with bones; real dogs deserve a fuller menu."),
            ("実績ヒント: 放置系の実績は、ランチャーを開いたまま少し離れると取れるよ。休止中は数えないから安心して。",
             "Achievement hint: idle eggs unlock if you step away with the launcher open. Sleep time does not count."),
        };

        private static void LoadState()
        {
            try
            {
                if (!File.Exists(StatePath)) return;
                var json = JObject.Parse(File.ReadAllText(StatePath));
                _enabled = json.Value<bool?>("enabled") ?? true;
                _lastOpenedDate = json.Value<string>("lastOpened") ?? "";
            }
            catch (Exception ex)
            {
                Trace.WriteLine("AnniversaryMode state load failed: " + ex.Message);
            }
        }

        private static bool SaveState(bool warn = true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
                string tmp = StatePath + ".tmp";
                File.WriteAllText(tmp, new JObject
                {
                    ["enabled"] = _enabled,
                    ["lastOpened"] = _lastOpenedDate,
                }.ToString());
                if (File.Exists(StatePath)) File.Replace(tmp, StatePath, null);
                else File.Move(tmp, StatePath);
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("AnniversaryMode state save failed: " + ex);
                if (warn)
                    UiFeedback.Warn(
                        "周年モードの設定を保存できなかったよ: " + ex.Message,
                        "Could not save the anniversary setting: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// Click-through overlay: sagging bunting garlands across the top
    /// and gentle confetti, plus a burst when the daily box opens.
    /// </summary>
    internal sealed class AnniversaryOverlay : FrameworkElement
    {
        private sealed class Confetti
        {
            public double X, Y, Vx, Vy, Size, Angle, Spin, Life;
            public Color Color;
        }

        private readonly List<Confetti> _confetti = new List<Confetti>();
        private readonly Random _random = new Random(20260517);

        private static readonly Color[] Palette =
        {
            Color.FromRgb(0xE8, 0x4A, 0x4A), Color.FromRgb(0xF5, 0xA8, 0x2E),
            Color.FromRgb(0xFF, 0xD9, 0x4D), Color.FromRgb(0x4D, 0xC8, 0x6E),
            Color.FromRgb(0x4D, 0x9D, 0xFF), Color.FromRgb(0xB0, 0x6C, 0xE8),
            Color.FromRgb(0xFF, 0x7D, 0xB8),
        };

        private Page _page;
        private bool _enabled;
        private bool _rendering;
        private TimeSpan _lastFrame;

        private bool AnimationsDisabled
        {
            get
            {
                try { return Properties.LauncherSettings.Default.DisableAnimations; }
                catch { return false; }
            }
        }

        public bool EnabledState => _enabled;

        public void SetEnabled(bool enabled, Page page)
        {
            _page = page;
            _enabled = enabled;
            Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (!enabled)
            {
                Stop();
                return;
            }
            InvalidateVisual();
            Start();
        }

        public void BurstConfetti()
        {
            if (!_enabled || AnimationsDisabled) return;
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            Start();
            for (int i = 0; i < 90 && _confetti.Count < 260; i++)
            {
                double angle = -Math.PI / 2 + (_random.NextDouble() - 0.5) * 1.6;
                double speed = 220 + _random.NextDouble() * 340;
                _confetti.Add(new Confetti
                {
                    X = width / 2 + (_random.NextDouble() - 0.5) * width * 0.4,
                    Y = height * 0.55,
                    Vx = Math.Cos(angle) * speed,
                    Vy = Math.Sin(angle) * speed,
                    Size = 5 + _random.NextDouble() * 6,
                    Angle = _random.NextDouble() * 360,
                    Spin = (_random.NextDouble() - 0.5) * 420,
                    Life = 1,
                    Color = Palette[_random.Next(Palette.Length)],
                });
            }
            InvalidateVisual();
        }

        public void Stop()
        {
            if (_rendering)
            {
                CompositionTarget.Rendering -= OnRendering;
                _rendering = false;
            }
        }

        private void Start()
        {
            if (_rendering) return; // loop stays alive; stepping is gated
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
            _rendering = true;
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (!_enabled) { Stop(); return; }
            var args = (RenderingEventArgs)e;
            if (_lastFrame == TimeSpan.Zero)
            {
                _lastFrame = args.RenderingTime;
                return;
            }
            double dt = (args.RenderingTime - _lastFrame).TotalSeconds;
            if (dt < 1.0 / 32) return;
            _lastFrame = args.RenderingTime;
            dt = Math.Min(dt, 0.1);
            if (AnimationsDisabled) return;

            var window = _page != null ? Window.GetWindow(_page) : null;
            if (!IsVisible || (window != null &&
                (window.WindowState == WindowState.Minimized || !window.IsVisible)))
                return;

            Step(dt);
            InvalidateVisual();
        }

        private void Step(double dt)
        {
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;

            // A slow, steady sprinkle of confetti.
            if (_confetti.Count < 70 && _random.NextDouble() < dt * 9)
            {
                _confetti.Add(new Confetti
                {
                    X = _random.NextDouble() * width,
                    Y = -10,
                    Vx = (_random.NextDouble() - 0.5) * 30,
                    Vy = 36 + _random.NextDouble() * 50,
                    Size = 5 + _random.NextDouble() * 6,
                    Angle = _random.NextDouble() * 360,
                    Spin = (_random.NextDouble() - 0.5) * 300,
                    Life = 1,
                    Color = Palette[_random.Next(Palette.Length)],
                });
            }

            for (int i = _confetti.Count - 1; i >= 0; i--)
            {
                var c = _confetti[i];
                c.Vy += 130 * dt;
                c.Vy = Math.Min(c.Vy, 150);
                c.Vx *= 1 - 0.6 * dt;
                c.X += c.Vx * dt + Math.Sin(c.Angle * 0.05) * 22 * dt;
                c.Y += c.Vy * dt;
                c.Angle += c.Spin * dt;
                if (c.Y > height + 14) _confetti.RemoveAt(i);
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!_enabled || ActualWidth <= 0) return;
            DrawGarlands(dc);

            if (AnimationsDisabled) return;
            foreach (var c in _confetti)
            {
                var brush = new SolidColorBrush(c.Color);
                brush.Freeze();
                dc.PushTransform(new RotateTransform(c.Angle, c.X, c.Y));
                try
                {
                    dc.DrawRectangle(brush, null,
                        new Rect(c.X - c.Size / 2, c.Y - c.Size / 4,
                            c.Size, c.Size / 2));
                }
                finally { dc.Pop(); }
            }
        }

        private void DrawGarlands(DrawingContext dc)
        {
            double width = ActualWidth;
            var stringPen = new Pen(new SolidColorBrush(
                Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), 1.4);
            stringPen.Freeze();

            // Two sagging swags of triangular bunting across the top.
            for (int row = 0; row < 2; row++)
            {
                // Below the 84px tab header, over the hero area,
                // so flags do not cover the tab labels.
                double topY = 88 + row * 26;
                double sag = 34 + row * 10;
                int swags = Math.Max(2, (int)(width / 340));
                double swagW = width / swags;
                for (int s = 0; s < swags; s++)
                {
                    double x0 = s * swagW, x1 = x0 + swagW;
                    var curve = new StreamGeometry();
                    using (var ctx = curve.Open())
                    {
                        ctx.BeginFigure(new Point(x0, topY), false, false);
                        ctx.QuadraticBezierTo(
                            new Point((x0 + x1) / 2, topY + sag * 2),
                            new Point(x1, topY), true, false);
                    }
                    curve.Freeze();
                    dc.DrawGeometry(null, stringPen, curve);

                    int flags = Math.Max(5, (int)(swagW / 42));
                    for (int i = 0; i < flags; i++)
                    {
                        double t = (i + 0.5) / flags;
                        // Point on the quadratic curve.
                        double mt = 1 - t;
                        double fx = mt * mt * x0 + 2 * mt * t * (x0 + x1) / 2 + t * t * x1;
                        double fy = mt * mt * topY + 2 * mt * t * (topY + sag * 2) + t * t * topY;
                        var color = Palette[(i + s * 3 + row * 2) % Palette.Length];
                        var brush = new SolidColorBrush(color);
                        brush.Freeze();
                        var flag = new StreamGeometry();
                        using (var ctx = flag.Open())
                        {
                            ctx.BeginFigure(new Point(fx - 11, fy), true, true);
                            ctx.LineTo(new Point(fx + 11, fy), true, false);
                            ctx.LineTo(new Point(fx, fy + 20), true, false);
                        }
                        flag.Freeze();
                        dc.DrawGeometry(brush, null, flag);
                    }
                }
            }
        }
    }
}
