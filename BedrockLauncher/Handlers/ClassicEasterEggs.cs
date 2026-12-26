using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BedrockLauncher.Pages;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Easter eggs from the old official Minecraft Launcher, always on:
    /// hovering the big play button for a few seconds makes a random
    /// mob peek in at the bottom-right; a translucent creeper face sits
    /// in the top-right corner (1 in 11 launches it is a shrug instead)
    /// and clicking it toggles a white inverted version; Ctrl+B plays
    /// a synthesized experience-orb ping (no external audio assets).
    /// Drawn by one click-through overlay; input is observed, never
    /// consumed, so the UI cannot break.
    /// </summary>
    internal static class ClassicEasterEggs
    {
        private static ClassicOverlay _overlay;
        private static Page _page;
        private static Window _hookedWindow;
        private static bool _attached;
        private static readonly Random Random = new Random();

        // 1 in 11 launches shows the shrug instead of the creeper.
        internal static readonly bool ShowShrug = Random.Next(11) == 0;
        internal static bool Inverted;

        internal const double FaceMargin = 8, FaceY = 8, FaceSize = 30;

        // Top-right corner of the client area. The window uses the
        // standard Windows caption, so the minimize/maximize/close
        // buttons sit outside this area and never overlap the face.
        internal static Rect FaceRect(double width)
        {
            double w = ShowShrug ? 78 : FaceSize;
            return new Rect(Math.Max(0, width - FaceMargin - w),
                FaceY, w, FaceSize);
        }

        public static void Attach(Page page, Grid rootGrid)
        {
            if (page == null || rootGrid == null) return;
            if (_attached && ReferenceEquals(page, _page)) return;
            try
            {
                if (_attached)
                {
                    if (_overlay?.Parent is Panel oldParent)
                        oldParent.Children.Remove(_overlay);
                    _attached = false;
                }
                _page = page;
                _overlay = new ClassicOverlay { IsHitTestVisible = false };
                // Content column only, like the seasonal overlays; the
                // corner face/mob anchor to its right edge either way.
                Grid.SetColumn(_overlay,
                    Math.Max(0, rootGrid.ColumnDefinitions.Count - 1));
                Panel.SetZIndex(_overlay, 896);
                rootGrid.Children.Add(_overlay);

                page.PreviewMouseMove += (s, e) =>
                {
                    if (ReferenceEquals(page, _page))
                        _overlay.OnMouseMove(page, e.GetPosition(rootGrid));
                };
                page.MouseLeave += (s, e) =>
                {
                    if (ReferenceEquals(page, _page))
                        _overlay.ClearHover();
                };
                page.PreviewMouseDown += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page)) return;
                    if (e.ChangedButton != MouseButton.Left) return;
                    var pos = e.GetPosition(rootGrid);
                    if (FaceRect(rootGrid.ActualWidth).Contains(pos))
                    {
                        Inverted = !Inverted;
                        _overlay.InvalidateVisual();
                        ShowFaceToast();
                    }
                };
                // Ctrl+B on the window only, registered once: the old
                // page+window pair both fired for one press (tunnelling
                // PreviewKeyDown passes through both), playing the ping
                // twice, and every Loaded added another window handler.
                page.Loaded += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page)) return;
                    var window = Window.GetWindow(page);
                    if (window == null ||
                        ReferenceEquals(window, _hookedWindow)) return;
                    if (_hookedWindow != null)
                        _hookedWindow.PreviewKeyDown -= OnWindowPreviewKeyDown;
                    _hookedWindow = window;
                    _hookedWindow.PreviewKeyDown += OnWindowPreviewKeyDown;
                    _overlay.SetPage(page);
                };
                page.Unloaded += (s, e) =>
                {
                    if (ReferenceEquals(page, _page)) _overlay.Stop();
                };
                _overlay.SetPage(page);
                _attached = true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ClassicEasterEggs attach failed: " + ex);
            }
        }

        private static void OnWindowPreviewKeyDown(object sender,
            KeyEventArgs e)
        {
            if (e.Key == Key.B &&
                (Keyboard.Modifiers & ModifierKeys.Control) != 0 &&
                !e.IsRepeat)
                PlayOrbSound();
        }

        private static DateTime _lastFaceToast = DateTime.MinValue;

        /// <summary>
        /// Advancement-style toast for clicking the corner face.
        /// Display only: no new egg is recorded, so the 188 total and
        /// the discovered count stay exactly as they are. A short
        /// cooldown keeps rapid clicking from queueing a stack.
        /// </summary>
        private static void ShowFaceToast()
        {
            try
            {
                if ((DateTime.Now - _lastFaceToast).TotalSeconds < 5)
                    return;
                _lastFaceToast = DateTime.Now;
                bool ja = UiFeedback.IsJapanese;
                // No egg is recorded for the face, so the title must
                // not claim an advancement was made; it only shows the
                // current progress.
                string title = "EasterEgg " +
                    EasterEggs.DiscoveredCount + "/" +
                    EasterEggs.TotalCount;
                string body = ShowShrug
                    ? (ja
                        ? "¯\\_(ツ)_/¯\n11分の1の顔を見つけた"
                        : "¯\\_(ツ)_/¯\nYou found the 1-in-11 face")
                    : (ja
                        ? "クリーパー接近中\n右上の顔をクリックした"
                        : "Creeper Approaching\nYou clicked the corner face");
                InAppToast.Show(title, body, seconds: 5,
                    iconGlyph: "★");
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ClassicEasterEggs toast failed: " +
                    ex.Message);
            }
        }

        /// <summary>
        /// Synthesized XP-orb ping: a short sine sweep with harmonics
        /// and a random pitch, generated as an in-memory WAV.
        /// </summary>
        private static System.Media.SoundPlayer _orbPlayer;
        private static MemoryStream _orbStream;

        private static void PlayOrbSound()
        {
            try
            {
                const int sampleRate = 44100;
                const double seconds = 0.28;
                int samples = (int)(sampleRate * seconds);
                double baseFreq = 880 * Math.Pow(2,
                    Random.Next(-4, 8) / 12.0);
                var stream = new MemoryStream();
                using (var writer = new BinaryWriter(
                    stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    int dataBytes = samples * 2;
                    writer.Write(new[] { 'R', 'I', 'F', 'F' });
                    writer.Write(36 + dataBytes);
                    writer.Write(new[] { 'W', 'A', 'V', 'E' });
                    writer.Write(new[] { 'f', 'm', 't', ' ' });
                    writer.Write(16);
                    writer.Write((short)1);          // PCM
                    writer.Write((short)1);          // mono
                    writer.Write(sampleRate);
                    writer.Write(sampleRate * 2);
                    writer.Write((short)2);
                    writer.Write((short)16);
                    writer.Write(new[] { 'd', 'a', 't', 'a' });
                    writer.Write(dataBytes);
                    double phase = 0;
                    for (int i = 0; i < samples; i++)
                    {
                        double t = (double)i / samples;
                        double freq = baseFreq * (1 + 0.9 * t);
                        phase += 2 * Math.PI * freq / sampleRate;
                        double envelope = Math.Sin(Math.PI * Math.Min(1, t * 1.15)) *
                            Math.Exp(-3.2 * t);
                        double value = Math.Sin(phase) * 0.72 +
                            Math.Sin(phase * 2) * 0.20 +
                            Math.Sin(phase * 3) * 0.08;
                        short sample = (short)(value * envelope * 0.55 * short.MaxValue);
                        writer.Write(sample);
                    }
                    stream.Position = 0;
                }
                // Play() is asynchronous over the stream; keep the
                // latest player/stream alive until the next ping.
                _orbPlayer?.Dispose();
                _orbStream?.Dispose();
                _orbStream = stream;
                _orbPlayer = new System.Media.SoundPlayer(stream);
                _orbPlayer.Play();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ClassicEasterEggs orb sound failed: " + ex.Message);
                try { Console.Beep(1320, 120); } catch { }
            }
        }
    }

    /// <summary>
    /// Click-through overlay: creeper face / shrug in the top-right and
    /// the random mob that peeks in after hovering the play button.
    /// </summary>
    internal sealed class ClassicOverlay : FrameworkElement
    {
        private Page _page;
        private bool _rendering;
        private TimeSpan _lastFrame;

        private object _hoverTarget;
        private DateTime _hoverSince;
        private bool _mobShownForHover;

        private int _mobKind = -1;      // -1 = none
        private double _mobAlpha;
        private double _mobTimer;
        private readonly Random _random = new Random();

        private bool AnimationsDisabled
        {
            get
            {
                try { return Properties.LauncherSettings.Default.DisableAnimations; }
                catch { return false; }
            }
        }

        public void SetPage(Page page)
        {
            _page = page;
            InvalidateVisual();
            Start();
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
            if (_rendering) return;
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
            _rendering = true;
        }

        public void ClearHover()
        {
            _hoverTarget = null;
            _mobShownForHover = false;
        }

        public void OnMouseMove(Page page, Point pos)
        {
            if (AnimationsDisabled) return;
            object target = null;
            try
            {
                var hit = VisualTreeHelper.HitTest(page, pos);
                DependencyObject node = hit?.VisualHit;
                while (node != null)
                {
                    if (node is Button button &&
                        (button.Name == "MainPlayButton" ||
                         button.Name == "EditorPlayButton"))
                    {
                        target = button;
                        break;
                    }
                    node = VisualTreeHelper.GetParent(node);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ClassicEasterEggs hit test failed: " + ex.Message);
            }

            if (!ReferenceEquals(target, _hoverTarget))
            {
                _hoverTarget = target;
                _hoverSince = DateTime.Now;
                _mobShownForHover = false;
            }
        }

        private void OnRendering(object sender, EventArgs e)
        {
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

            var window = _page != null ? Window.GetWindow(_page) : null;
            if (!IsVisible || (window != null &&
                (window.WindowState == WindowState.Minimized || !window.IsVisible)))
                return;

            bool changed = false;

            if (AnimationsDisabled)
            {
                // A hover recorded before animations were disabled, or
                // a mob already out, must not linger/summon now.
                if (_mobKind >= 0) { _mobKind = -1; _mobAlpha = 0; changed = true; }
                ClearHover();
                if (changed) InvalidateVisual();
                return;
            }
            // Navigating away (or the button being disabled/hidden)
            // while hovering must not summon the mob on another page.
            if (_hoverTarget is FrameworkElement hoverElement &&
                !hoverElement.IsVisible)
                ClearHover();

            // A few seconds of hovering the play button summons a mob.
            if (_hoverTarget != null && !_mobShownForHover &&
                (DateTime.Now - _hoverSince).TotalSeconds >= 2.5)
            {
                _mobShownForHover = true;
                _mobKind = _random.Next(8);
                _mobTimer = 6;
                changed = true;
            }

            if (_mobKind >= 0)
            {
                _mobTimer -= dt;
                double target = _mobTimer > 1 ? 1 : Math.Max(0, _mobTimer);
                _mobAlpha += (target - _mobAlpha) * Math.Min(1, dt * 5);
                if (_mobTimer <= 0 && _mobAlpha < 0.02)
                {
                    _mobKind = -1;
                    _mobAlpha = 0;
                }
                changed = true;
            }

            if (changed) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (ActualWidth <= 0) return;
            DrawCornerFace(dc);
            if (_mobKind >= 0 && _mobAlpha > 0)
                DrawMob(dc);
        }

        private void DrawCornerFace(DrawingContext dc)
        {
            var rect = ClassicEasterEggs.FaceRect(ActualWidth);
            double x = rect.X, y = rect.Y;
            double s = ClassicEasterEggs.FaceSize;
            dc.PushOpacity(0.20);
            try
            {
                if (ClassicEasterEggs.ShowShrug)
                {
                    var text = new FormattedText("¯\\_(ツ)_/¯",
                        System.Globalization.CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 13,
                        ClassicEasterEggs.Inverted ? Brushes.Black : Brushes.White,
                        1.0);
                    dc.DrawText(text, new Point(
                        x + rect.Width - text.Width, y + 10));
                    return;
                }
                DrawCreeperFace(dc, x, y, s, ClassicEasterEggs.Inverted);
            }
            finally { dc.Pop(); }
        }

        private static void DrawCreeperFace(DrawingContext dc,
            double x, double y, double s, bool inverted)
        {
            var face = new SolidColorBrush(inverted
                ? Color.FromRgb(0xF2, 0xF2, 0xF2)
                : Color.FromRgb(0x4D, 0xC8, 0x3E));
            var dark = new SolidColorBrush(inverted
                ? Color.FromRgb(0x1A, 0x1A, 0x1A)
                : Color.FromRgb(0x14, 0x2B, 0x10));
            face.Freeze(); dark.Freeze();
            dc.DrawRectangle(face, null, new Rect(x, y, s, s));
            double u = s / 8;
            // Eyes.
            dc.DrawRectangle(dark, null, new Rect(x + u, y + u * 2, u * 2, u * 2));
            dc.DrawRectangle(dark, null, new Rect(x + u * 5, y + u * 2, u * 2, u * 2));
            // Nose and mouth.
            dc.DrawRectangle(dark, null, new Rect(x + u * 3, y + u * 4, u * 2, u * 2));
            dc.DrawRectangle(dark, null, new Rect(x + u * 2, y + u * 5, u, u * 3));
            dc.DrawRectangle(dark, null, new Rect(x + u * 5, y + u * 5, u, u * 3));
            dc.DrawRectangle(dark, null, new Rect(x + u * 3, y + u * 6, u * 2, u * 2));
        }

        private void DrawMob(DrawingContext dc)
        {
            double s = 92;
            double x = ActualWidth - s - 26;
            double y = ActualHeight - s - 30 +
                (1 - _mobAlpha) * 26;
            dc.PushOpacity(_mobAlpha);
            try
            {
                switch (_mobKind)
                {
                    case 0: DrawCreeperFace(dc, x, y, s, false); break;
                    case 1: DrawFace(dc, x, y, s,
                        Color.FromRgb(0x3E, 0x7A, 0x4D), // zombie
                        Color.FromRgb(0x14, 0x2B, 0x1A),
                        Color.FromRgb(0x2B, 0x5C, 0x3A)); break;
                    case 2: DrawFace(dc, x, y, s,
                        Color.FromRgb(0xD8, 0xD8, 0xD8), // skeleton
                        Color.FromRgb(0x1A, 0x1A, 0x1A),
                        Color.FromRgb(0xA8, 0xA8, 0xA8)); break;
                    case 3: DrawSpider(dc, x, y, s); break;
                    case 4: DrawEndermanFace(dc, x, y, s); break;
                    case 5: DrawFace(dc, x, y, s,
                        Color.FromRgb(0xF2, 0xA8, 0xB8), // pig
                        Color.FromRgb(0x1A, 0x1A, 0x1A),
                        Color.FromRgb(0xE8, 0x8C, 0xA0)); break;
                    case 6: DrawFace(dc, x, y, s,
                        Color.FromRgb(0xF2, 0xF2, 0xF2), // sheep
                        Color.FromRgb(0x1A, 0x1A, 0x1A),
                        Color.FromRgb(0xC8, 0xA8, 0x8C)); break;
                    default: DrawFace(dc, x, y, s,
                        Color.FromRgb(0xB8, 0x8C, 0x5E), // villager
                        Color.FromRgb(0x1A, 0x1A, 0x1A),
                        Color.FromRgb(0x8C, 0x6C, 0x42)); break;
                }
            }
            finally { dc.Pop(); }
        }

        private static void DrawFace(DrawingContext dc, double x, double y,
            double s, Color skin, Color dark, Color accent)
        {
            var skinBrush = new SolidColorBrush(skin);
            var darkBrush = new SolidColorBrush(dark);
            var accentBrush = new SolidColorBrush(accent);
            skinBrush.Freeze(); darkBrush.Freeze(); accentBrush.Freeze();
            dc.DrawRectangle(skinBrush, null, new Rect(x, y, s, s));
            double u = s / 8;
            dc.DrawRectangle(darkBrush, null,
                new Rect(x + u * 1.5, y + u * 3, u, u));
            dc.DrawRectangle(darkBrush, null,
                new Rect(x + u * 5.5, y + u * 3, u, u));
            dc.DrawRectangle(accentBrush, null,
                new Rect(x + u * 3, y + u * 5.5, u * 2, u));
        }

        private static void DrawSpider(DrawingContext dc,
            double x, double y, double s)
        {
            var body = new SolidColorBrush(Color.FromRgb(0x2B, 0x24, 0x20));
            var eye = new SolidColorBrush(Color.FromRgb(0xE8, 0x2E, 0x2E));
            body.Freeze(); eye.Freeze();
            dc.DrawEllipse(body, null,
                new Point(x + s / 2, y + s * 0.58), s * 0.42, s * 0.30);
            dc.DrawEllipse(body, null,
                new Point(x + s / 2, y + s * 0.34), s * 0.26, s * 0.22);
            var legPen = new Pen(body, 5);
            legPen.Freeze();
            for (int i = 0; i < 4; i++)
            {
                double ly = y + s * (0.42 + i * 0.13);
                dc.DrawLine(legPen, new Point(x + s * 0.22, ly),
                    new Point(x - 6, ly + s * 0.16));
                dc.DrawLine(legPen, new Point(x + s * 0.78, ly),
                    new Point(x + s + 6, ly + s * 0.16));
            }
            dc.DrawEllipse(eye, null,
                new Point(x + s * 0.42, y + s * 0.32), 4, 4);
            dc.DrawEllipse(eye, null,
                new Point(x + s * 0.58, y + s * 0.32), 4, 4);
        }

        private static void DrawEndermanFace(DrawingContext dc,
            double x, double y, double s)
        {
            var body = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x10));
            var eye = new SolidColorBrush(Color.FromRgb(0xD8, 0x8C, 0xFF));
            body.Freeze(); eye.Freeze();
            dc.DrawRectangle(body, null, new Rect(x, y, s, s));
            double u = s / 8;
            dc.DrawRectangle(eye, null,
                new Rect(x + u * 1.2, y + u * 3.4, u * 1.8, u * 0.55));
            dc.DrawRectangle(eye, null,
                new Rect(x + u * 5.0, y + u * 3.4, u * 1.8, u * 0.55));
        }
    }
}
