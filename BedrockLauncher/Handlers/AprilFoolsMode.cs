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
    /// April Fools mode, modelled on the official Minecraft Launcher's
    /// April 1st pranks, including the 2025 "Launchcraft" event: a
    /// 31-level progression bar with a skill tree. Clicking anywhere
    /// flings 1-10 potatoes, flames occasionally spread along the
    /// bottom and can be doused by clicking them (water-bucket
    /// cursor), and XP from clicks, dousing and just hanging around
    /// levels you up, unlocking toggleable skills (falling leaves,
    /// font change, weather, diamond rain and more). Seasonal like
    /// Winter/Tricks: only Mar 30 - Apr 3, toggle hidden out of
    /// season, state kept in data/aprilfools.json so level and skills
    /// revive next year. Input is observed, never consumed.
    /// </summary>
    internal static class AprilFoolsMode
    {
        private static bool Ja => UiFeedback.IsJapanese;
        private static string T(string ja, string en) => Ja ? ja : en;

        private static string StatePath =>
            Path.Combine(AppContext.BaseDirectory, "data", "aprilfools.json");

        internal sealed class Skill
        {
            public string Id, Icon, JaName, EnName;
            public int UnlockLevel;
            public bool On = true;
            public string Name => T(JaName, EnName);
        }

        internal static readonly Skill[] Skills =
        {
            new Skill { Id = "leaves",    Icon = "", JaName = "落ち葉",         EnName = "Falling leaves",  UnlockLevel = 2 },
            new Skill { Id = "font",      Icon = "", JaName = "フォント変更",   EnName = "Font change",     UnlockLevel = 4 },
            new Skill { Id = "weather",   Icon = "", JaName = "天候",           EnName = "Weather",         UnlockLevel = 6 },
            new Skill { Id = "diamonds",  Icon = "", JaName = "ダイヤ雨",       EnName = "Diamond rain",    UnlockLevel = 8 },
            new Skill { Id = "potatorain",Icon = "", JaName = "ジャガイモ雨",   EnName = "Potato rain",     UnlockLevel = 10 },
            new Skill { Id = "fireflies", Icon = "", JaName = "蛍",             EnName = "Fireflies",       UnlockLevel = 12 },
            new Skill { Id = "bubbles",   Icon = "", JaName = "泡",             EnName = "Bubbles",         UnlockLevel = 14 },
            new Skill { Id = "stars",     Icon = "", JaName = "星降り",         EnName = "Star rain",       UnlockLevel = 16 },
            new Skill { Id = "golden",    Icon = "", JaName = "黄金ジャガイモ", EnName = "Golden potatoes", UnlockLevel = 18 },
            new Skill { Id = "parade",    Icon = "", JaName = "モブパレード",   EnName = "Mob parade",      UnlockLevel = 20 },
            new Skill { Id = "rainbow",   Icon = "", JaName = "虹色バー",       EnName = "Rainbow bar",     UnlockLevel = 22 },
            new Skill { Id = "big",       Icon = "", JaName = "でかジャガイモ", EnName = "Big potatoes",    UnlockLevel = 24 },
            new Skill { Id = "creeper",   Icon = "", JaName = "クリーパー紙吹雪", EnName = "Creeper confetti", UnlockLevel = 28 },
            new Skill { Id = "launchcraft", Icon = "", JaName = "Launchcraft",  EnName = "Launchcraft",     UnlockLevel = 31 },
        };

        internal const int MaxLevel = 31;

        private static AprilFoolsOverlay _overlay;
        private static TextBlock _toggleState;
        private static Button _toggleButton;
        private static StackPanel _skillPanel;
        private static Page _page;
        private static Border _toggleHost;
        private static Window _hookedWindow;
        private static DispatcherTimer _seasonTimer;
        private static bool? _hostInSeason;
        private static bool _attached;
        private static FontFamily _originalFont;
        private static bool _fontApplied;

        internal static bool EnabledChoice = true;
        internal static double Xp;

        /// <summary>XP needed to go from level to level+1.</summary>
        internal static double XpForNext(int level) => 20 + (level - 1) * 10;

        internal static int Level
        {
            get
            {
                int level = 1;
                double remaining = Xp;
                while (level < MaxLevel && remaining >= XpForNext(level))
                {
                    remaining -= XpForNext(level);
                    level++;
                }
                return level;
            }
        }

        /// <summary>Progress within the current level, 0..1.</summary>
        internal static double LevelProgress
        {
            get
            {
                if (Level >= MaxLevel) return 1;
                double remaining = Xp;
                for (int l = 1; l < Level; l++) remaining -= XpForNext(l);
                return Math.Min(1, remaining / XpForNext(Level));
            }
        }

        internal static bool SkillActive(string id)
        {
            foreach (var skill in Skills)
                if (skill.Id == id)
                    return Level >= skill.UnlockLevel && skill.On;
            return false;
        }

        public static bool InSeason
        {
            get
            {
                var now = DateTime.Now;
                if (now.Month == 3) return now.Day >= 30;
                if (now.Month == 4) return now.Day <= 3;
                return false;
            }
        }

        public static bool Enabled => InSeason && EnabledChoice;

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

                _overlay = new AprilFoolsOverlay { IsHitTestVisible = false };
                // Content column only: the level bar, flames and
                // walkers must not cover the sidebar, and clicks on
                // sidebar buttons must not fling potatoes.
                Grid.SetColumn(_overlay,
                    Math.Max(0, rootGrid.ColumnDefinitions.Count - 1));
                Panel.SetZIndex(_overlay, 898);
                rootGrid.Children.Add(_overlay);
                _overlay.ProgressGained = amount =>
                {
                    int before = Level;
                    Xp += amount;
                    if (Level != before)
                    {
                        // No warning dialog from inside the render
                        // loop; a failed XP save retries on the next
                        // level/toggle/unload save.
                        SaveState(warn: false);
                        RefreshSkillPanel();
                        RefreshToggleText();
                        ApplyFontSkill();
                    }
                };

                page.PreviewMouseMove += (s, e) =>
                {
                    if (ReferenceEquals(page, _page) && Enabled)
                        _overlay.SetCursor(e.GetPosition(_overlay));
                };
                page.PreviewMouseDown += (s, e) =>
                {
                    if (!ReferenceEquals(page, _page) || !Enabled) return;
                    if (e.ChangedButton != MouseButton.Left) return;
                    var pos = e.GetPosition(_overlay);
                    if (pos.X < 0 || pos.Y < 0 ||
                        pos.X > _overlay.ActualWidth ||
                        pos.Y > _overlay.ActualHeight) return;
                    _overlay.OnClick(pos);
                };
                page.MouseLeave += (s, e) =>
                {
                    if (ReferenceEquals(page, _page))
                        _overlay.ClearCursor();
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
                    // Never pop a modal warning while the window is
                    // closing/unloading.
                    SaveState(warn: false);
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
                Trace.WriteLine("AprilFoolsMode attach failed: " + ex);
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
                    var stack = new StackPanel();
                    stack.Children.Add(BuildToggleButton(_page));
                    _skillPanel = new StackPanel();
                    // Cap the skill list: at high levels 14 rows plus
                    // the toggle pushed Settings/version off the bottom
                    // of a minimum-size window. Scroll instead.
                    var skillScroll = new ScrollViewer
                    {
                        MaxHeight = 224,
                        VerticalScrollBarVisibility =
                            ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility =
                            ScrollBarVisibility.Disabled,
                        Content = _skillPanel,
                    };
                    stack.Children.Add(skillScroll);
                    _toggleHost.Child = stack;
                    RefreshSkillPanel();
                }
                else
                {
                    _toggleHost.Child = null;
                    _toggleButton = null;
                    _toggleState = null;
                    _skillPanel = null;
                    _toggleHost.Visibility = Visibility.Collapsed;
                }
            }
            if (_overlay != null &&
                (forceOverlay || _overlay.EnabledState != Enabled))
                _overlay.SetEnabled(Enabled, _page);
            RefreshToggleText();
            ApplyFontSkill();
        }

        private static void ApplyFontSkill()
        {
            if (_page == null) return;
            bool want = Enabled && SkillActive("font");
            try
            {
                if (want && !_fontApplied)
                {
                    _originalFont = _page.FontFamily;
                    _page.FontFamily = new FontFamily(
                        "/BedrockLauncher;component/Resources/fonts/#Minecraft Ten");
                    _fontApplied = true;
                }
                else if (!want && _fontApplied)
                {
                    _page.FontFamily = _originalFont;
                    _fontApplied = false;
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("AprilFoolsMode font skill failed: " + ex.Message);
            }
        }

        private static Button BuildToggleButton(Page page)
        {
            var grid = new Grid { Margin = new Thickness(14, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new SeasonalIcon(SeasonalIcon.Kind.Potato);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = "APRIL FOOLS",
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
                ToolTip = T("Launchcraft: クリックでジャガイモ、炎はクリックで消火。経験値を溜めて31レベルまで上げてスキル解放",
                            "Launchcraft: click to fling potatoes, click flames to douse them. Gain XP up to level 31 to unlock skills"),
            };
            if (page.TryFindResource("ButtonSide.Static.Background") is Brush bg)
                button.Background = bg;
            if (page.TryFindResource("ButtonSide.Static.Border") is Brush border)
                button.BorderBrush = border;
            button.Click += (s, e) =>
            {
                if (!InSeason) { ApplySeasonState(); return; }
                EnabledChoice = !EnabledChoice;
                if (!SaveState()) EnabledChoice = !EnabledChoice;
                _overlay.SetEnabled(Enabled, page);
                RefreshToggleText();
                RefreshSkillPanel();
                ApplyFontSkill();
            };
            _toggleButton = button;
            return button;
        }

        private static void RefreshSkillPanel()
        {
            if (_skillPanel == null || _page == null) return;
            _skillPanel.Children.Clear();
            if (!EnabledChoice) return;
            bool shownLocked = false;
            foreach (var skill in Skills)
            {
                bool unlocked = Level >= skill.UnlockLevel;
                if (!unlocked)
                {
                    if (shownLocked) continue;
                    shownLocked = true;
                }
                AddSkillRow(skill, unlocked);
            }
        }

        private static void AddSkillRow(Skill skill, bool unlocked)
        {
            var text = new TextBlock
            {
                Text = unlocked
                    ? $"Lv{skill.UnlockLevel} {skill.Name}: {(skill.On ? T("オン", "On") : T("オフ", "Off"))}"
                    : $"Lv{skill.UnlockLevel} {skill.Name} ({T("未解放", "locked")})",
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 12,
                Margin = new Thickness(16, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("/BedrockLauncher;component/Resources/fonts/#Noto Sans"),
            };
            if (_page.TryFindResource(unlocked
                    ? "SecondaryText.Foreground" : "TertiaryText.Foreground") is Brush brush)
                text.Foreground = brush;
            else text.Foreground = Brushes.LightGray;

            var button = new Button
            {
                Content = text,
                Height = 28,
                Margin = new Thickness(1, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = unlocked ? Cursors.Hand : Cursors.Arrow,
                IsEnabled = unlocked,
                ToolTip = unlocked
                    ? skill.Name + ": " + T("クリックで切り替え", "Click to toggle")
                    : skill.Name + ": " + T($"レベル{skill.UnlockLevel}で解放", $"Unlocks at level {skill.UnlockLevel}"),
            };
            if (_page.TryFindResource("ButtonSide.Static.Background") is Brush bg)
                button.Background = bg;
            if (_page.TryFindResource("ButtonSide.Static.Border") is Brush border)
                button.BorderBrush = border;
            // Disabled buttons do not show tooltips by default, which
            // left locked skills with no explanation on hover.
            ToolTipService.SetShowOnDisabled(button, true);
            button.Click += (s, e) =>
            {
                skill.On = !skill.On;
                if (!SaveState()) skill.On = !skill.On;
                RefreshSkillPanel();
                ApplyFontSkill();
            };
            _skillPanel.Children.Add(button);
        }

        private static void RefreshToggleText()
        {
            if (_toggleState != null)
                _toggleState.Text = EnabledChoice
                    ? T($"オン ・ Lv{Level}", $"On - Lv{Level}")
                    : T("オフ", "Off");
            if (_toggleButton != null)
                _toggleButton.ToolTip = T(
                    "Launchcraft: クリックでジャガイモ、炎はクリックで消火。経験値を溜めて31レベルまで上げてスキル解放",
                    "Launchcraft: click to fling potatoes, click flames to douse them. Gain XP up to level 31 to unlock skills");
        }

        private static void LoadState()
        {
            try
            {
                if (!File.Exists(StatePath)) return;
                var json = JObject.Parse(File.ReadAllText(StatePath));
                EnabledChoice = json.Value<bool?>("enabled") ?? true;
                // "xp" is current; older saves used "progress" points.
                double loadedXp = json.Value<double?>("xp") ??
                    json.Value<double?>("progress") ?? 0;
                // NaN/Infinity from a hand-edited file would poison
                // Level/LevelProgress (and the level bar) forever.
                if (double.IsNaN(loadedXp) || double.IsInfinity(loadedXp))
                    loadedXp = 0;
                double maxXp = 0;
                for (int l = 1; l < MaxLevel; l++) maxXp += XpForNext(l);
                Xp = Math.Min(maxXp, Math.Max(0, loadedXp));
                if (json["skills"] is JObject skills)
                {
                    foreach (var skill in Skills)
                        skill.On = skills.Value<bool?>(skill.Id) ?? true;
                }
                else
                {
                    foreach (var skill in Skills)
                    {
                        if (skill.Id == "leaves")
                            skill.On = json.Value<bool?>("leaves") ?? true;
                        if (skill.Id == "diamonds")
                            skill.On = json.Value<bool?>("diamonds") ?? true;
                        if (skill.Id == "weather")
                            skill.On = json.Value<bool?>("weather") ?? true;
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("AprilFoolsMode state load failed: " + ex.Message);
            }
        }

        private static bool SaveState(bool warn = true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
                var skills = new JObject();
                foreach (var skill in Skills) skills[skill.Id] = skill.On;
                string tmp = StatePath + ".tmp";
                File.WriteAllText(tmp, new JObject
                {
                    ["enabled"] = EnabledChoice,
                    ["xp"] = Xp,
                    ["skills"] = skills,
                }.ToString());
                if (File.Exists(StatePath)) File.Replace(tmp, StatePath, null);
                else File.Move(tmp, StatePath);
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("AprilFoolsMode state save failed: " + ex);
                if (warn)
                    UiFeedback.Warn(
                        "April Foolsの設定を保存できなかったよ: " + ex.Message,
                        "Could not save the April Fools setting: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// Click-through overlay: potatoes, flames + water bucket, skill
    /// effects and the Launchcraft level bar in a single OnRender pass.
    /// </summary>
    internal sealed class AprilFoolsOverlay : FrameworkElement
    {
        internal Action<double> ProgressGained;

        private sealed class Potato
        {
            public double X, Y, Vx, Vy, Size, Angle, Spin;
            public bool Golden;
        }

        private sealed class Faller
        {
            public double X, Y, Size, Speed, Phase, Hue;
            public int Kind; // 0 leaf, 1 gem, 2 star, 3 creeper confetti, 4 gold
        }

        private sealed class Flame
        {
            public double X, Width, Height, TargetHeight, Life;
        }

        private sealed class Drop
        {
            public double X, Y, Vx, Vy, Life;
        }

        private sealed class Floater
        {
            public double X, Y, Size, Phase;
            public int Kind; // 0 firefly, 1 bubble
        }

        private sealed class Walker
        {
            public double X, Speed, Phase;
            public int Kind;
        }

        private readonly List<Potato> _potatoes = new List<Potato>();
        private readonly List<Faller> _fallers = new List<Faller>();
        private readonly List<Flame> _flames = new List<Flame>();
        private readonly List<Drop> _drops = new List<Drop>();
        private readonly List<Floater> _floaters = new List<Floater>();
        private readonly List<Walker> _walkers = new List<Walker>();
        private readonly Random _random = new Random(20260401);

        private Page _page;
        private bool _enabled;
        private bool _rendering;
        private TimeSpan _lastFrame;
        private Point? _cursor;
        private bool _bucketActive;
        private double _flameTimer = 20;
        private double _weatherTimer;
        private int _weatherKind; // 0 rain, 1 snow

        private static readonly Brush PotatoBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xC8, 0x9A, 0x5E)));
        private static readonly Brush PotatoSpotBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x9A, 0x72, 0x3E)));
        private static readonly Brush GoldenBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xFF, 0xC9, 0x2E)));
        private static readonly Brush GoldenSpotBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xD8, 0x9A, 0x1E)));
        private static readonly Brush GemBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x4D, 0xE6, 0xE0)));
        private static readonly Brush GemDarkBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x2B, 0xB8, 0xB0)));
        private static readonly Brush BucketBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x8A, 0x8F, 0x96)));
        private static readonly Brush WaterBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x2E, 0x6F, 0xE8)));
        private static readonly Brush BarBackBrush = Freeze(
            new SolidColorBrush(Color.FromArgb(0xB3, 0x13, 0x13, 0x13)));
        private static readonly Brush BarFillBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0x7A, 0xE8, 0x3E)));
        private static readonly Brush BarTextBrush = Freeze(
            new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));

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
                ClearCursor();
                Stop();
                return;
            }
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
            UpdateBucketState();
        }

        public void ClearCursor()
        {
            _cursor = null;
            UpdateBucketState();
            if (_enabled) InvalidateVisual();
        }

        public void OnClick(Point point)
        {
            if (!_enabled) return;
            if (AnimationsDisabled)
            {
                // No potatoes/flames to draw, but clicks still earn XP
                // and the static level bar updates, so the mode is not
                // silently dead with animations off.
                ProgressGained?.Invoke(6);
                InvalidateVisual();
                return;
            }
            for (int i = _flames.Count - 1; i >= 0; i--)
            {
                var flame = _flames[i];
                if (Math.Abs(point.X - flame.X) < flame.Width &&
                    point.Y > ActualHeight - flame.Height - 70)
                {
                    Splash(flame.X, ActualHeight - flame.Height * 0.5);
                    _flames.RemoveAt(i);
                    ProgressGained?.Invoke(30);
                    InvalidateVisual();
                    return;
                }
            }
            int count = 1 + _random.Next(10);
            for (int i = 0; i < count; i++)
                SpawnPotato(point.X, point.Y, true);
            ProgressGained?.Invoke(6);
            InvalidateVisual();
        }

        private void SpawnPotato(double x, double y, bool fling)
        {
            if (_potatoes.Count >= 140) return;
            double angle = _random.NextDouble() * Math.PI * 2;
            double speed = 120 + _random.NextDouble() * 320;
            double size = 12 + _random.NextDouble() * 12;
            if (AprilFoolsMode.SkillActive("big")) size *= 1.9;
            _potatoes.Add(new Potato
            {
                X = x,
                Y = y,
                Vx = fling ? Math.Cos(angle) * speed : (_random.NextDouble() - 0.5) * 40,
                Vy = fling ? Math.Sin(angle) * speed - 160 : 30,
                Size = size,
                Angle = _random.NextDouble() * 360,
                Spin = (_random.NextDouble() - 0.5) * 540,
                Golden = AprilFoolsMode.SkillActive("golden") &&
                    _random.NextDouble() < 0.35,
            });
        }

        private void Splash(double x, double y)
        {
            for (int i = 0; i < 26 && _drops.Count < 160; i++)
            {
                double angle = _random.NextDouble() * Math.PI * 2;
                double speed = 60 + _random.NextDouble() * 220;
                _drops.Add(new Drop
                {
                    X = x, Y = y,
                    Vx = Math.Cos(angle) * speed,
                    Vy = Math.Sin(angle) * speed - 120,
                    Life = 1,
                });
            }
        }

        public void Stop()
        {
            if (_rendering)
            {
                CompositionTarget.Rendering -= OnRendering;
                _rendering = false;
            }
            SetBucketCursor(false);
        }

        private void Start()
        {
            if (_rendering) return; // loop stays alive; stepping is gated
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
            _rendering = true;
        }

        private bool CursorNearFlames()
        {
            if (!_enabled || !_cursor.HasValue || _flames.Count == 0) return false;
            foreach (var flame in _flames)
            {
                if (Math.Abs(_cursor.Value.X - flame.X) < flame.Width + 50 &&
                    _cursor.Value.Y > ActualHeight - flame.Height - 110)
                    return true;
            }
            return false;
        }

        private void UpdateBucketState()
        {
            bool active = _enabled && !AnimationsDisabled && CursorNearFlames();
            if (active != _bucketActive) SetBucketCursor(active);
            if (_enabled) InvalidateVisual();
        }

        private void SetBucketCursor(bool bucket)
        {
            _bucketActive = bucket;
            try
            {
                if (_page != null) _page.Cursor = null;
                if (bucket) Mouse.OverrideCursor = Cursors.None;
                else if (Mouse.OverrideCursor == Cursors.None)
                    Mouse.OverrideCursor = null;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("AprilFoolsMode cursor change failed: " + ex.Message);
            }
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

            if (AprilFoolsMode.Level < AprilFoolsMode.MaxLevel)
                ProgressGained?.Invoke(dt * 2);

            for (int i = _potatoes.Count - 1; i >= 0; i--)
            {
                var p = _potatoes[i];
                p.Vy += 900 * dt;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Angle += p.Spin * dt;
                if (p.Y > height - p.Size / 2 && p.Vy > 0)
                {
                    p.Y = height - p.Size / 2;
                    p.Vy = -p.Vy * 0.45;
                    p.Vx *= 0.8;
                    p.Spin *= 0.6;
                    if (Math.Abs(p.Vy) < 40)
                    {
                        if (p.Golden) ProgressGained?.Invoke(3);
                        _potatoes.RemoveAt(i);
                        continue;
                    }
                }
                if (p.X < -60 || p.X > width + 60) _potatoes.RemoveAt(i);
            }

            // Potato rain skill.
            if (AprilFoolsMode.SkillActive("potatorain") &&
                _random.NextDouble() < dt * 2.2)
                SpawnPotato(_random.NextDouble() * width, -16, false);

            StepFallers(dt, time, width, height);
            StepFloaters(dt, time, width, height);
            StepWalkers(dt, width);

            _flameTimer -= dt;
            if (_flameTimer <= 0)
            {
                _flameTimer = 35 + _random.NextDouble() * 40;
                if (_flames.Count < 3)
                {
                    _flames.Add(new Flame
                    {
                        X = width * (0.15 + _random.NextDouble() * 0.7),
                        Width = 46,
                        Height = 8,
                        TargetHeight = 52 + _random.NextDouble() * 40,
                        Life = 26,
                    });
                }
            }
            for (int i = _flames.Count - 1; i >= 0; i--)
            {
                var flame = _flames[i];
                flame.Height += (flame.TargetHeight - flame.Height) * dt * 0.7;
                flame.Width = Math.Min(96, flame.Width + dt * 1.6);
                flame.Life -= dt;
                if (flame.Life <= 0) _flames.RemoveAt(i);
            }

            for (int i = _drops.Count - 1; i >= 0; i--)
            {
                var drop = _drops[i];
                drop.Vy += 800 * dt;
                drop.X += drop.Vx * dt;
                drop.Y += drop.Vy * dt;
                drop.Life -= dt * 1.4;
                if (drop.Life <= 0 || drop.Y > height) _drops.RemoveAt(i);
            }

            _weatherTimer -= dt;
            if (_weatherTimer <= 0)
            {
                _weatherTimer = 20;
                _weatherKind = 1 - _weatherKind;
            }

            UpdateBucketState();
        }

        private void StepFallers(double dt, double time, double width, double height)
        {
            var wanted = new List<(int kind, int count)>();
            if (AprilFoolsMode.SkillActive("leaves")) wanted.Add((0, 36));
            if (AprilFoolsMode.SkillActive("diamonds")) wanted.Add((1, 18));
            if (AprilFoolsMode.SkillActive("stars")) wanted.Add((2, 22));
            if (AprilFoolsMode.SkillActive("creeper")) wanted.Add((3, 26));
            if (AprilFoolsMode.SkillActive("launchcraft")) wanted.Add((4, 30));

            foreach (var (kind, count) in wanted)
            {
                int have = 0;
                foreach (var f in _fallers) if (f.Kind == kind) have++;
                while (have < count)
                {
                    _fallers.Add(new Faller
                    {
                        Kind = kind,
                        X = _random.NextDouble() * width,
                        // Spawn spread over the visible area so a
                        // freshly unlocked/toggled skill shows at once
                        // instead of minutes later; respawns use the top.
                        Y = _random.NextDouble() * height - 14,
                        Size = kind == 0 ? 7 + _random.NextDouble() * 8
                            : 9 + _random.NextDouble() * 8,
                        Speed = kind == 0 ? 30 + _random.NextDouble() * 45
                            : 55 + _random.NextDouble() * 70,
                        Phase = _random.NextDouble() * Math.PI * 2,
                        Hue = _random.NextDouble(),
                    });
                    have++;
                }
            }
            for (int i = _fallers.Count - 1; i >= 0; i--)
            {
                var f = _fallers[i];
                bool stillWanted = false;
                foreach (var (kind, _) in wanted)
                    if (kind == f.Kind) stillWanted = true;
                if (!stillWanted)
                {
                    _fallers.RemoveAt(i);
                    continue;
                }
                f.Y += f.Speed * dt;
                f.X += Math.Sin(time * 1.3 + f.Phase) *
                    (f.Kind == 0 ? 34 : 12) * dt;
                if (f.Y > height + 14)
                {
                    f.Y = -14;
                    f.X = _random.NextDouble() * width;
                }
            }
        }

        private void StepFloaters(double dt, double time, double width, double height)
        {
            var wanted = new List<(int kind, int count)>();
            if (AprilFoolsMode.SkillActive("fireflies")) wanted.Add((0, 26));
            if (AprilFoolsMode.SkillActive("bubbles")) wanted.Add((1, 22));
            foreach (var (kind, count) in wanted)
            {
                int have = 0;
                foreach (var f in _floaters) if (f.Kind == kind) have++;
                while (have < count)
                {
                    _floaters.Add(new Floater
                    {
                        Kind = kind,
                        X = _random.NextDouble() * width,
                        Y = _random.NextDouble() * height,
                        Size = 3 + _random.NextDouble() * 6,
                        Phase = _random.NextDouble() * Math.PI * 2,
                    });
                    have++;
                }
            }
            for (int i = _floaters.Count - 1; i >= 0; i--)
            {
                var f = _floaters[i];
                bool stillWanted = false;
                foreach (var (kind, _) in wanted)
                    if (kind == f.Kind) stillWanted = true;
                if (!stillWanted)
                {
                    _floaters.RemoveAt(i);
                    continue;
                }
                if (f.Kind == 0)
                {
                    f.X += Math.Sin(time * 0.9 + f.Phase) * 26 * dt;
                    f.Y += Math.Cos(time * 0.7 + f.Phase * 1.3) * 18 * dt;
                }
                else
                {
                    f.Y -= (26 + f.Size * 4) * dt;
                    f.X += Math.Sin(time * 2 + f.Phase) * 14 * dt;
                    if (f.Y < -12)
                    {
                        f.Y = height + 12;
                        f.X = _random.NextDouble() * width;
                    }
                }
                if (f.X < -12) f.X = width + 12;
                else if (f.X > width + 12) f.X = -12;
                if (f.Y < -16) f.Y = height + 12;
                else if (f.Y > height + 16) f.Y = -12;
            }
        }

        private void StepWalkers(double dt, double width)
        {
            if (!AprilFoolsMode.SkillActive("parade"))
            {
                _walkers.Clear();
                return;
            }
            while (_walkers.Count < 5)
            {
                _walkers.Add(new Walker
                {
                    X = _random.NextDouble() * width,
                    Speed = 26 + _random.NextDouble() * 30,
                    Phase = _random.NextDouble() * Math.PI * 2,
                    Kind = _random.Next(4),
                });
            }
            foreach (var w in _walkers)
            {
                w.X += w.Speed * dt;
                if (w.X > width + 50) w.X = -50;
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!_enabled || ActualWidth <= 0) return;
            double time = DateTime.Now.TimeOfDay.TotalSeconds;
            double width = ActualWidth, height = ActualHeight;
            if (AnimationsDisabled)
            {
                // Static level bar only, like the other seasonal modes'
                // static fallback, so progress stays visible.
                DrawLevelBar(dc, width, height, time);
                return;
            }

            if (AprilFoolsMode.SkillActive("weather"))
                DrawWeather(dc, time);

            foreach (var f in _fallers)
            {
                switch (f.Kind)
                {
                    case 0: DrawLeaf(dc, f, time); break;
                    case 1: DrawGem(dc, f.X, f.Y, f.Size); break;
                    case 2: DrawStar(dc, f.X, f.Y, f.Size); break;
                    case 3: DrawCreeperBit(dc, f, time); break;
                    case 4: DrawGoldBit(dc, f, time); break;
                }
            }

            foreach (var f in _floaters)
            {
                if (f.Kind == 0)
                {
                    double glow = 0.45 + 0.55 *
                        (0.5 + 0.5 * Math.Sin(time * 2.4 + f.Phase * 3));
                    var brush = new SolidColorBrush(Color.FromArgb(
                        (byte)(0xE6 * glow), 0xFF, 0xE8, 0x8A));
                    brush.Freeze();
                    dc.DrawEllipse(brush, null, new Point(f.X, f.Y),
                        f.Size / 2, f.Size / 2);
                }
                else
                {
                    var pen = new Pen(new SolidColorBrush(
                        Color.FromArgb(0x99, 0xB8, 0xE0, 0xFF)), 1.4);
                    pen.Freeze();
                    dc.DrawEllipse(null, pen, new Point(f.X, f.Y),
                        f.Size / 2, f.Size / 2);
                }
            }

            foreach (var w in _walkers)
                DrawWalker(dc, w, time, height);

            foreach (var flame in _flames)
                DrawFlameCluster(dc, flame, time);

            foreach (var p in _potatoes)
                DrawPotato(dc, p);

            foreach (var drop in _drops)
            {
                var brush = new SolidColorBrush(Color.FromArgb(
                    (byte)(0xCC * Math.Max(0, drop.Life)), 0x4D, 0x9D, 0xFF));
                brush.Freeze();
                dc.DrawEllipse(brush, null, new Point(drop.X, drop.Y), 2.2, 3.2);
            }

            if (AprilFoolsMode.SkillActive("launchcraft"))
                DrawLaunchcraftTitle(dc, width);

            DrawLevelBar(dc, width, height, time);

            if (_bucketActive && _cursor.HasValue)
                DrawBucket(dc, _cursor.Value);
        }

        private void DrawLaunchcraftTitle(DrawingContext dc, double width)
        {
            var text = new FormattedText("LAUNCHCRAFT",
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily(
                    "/BedrockLauncher;component/Resources/fonts/#Minecraft Ten"),
                    FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                30, GoldenBrush, 1.0);
            dc.DrawText(text, new Point((width - text.Width) / 2, 92));
        }

        private void DrawWeather(DrawingContext dc, double time)
        {
            var random = new Random(7);
            if (_weatherKind == 0)
            {
                var pen = new Pen(new SolidColorBrush(
                    Color.FromArgb(0x66, 0x9D, 0xC8, 0xFF)), 1.4);
                pen.Freeze();
                for (int i = 0; i < 70; i++)
                {
                    double x = random.NextDouble() * (ActualWidth + 80) - 40;
                    double y = (random.NextDouble() * ActualHeight +
                        time * 520) % (ActualHeight + 30) - 15;
                    dc.DrawLine(pen, new Point(x, y), new Point(x - 5, y + 15));
                }
            }
            else
            {
                var brush = new SolidColorBrush(
                    Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF));
                brush.Freeze();
                for (int i = 0; i < 60; i++)
                {
                    double x = (random.NextDouble() * ActualWidth +
                        Math.Sin(time + i) * 18 + ActualWidth) % ActualWidth;
                    double y = (random.NextDouble() * ActualHeight +
                        time * 46) % (ActualHeight + 10) - 5;
                    dc.DrawEllipse(brush, null, new Point(x, y), 2, 2);
                }
            }
        }

        private void DrawLeaf(DrawingContext dc, Faller f, double time)
        {
            var color = f.Hue < 0.4
                ? Color.FromRgb(0x6F, 0xB8, 0x3E)
                : f.Hue < 0.75
                    ? Color.FromRgb(0xD8, 0x8C, 0x2E)
                    : Color.FromRgb(0xC2, 0x4A, 0x2E);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            dc.PushTransform(new RotateTransform(
                Math.Sin(time * 2 + f.Phase) * 50, f.X, f.Y));
            try
            {
                dc.DrawEllipse(brush, null, new Point(f.X, f.Y),
                    f.Size / 2, f.Size / 4);
            }
            finally { dc.Pop(); }
        }

        private void DrawStar(DrawingContext dc, double x, double y, double size)
        {
            var brush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD9, 0x4D));
            brush.Freeze();
            var star = new StreamGeometry();
            using (var ctx = star.Open())
            {
                for (int i = 0; i < 10; i++)
                {
                    double angle = -Math.PI / 2 + i * Math.PI / 5;
                    double radius = i % 2 == 0 ? size / 2 : size / 5;
                    var point = new Point(x + Math.Cos(angle) * radius,
                        y + Math.Sin(angle) * radius);
                    if (i == 0) ctx.BeginFigure(point, true, true);
                    else ctx.LineTo(point, true, false);
                }
            }
            star.Freeze();
            dc.DrawGeometry(brush, null, star);
        }

        private void DrawCreeperBit(DrawingContext dc, Faller f, double time)
        {
            var green = new SolidColorBrush(Color.FromRgb(0x4D, 0xC8, 0x3E));
            var dark = new SolidColorBrush(Color.FromRgb(0x14, 0x2B, 0x10));
            green.Freeze(); dark.Freeze();
            dc.PushTransform(new RotateTransform(
                Math.Sin(time * 1.6 + f.Phase) * 36, f.X, f.Y));
            try
            {
                double s = f.Size;
                dc.DrawRectangle(green, null,
                    new Rect(f.X - s / 2, f.Y - s / 2, s, s));
                double u = s / 4;
                dc.DrawRectangle(dark, null,
                    new Rect(f.X - u * 1.5, f.Y - u, u, u));
                dc.DrawRectangle(dark, null,
                    new Rect(f.X + u * 0.5, f.Y - u, u, u));
                dc.DrawRectangle(dark, null,
                    new Rect(f.X - u / 2, f.Y, u, u * 1.5));
            }
            finally { dc.Pop(); }
        }

        private void DrawGoldBit(DrawingContext dc, Faller f, double time)
        {
            dc.PushTransform(new RotateTransform(
                Math.Sin(time * 2.2 + f.Phase) * 60, f.X, f.Y));
            try
            {
                dc.DrawRectangle(GoldenBrush, null,
                    new Rect(f.X - f.Size / 2, f.Y - f.Size / 4,
                        f.Size, f.Size / 2));
            }
            finally { dc.Pop(); }
        }

        private void DrawWalker(DrawingContext dc, Walker w, double time,
            double height)
        {
            double s = 34;
            double bob = Math.Abs(Math.Sin(time * 6 + w.Phase)) * 4;
            double x = w.X, y = height - s - 26 - bob;
            Color bodyColor = w.Kind == 0 ? Color.FromRgb(0x4D, 0xC8, 0x3E)
                : w.Kind == 1 ? Color.FromRgb(0xF2, 0xA8, 0xB8)
                : w.Kind == 2 ? Color.FromRgb(0xF2, 0xF2, 0xF2)
                : Color.FromRgb(0x3E, 0x7A, 0x4D);
            var body = new SolidColorBrush(bodyColor);
            var dark = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
            body.Freeze(); dark.Freeze();
            dc.DrawRectangle(body, null, new Rect(x, y, s, s));
            dc.DrawRectangle(dark, null,
                new Rect(x + s * 0.22, y + s * 0.36, 4, 5));
            dc.DrawRectangle(dark, null,
                new Rect(x + s * 0.66, y + s * 0.36, 4, 5));
            // Little legs mid-stride.
            double stride = Math.Sin(time * 6 + w.Phase) * 5;
            dc.DrawRectangle(dark, null,
                new Rect(x + s * 0.24 + stride, y + s, 6, 8));
            dc.DrawRectangle(dark, null,
                new Rect(x + s * 0.62 - stride, y + s, 6, 8));
        }

        private void DrawFlameCluster(DrawingContext dc, Flame flame, double time)
        {
            int tongues = Math.Max(3, (int)(flame.Width / 14));
            for (int i = 0; i < tongues; i++)
            {
                double t = tongues == 1 ? 0.5 : (double)i / (tongues - 1);
                double x = flame.X - flame.Width / 2 + flame.Width * t;
                double h = flame.Height *
                    (0.55 + 0.45 * Math.Sin(Math.PI * t)) *
                    (0.85 + 0.15 * Math.Sin(time * 11 + i * 1.7));
                DrawFlameTongue(dc, x, ActualHeight, 11, h,
                    Color.FromArgb(0xE6, 0xF5, 0x5E, 0x1E));
                DrawFlameTongue(dc, x, ActualHeight, 7, h * 0.68,
                    Color.FromArgb(0xF2, 0xFF, 0xA8, 0x2E));
                DrawFlameTongue(dc, x, ActualHeight, 3.6, h * 0.42,
                    Color.FromArgb(0xFF, 0xFF, 0xE0, 0x8A));
            }
        }

        private static void DrawFlameTongue(DrawingContext dc, double x,
            double baseY, double halfWidth, double height, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var flame = new StreamGeometry();
            using (var ctx = flame.Open())
            {
                ctx.BeginFigure(new Point(x, baseY - height), true, true);
                ctx.BezierTo(
                    new Point(x + halfWidth, baseY - height * 0.45),
                    new Point(x + halfWidth * 0.8, baseY),
                    new Point(x, baseY), true, false);
                ctx.BezierTo(
                    new Point(x - halfWidth * 0.8, baseY),
                    new Point(x - halfWidth, baseY - height * 0.45),
                    new Point(x, baseY - height), true, false);
            }
            flame.Freeze();
            dc.DrawGeometry(brush, null, flame);
        }

        private void DrawPotato(DrawingContext dc, Potato p)
        {
            dc.PushTransform(new RotateTransform(p.Angle, p.X, p.Y));
            try
            {
                dc.DrawEllipse(p.Golden ? GoldenBrush : PotatoBrush, null,
                    new Point(p.X, p.Y), p.Size / 2, p.Size * 0.38);
                var spot = p.Golden ? GoldenSpotBrush : PotatoSpotBrush;
                dc.DrawEllipse(spot, null,
                    new Point(p.X - p.Size * 0.18, p.Y - p.Size * 0.08),
                    p.Size * 0.07, p.Size * 0.05);
                dc.DrawEllipse(spot, null,
                    new Point(p.X + p.Size * 0.16, p.Y + p.Size * 0.10),
                    p.Size * 0.06, p.Size * 0.045);
                dc.DrawEllipse(spot, null,
                    new Point(p.X + p.Size * 0.02, p.Y - p.Size * 0.16),
                    p.Size * 0.05, p.Size * 0.04);
            }
            finally { dc.Pop(); }
        }

        private void DrawGem(DrawingContext dc, double x, double y, double size)
        {
            var gem = new StreamGeometry();
            using (var ctx = gem.Open())
            {
                ctx.BeginFigure(new Point(x - size / 2, y - size * 0.18), true, true);
                ctx.LineTo(new Point(x - size * 0.22, y - size / 2), true, false);
                ctx.LineTo(new Point(x + size * 0.22, y - size / 2), true, false);
                ctx.LineTo(new Point(x + size / 2, y - size * 0.18), true, false);
                ctx.LineTo(new Point(x, y + size / 2), true, false);
            }
            gem.Freeze();
            dc.DrawGeometry(GemBrush, null, gem);
            dc.DrawLine(new Pen(GemDarkBrush, 1.2),
                new Point(x - size / 2, y - size * 0.18),
                new Point(x + size / 2, y - size * 0.18));
        }

        private void DrawLevelBar(DrawingContext dc, double width,
            double height, double time)
        {
            double barW = Math.Min(560, width * 0.58);
            double x = (width - barW) / 2, y = height - 24;
            dc.DrawRectangle(BarBackBrush, null, new Rect(x, y, barW, 10));

            Brush fillBrush = BarFillBrush;
            if (AprilFoolsMode.SkillActive("rainbow"))
            {
                double hue = (time * 40) % 360;
                fillBrush = new SolidColorBrush(HsvToColor(hue, 0.75, 0.95));
                fillBrush.Freeze();
            }
            double fill = barW * AprilFoolsMode.LevelProgress;
            if (fill > 0)
                dc.DrawRectangle(fillBrush, null, new Rect(x, y, fill, 10));

            // Segment ticks, XP-bar style.
            var tickPen = new Pen(BarBackBrush, 1.6);
            tickPen.Freeze();
            for (int i = 1; i < 20; i++)
            {
                double tx = x + barW * i / 20;
                dc.DrawLine(tickPen, new Point(tx, y), new Point(tx, y + 10));
            }

            string label = AprilFoolsMode.Level >= AprilFoolsMode.MaxLevel
                ? $"Lv{AprilFoolsMode.MaxLevel} MAX"
                : $"Lv{AprilFoolsMode.Level}";
            var text = new FormattedText(label,
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily(
                    "/BedrockLauncher;component/Resources/fonts/#Minecraft Ten"),
                    FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                15, BarTextBrush, 1.0);
            dc.DrawText(text, new Point(x + (barW - text.Width) / 2, y - 19));
        }

        private static Color HsvToColor(double hue, double saturation, double value)
        {
            double c = value * saturation;
            double x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
            double m = value - c;
            double r, g, b;
            if (hue < 60) { r = c; g = x; b = 0; }
            else if (hue < 120) { r = x; g = c; b = 0; }
            else if (hue < 180) { r = 0; g = c; b = x; }
            else if (hue < 240) { r = 0; g = x; b = c; }
            else if (hue < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromRgb(
                (byte)((r + m) * 255), (byte)((g + m) * 255),
                (byte)((b + m) * 255));
        }

        private void DrawBucket(DrawingContext dc, Point cursor)
        {
            dc.PushTransform(new RotateTransform(-24, cursor.X, cursor.Y));
            try
            {
                var bucket = new StreamGeometry();
                using (var ctx = bucket.Open())
                {
                    ctx.BeginFigure(new Point(cursor.X - 13, cursor.Y - 4), true, true);
                    ctx.LineTo(new Point(cursor.X + 13, cursor.Y - 4), true, false);
                    ctx.LineTo(new Point(cursor.X + 10, cursor.Y + 20), true, false);
                    ctx.LineTo(new Point(cursor.X - 10, cursor.Y + 20), true, false);
                }
                bucket.Freeze();
                dc.DrawGeometry(BucketBrush, null, bucket);
                dc.DrawEllipse(WaterBrush, null,
                    new Point(cursor.X, cursor.Y - 4), 13, 3.6);
                dc.DrawRectangle(BucketBrush, null,
                    new Rect(cursor.X - 14, cursor.Y - 8, 28, 3));
            }
            finally { dc.Pop(); }
        }
    }
}
