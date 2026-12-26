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
    /// Tricks mode, modelled on the official Minecraft Launcher's
    /// Halloween seasonal feature: jack-o'-lanterns drift down the main
    /// page and, every so often, an enderman silhouette appears holding
    /// a block, vanishing at the first mouse or key input (the official
    /// one also moves UI elements around; here the UI is left alone and
    /// only the held block jitters, so nothing can break). Like Winter
    /// it is seasonal: the toggle row and the effect only exist from
    /// Oct 20 through Nov 3. Outside that window the toggle is hidden
    /// and no effect runs, but the saved choice in data/tricks.json is
    /// kept untouched so it revives next year. Default is on in season.
    /// Everything is drawn by one click-through overlay element updated
    /// at ~30 fps only while enabled, visible and not minimized.
    /// Strings are an in-code JA/EN dictionary (language files untouched).
    /// </summary>
    internal static class TricksMode
    {
        private static bool Ja => UiFeedback.IsJapanese;
        private static string T(string ja, string en) => Ja ? ja : en;

        private static string StatePath =>
            Path.Combine(AppContext.BaseDirectory, "data", "tricks.json");

        private static TricksOverlay _overlay;
        private static TextBlock _toggleState;
        private static Button _toggleButton;
        private static Page _page;
        private static Border _toggleHost;
        private static DispatcherTimer _seasonTimer;
        private static bool? _hostInSeason;
        private static bool _enabled;
        private static bool _attached;

        /// <summary>Tricks season: Oct 20 through Nov 3.</summary>
        public static bool InSeason
        {
            get
            {
                var now = DateTime.Now;
                if (now.Month == 10) return now.Day >= 20;
                if (now.Month == 11) return now.Day <= 3;
                return false;
            }
        }

        /// <summary>Effective state: saved choice, but only in season.</summary>
        public static bool Enabled => InSeason && _enabled;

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
                _enabled = LoadEnabled();

                _overlay = new TricksOverlay { IsHitTestVisible = false };
                // Content column only, like Winter: pumpkins and the
                // enderman must not drift over the sidebar buttons.
                Grid.SetColumn(_overlay,
                    Math.Max(0, rootGrid.ColumnDefinitions.Count - 1));
                Panel.SetZIndex(_overlay, 899);
                rootGrid.Children.Add(_overlay);

                // The enderman vanishes at the first input, like the
                // official launcher. Input is never consumed.
                page.PreviewMouseMove += (s, e) =>
                {
                    if (ReferenceEquals(page, _page) && Enabled)
                        _overlay.OnInput();
                };
                page.PreviewMouseDown += (s, e) =>
                {
                    if (ReferenceEquals(page, _page) && Enabled)
                        _overlay.OnInput();
                };
                page.PreviewKeyDown += (s, e) =>
                {
                    if (ReferenceEquals(page, _page) && Enabled)
                        _overlay.OnInput();
                };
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
                Trace.WriteLine("TricksMode attach failed: " + ex);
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
                    _toggleHost.Child = BuildToggleButton(_page);
                }
                else
                {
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
            var grid = new Grid { Margin = new Thickness(14, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new SeasonalIcon(SeasonalIcon.Kind.JackOLantern);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = "TRICKS",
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
                ToolTip = T("ハロウィンの装飾（ジャック・オ・ランタンとエンダーマン）。入力するとエンダーマンは消えるよ",
                            "Halloween decorations (jack-o'-lanterns and an enderman). Any input makes the enderman vanish"),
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
                    "ハロウィンの装飾（ジャック・オ・ランタンとエンダーマン）。入力するとエンダーマンは消えるよ",
                    "Halloween decorations (jack-o'-lanterns and an enderman). Any input makes the enderman vanish");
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
                Trace.WriteLine("TricksMode state load failed: " + ex.Message);
            }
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
                Trace.WriteLine("TricksMode state save failed: " + ex);
                UiFeedback.Warn(
                    "Tricksの設定を保存できなかったよ: " + ex.Message,
                    "Could not save the Tricks setting: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// Click-through overlay drawing falling jack-o'-lanterns and the
    /// occasional enderman in a single OnRender pass.
    /// </summary>
    internal sealed class TricksOverlay : FrameworkElement
    {
        private sealed class Pumpkin
        {
            public double X, Y, Size, Speed, Phase, Spin;
        }

        private sealed class Mote
        {
            public double X, Y, Life;
        }

        private readonly List<Pumpkin> _pumpkins = new List<Pumpkin>();
        private readonly List<Mote> _motes = new List<Mote>();
        private readonly Random _random = new Random(20261031);

        private Page _page;
        private bool _enabled;
        private bool _rendering;
        private TimeSpan _lastFrame;
        private double _builtWidth = -1;

        // Enderman state: hidden -> fading in -> staring -> gone on input.
        private double _endermanTimer = 18;   // seconds until next visit
        private double _endermanAlpha;        // 0..1
        private double _endermanX, _endermanY, _endermanScale = 1;
        private bool _endermanPresent;
        private bool _endermanLeaving;

        private static readonly Brush PumpkinBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xE8, 0x7B, 0x1E)));
        private static readonly Brush PumpkinDarkBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xC2, 0x5F, 0x12)));
        private static readonly Brush StemBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x4E, 0x7A, 0x2E)));
        private static readonly Brush FaceBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xFF, 0xD9, 0x4D)));
        private static readonly Brush BodyBrush = Freeze(
            new SolidColorBrush(Color.FromArgb(0xE6, 0x0B, 0x0B, 0x10)));
        private static readonly Brush EyeBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xD8, 0x8C, 0xFF)));
        private static readonly Brush MoteBrush = Freeze(
            new SolidColorBrush(Color.FromArgb(0xB3, 0xB0, 0x6C, 0xE8)));
        private static readonly Brush BlockBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x5A, 0x8F, 0x3E)));
        private static readonly Brush BlockTopBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x7A, 0xB8, 0x52)));

        private static Brush Freeze(Brush brush)
        {
            brush.Freeze();
            return brush;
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
                _endermanPresent = false;
                _endermanAlpha = 0;
                Stop();
                return;
            }
            _builtWidth = -1;
            InvalidateVisual();
            Start();
        }

        /// <summary>Any mouse/key input scares the enderman away.</summary>
        public void OnInput()
        {
            if (_endermanPresent && !_endermanLeaving)
                _endermanLeaving = true;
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

            Step(dt, args.RenderingTime.TotalSeconds);
            InvalidateVisual();
        }

        private void Step(double dt, double time)
        {
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            EnsureLayout(width, height);

            foreach (var p in _pumpkins)
            {
                p.Y += p.Speed * dt;
                p.X += Math.Sin(time * 0.8 + p.Phase) * 18 * dt;
                if (p.Y > height + p.Size)
                {
                    p.Y = -p.Size;
                    p.X = _random.NextDouble() * width;
                }
                if (p.X < -p.Size) p.X = width + p.Size;
                else if (p.X > width + p.Size) p.X = -p.Size;
            }

            // Enderman visits: fade in at a random spot, stare until
            // input (or a while passes), fade out in a puff of motes.
            if (!_endermanPresent)
            {
                _endermanTimer -= dt;
                if (_endermanTimer <= 0)
                {
                    _endermanPresent = true;
                    _endermanLeaving = false;
                    _endermanAlpha = 0;
                    _endermanScale = 0.8 + _random.NextDouble() * 0.5;
                    // Keep the whole figure (about 216*scale tall,
                    // ground at Y+130*scale) inside the content area
                    // instead of clipping its legs/head at the edges.
                    double halfW = 60 * _endermanScale;
                    _endermanX = Math.Min(Math.Max(
                        width * (0.18 + _random.NextDouble() * 0.64),
                        halfW), Math.Max(halfW, width - halfW));
                    double ground = height * (0.55 + _random.NextDouble() * 0.35);
                    ground = Math.Min(ground, height - 8);
                    ground = Math.Max(ground,
                        Math.Min(height - 8, 224 * _endermanScale));
                    _endermanY = ground - 130 * _endermanScale;
                    _endermanTimer = 14 + _random.NextDouble() * 10;
                }
            }
            else
            {
                if (_endermanLeaving)
                {
                    _endermanAlpha -= dt * 3.2;
                    if (_endermanAlpha <= 0)
                    {
                        _endermanAlpha = 0;
                        _endermanPresent = false;
                        _endermanTimer = 25 + _random.NextDouble() * 35;
                    }
                }
                else
                {
                    _endermanAlpha = Math.Min(1, _endermanAlpha + dt * 1.4);
                    _endermanTimer -= dt;
                    if (_endermanTimer <= 0) _endermanLeaving = true;
                }
                if (_endermanPresent && _motes.Count < 30 &&
                    _random.NextDouble() < dt * 14)
                {
                    _motes.Add(new Mote
                    {
                        X = _endermanX + (_random.NextDouble() - 0.5) * 90 * _endermanScale,
                        Y = _endermanY + (_random.NextDouble() - 0.5) * 220 * _endermanScale,
                        Life = 1,
                    });
                }
            }

            for (int i = _motes.Count - 1; i >= 0; i--)
            {
                _motes[i].Life -= dt * 0.9;
                _motes[i].Y -= 12 * dt;
                if (_motes[i].Life <= 0) _motes.RemoveAt(i);
            }
        }

        private void EnsureLayout(double width, double height)
        {
            if (Math.Abs(width - _builtWidth) < 24 && _pumpkins.Count > 0) return;
            _builtWidth = width;
            _pumpkins.Clear();
            int count = (int)Math.Min(22, Math.Max(8, width / 64));
            for (int i = 0; i < count; i++)
            {
                _pumpkins.Add(new Pumpkin
                {
                    X = _random.NextDouble() * width,
                    Y = _random.NextDouble() * Math.Max(height, 1),
                    Size = 13 + _random.NextDouble() * 17,
                    Speed = 22 + _random.NextDouble() * 38,
                    Phase = _random.NextDouble() * Math.PI * 2,
                    Spin = (_random.NextDouble() - 0.5) * 24,
                });
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!_enabled || ActualWidth <= 0) return;
            EnsureLayout(ActualWidth, ActualHeight);
            double time = DateTime.Now.TimeOfDay.TotalSeconds;

            if (AnimationsDisabled)
            {
                // Static pumpkins resting in the bottom corners only.
                DrawPumpkin(dc, 42, ActualHeight - 92, 30, 0, time);
                DrawPumpkin(dc, ActualWidth - 42, ActualHeight - 92, 30, 0, time);
                return;
            }

            foreach (var p in _pumpkins)
                DrawPumpkin(dc, p.X, p.Y, p.Size,
                    Math.Sin(time * 0.7 + p.Phase) * p.Spin, time + p.Phase);

            if (_endermanPresent && _endermanAlpha > 0)
                DrawEnderman(dc, time);

            foreach (var mote in _motes)
            {
                var brush = new SolidColorBrush(
                    Color.FromArgb((byte)(0xB3 * Math.Max(0, mote.Life)),
                        0xB0, 0x6C, 0xE8));
                brush.Freeze();
                dc.DrawRectangle(brush, null, new Rect(mote.X, mote.Y, 3, 3));
            }
        }

        private void DrawPumpkin(DrawingContext dc, double x, double y,
            double size, double angle, double time)
        {
            dc.PushTransform(new RotateTransform(angle, x, y));
            try
            {
                double w = size, h = size * 0.86;
                // Body with side ribs.
                dc.DrawEllipse(PumpkinBrush, null, new Point(x, y), w / 2, h / 2);
                dc.DrawEllipse(PumpkinDarkBrush, null,
                    new Point(x - w * 0.27, y), w * 0.16, h * 0.46);
                dc.DrawEllipse(PumpkinDarkBrush, null,
                    new Point(x + w * 0.27, y), w * 0.16, h * 0.46);
                dc.DrawEllipse(PumpkinBrush, null, new Point(x, y), w * 0.30, h / 2);
                // Stem.
                var stem = new StreamGeometry();
                using (var ctx = stem.Open())
                {
                    ctx.BeginFigure(new Point(x - w * 0.07, y - h / 2), true, true);
                    ctx.LineTo(new Point(x + w * 0.02, y - h / 2 - size * 0.22), true, false);
                    ctx.LineTo(new Point(x + w * 0.13, y - h / 2 - size * 0.20), true, false);
                    ctx.LineTo(new Point(x + w * 0.08, y - h / 2), true, false);
                }
                stem.Freeze();
                dc.DrawGeometry(StemBrush, null, stem);

                // Carved face, flickering like a candle inside.
                double flicker = 0.82 + 0.18 * Math.Sin(time * 9 + x);
                var face = new SolidColorBrush(Color.FromArgb(
                    (byte)(255 * flicker), 0xFF, 0xD9, 0x4D));
                face.Freeze();
                DrawTriangle(dc, face,
                    x - w * 0.24, y - h * 0.10, w * 0.17, h * 0.20);
                DrawTriangle(dc, face,
                    x + w * 0.24, y - h * 0.10, w * 0.17, h * 0.20);
                DrawTriangle(dc, face, x, y + h * 0.06, w * 0.11, h * 0.14);
                // Jagged grin.
                var grin = new StreamGeometry();
                using (var ctx = grin.Open())
                {
                    double gy = y + h * 0.22, gw = w * 0.30, tooth = h * 0.09;
                    ctx.BeginFigure(new Point(x - gw, gy), true, true);
                    for (int i = 1; i <= 6; i++)
                    {
                        double gx = x - gw + gw * 2 * i / 6;
                        ctx.LineTo(new Point(gx, gy + (i % 2 == 0 ? 0 : tooth)), true, false);
                    }
                    ctx.LineTo(new Point(x + gw, gy + h * 0.16), true, false);
                    ctx.LineTo(new Point(x - gw, gy + h * 0.16), true, false);
                }
                grin.Freeze();
                dc.DrawGeometry(face, null, grin);
            }
            finally
            {
                dc.Pop();
            }
        }

        private static void DrawTriangle(DrawingContext dc, Brush brush,
            double cx, double cy, double w, double h)
        {
            var tri = new StreamGeometry();
            using (var ctx = tri.Open())
            {
                ctx.BeginFigure(new Point(cx, cy - h / 2), true, true);
                ctx.LineTo(new Point(cx + w / 2, cy + h / 2), true, false);
                ctx.LineTo(new Point(cx - w / 2, cy + h / 2), true, false);
            }
            tri.Freeze();
            dc.DrawGeometry(brush, null, tri);
        }

        private void DrawEnderman(DrawingContext dc, double time)
        {
            double s = _endermanScale;
            double x = _endermanX, groundY = _endermanY + 130 * s;
            dc.PushOpacity(_endermanAlpha);
            try
            {
                // Long legs, slim torso, long arms, small head: the
                // classic silhouette, all near-black.
                double legW = 11 * s, legH = 105 * s;
                dc.DrawRectangle(BodyBrush, null,
                    new Rect(x - legW - 3 * s, groundY - legH, legW, legH));
                dc.DrawRectangle(BodyBrush, null,
                    new Rect(x + 3 * s, groundY - legH, legW, legH));
                double torsoW = 34 * s, torsoH = 78 * s;
                double torsoY = groundY - legH - torsoH;
                dc.DrawRectangle(BodyBrush, null,
                    new Rect(x - torsoW / 2, torsoY, torsoW, torsoH));
                double armW = 9 * s, armH = 118 * s;
                dc.DrawRectangle(BodyBrush, null,
                    new Rect(x - torsoW / 2 - armW - 2 * s, torsoY + 4 * s, armW, armH));
                dc.DrawRectangle(BodyBrush, null,
                    new Rect(x + torsoW / 2 + 2 * s, torsoY + 4 * s, armW, armH));
                double head = 30 * s;
                double headY = torsoY - head - 3 * s;
                dc.DrawRectangle(BodyBrush, null,
                    new Rect(x - head / 2, headY, head, head));
                // Glowing purple eyes.
                double eyeW = 8 * s, eyeH = 2.6 * s;
                dc.DrawRectangle(EyeBrush, null,
                    new Rect(x - head * 0.34, headY + head * 0.44, eyeW, eyeH));
                dc.DrawRectangle(EyeBrush, null,
                    new Rect(x + head * 0.34 - eyeW, headY + head * 0.44, eyeW, eyeH));

                // The block it "picked up", jittering in front of its
                // hands instead of moving real UI elements.
                double jitterX = Math.Sin(time * 13) * 2.2;
                double jitterY = Math.Cos(time * 17) * 2.2;
                double block = 30 * s;
                double bx = x - block / 2 + jitterX;
                double by = torsoY + torsoH * 0.55 + jitterY;
                dc.DrawRectangle(BlockBrush, null, new Rect(bx, by, block, block));
                dc.DrawRectangle(BlockTopBrush, null,
                    new Rect(bx, by, block, block * 0.30));
            }
            finally
            {
                dc.Pop();
            }
        }
    }
}
