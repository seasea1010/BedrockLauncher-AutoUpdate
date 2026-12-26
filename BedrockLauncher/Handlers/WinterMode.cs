using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        private static bool Ja =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
        private static string T(string ja, string en) => Ja ? ja : en;

        private static string StatePath =>
            Path.Combine(AppContext.BaseDirectory, "data", "winter.json");

        private static WinterOverlay _overlay;
        private static TextBlock _toggleState;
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
            if (_attached || page == null || rootGrid == null) return;
            try
            {
                _enabled = LoadEnabled();

                _overlay = new WinterOverlay { IsHitTestVisible = false };
                Grid.SetColumn(_overlay, 0);
                Grid.SetColumnSpan(_overlay, Math.Max(1, rootGrid.ColumnDefinitions.Count));
                Panel.SetZIndex(_overlay, 900);
                rootGrid.Children.Add(_overlay);

                if (toggleHost != null)
                {
                    if (InSeason)
                    {
                        toggleHost.Child = BuildToggleButton(page);
                    }
                    else
                    {
                        // Out of season the whole row disappears, like
                        // the official launcher; the saved choice in
                        // data/winter.json is left as-is for next year.
                        toggleHost.Visibility = Visibility.Collapsed;
                    }
                }

                page.PreviewMouseMove += (s, e) =>
                {
                    if (!Enabled) return;
                    _overlay.SetCursor(e.GetPosition(rootGrid));
                };
                page.MouseLeave += (s, e) => _overlay.ClearCursor();
                page.Unloaded += (s, e) => _overlay.Stop();

                _overlay.SetEnabled(Enabled, page);
                RefreshToggleText();
                _attached = true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("WinterMode attach failed: " + ex);
            }
        }

        private static Button BuildToggleButton(Page page)
        {
            // Same row shape as the sidebar buttons (59px, ButtonSide
            // background, #353535 hover from the generic template) and
            // the official launcher's two-line "WINTER / オン" label.
            var grid = new Grid { Margin = new Thickness(14, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new TextBlock
            {
                Text = "❄",
                FontSize = 22,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0xBF, 0xE3, 0xF7)),
            };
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
                ToolTip = T("冬の装飾（つららと雪）。カーソルを近づけると松明になってつららが溶けるよ",
                            "Winter decorations (icicles and snow). Move the cursor close and it becomes a torch that melts the icicles"),
            };
            if (page.TryFindResource("ButtonSide.Static.Background") is Brush bg)
                button.Background = bg;
            if (page.TryFindResource("ButtonSide.Static.Border") is Brush border)
                button.BorderBrush = border;
            button.Click += (s, e) =>
            {
                if (!InSeason) return;
                _enabled = !_enabled;
                SaveEnabled();
                _overlay.SetEnabled(Enabled, page);
                RefreshToggleText();
            };
            return button;
        }

        private static void RefreshToggleText()
        {
            if (_toggleState != null)
                _toggleState.Text = _enabled ? T("オン", "On") : T("オフ", "Off");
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

        private static void SaveEnabled()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
                string tmp = StatePath + ".tmp";
                File.WriteAllText(tmp,
                    new JObject { ["enabled"] = _enabled }.ToString());
                if (File.Exists(StatePath)) File.Replace(tmp, StatePath, null);
                else File.Move(tmp, StatePath);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("WinterMode state save failed: " + ex);
                UiFeedback.Warn(
                    "Winterの設定を保存できなかったよ: " + ex.Message,
                    "Could not save the Winter setting: " + ex.Message);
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

        private static readonly Brush IcicleBrush = Freeze(new LinearGradientBrush(
            Color.FromArgb(0xE6, 0xF2, 0xFA, 0xFF),
            Color.FromArgb(0xB3, 0x9F, 0xD4, 0xF2),
            new Point(0, 0), new Point(0, 1)));
        private static readonly Brush FrostBrush = Freeze(new LinearGradientBrush(
            Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            new Point(0, 0), new Point(0, 1)));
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
            _cursor = point;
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
            if (_rendering || AnimationsDisabled) return;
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
            if (y > 300) return false;
            foreach (var icicle in _icicles)
            {
                double length = CurrentLength(icicle);
                if (Math.Abs(_cursor.Value.X - icicle.X) < 110 &&
                    y < length + 130)
                    return true;
            }
            return y < 90; // along the frost band itself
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
                if (_page != null)
                    _page.Cursor = torch ? Cursors.None : null;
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
            if (dt < 1.0 / 32) return; // ~30 fps is plenty for snow
            _lastFrame = args.RenderingTime;
            dt = Math.Min(dt, 0.1);

            // Pause while minimized / hidden: no CPU for invisible snow.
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

            bool torch = _torchActive && _cursor.HasValue;
            foreach (var icicle in _icicles)
            {
                bool melting = false;
                if (torch)
                {
                    double dx = Math.Abs(_cursor.Value.X - icicle.X);
                    double reach = CurrentLength(icicle) + 130;
                    if (dx < 110 && _cursor.Value.Y < reach)
                    {
                        double strength = (1 - dx / 110) *
                            (1 - Math.Max(0, _cursor.Value.Y - CurrentLength(icicle)) / 160);
                        icicle.Melt = Math.Min(1,
                            icicle.Melt + dt * 0.55 * Math.Max(0.15, strength));
                        melting = icicle.Melt < 1;
                    }
                }
                if (!melting)
                {
                    // Slowly refreeze so the decoration comes back.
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
                            Y = CurrentLength(icicle) + 2,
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

            UpdateTorchState();
        }

        private void EnsureLayout(double width, double height)
        {
            if (Math.Abs(width - _builtWidth) < 24 && _icicles.Count > 0) return;
            _builtWidth = width;
            _icicles.Clear();
            _flakes.Clear();

            // Clusters of icicles along the top, denser at the edges
            // like the official launcher's key art.
            double x = 6;
            while (x < width - 6)
            {
                int cluster = 2 + _random.Next(4);
                double clusterBase = 46 + _random.NextDouble() * 130;
                for (int i = 0; i < cluster && x < width - 6; i++)
                {
                    double w = 9 + _random.NextDouble() * 15;
                    var jag = new double[5];
                    for (int j = 0; j < jag.Length; j++)
                        jag[j] = 0.55 + _random.NextDouble() * 0.45;
                    _icicles.Add(new Icicle
                    {
                        X = x + w / 2,
                        Width = w,
                        BaseLength = clusterBase * (0.45 + _random.NextDouble() * 0.75),
                        Jag = jag,
                    });
                    x += w * (0.55 + _random.NextDouble() * 0.5);
                }
                x += 26 + _random.NextDouble() * 90;
            }

            int flakeCount = (int)Math.Min(90, Math.Max(30, width / 16));
            for (int i = 0; i < flakeCount; i++)
            {
                _flakes.Add(new Flake
                {
                    X = _random.NextDouble() * width,
                    Y = _random.NextDouble() * Math.Max(height, 1),
                    Radius = 1.1 + _random.NextDouble() * 2.2,
                    Speed = 26 + _random.NextDouble() * 52,
                    Phase = _random.NextDouble() * Math.PI * 2,
                });
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!_enabled || ActualWidth <= 0) return;
            EnsureLayout(ActualWidth, ActualHeight);

            // Frost band along the very top.
            dc.DrawRectangle(FrostBrush, null,
                new Rect(0, 0, ActualWidth, 16));

            foreach (var icicle in _icicles)
            {
                double length = CurrentLength(icicle);
                if (length < 3) continue;
                double half = icicle.Width / 2;
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(new Point(icicle.X - half, -2), true, true);
                    int steps = icicle.Jag.Length;
                    for (int i = 0; i < steps; i++)
                    {
                        double t = (i + 1.0) / (steps + 1);
                        double inset = half * (1 - t * 0.82) * icicle.Jag[i];
                        ctx.LineTo(new Point(icicle.X - inset, length * t), true, false);
                    }
                    ctx.LineTo(new Point(icicle.X, length), true, false);
                    for (int i = steps - 1; i >= 0; i--)
                    {
                        double t = (i + 1.0) / (steps + 1);
                        double inset = half * (1 - t * 0.82) * icicle.Jag[i];
                        ctx.LineTo(new Point(icicle.X + inset, length * t), true, false);
                    }
                    ctx.LineTo(new Point(icicle.X + half, -2), true, false);
                }
                geometry.Freeze();
                dc.DrawGeometry(IcicleBrush, null, geometry);
                // Bright core line for the glassy look.
                dc.DrawLine(new Pen(SnowBrush, 1.4),
                    new Point(icicle.X, 0), new Point(icicle.X, length * 0.82));
            }

            if (!AnimationsDisabled)
            {
                foreach (var flake in _flakes)
                    dc.DrawEllipse(SnowBrush, null,
                        new Point(flake.X, flake.Y), flake.Radius, flake.Radius);
                foreach (var drip in _drips)
                    dc.DrawEllipse(DripBrush, null,
                        new Point(drip.X, drip.Y), 1.8, 2.8);
            }

            if (_torchActive && _cursor.HasValue)
                DrawTorch(dc, _cursor.Value);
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
