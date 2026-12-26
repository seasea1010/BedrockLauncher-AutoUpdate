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
    /// Winter mode, modelled on the official Minecraft Launcher's WINTER
    /// toggle: icicles hang from the top of the main page, light snow
    /// falls, and moving the cursor near the icicles turns it into a
    /// torch (drawn overlay + hidden system cursor) that melts them.
    /// Everything is drawn by one click-through overlay element, updated
    /// at ~30 fps only while enabled, visible and not minimized, so the
    /// cost stays negligible. Like the official launcher, Winter is a
    /// seasonal feature: the toggle row and the effect only exist from
    /// December through February. Outside that window the toggle is
    /// hidden and no effect runs, but the saved choice in
    /// data/winter.json is kept untouched so it revives next season.
    /// With no saved choice the in-season default is on.
    /// Strings are an in-code JA/EN dictionary (language files untouched).
    /// </summary>
    internal static class WinterMode
    {
        private static bool Ja => UiFeedback.IsJapanese;
        private static string T(string ja, string en) => Ja ? ja : en;

        private static string StatePath =>
            Path.Combine(AppContext.BaseDirectory, "data", "winter.json");

        private static WinterOverlay _overlay;
        private static TextBlock _toggleState;
        private static Button _toggleButton;
        private static Page _page;
        private static Grid _rootGrid;
        private static Border _toggleHost;
        private static Window _hookedWindow;
        private static DispatcherTimer _seasonTimer;
        private static bool? _hostInSeason;
        private static bool _enabled;
        private static bool _attached;

        /// <summary>Winter season: December through February.</summary>
        public static bool InSeason
        {
            get
            {
                int month = DateTime.Now.Month;
                return month == 12 || month <= 2;
            }
        }

        /// <summary>Effective state: saved choice, but only in season.</summary>
        public static bool Enabled => InSeason && _enabled;

        /// <summary>
        /// Wire the toggle row (above Settings in the sidebar) and the
        /// overlay (spanning the whole main page) into MainPage.
        /// </summary>
        public static void Attach(Page page, Grid rootGrid, Border toggleHost)
        {
            if (page == null || rootGrid == null) return;
            if (_attached && ReferenceEquals(page, _page)) return;
            try
            {
                if (_attached)
                {
                    // A recreated MainPage must not inherit a dead
                    // overlay/toggle bound to the old page.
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
                _rootGrid = rootGrid;
                _toggleHost = toggleHost;
                _hostInSeason = null;
                _enabled = LoadEnabled();

                _overlay = new WinterOverlay { IsHitTestVisible = false };
                // Official launcher: icicles hang over the page content
                // (hero/header area of the Bedrock tab), never over the
                // sidebar or the title/tab header.
                Grid.SetColumn(_overlay, Math.Max(0, rootGrid.ColumnDefinitions.Count - 1));
                Panel.SetZIndex(_overlay, 900);
                rootGrid.Children.Add(_overlay);

                page.PreviewMouseMove += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page) || !Enabled) return;
                    _overlay.SetCursor(e.GetPosition(_overlay));
                };
                page.MouseLeave += (s, e) =>
                {
                    if (ReferenceEquals(page, _page)) _overlay.ClearCursor();
                };
                page.Loaded += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page)) return;
                    HookWindow(page);
                    ApplySeasonState(forceOverlay: true);
                    _seasonTimer?.Start();
                };
                page.Unloaded += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page)) return;
                    _overlay.Stop();
                    _seasonTimer?.Stop();
                };

                // Season boundaries and language/animation changes can
                // happen while the launcher stays open for days; without
                // this the toggle stayed visible-but-dead after Feb, the
                // effect kept running out of season, and entering the
                // season never revived the row.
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
                Trace.WriteLine("WinterMode attach failed: " + ex);
            }
        }

        private static void HookWindow(Page page)
        {
            var window = Window.GetWindow(page);
            if (window == null || ReferenceEquals(window, _hookedWindow))
                return;
            if (_hookedWindow != null)
                _hookedWindow.Deactivated -= OnWindowDeactivated;
            _hookedWindow = window;
            // A modal dialog must not inherit the hidden torch cursor.
            _hookedWindow.Deactivated += OnWindowDeactivated;
        }

        private static void OnWindowDeactivated(object sender, EventArgs e)
        {
            _overlay?.ClearCursor();
        }

        private static void ApplySeasonState(bool forceOverlay = false)
        {
            if (_toggleHost != null && _hostInSeason != InSeason)
            {
                _hostInSeason = InSeason;
                if (InSeason)
                {
                    _toggleHost.Visibility = Visibility.Visible;
                    _toggleHost.Child = BuildToggleButton(_page);
                }
                else
                {
                    // Out of season the whole row disappears, like the
                    // official launcher; the saved choice is left as-is.
                    _toggleHost.Child = null;
                    _toggleButton = null;
                    _toggleState = null;
                    _toggleHost.Visibility = Visibility.Collapsed;
                }
            }
            if (_overlay != null &&
                (forceOverlay || _overlay.EnabledState != Enabled))
                _overlay.SetEnabled(Enabled, _page);
            RefreshToggleText();
        }

        private static Button BuildToggleButton(Page page)
        {
            // Same row shape as the sidebar buttons (59px, ButtonSide
            // background, #353535 hover from the generic template) and
            // the official launcher's two-line "WINTER / オン" label.
            var grid = new Grid { Margin = new Thickness(14, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new SeasonalIcon(SeasonalIcon.Kind.Snowflake);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = "WINTER",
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
                ToolTip = T("冬の装飾（つらら）。ホバーで折れて、カーソルを近づけると松明になって溶けるよ",
                            "Winter icicles. Hover to break them; move close and the cursor becomes a torch that melts them"),
            };
            if (page.TryFindResource("ButtonSide.Static.Background") is Brush bg)
                button.Background = bg;
            if (page.TryFindResource("ButtonSide.Static.Border") is Brush border)
                button.BorderBrush = border;
            button.Click += (s, e) =>
            {
                if (!InSeason) { ApplySeasonState(); return; }
                _enabled = !_enabled;
                if (!SaveEnabled()) _enabled = !_enabled;
                _overlay.SetEnabled(Enabled, page);
                RefreshToggleText();
            };
            _toggleButton = button;
            return button;
        }

        private static void RefreshToggleText()
        {
            if (_toggleState != null)
                _toggleState.Text = _enabled ? T("オン", "On") : T("オフ", "Off");
            if (_toggleButton != null)
                _toggleButton.ToolTip = T(
                    "冬の装飾（つらら）。ホバーで折れて、カーソルを近づけると松明になって溶けるよ",
                    "Winter icicles. Hover to break them; move close and the cursor becomes a torch that melts them");
        }

        private static bool LoadEnabled()
        {
            try
            {
                if (File.Exists(StatePath))
                {
                    var saved = JObject.Parse(File.ReadAllText(StatePath))
                        .Value<bool?>("enabled");
                    if (saved.HasValue) return saved.Value;
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("WinterMode state load failed: " + ex.Message);
            }
            // No saved choice yet: on by default during the season.
            // (Out of season this value is never shown or saved, so a
            // first launch in summer does not lock in "off" for winter.)
            return true;
        }

        private static bool SaveEnabled()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
                string tmp = StatePath + ".tmp";
                File.WriteAllText(tmp,
                    new JObject { ["enabled"] = _enabled }.ToString());
                if (File.Exists(StatePath)) File.Replace(tmp, StatePath, null);
                else File.Move(tmp, StatePath);
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("WinterMode state save failed: " + ex);
                UiFeedback.Warn(
                    "Winterの設定を保存できなかったよ: " + ex.Message,
                    "Could not save the Winter setting: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// Click-through overlay drawing icicles, falling snow, melt drips
    /// and the torch cursor in a single OnRender pass.
    /// </summary>
    internal sealed class WinterOverlay : FrameworkElement
    {
        private sealed class Icicle
        {
            public double X;          // center x
            public double Width;
            public double BaseLength;
            public double Melt;       // 0 = full, 1 = melted away
            public double[] Jag;      // side jag offsets, 0..1 down the icicle
            public double DripCooldown;
        }

        private sealed class Flake
        {
            public double X, Y, Radius, Speed, Phase;
        }

        private sealed class Drip
        {
            public double X, Y, Speed;
        }

        private readonly List<Icicle> _icicles = new List<Icicle>();
        private readonly List<Flake> _flakes = new List<Flake>();
        private readonly List<Drip> _drips = new List<Drip>();
        private readonly Random _random = new Random(20261226);

        private Page _page;
        private bool _enabled;
        private bool _rendering;
        private TimeSpan _lastFrame;
        private Point? _cursor;
        private bool _torchActive;
        private double _builtWidth = -1;
        private const double HeaderOffset = 96; // below title + tabs, over hero

        // Pixel ice palette: flat translucent bands, no smooth gradient,
        // like the official launcher's blocky icicle texture.
        private static readonly Brush IceLight = Freeze(new SolidColorBrush(Color.FromArgb(0xD9, 0xE8, 0xF6, 0xFF)));
        private static readonly Brush IceMid = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0xBF, 0xE3, 0xF7)));
        private static readonly Brush IceDeep = Freeze(new SolidColorBrush(Color.FromArgb(0xB3, 0x8F, 0xC8, 0xEC)));
        private static readonly Brush IceEdge = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush IceShade = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0x5E, 0xA8, 0xDB)));
        private static readonly Brush IceBubble = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush SnowBrush = Freeze(
            new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush DripBrush = Freeze(
            new SolidColorBrush(Color.FromArgb(0xB3, 0xBF, 0xE3, 0xF7)));
        private static readonly Brush StickBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x6B, 0x4A, 0x2B)));
        private static readonly Brush StickDarkBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x4A, 0x32, 0x1D)));
        private static readonly Brush GlowBrush = Freeze(MakeGlow());

        private static Brush Freeze(Brush brush)
        {
            brush.Freeze();
            return brush;
        }

        private static RadialGradientBrush MakeGlow()
        {
            var glow = new RadialGradientBrush();
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x59, 0xFF, 0xB3, 0x47), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x26, 0xFF, 0x8C, 0x2E), 0.55));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0x8C, 0x2E), 1));
            return glow;
        }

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
                ClearCursor();
                Stop();
                return;
            }
            _builtWidth = -1; // rebuild icicles for the current width
            InvalidateVisual();
            Start();
        }

        public void SetCursor(Point point)
        {
            // Pointer over the sidebar (negative overlay coords) must
            // not hide the system cursor or draw a clipped torch/bucket.
            if (point.X < 0 || point.Y < 0 ||
                point.X > ActualWidth || point.Y > ActualHeight)
            {
                ClearCursor();
                return;
            }
            _cursor = point;
            if (AnimationsDisabled && _enabled && ActualWidth > 0)
            {
                // No animation loop, but hovering still breaks icicles
                // as the tooltip promises (torch stays off).
                EnsureLayout(ActualWidth, ActualHeight);
                bool broke = false;
                foreach (var icicle in _icicles)
                {
                    if (icicle.Melt < 0.55 &&
                        Math.Abs(point.X - icicle.X) < icicle.Width / 2 + 3 &&
                        point.Y > HeaderOffset &&
                        point.Y < HeaderOffset + CurrentLength(icicle))
                    {
                        icicle.Melt = 0.92;
                        broke = true;
                    }
                }
                if (broke) InvalidateVisual();
            }
            UpdateTorchState();
        }

        public void ClearCursor()
        {
            _cursor = null;
            UpdateTorchState();
            if (_enabled) InvalidateVisual();
        }

        public void Stop()
        {
            if (_rendering)
            {
                CompositionTarget.Rendering -= OnRendering;
                _rendering = false;
            }
            SetTorchCursor(false);
        }

        private void Start()
        {
            // Keep the loop alive while animations are disabled so
            // re-enabling the setting revives the effect without a
            // toggle/restart; OnRendering skips the actual stepping.
            if (_rendering) return;
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
            _rendering = true;
        }

        // The torch appears (and the system cursor hides) only while the
        // pointer is near the icicle band at the top, like the official
        // launcher; everywhere else the normal cursor stays.
        private bool CursorNearIcicles()
        {
            if (!_enabled || !_cursor.HasValue) return false;
            double y = _cursor.Value.Y;
            if (y < HeaderOffset - 10 || y > HeaderOffset + 320) return false;
            foreach (var icicle in _icicles)
            {
                double length = CurrentLength(icicle);
                if (Math.Abs(_cursor.Value.X - icicle.X) < 110 &&
                    y < HeaderOffset + length + 130)
                    return true;
            }
            return y < HeaderOffset + 40;
        }

        private void UpdateTorchState()
        {
            bool active = _enabled && !AnimationsDisabled && CursorNearIcicles();
            if (active != _torchActive) SetTorchCursor(active);
            if (_enabled) InvalidateVisual();
        }

        private void SetTorchCursor(bool torch)
        {
            _torchActive = torch;
            try
            {
                // Page.Cursor alone loses to child controls that set
                // their own cursor (buttons show Hand next to the
                // torch); OverrideCursor hides it everywhere. The
                // window Deactivated hook clears it for dialogs.
                if (_page != null) _page.Cursor = null;
                if (torch) Mouse.OverrideCursor = Cursors.None;
                else if (Mouse.OverrideCursor == Cursors.None)
                    Mouse.OverrideCursor = null;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("WinterMode cursor change failed: " + ex.Message);
            }
        }

        private static double CurrentLength(Icicle icicle) =>
            icicle.BaseLength * (1 - 0.88 * icicle.Melt);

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
            Step(dt, args.RenderingTime.TotalSeconds);
            InvalidateVisual();
        }

        private void Step(double dt, double time)
        {
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            EnsureLayout(width, height);
            bool torch = _torchActive && _cursor.HasValue;
            foreach (var icicle in _icicles)
            {
                if (_cursor.HasValue && icicle.Melt < 0.55 &&
                    Math.Abs(_cursor.Value.X - icicle.X) < icicle.Width / 2 + 3 &&
                    _cursor.Value.Y > HeaderOffset &&
                    _cursor.Value.Y < HeaderOffset + CurrentLength(icicle))
                {
                    icicle.Melt = 0.92;
                    PlayCrackSound();
                    _drips.Add(new Drip { X = icicle.X, Y = HeaderOffset + CurrentLength(icicle), Speed = 120 });
                }
                bool melting = false;
                if (torch)
                {
                    double dx = Math.Abs(_cursor.Value.X - icicle.X);
                    double reach = HeaderOffset + CurrentLength(icicle) + 130;
                    if (dx < 110 && _cursor.Value.Y < reach)
                    {
                        double strength = (1 - dx / 110) *
                            (1 - Math.Max(0, _cursor.Value.Y - HeaderOffset - CurrentLength(icicle)) / 160);
                        icicle.Melt = Math.Min(1,
                            icicle.Melt + dt * 0.55 * Math.Max(0.15, strength));
                        melting = icicle.Melt < 1;
                    }
                }
                if (!melting)
                {
                    icicle.Melt = Math.Max(0, icicle.Melt - dt / 75);
                }
                else
                {
                    icicle.DripCooldown -= dt;
                    if (icicle.DripCooldown <= 0 && _drips.Count < 40)
                    {
                        icicle.DripCooldown = 0.25 + _random.NextDouble() * 0.7;
                        _drips.Add(new Drip
                        {
                            X = icicle.X + (_random.NextDouble() - 0.5) * 4,
                            Y = HeaderOffset + CurrentLength(icicle) + 2,
                            Speed = 60,
                        });
                    }
                }
            }
            for (int i = _drips.Count - 1; i >= 0; i--)
            {
                var drip = _drips[i];
                drip.Speed += 900 * dt;
                drip.Y += drip.Speed * dt;
                if (drip.Y > height) _drips.RemoveAt(i);
            }
            foreach (var flake in _flakes)
            {
                flake.Y += flake.Speed * dt;
                flake.X += Math.Sin(time * 0.9 + flake.Phase) * 14 * dt;
                if (flake.Y > height + 4)
                {
                    flake.Y = -4;
                    flake.X = _random.NextDouble() * width;
                }
                if (flake.X < -4) flake.X = width + 4;
                else if (flake.X > width + 4) flake.X = -4;
            }
            UpdateTorchState();
        }

        private void EnsureLayout(double width, double height)
        {
            if (Math.Abs(width - _builtWidth) < 24 && _icicles.Count > 0) return;
            _builtWidth = width;
            _icicles.Clear();
            _flakes.Clear();
            double[] clusterAt = { 0.02, 0.16, 0.34, 0.82, 0.96 };
            foreach (double frac in clusterAt)
            {
                double x = width * frac;
                int cluster = 3 + _random.Next(3);
                double clusterBase = 90 + _random.NextDouble() * 150;
                for (int i = 0; i < cluster; i++)
                {
                    double w = 10 + _random.NextDouble() * 14;
                    var jag = new double[7];
                    for (int j = 0; j < jag.Length; j++)
                        jag[j] = 0.7 + _random.NextDouble() * 0.3;
                    _icicles.Add(new Icicle
                    {
                        X = x + w / 2,
                        Width = w,
                        BaseLength = clusterBase * (0.5 + _random.NextDouble() * 0.7),
                        Jag = jag,
                    });
                    x += w * (0.7 + _random.NextDouble() * 0.4);
                }
            }
            int flakeCount = (int)Math.Min(70, Math.Max(24, width / 18));
            for (int i = 0; i < flakeCount; i++)
            {
                _flakes.Add(new Flake
                {
                    X = _random.NextDouble() * width,
                    Y = _random.NextDouble() * Math.Max(height, 1),
                    Radius = 1.2 + _random.NextDouble() * 2.2,
                    Speed = 26 + _random.NextDouble() * 44,
                    Phase = _random.NextDouble() * Math.PI * 2,
                });
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!_enabled || ActualWidth <= 0) return;
            EnsureLayout(ActualWidth, ActualHeight);
            foreach (var icicle in _icicles)
                DrawIcicle(dc, icicle);
            if (!AnimationsDisabled)
            {
                foreach (var flake in _flakes)
                    dc.DrawEllipse(SnowBrush, null,
                        new Point(flake.X, flake.Y),
                        flake.Radius, flake.Radius);
                foreach (var drip in _drips)
                    dc.DrawEllipse(DripBrush, null,
                        new Point(drip.X, drip.Y), 1.8, 2.8);
            }
            if (_torchActive && _cursor.HasValue)
                DrawTorch(dc, _cursor.Value);
        }

        // Blocky pixel icicle: 4px rows snapped to a 2px grid, flat
        // ice bands, white edge highlight, blue shade side, and
        // deterministic bubble/streak pixels inside.
        private void DrawIcicle(DrawingContext dc, Icicle icicle)
        {
            double length = CurrentLength(icicle);
            if (length < 4) return;
            const double rowH = 4;
            int rows = (int)Math.Ceiling(length / rowH);
            int seed = (int)(icicle.X * 7) + (int)icicle.BaseLength;
            for (int r = 0; r < rows; r++)
            {
                double t = rows <= 1 ? 0 : (double)r / (rows - 1);
                double jag = icicle.Jag[Math.Min(icicle.Jag.Length - 1,
                    (int)(t * icicle.Jag.Length))];
                double half = icicle.Width / 2 * (1 - t * 0.86) * jag;
                half = Math.Max(1, Math.Round(half / 2) * 2);
                double x0 = Math.Round((icicle.X - half) / 2) * 2;
                double w = half * 2;
                double y = HeaderOffset + r * rowH;
                int hash = (seed * 31 + r * 17) & 0x7fffffff;
                Brush body = (hash % 5 == 0) ? IceLight
                    : (hash % 5 == 1) ? IceDeep : IceMid;
                dc.DrawRectangle(body, null, new Rect(x0, y, w, rowH + 0.4));
                // Left edge highlight and right shade, pixel columns.
                dc.DrawRectangle(IceEdge, null, new Rect(x0, y, 2, rowH + 0.4));
                if (w >= 8)
                    dc.DrawRectangle(IceShade, null, new Rect(x0 + w - 3, y, 3, rowH + 0.4));
                // Bright core streak near the left third.
                if (w >= 10)
                    dc.DrawRectangle(IceLight, null,
                        new Rect(x0 + Math.Round(w / 3 / 2) * 2, y, 2, rowH + 0.4));
                // Bubbles / internal streak pixels.
                if (hash % 7 == 0 && w >= 8)
                {
                    double bx = x0 + 2 + (hash % Math.Max(1, (int)w - 6));
                    bx = Math.Round(bx / 2) * 2;
                    dc.DrawRectangle(IceBubble, null, new Rect(bx, y, 2, rowH));
                }
                if (hash % 11 == 0 && w >= 12)
                    dc.DrawRectangle(IceDeep, null,
                        new Rect(x0 + w - 6, y, 2, rowH));
            }
            // Pointed tip pixel.
            double tipY = HeaderOffset + rows * rowH;
            dc.DrawRectangle(IceMid, null,
                new Rect(Math.Round(icicle.X / 2) * 2 - 1, tipY, 2, 4));
        }

        private DateTime _lastCrack = DateTime.MinValue;
        private System.Media.SoundPlayer _crackPlayer;
        private System.IO.MemoryStream _crackStream;
        private void PlayCrackSound()
        {
            if ((DateTime.Now - _lastCrack).TotalMilliseconds < 250) return;
            _lastCrack = DateTime.Now;
            try
            {
                const int sampleRate = 44100;
                const double seconds = 0.16;
                int samples = (int)(sampleRate * seconds);
                var stream = new System.IO.MemoryStream();
                using (var writer = new System.IO.BinaryWriter(
                    stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    int dataBytes = samples * 2;
                    writer.Write(new[] { 'R', 'I', 'F', 'F' });
                    writer.Write(36 + dataBytes);
                    writer.Write(new[] { 'W', 'A', 'V', 'E' });
                    writer.Write(new[] { 'f', 'm', 't', ' ' });
                    writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                    writer.Write(sampleRate); writer.Write(sampleRate * 2);
                    writer.Write((short)2); writer.Write((short)16);
                    writer.Write(new[] { 'd', 'a', 't', 'a' });
                    writer.Write(dataBytes);
                    var rng = new Random();
                    for (int i = 0; i < samples; i++)
                    {
                        double t = (double)i / samples;
                        double env = Math.Exp(-t * 14);
                        double v = (rng.NextDouble() * 2 - 1) * env * 0.7
                            + Math.Sin(2 * Math.PI * (2400 - 1400 * t) * i / sampleRate) * env * 0.3;
                        writer.Write((short)(Math.Max(-1, Math.Min(1, v)) * short.MaxValue));
                    }
                    stream.Position = 0;
                }
                // SoundPlayer plays asynchronously from the stream;
                // disposing it immediately (the old using block) could
                // cut the crack off before it sounded. Keep the latest
                // player/stream alive until the next crack replaces it.
                _crackPlayer?.Dispose();
                _crackStream?.Dispose();
                _crackStream = stream;
                _crackPlayer = new System.Media.SoundPlayer(stream);
                _crackPlayer.Play();
            }
            catch (Exception ex) { Trace.WriteLine("Winter crack sound failed: " + ex.Message); }
        }

        private void DrawTorch(DrawingContext dc, Point cursor)
        {
            double time = DateTime.Now.TimeOfDay.TotalSeconds;
            double flicker = Math.Sin(time * 11) * 1.6 + Math.Sin(time * 23 + 1.3) * 1.1;

            // Warm glow around the flame.
            double glowRadius = 95 + flicker * 3;
            dc.DrawEllipse(GlowBrush, null, cursor, glowRadius, glowRadius);

            // Torch held diagonally, flame tip at the pointer position.
            var transform = new RotateTransform(28, cursor.X, cursor.Y);
            dc.PushTransform(transform);
            try
            {
                // Stick below the flame.
                var stick = new StreamGeometry();
                using (var ctx = stick.Open())
                {
                    ctx.BeginFigure(new Point(cursor.X - 3.4, cursor.Y + 12), true, true);
                    ctx.LineTo(new Point(cursor.X + 3.4, cursor.Y + 12), true, false);
                    ctx.LineTo(new Point(cursor.X + 2.4, cursor.Y + 42), true, false);
                    ctx.LineTo(new Point(cursor.X - 2.4, cursor.Y + 42), true, false);
                }
                stick.Freeze();
                dc.DrawGeometry(StickBrush, null, stick);
                dc.DrawRectangle(StickDarkBrush, null,
                    new Rect(cursor.X - 4.2, cursor.Y + 8, 8.4, 7));

                // Layered flame: outer orange, mid yellow, white-hot core.
                DrawFlame(dc, cursor, 10.5 + flicker * 0.5, 24 + flicker,
                    Color.FromArgb(0xE6, 0xF5, 0x7D, 0x1E));
                DrawFlame(dc, new Point(cursor.X, cursor.Y + 5),
                    7 + flicker * 0.35, 16 + flicker * 0.7,
                    Color.FromArgb(0xF2, 0xFF, 0xC9, 0x2E));
                DrawFlame(dc, new Point(cursor.X, cursor.Y + 9),
                    3.6, 9 + flicker * 0.4,
                    Color.FromArgb(0xFF, 0xFF, 0xF3, 0xC4));
            }
            finally
            {
                dc.Pop();
            }
        }

        private static void DrawFlame(DrawingContext dc, Point tip,
            double halfWidth, double height, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var flame = new StreamGeometry();
            using (var ctx = flame.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.BezierTo(
                    new Point(tip.X + halfWidth, tip.Y + height * 0.45),
                    new Point(tip.X + halfWidth * 0.72, tip.Y + height),
                    new Point(tip.X, tip.Y + height), true, false);
                ctx.BezierTo(
                    new Point(tip.X - halfWidth * 0.72, tip.Y + height),
                    new Point(tip.X - halfWidth, tip.Y + height * 0.45),
                    tip, true, false);
            }
            flame.Freeze();
            dc.DrawGeometry(brush, null, flame);
        }
    }
}
