using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// In-app toast notifications, Minecraft advancement style.
    ///
    /// Toasts render as an overlay anchored to the bottom-right corner
    /// INSIDE the main window (not the screen corner, not the Windows
    /// notification center), so they follow window moves and resizes.
    /// While the main window is minimized, hidden (tray) or another
    /// application is in front, toasts stay queued and appear when the
    /// user comes back. One toast at a time, slide-in from the right,
    /// auto-dismiss, click runs an optional action.
    /// </summary>
    internal static class InAppToast
    {
        internal sealed class Item
        {
            public string Title;
            public string Body;
            public string IconGlyph = "★";
            public Action OnClick;
            public Action OnClosed;
            public double Seconds = 5;
            public bool GoldTitle = true;
        }

        private static readonly Queue<Item> Queue = new Queue<Item>();
        private static bool _showing;
        private static StackPanel _host;
        private static Window _hostWindow;
        private static DispatcherTimer _retryTimer;

        public static void Show(string title, string body,
                                Action onClick = null, double seconds = 5,
                                string iconGlyph = "★",
                                Action onClosed = null)
        {
            Enqueue(new Item
            {
                Title = title,
                Body = body,
                OnClick = onClick,
                Seconds = seconds,
                IconGlyph = iconGlyph,
                OnClosed = onClosed
            });
        }

        public static void Enqueue(Item item)
        {
            if (item == null) return;
            // NaN/huge durations used to throw inside ShowItem and
            // strand the rest of the queue with no retry running.
            if (double.IsNaN(item.Seconds) ||
                double.IsInfinity(item.Seconds))
                item.Seconds = 5;
            item.Seconds = Math.Min(30, Math.Max(2, item.Seconds));
            try
            {
                var app = Application.Current;
                if (app == null) return;
                app.Dispatcher.InvokeAsync(() =>
                {
                    Queue.Enqueue(item);
                    Pump();
                });
            }
            catch (Exception ex)
            {
                Trace.WriteLine("InAppToast enqueue failed: " + ex.Message);
            }
        }

        private static Window FindMainWindow()
        {
            var app = Application.Current;
            if (app == null) return null;
            if (app.MainWindow != null && app.MainWindow.IsVisible)
                return app.MainWindow;
            foreach (Window window in app.Windows)
            {
                if (window.IsVisible &&
                    window.WindowState != WindowState.Minimized &&
                    window.Content is Grid)
                    return window;
            }
            return app.MainWindow;
        }

        private static bool CanShow(Window main)
        {
            // Defer while minimized / hidden in tray / another app in
            // front; the retry timer (and window activation) pumps again.
            return main != null && main.IsVisible &&
                   main.WindowState != WindowState.Minimized &&
                   main.IsActive;
        }

        private static StackPanel EnsureHost(Window main)
        {
            if (_host != null && _hostWindow == main &&
                _host.Parent != null)
                return _host;
            var root = main.Content as Grid;
            if (root == null) return null;
            _host = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 16, 16),
                IsHitTestVisible = true
            };
            Panel.SetZIndex(_host, 1000);
            root.Children.Add(_host);
            _hostWindow = main;
            main.Activated -= OnMainActivated;
            main.Activated += OnMainActivated;
            main.StateChanged -= OnMainActivated;
            main.StateChanged += OnMainActivated;
            return _host;
        }

        private static void OnMainActivated(object sender, EventArgs e)
        {
            Pump();
        }

        private static void StartRetry()
        {
            if (_retryTimer != null) return;
            _retryTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _retryTimer.Tick += (s, e) =>
            {
                if (Queue.Count == 0 && !_showing)
                {
                    _retryTimer.Stop();
                    _retryTimer = null;
                    return;
                }
                Pump();
            };
            _retryTimer.Start();
        }

        private static void Pump()
        {
            try
            {
                if (_showing || Queue.Count == 0) return;
                var main = FindMainWindow();
                if (!CanShow(main))
                {
                    StartRetry();
                    return;
                }
                var host = EnsureHost(main);
                if (host == null)
                {
                    StartRetry();
                    return;
                }
                var item = Queue.Dequeue();
                _showing = true;
                try
                {
                    ShowItem(host, item);
                }
                catch
                {
                    // Never leave a half-built toast stuck on screen.
                    host.Children.Clear();
                    throw;
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("InAppToast pump failed: " + ex.Message);
                _showing = false;
                if (Queue.Count > 0) StartRetry();
            }
        }

        private static void ShowItem(StackPanel host, Item item)
        {
            // Minecraft advancement toast look: dark panel, light frame,
            // icon box on the left, gold title, white body.
            var border = new Border
            {
                Background = new SolidColorBrush(
                    Color.FromArgb(242, 33, 33, 33)),
                BorderBrush = new SolidColorBrush(
                    Color.FromRgb(0x8B, 0x8B, 0x8B)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(10, 8, 14, 10),
                Width = 340,
                MaxHeight = 220,
                // A toast with no click action must not swallow clicks
                // meant for the UI underneath (play/cancel buttons in
                // the bottom-right corner); it dismisses itself.
                IsHitTestVisible = item.OnClick != null,
                Cursor = item.OnClick != null
                    ? System.Windows.Input.Cursors.Hand
                    : System.Windows.Input.Cursors.Arrow,
                RenderTransform = new TranslateTransform(360, 0)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconBox = new Border
            {
                Background = new SolidColorBrush(
                    Color.FromRgb(0x3C, 0x3C, 0x3C)),
                BorderBrush = new SolidColorBrush(
                    Color.FromRgb(0x5A, 0x5A, 0x5A)),
                BorderThickness = new Thickness(1),
                Width = 40,
                Height = 40,
                Margin = new Thickness(0, 2, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = item.IconGlyph ?? "★",
                    Foreground = Brushes.Gold,
                    FontSize = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconBox, 0);
            grid.Children.Add(iconBox);

            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = item.Title ?? "",
                Foreground = item.GoldTitle ? Brushes.Gold : Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 44
            });
            if (!string.IsNullOrEmpty(item.Body))
            {
                text.Children.Add(new TextBlock
                {
                    Text = item.Body,
                    Foreground = Brushes.WhiteSmoke,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 150,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            border.Child = grid;
            host.Children.Add(border);

            bool animationsDisabled = false;
            try
            {
                animationsDisabled = Properties.LauncherSettings
                    .Default.DisableAnimations;
            }
            catch { /* default to animated */ }
            if (animationsDisabled)
            {
                ((TranslateTransform)border.RenderTransform).X = 0;
            }
            else
            {
                // Slide in from the right edge of the window.
                var slide = new DoubleAnimation(360, 0,
                    new Duration(TimeSpan.FromMilliseconds(280)))
                {
                    EasingFunction = new QuadraticEase
                    {
                        EasingMode = EasingMode.EaseOut
                    }
                };
                ((TranslateTransform)border.RenderTransform)
                    .BeginAnimation(TranslateTransform.XProperty, slide);
            }

            bool closed = false;
            bool finished = false;
            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(
                    Math.Max(2, item.Seconds))
            };
            void Finish()
            {
                if (finished) return;
                finished = true;
                try { host.Children.Remove(border); }
                catch { /* host already gone */ }
                _showing = false;
                try { item.OnClosed?.Invoke(); }
                catch (Exception ex)
                {
                    Trace.WriteLine(
                        "InAppToast onClosed failed: " + ex.Message);
                }
                Pump();
            }
            void Close(bool clicked)
            {
                if (closed) return;
                closed = true;
                timer.Stop();
                if (clicked && item.OnClick != null)
                {
                    try { item.OnClick(); }
                    catch (Exception ex)
                    {
                        Trace.WriteLine(
                            "InAppToast click failed: " + ex.Message);
                    }
                }
                if (animationsDisabled || !border.IsLoaded)
                {
                    Finish();
                    return;
                }
                var fade = new DoubleAnimation(1, 0,
                    new Duration(TimeSpan.FromMilliseconds(200)));
                fade.Completed += (s, e) => Finish();
                border.BeginAnimation(UIElement.OpacityProperty, fade);
                // If the window closes mid-fade the animation clock
                // may never complete; without this fallback _showing
                // stayed true and every later toast was stranded.
                var fallback = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(400)
                };
                fallback.Tick += (s, e) =>
                {
                    fallback.Stop();
                    Finish();
                };
                fallback.Start();
            }
            timer.Tick += (s, e) =>
            {
                // Do not expire unseen: if the user alt-tabbed or
                // minimized right after the toast appeared, wait until
                // the window is in front again (same deferral rule as
                // before showing). A closed host finishes at once.
                var hostWindow = Window.GetWindow(host);
                if (hostWindow == null || !hostWindow.IsVisible)
                {
                    Close(false);
                    return;
                }
                if (!CanShow(hostWindow))
                {
                    timer.Interval = TimeSpan.FromSeconds(1);
                    timer.Start();
                    return;
                }
                Close(false);
            };
            border.MouseLeftButtonDown += (s, e) => Close(true);
            // Right-click dismisses without running the action.
            border.MouseRightButtonDown += (s, e) =>
            {
                e.Handled = true;
                Close(false);
            };
            timer.Start();
        }
    }
}
