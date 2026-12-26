using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BedrockLauncher.Classes;
using BedrockLauncher.Pages.Toolbox;
using BedrockLauncher.ViewModels;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Toolbox small features, batch 2 (17 items). Self-registers into the
    /// toolbox via a module initializer; no existing file is modified.
    ///
    /// Registry API (BedrockLauncher/Pages/Toolbox/ToolboxRegistry.cs):
    ///   ToolboxRegistry.Register(categoryJa, categoryEn, nameJa, nameEn,
    ///                            descriptionJa, descriptionEn, Action run)
    /// </summary>
    internal static class ToolboxFeatures2
    {
        [ModuleInitializer]
        internal static void RegisterAll()
        {
            try
            {
                // (categoryJa, categoryEn) pairs for the 7-arg Register overload
                var inst = ("起動構成", "Installations");
                var world = ("ワールド", "Worlds");
                var memo = ("メモ・早見表", "Notes & references");
                var tool = ("ツール", "Tools");

                ToolboxRegistry.Register(inst.Item1, inst.Item2, "起動構成メモ", "Installation notes", "起動構成ごとにメモを保存・表示", "Save a note per installation", InstallationNotes);
                ToolboxRegistry.Register(inst.Item1, inst.Item2, "起動構成タグ付け", "Installation tags", "タグ追加・一覧・絞り込み", "Add tags and filter by them", InstallationTags);
                ToolboxRegistry.Register(inst.Item1, inst.Item2, "起動構成ピン留め", "Pinned installations", "お気に入りをピン留めして一覧", "Pin favourites and list them", InstallationPins);
                ToolboxRegistry.Register(inst.Item1, inst.Item2, "最近遊んだ起動構成", "Recently played", "最終プレイ順の一覧", "Installations by last played", RecentInstallations);

                ToolboxRegistry.Register(world.Item1, world.Item2, "ワールド名を編集", "Rename world", "levelname.txt を書き換える", "Rewrite levelname.txt", RenameWorld);
                ToolboxRegistry.Register(world.Item1, world.Item2, "ワールドアイコン変更", "Change world icon", "画像を選んで world_icon.jpeg にする", "Pick an image for world_icon.jpeg", ChangeWorldIcon);
                ToolboxRegistry.Register(world.Item1, world.Item2, "シード値メモ", "Seed notes", "ワールドごとにシードを保存・一覧", "Save a seed per world", SeedNotes);

                ToolboxRegistry.Register(tool.Item1, tool.Item2, "サーバー情報コピー", "Copy server info", "コピー形式を切り替えてコピー", "Copy in a selectable format", ServerCopy);
                ToolboxRegistry.Register(tool.Item1, tool.Item2, "コマンド生成器", "Command generator", "/give や /tp などを組み立ててコピー", "Build /give, /tp, etc. and copy", CommandGenerator);

                ToolboxRegistry.Register(memo.Item1, memo.Item2, "ポーション材料メモ", "Potion ingredients", "材料一覧＋コピー", "Ingredient list with copy", PotionMemo);
                ToolboxRegistry.Register(memo.Item1, memo.Item2, "エンチャント一覧", "Enchantments", "最大レベル付き・検索可", "With max levels, searchable", EnchantMemo);
                ToolboxRegistry.Register(memo.Item1, memo.Item2, "ブロックID検索", "Block ID search", "代表的なブロックIDを検索・コピー", "Search and copy block IDs", BlockIdSearch);
                ToolboxRegistry.Register(memo.Item1, memo.Item2, "アイテムID検索", "Item ID search", "代表的なアイテムIDを検索・コピー", "Search and copy item IDs", ItemIdSearch);
                ToolboxRegistry.Register(memo.Item1, memo.Item2, "色コード一覧", "Colour codes", "§コードと色見本、コピー", "Section-sign codes with swatches", ColourCodes);
                ToolboxRegistry.Register(memo.Item1, memo.Item2, "難易度・ゲームモード早見表", "Difficulty & game modes", "違いをまとめて表示", "Side-by-side reference", DifficultyTable);
                ToolboxRegistry.Register(memo.Item1, memo.Item2, "バイオーム一覧", "Biomes", "検索付き一覧", "Searchable list", BiomeMemo);
                ToolboxRegistry.Register(memo.Item1, memo.Item2, "村人の取引メモ", "Villager trades", "職業別の代表取引・検索可", "Typical trades by profession", VillagerMemo);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("ToolboxFeatures2 registration failed: " + ex);
            }
        }

        // ---------- shared helpers ----------

        private static bool Ja => ExtraL10n.Ja;
        private static string L(string ja, string en) => Ja ? ja : en;

        private static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
        private static readonly Brush Panel = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26));
        private static readonly Brush Fg = Brushes.White;
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x3C, 0x85, 0x27));

        private static void Guard(Action body)
        {
            try { body(); }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, L("エラー", "Error"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static void Info(string text) =>
            MessageBox.Show(text, "BedrockLauncher", MessageBoxButton.OK, MessageBoxImage.Information);

        private static bool Confirm(string text) =>
            MessageBox.Show(text, L("確認", "Confirm"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        private static void Copy(string text)
        {
            try
            {
                Clipboard.SetText(text);
                Info(L("コピーしました: ", "Copied: ") + text);
            }
            catch (Exception ex)
            {
                MessageBox.Show(L("コピーに失敗しました: ", "Copy failed: ") + ex.Message,
                    L("エラー", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static Window MakeWindow(string title, UIElement content, double w = 560, double h = 520)
        {
            var win = new Window
            {
                Title = title,
                Width = w,
                Height = h,
                Background = Bg,
                Foreground = Fg,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = content
            };
            try
            {
                var main = Application.Current?.MainWindow;
                if (main != null && main != win && main.IsLoaded)
                {
                    win.Owner = main;
                    win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
            }
            catch { /* owner is optional */ }
            win.PreviewKeyDown += (s2, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape)
                {
                    e.Handled = true;
                    win.Close();
                }
            };
            return win;
        }

        private static Button Btn(string text, Action onClick, bool accent = false)
        {
            var b = new Button
            {
                Content = text,
                Margin = new Thickness(4),
                Padding = new Thickness(14, 6, 14, 6),
                Background = accent ? Accent : Panel,
                Foreground = Fg,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55))
            };
            b.Click += (s, e) => Guard(onClick);
            return b;
        }

        private static TextBlock Label(string text) => new TextBlock
        {
            Text = text,
            Foreground = Fg,
            Margin = new Thickness(4, 8, 4, 2),
            TextWrapping = TextWrapping.Wrap
        };

        private static TextBox Input(string text = "", bool multiline = false) => new TextBox
        {
            Text = text,
            Margin = new Thickness(4),
            Padding = new Thickness(6, 4, 6, 4),
            Background = Panel,
            Foreground = Fg,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
        };

        private static void ListWindow(string title, IList<string> rows,
            Action<int> onPick, string pickLabel, bool searchable = true) =>
            ListWindow(title, () => rows, onPick, pickLabel, searchable);

        /// <summary>Searchable list window. Rows are display strings;
        /// onPick gets the index. The factory is re-run after each pick so
        /// edits (notes/tags/pins/seeds/renames) show immediately instead
        /// of leaving the pre-edit text on screen.</summary>
        private static void ListWindow(string title, Func<IList<string>> rowsFactory,
            Action<int> onPick, string pickLabel, bool searchable = true)
        {
            IList<string> rows = rowsFactory() ?? new List<string>();
            string query = string.Empty;
            var root = new DockPanel { Margin = new Thickness(10) };
            var list = new ListBox
            {
                Background = Panel,
                Foreground = Fg,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55))
            };
            var visible = new List<int>();
            void Refresh(string q)
            {
                query = q ?? string.Empty;
                list.Items.Clear();
                visible.Clear();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (string.IsNullOrEmpty(query) ||
                        (rows[i] ?? string.Empty).IndexOf(query,
                            StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        list.Items.Add(rows[i]);
                        visible.Add(i);
                    }
                }
                if (visible.Count == 0)
                {
                    list.Items.Add(new ListBoxItem
                    {
                        Content = rows.Count == 0
                            ? L("項目がありません。", "Nothing here.")
                            : L("一致する項目がありません。", "No matching items."),
                        IsEnabled = false,
                        Foreground = Fg,
                    });
                }
            }
            void Pick(int visibleIndex)
            {
                if (visibleIndex < 0 || visibleIndex >= visible.Count) return;
                int index = visible[visibleIndex];
                onPick(index);
                // Reload rows: the pick may have edited the underlying
                // data, and the old text must not stay on screen.
                try { rows = rowsFactory() ?? new List<string>(); }
                catch { /* keep old rows if reload fails */ }
                Refresh(query);
                if (visibleIndex < visible.Count)
                    list.SelectedIndex = visibleIndex;
            }
            Refresh("");
            if (searchable)
            {
                var search = Input();
                search.ToolTip = L("検索", "Search");
                search.TextChanged += (s, e) => Refresh(search.Text.Trim());
                DockPanel.SetDock(search, Dock.Top);
                root.Children.Add(search);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Window win = null;
            buttons.Children.Add(Btn(pickLabel, () =>
            {
                int sel = list.SelectedIndex;
                if (sel < 0 || sel >= visible.Count)
                { Info(L("項目を選んでください。", "Select an item first.")); return; }
                Pick(sel);
            }, accent: true));
            buttons.Children.Add(Btn(L("閉じる", "Close"), () => win?.Close()));
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            root.Children.Add(list);
            list.MouseDoubleClick += (s, e) =>
            {
                // Only a double-click on an actual item counts; clicking
                // empty space/scrollbar re-fired the previous selection.
                var item = System.Windows.Media.VisualTreeHelper.HitTest(
                    list, e.GetPosition(list))?.VisualHit as DependencyObject;
                while (item != null && !(item is ListBoxItem))
                    item = System.Windows.Media.VisualTreeHelper.GetParent(item);
                if (item == null) return;
                int sel = list.SelectedIndex;
                if (sel >= 0) Guard(() => Pick(sel));
            };
            win = MakeWindow(title, root);
            win.Show();
        }

        private static string Prompt(string title, string label, string initial = "")
        {
            string result = null;
            var root = new StackPanel { Margin = new Thickness(12) };
            root.Children.Add(Label(label));
            var box = Input(initial);
            root.Children.Add(box);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Window win = null;
            var ok = Btn("OK", () => { result = box.Text; win?.Close(); }, accent: true);
            ok.IsDefault = true;
            var cancel = Btn(L("キャンセル", "Cancel"), () => win?.Close());
            cancel.IsCancel = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            root.Children.Add(buttons);
            win = MakeWindow(title, root, 460, 200);
            box.Focus();
            box.SelectAll();
            win.ShowDialog();
            return result;
        }

        // ---------- persistence ----------

        private class Store
        {
            public Dictionary<string, string> Notes = new Dictionary<string, string>();
            public Dictionary<string, List<string>> Tags = new Dictionary<string, List<string>>();
            public List<string> Pins = new List<string>();
            public Dictionary<string, string> Seeds = new Dictionary<string, string>();
            public string ServerCopyFormat = "addressPort";
        }

        private static string DataDir =>
            MainDataModel.Default.FilePaths.ExecutableDataDirectory;

        private static string StorePath => Path.Combine(DataDir, "toolbox-features2.json");
        private static string NotesPath => Path.Combine(DataDir, "notes.json");

        private static Store LoadStore()
        {
            try
            {
                if (File.Exists(StorePath))
                {
                    var s = JsonConvert.DeserializeObject<Store>(File.ReadAllText(StorePath));
                    if (s != null)
                    {
                        s.Notes ??= new Dictionary<string, string>();
                        s.Tags ??= new Dictionary<string, List<string>>();
                        s.Pins ??= new List<string>();
                        s.Seeds ??= new Dictionary<string, string>();
                        foreach (string key in s.Tags.Keys.ToList())
                            s.Tags[key] = (s.Tags[key] ?? new List<string>())
                                .Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                        s.Pins = s.Pins.Where(x => !string.IsNullOrEmpty(x)).ToList();
                        return s;
                    }
                }
            }
            catch (JsonException ex)
            {
                BackupCorrupt(StorePath);
                Info(L("保存データが壊れていたため退避して初期化しました: ",
                       "Saved data was corrupt; backed it up and reset: ") + ex.Message);
            }
            catch (Exception ex)
            {
                // Transient IO (locked file etc.): do not move a healthy
                // file aside and lose tags/pins/seeds.
                Info(L("保存データを読み込めませんでした: ",
                       "Could not read saved data: ") + ex.Message);
                return new Store();
            }
            // notes.json is the canonical note file; seed from it if present.
            var store = new Store();
            try
            {
                if (File.Exists(NotesPath))
                    store.Notes = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                        File.ReadAllText(NotesPath)) ?? store.Notes;
            }
            catch { BackupCorrupt(NotesPath); }
            return store;
        }

        private static void SaveStore(Store store)
        {
            Directory.CreateDirectory(DataDir);
            WriteAtomic(StorePath, JsonConvert.SerializeObject(store, Formatting.Indented));
            WriteAtomic(NotesPath, JsonConvert.SerializeObject(store.Notes, Formatting.Indented));
        }

        // Reload-then-apply so two open windows do not clobber each other.
        private static void UpdateStore(Action<Store> apply)
        {
            var fresh = LoadStore();
            apply(fresh);
            SaveStore(fresh);
        }

        private static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        private static void BackupCorrupt(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Move(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            }
            catch { /* best effort */ }
        }

        // ---------- installations / worlds ----------

        private class InstRef
        {
            public BLProfile Profile;
            public BLInstallation Inst;
            public string Label => (Profile?.Name ?? "?") + " / " + (Inst?.DisplayName_Full ?? "?");
            public string Key => Inst?.InstallationUUID ?? Label;
        }

        private static List<InstRef> AllInstallations()
        {
            var result = new List<InstRef>();
            var profiles = MainDataModel.Default.Config?.profiles;
            if (profiles == null) return result;
            foreach (var p in profiles.Values)
            {
                if (p?.Installations == null) continue;
                foreach (var i in p.Installations)
                    if (i != null) result.Add(new InstRef { Profile = p, Inst = i });
            }
            return result;
        }

        private static List<InstRef> RequireInstallations()
        {
            var all = AllInstallations();
            if (all.Count == 0)
                Info(L("起動構成がまだありません。", "No installations yet."));
            return all;
        }

        private class WorldRef
        {
            public string Dir;
            public string Name;
            public string Label;
            public string Key => Dir;
        }

        private static List<WorldRef> AllWorlds()
        {
            // Reuse the toolbox scan: it aggregates every com.mojang root
            // (GDK Users/<id> per account plus Users/Shared, UWP packageData
            // itself). Looking only at packageData/minecraftWorlds or at
            // Users/Shared misses a signed-in player's real worlds.
            return ToolboxUi.AllWorlds(measureSize: false)
                .Select(w => new WorldRef
                {
                    Dir = w.Folder,
                    Name = w.Name,
                    Label = w.Owner.Display + " / " + w.Name,
                })
                .ToList();
        }

        private static List<WorldRef> RequireWorlds()
        {
            var all = AllWorlds();
            if (all.Count == 0)
                Info(L("ワールドが見つかりませんでした（minecraftWorlds が空です）。",
                       "No worlds found (minecraftWorlds is empty)."));
            return all;
        }

        // ---------- 1-4: installation notes / tags / pins / recent ----------

        private static void InstallationNotes() => Guard(() =>
        {
            var all = RequireInstallations();
            if (all.Count == 0) return;
            var store = LoadStore();
            List<string> Rows()
            {
                store = LoadStore();
                return all.Select(r =>
                    r.Label + (store.Notes.TryGetValue(r.Key, out var n) && !string.IsNullOrWhiteSpace(n)
                        ? "  —  " + n.Replace("\r", " ").Replace("\n", " ")
                        : "")).ToList();
            }
            ListWindow(L("起動構成メモ", "Installation notes"), Rows, idx =>
            {
                var r = all[idx];
                store = LoadStore();
                store.Notes.TryGetValue(r.Key, out var current);
                string edited = Prompt(L("メモ編集", "Edit note"), r.Label, current ?? "");
                if (edited == null) return;
                UpdateStore(fresh =>
                {
                    if (string.IsNullOrWhiteSpace(edited)) fresh.Notes.Remove(r.Key);
                    else fresh.Notes[r.Key] = edited.Trim();
                });
                Info(L("保存しました。", "Saved."));
            }, L("メモを編集", "Edit note"));
        });

        private static void InstallationTags() => Guard(() =>
        {
            var all = RequireInstallations();
            if (all.Count == 0) return;
            var store = LoadStore();
            string Row(InstRef r) => r.Label +
                (store.Tags.TryGetValue(r.Key, out var t) && t != null && t.Count > 0
                    ? "  [" + string.Join(", ", t) + "]" : "");
            List<string> Rows() { store = LoadStore(); return all.Select(Row).ToList(); }
            ListWindow(L("起動構成タグ付け（検索欄でタグ絞り込み可）",
                         "Installation tags (search filters by tag)"), Rows, idx =>
            {
                var r = all[idx];
                store = LoadStore();
                store.Tags.TryGetValue(r.Key, out var tags);
                string edited = Prompt(L("タグ編集", "Edit tags"),
                    r.Label + L("（カンマ区切り）", " (comma separated)"),
                    tags != null ? string.Join(", ", tags) : "");
                if (edited == null) return;
                var parsed = edited.Split(',')
                    .Select(x => x.Trim()).Where(x => x.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                UpdateStore(fresh =>
                {
                    if (parsed.Count == 0) fresh.Tags.Remove(r.Key);
                    else fresh.Tags[r.Key] = parsed;
                });
                Info(L("保存しました。", "Saved."));
            }, L("タグを編集", "Edit tags"));
        });

        private static void InstallationPins() => Guard(() =>
        {
            var all = RequireInstallations();
            if (all.Count == 0) return;
            var store = LoadStore();
            List<string> Rows()
            {
                store = LoadStore();
                return all.Select(r =>
                    (store.Pins.Contains(r.Key) ? "★ " : "☆ ") + r.Label).ToList();
            }
            ListWindow(L("起動構成ピン留め", "Pinned installations"), Rows, idx =>
            {
                var r = all[idx];
                bool pinned = false;
                UpdateStore(fresh =>
                {
                    if (fresh.Pins.Contains(r.Key)) fresh.Pins.Remove(r.Key);
                    else { fresh.Pins.Add(r.Key); pinned = true; }
                });
                Info(pinned
                    ? L("ピン留めしました: ", "Pinned: ") + r.Label
                    : L("ピンを外しました: ", "Unpinned: ") + r.Label);
            }, L("ピン切替", "Toggle pin"));
        });

        private static void RecentInstallations() => Guard(() =>
        {
            var all = RequireInstallations();
            if (all.Count == 0) return;
            var sorted = all.OrderByDescending(r => r.Inst.LastPlayed).ToList();
            var rows = sorted.Select(r => r.Label + "  —  " +
                (r.Inst.LastPlayed == default
                    ? L("未プレイ", "never played")
                    : r.Inst.LastPlayed.ToString("yyyy-MM-dd HH:mm"))).ToList();
            ListWindow(L("最近遊んだ起動構成", "Recently played"), rows,
                idx => Copy(sorted[idx].Inst.DisplayName_Full),
                L("名前をコピー", "Copy name"));
        });

        // ---------- 5-7: world name / icon / seeds ----------

        private static void RenameWorld() => Guard(() =>
        {
            var worlds = RequireWorlds();
            if (worlds.Count == 0) return;
            ListWindow(L("ワールド名を編集", "Rename world"),
                () => { worlds = AllWorlds(); return worlds.Select(w => w.Label).ToList(); },
                idx =>
            {
                var w = worlds[idx];
                string edited = Prompt(L("ワールド名", "World name"), w.Label, w.Name);
                if (edited == null) return;
                edited = edited.Trim();
                edited = new string(edited.Where(c => !char.IsControl(c)).ToArray()).Trim();
                if (edited.Length > 100) edited = edited.Substring(0, 100);
                if (edited.Length == 0)
                {
                    Info(L("名前が空です。", "Name is empty."));
                    return;
                }
                if (!Confirm(L($"「{w.Name}」を「{edited}」に変更しますか？\n（levelname.txt を書き換えます。ゲーム実行中は避けてください）",
                               $"Rename \"{w.Name}\" to \"{edited}\"?\n(Rewrites levelname.txt; avoid while the game is running)")))
                    return;
                WriteAtomic(Path.Combine(w.Dir, "levelname.txt"), edited);
                Info(L("変更しました。", "Renamed."));
            }, L("名前を編集", "Rename"));
        });

        private static void ChangeWorldIcon() => Guard(() =>
        {
            var worlds = RequireWorlds();
            if (worlds.Count == 0) return;
            ListWindow(L("ワールドアイコン変更", "Change world icon"),
                worlds.Select(w => w.Label).ToList(), idx =>
            {
                var w = worlds[idx];
                var dlg = new OpenFileDialog
                {
                    Title = L("アイコン画像を選択", "Choose icon image"),
                    Filter = L("画像|*.png;*.jpg;*.jpeg;*.bmp|すべて|*.*",
                               "Images|*.png;*.jpg;*.jpeg;*.bmp|All|*.*")
                };
                if (dlg.ShowDialog() != true) return;
                if (!Confirm(L($"「{w.Name}」のアイコンを変更しますか？\n（world_icon.jpeg を上書きします）",
                               $"Change the icon of \"{w.Name}\"?\n(Overwrites world_icon.jpeg)")))
                    return;
                var bitmap = new BitmapImage();
                using (var stream = File.OpenRead(dlg.FileName))
                {
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 256;
                    bitmap.EndInit();
                }
                bitmap.Freeze();
                var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                string dest = Path.Combine(w.Dir, "world_icon.jpeg");
                string tmp = dest + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    using (var fs = File.Create(tmp)) encoder.Save(fs);
                    if (File.Exists(dest)) File.Replace(tmp, dest, null);
                    else File.Move(tmp, dest);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                Info(L("アイコンを変更しました。", "Icon changed."));
            }, L("画像を選ぶ", "Choose image"));
        });

        private static void SeedNotes() => Guard(() =>
        {
            var worlds = RequireWorlds();
            if (worlds.Count == 0) return;
            var store = LoadStore();
            List<string> Rows()
            {
                store = LoadStore();
                return worlds.Select(w => w.Label +
                    (store.Seeds.TryGetValue(w.Key, out var s) && !string.IsNullOrWhiteSpace(s)
                        ? "  —  seed: " + s : "")).ToList();
            }
            ListWindow(L("シード値メモ", "Seed notes"), Rows, idx =>
            {
                var w = worlds[idx];
                store = LoadStore();
                store.Seeds.TryGetValue(w.Key, out var current);
                string edited = Prompt(L("シード値", "Seed"), w.Label, current ?? "");
                if (edited == null) return;
                UpdateStore(fresh =>
                {
                    if (string.IsNullOrWhiteSpace(edited)) fresh.Seeds.Remove(w.Key);
                    else fresh.Seeds[w.Key] = edited.Trim();
                });
                Info(L("保存しました。", "Saved."));
            }, L("シードを編集", "Edit seed"));
        });

        // ---------- 8-9: server copy / command generator ----------

        private static void ServerCopy() => Guard(() =>
        {
            var store = LoadStore();
            var root = new StackPanel { Margin = new Thickness(12) };

            // Prefill from data/servers.json if the server-list feature made one.
            string name = "", address = "", port = "19132";
            try
            {
                string serversPath = Path.Combine(DataDir, "servers.json");
                if (File.Exists(serversPath))
                {
                    // servers.json is {"servers":[...]} (ServerListStore),
                    // not a bare array; the old parse never matched and
                    // prefill silently never happened.
                    var json = Newtonsoft.Json.Linq.JObject.Parse(
                        File.ReadAllText(serversPath));
                    var arr = json["servers"] as Newtonsoft.Json.Linq.JArray;
                    var first = arr != null && arr.Count > 0 ? arr[0] : null;
                    if (first != null)
                    {
                        name = (string)(first["Name"] ?? first["name"]) ?? "";
                        address = (string)(first["Address"] ?? first["address"]) ?? "";
                        port = ((object)(first["Port"] ?? first["port"]))?.ToString() ?? port;
                    }
                }
            }
            catch { /* prefill is best effort; manual input still works */ }

            root.Children.Add(Label(L("サーバー名", "Server name")));
            var nameBox = Input(name);
            root.Children.Add(nameBox);
            root.Children.Add(Label(L("アドレス", "Address")));
            var addrBox = Input(address);
            root.Children.Add(addrBox);
            root.Children.Add(Label(L("ポート", "Port")));
            var portBox = Input(port);
            root.Children.Add(portBox);

            var formats = new[]
            {
                ("named", L("名前付き（名前 / アドレス:ポート）", "Named (name / address:port)")),
                ("address", L("アドレスのみ", "Address only")),
                ("addressPort", L("ポート付き（アドレス:ポート）", "Address:port"))
            };
            var radios = new List<RadioButton>();
            foreach (var (key, text) in formats)
            {
                var rb = new RadioButton
                {
                    Content = text,
                    Foreground = Fg,
                    Margin = new Thickness(4),
                    IsChecked = store.ServerCopyFormat == key,
                    Tag = key
                };
                radios.Add(rb);
                root.Children.Add(rb);
            }
            if (!radios.Any(r => r.IsChecked == true)) radios[2].IsChecked = true;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Window win = null;
            buttons.Children.Add(Btn(L("コピー", "Copy"), () =>
            {
                string addr = addrBox.Text.Trim();
                if (addr.Length == 0)
                {
                    Info(L("アドレスを入れてください。", "Enter an address."));
                    return;
                }
                string p = portBox.Text.Trim();
                if (p.Length > 0 && (!int.TryParse(p, out int portNum) ||
                                     portNum < 1 || portNum > 65535))
                {
                    Info(L("ポートは1〜65535で入れてください。",
                           "Port must be 1-65535."));
                    return;
                }
                // Normalize host:port / [ipv6] input so the copied text
                // never becomes "host:19132:19132".
                string hostPort;
                if (addr.StartsWith("[") && addr.Contains("]"))
                    hostPort = addr.Contains("]:") ? addr
                        : addr + (p.Length > 0 ? ":" + p : "");
                else if (addr.Count(c => c == ':') == 1)
                    hostPort = addr;
                else if (addr.Count(c => c == ':') > 1)
                    hostPort = "[" + addr + "]" + (p.Length > 0 ? ":" + p : "");
                else
                    hostPort = addr + (p.Length > 0 ? ":" + p : "");
                string fmt = radios.First(r => r.IsChecked == true).Tag as string;
                UpdateStore(fresh => fresh.ServerCopyFormat = fmt);
                string text = fmt == "address" ? addr
                    : fmt == "named"
                        ? (string.IsNullOrWhiteSpace(nameBox.Text) ? hostPort : nameBox.Text.Trim())
                          + " / " + hostPort
                        : hostPort;
                Copy(text);
            }, accent: true));
            buttons.Children.Add(Btn(L("閉じる", "Close"), () => win?.Close()));
            root.Children.Add(buttons);
            win = MakeWindow(L("サーバー情報コピー", "Copy server info"), root, 480, 460);
            win.Show();
        });

        private static void CommandGenerator() => Guard(() =>
        {
            var templates = new (string Name, string Hint, Func<string[], string> Build)[]
            {
                ("/give", L("対象 / アイテムID / 個数", "target / item id / count"),
                    a => $"/give {A(a,0,"@p")} {A(a,1,"diamond")} {A(a,2,"1")}"),
                ("/tp", L("対象 / X / Y / Z（X欄に対象を入れると対象へTP）",
                          "target / x / y / z (put a target in the X field to tp to it)"),
                    a => !string.IsNullOrWhiteSpace(A(a,1,"")) &&
                         string.IsNullOrWhiteSpace(A(a,2,"")) &&
                         string.IsNullOrWhiteSpace(A(a,3,"")) &&
                         !char.IsDigit(A(a,1,"")[0]) && A(a,1,"")[0] != '-' &&
                         A(a,1,"")[0] != '~'
                        ? $"/tp {A(a,0,"@p")} {A(a,1,"@s")}"
                        : $"/tp {A(a,0,"@p")} {A(a,1,"0")} {A(a,2,"64")} {A(a,3,"0")}"),
                ("/gamemode", L("モード(survival/creative/adventure/spectator) / 対象", "mode / target"),
                    a => $"/gamemode {A(a,0,"creative")} {A(a,1,"@p")}"),
                ("/time set", L("値(day/night/数値)", "value (day/night/number)"),
                    a => $"/time set {A(a,0,"day")}"),
                ("/weather", L("clear/rain/thunder / 秒数", "clear/rain/thunder / seconds"),
                    a => $"/weather {A(a,0,"clear")} {A(a,1,"600")}"),
                ("/effect", L("対象 / 効果ID / 秒数 / 強さ", "target / effect / seconds / amplifier"),
                    a => $"/effect {A(a,0,"@p")} {A(a,1,"speed")} {A(a,2,"30")} {A(a,3,"1")}"),
                ("/enchant", L("対象 / エンチャントID / レベル", "target / enchantment / level"),
                    a => $"/enchant {A(a,0,"@p")} {A(a,1,"sharpness")} {A(a,2,"5")}"),
                ("/summon", L("エンティティID / X / Y / Z", "entity / x / y / z"),
                    a => $"/summon {A(a,0,"pig")} {A(a,1,"~")} {A(a,2,"~")} {A(a,3,"~")}"),
                ("/setblock", L("X / Y / Z / ブロックID", "x / y / z / block id"),
                    a => $"/setblock {A(a,0,"~")} {A(a,1,"~")} {A(a,2,"~")} {A(a,3,"stone")}"),
                ("/kill", L("対象", "target"), a => $"/kill {A(a,0,"@e[type=zombie]")}"),
            };

            var root = new StackPanel { Margin = new Thickness(12) };
            root.Children.Add(Label(L("コマンド", "Command")));
            var combo = new ComboBox { Style = Application.Current?.TryFindResource("GenericComboBoxStyle") as Style, ItemContainerStyle = Application.Current?.TryFindResource("GenericComboBoxItemStyle") as Style, Foreground = Brushes.White, Margin = new Thickness(4) };
            foreach (var t in templates) combo.Items.Add(t.Name);
            combo.SelectedIndex = 0;
            root.Children.Add(combo);
            var hint = Label("");
            root.Children.Add(hint);
            var fields = new TextBox[4];
            var fieldLabels = new TextBlock[4];
            for (int i = 0; i < fields.Length; i++)
            {
                fieldLabels[i] = Label("");
                root.Children.Add(fieldLabels[i]);
                fields[i] = Input();
                root.Children.Add(fields[i]);
            }
            var preview = Input("", multiline: true);
            preview.IsReadOnly = true;
            preview.Height = 56;
            root.Children.Add(Label(L("プレビュー", "Preview")));
            root.Children.Add(preview);

            void Refresh()
            {
                var t = templates[Math.Max(0, combo.SelectedIndex)];
                hint.Text = t.Hint;
                // Label each field and disable the ones this command does
                // not use: typing into an unused box looked like a dead
                // control, and unlabelled boxes were guesswork.
                string[] parts = t.Hint.Split('/');
                for (int i = 0; i < fields.Length; i++)
                {
                    bool used = i < parts.Length;
                    fields[i].IsEnabled = used;
                    fieldLabels[i].Text = used ? parts[i].Trim() : string.Empty;
                    fieldLabels[i].Visibility = used
                        ? Visibility.Visible : Visibility.Collapsed;
                    fields[i].Visibility = used
                        ? Visibility.Visible : Visibility.Collapsed;
                }
                preview.Text = t.Build(fields.Select(f => f.Text.Trim()).ToArray());
            }
            combo.SelectionChanged += (s, e) => Refresh();
            foreach (var f in fields) f.TextChanged += (s, e) => Refresh();
            Refresh();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Window win = null;
            buttons.Children.Add(Btn(L("コピー", "Copy"), () => Copy(preview.Text), accent: true));
            buttons.Children.Add(Btn(L("閉じる", "Close"), () => win?.Close()));
            root.Children.Add(buttons);
            win = MakeWindow(L("コマンド生成器", "Command generator"), root, 500, 540);
            win.Show();
        });

        private static string A(string[] args, int i, string fallback) =>
            i < args.Length && !string.IsNullOrWhiteSpace(args[i]) ? args[i] : fallback;

        // ---------- 10-17: reference memos (search + copy) ----------

        private static void MemoList(string title, string[] rows) => Guard(() =>
            ListWindow(title, rows.ToList(),
                idx => Copy(rows[idx]), L("行をコピー", "Copy line")));

        private static void PotionMemo() => MemoList(L("ポーション材料メモ", "Potion ingredients"), new[]
        {
            "awkward_potion / ぎこちないポーション = 水入り瓶 + ネザーウォート",
            "speed / 俊敏 = ぎこちない + 砂糖（レッドストーンで延長、グロウストーンで強化）",
            "slowness / 鈍化 = 俊敏 or 跳躍に発酵したクモの目",
            "strength / 力 = ぎこちない + ブレイズパウダー",
            "healing / 治癒 = ぎこちない + きらめくスイカの薄切り",
            "harming / 負傷 = 治癒 or 毒に発酵したクモの目",
            "poison / 毒 = ぎこちない + クモの目",
            "regeneration / 再生 = ぎこちない + ガストの涙",
            "fire_resistance / 耐火 = ぎこちない + マグマクリーム",
            "water_breathing / 水中呼吸 = ぎこちない + フグ",
            "night_vision / 暗視 = ぎこちない + 金のニンジン",
            "invisibility / 透明化 = 暗視 + 発酵したクモの目",
            "leaping / 跳躍 = ぎこちない + ウサギの足",
            "slow_falling / 低速落下 = ぎこちない + ファントムの皮膜",
            "turtle_master / タートルマスター = ぎこちない + カメの甲羅",
            "weakness / 弱体化 = 水入り瓶 + 発酵したクモの目（ぎこちない不要）",
            "スプラッシュ化 = 完成ポーション + 火薬",
            "残留化 = スプラッシュ + ドラゴンの息",
            "延長 = レッドストーン / 強化(II) = グロウストーンダスト",
        });

        private static void EnchantMemo() => MemoList(L("エンチャント一覧", "Enchantments"), new[]
        {
            "protection / ダメージ軽減 — 最大4（防具）",
            "fire_protection / 火炎耐性 — 最大4（防具）",
            "blast_protection / 爆発耐性 — 最大4（防具）",
            "projectile_protection / 飛び道具耐性 — 最大4（防具）",
            "feather_falling / 落下耐性 — 最大4（ブーツ）",
            "respiration / 水中呼吸 — 最大3（ヘルメット）",
            "aqua_affinity / 水中採掘 — 最大1（ヘルメット）",
            "thorns / 棘の鎧 — 最大3（防具）",
            "depth_strider / 水中歩行 — 最大3（ブーツ）",
            "frost_walker / 氷渡り — 最大2（ブーツ）",
            "soul_speed / ソウルスピード — 最大3（ブーツ）",
            "swift_sneak / スニーク速度上昇 — 最大3（レギンス）",
            "sharpness / ダメージ増加 — 最大5（剣・斧）",
            "smite / アンデッド特効 — 最大5（剣・斧）",
            "bane_of_arthropods / 虫特効 — 最大5（剣・斧）",
            "knockback / ノックバック — 最大2（剣）",
            "fire_aspect / 火属性 — 最大2（剣）",
            "looting / ドロップ増加 — 最大3（剣）",
            "sweeping_edge / 範囲ダメージ増加 — 最大3（剣、Java版のみ・統合版には無い）",
            "efficiency / 効率強化 — 最大5（ツール）",
            "silk_touch / シルクタッチ — 最大1（ツール）",
            "unbreaking / 耐久力 — 最大3",
            "fortune / 幸運 — 最大3（ツール）",
            "power / 射撃ダメージ増加 — 最大5（弓）",
            "punch / パンチ — 最大2（弓）",
            "flame / フレイム — 最大1（弓）",
            "infinity / 無限 — 最大1（弓）",
            "luck_of_the_sea / 宝釣り — 最大3（釣り竿）",
            "lure / 入れ食い — 最大3（釣り竿）",
            "loyalty / 忠誠 — 最大3（トライデント）",
            "impaling / 水生特効 — 最大5（トライデント）",
            "riptide / 激流 — 最大3（トライデント）",
            "channeling / 召雷 — 最大1（トライデント）",
            "multishot / 拡散 — 最大1（クロスボウ）",
            "quick_charge / 高速装填 — 最大3（クロスボウ）",
            "piercing / 貫通 — 最大4（クロスボウ）",
            "mending / 修繕 — 最大1",
            "vanishing_curse / 消滅の呪い — 最大1",
            "binding_curse / 束縛の呪い — 最大1",
        });

        private static void BlockIdSearch() => MemoList(L("ブロックID検索", "Block ID search"), new[]
        {
            "stone / 石", "cobblestone / 丸石", "dirt / 土", "grass_block / 草ブロック",
            "sand / 砂", "gravel / 砂利", "oak_log / オークの原木", "oak_planks / オークの板材",
            "spruce_log / トウヒの原木", "birch_log / シラカバの原木", "jungle_log / ジャングルの原木",
            "acacia_log / アカシアの原木", "dark_oak_log / ダークオークの原木",
            "mangrove_log / マングローブの原木", "cherry_log / サクラの原木",
            "glass / ガラス", "bedrock / 岩盤", "obsidian / 黒曜石", "crying_obsidian / 泣く黒曜石",
            "coal_ore / 石炭鉱石", "iron_ore / 鉄鉱石", "gold_ore / 金鉱石", "diamond_ore / ダイヤモンド鉱石",
            "emerald_ore / エメラルド鉱石", "lapis_ore / ラピスラズリ鉱石", "redstone_ore / レッドストーン鉱石",
            "deepslate / 深層岩", "deepslate_diamond_ore / 深層ダイヤモンド鉱石",
            "netherrack / ネザーラック", "soul_sand / ソウルサンド", "glowstone / グロウストーン",
            "nether_bricks / ネザーレンガ", "quartz_block / クォーツブロック",
            "end_stone / エンドストーン", "purpur_block / プルプァブロック",
            "crafting_table / 作業台", "furnace / かまど", "blast_furnace / 溶鉱炉", "smoker / 燻製器",
            "chest / チェスト", "ender_chest / エンダーチェスト", "barrel / 樽", "shulker_box / シュルカーボックス",
            "enchanting_table / エンチャントテーブル", "anvil / 金床", "brewing_stand / 醸造台",
            "beacon / ビーコン", "conduit / コンジット", "respawn_anchor / リスポーンアンカー",
            "tnt / TNT", "redstone_block / レッドストーンブロック", "piston / ピストン",
            "sticky_piston / 粘着ピストン", "observer / オブザーバー", "hopper / ホッパー",
            "dispenser / ディスペンサー", "dropper / ドロッパー", "lever / レバー",
            "torch / 松明", "lantern / ランタン", "sea_lantern / シーランタン", "campfire / 焚き火",
            "bookshelf / 本棚", "lectern / 書見台", "grindstone / 砥石", "smithing_table / 鍛冶台",
            "stonecutter / 石切台", "loom / 機織り機", "cartography_table / 製図台",
            "fletching_table / 矢細工台", "composter / コンポスター", "cauldron / 大釜",
            "white_wool / 白色の羊毛", "white_concrete / 白色のコンクリート",
            "terracotta / テラコッタ", "bricks / レンガブロック", "stone_bricks / 石レンガ",
            "moss_block / 苔ブロック", "amethyst_block / アメジストブロック",
            "copper_block / 銅ブロック", "iron_block / 鉄ブロック", "gold_block / 金ブロック",
            "diamond_block / ダイヤモンドブロック", "emerald_block / エメラルドブロック",
            "netherite_block / ネザライトブロック", "slime_block / スライムブロック",
            "honey_block / ハチミツブロック", "sculk / スカルク", "sculk_sensor / スカルクセンサー",
            "command_block / コマンドブロック", "structure_block / ストラクチャーブロック",
            "barrier / バリアブロック", "light_block / ライトブロック",
        });

        private static void ItemIdSearch() => MemoList(L("アイテムID検索", "Item ID search"), new[]
        {
            "diamond / ダイヤモンド", "emerald / エメラルド", "iron_ingot / 鉄インゴット",
            "gold_ingot / 金インゴット", "copper_ingot / 銅インゴット", "netherite_ingot / ネザライトインゴット",
            "coal / 石炭", "charcoal / 木炭", "redstone / レッドストーンダスト",
            "lapis_lazuli / ラピスラズリ", "quartz / ネザークォーツ", "amethyst_shard / アメジストの欠片",
            "stick / 棒", "string / 糸", "feather / 羽根", "leather / 革", "paper / 紙", "book / 本",
            "diamond_sword / ダイヤモンドの剣", "diamond_pickaxe / ダイヤモンドのツルハシ",
            "diamond_axe / ダイヤモンドの斧", "diamond_shovel / ダイヤモンドのシャベル",
            "diamond_hoe / ダイヤモンドのクワ", "netherite_sword / ネザライトの剣",
            "netherite_pickaxe / ネザライトのツルハシ", "bow / 弓", "crossbow / クロスボウ",
            "arrow / 矢", "trident / トライデント", "shield / 盾", "fishing_rod / 釣り竿",
            "diamond_helmet / ダイヤモンドのヘルメット", "diamond_chestplate / ダイヤモンドのチェストプレート",
            "diamond_leggings / ダイヤモンドのレギンス", "diamond_boots / ダイヤモンドのブーツ",
            "elytra / エリトラ", "totem_of_undying / 不死のトーテム",
            "apple / リンゴ", "golden_apple / 金のリンゴ", "enchanted_golden_apple / エンチャントされた金のリンゴ",
            "bread / パン", "cooked_beef / ステーキ", "cooked_porkchop / 焼き豚",
            "cooked_chicken / 焼き鳥", "baked_potato / ベイクドポテト", "carrot / ニンジン",
            "golden_carrot / 金のニンジン", "melon_slice / スイカの薄切り", "sweet_berries / スイートベリー",
            "ender_pearl / エンダーパール", "ender_eye / エンダーアイ", "blaze_rod / ブレイズロッド",
            "blaze_powder / ブレイズパウダー", "ghast_tear / ガストの涙", "nether_star / ネザースター",
            "dragon_egg / ドラゴンの卵", "shulker_shell / シュルカーの殻", "phantom_membrane / ファントムの皮膜",
            "heart_of_the_sea / 海洋の心", "nautilus_shell / オウムガイの殻",
            "experience_bottle / エンチャントの瓶", "name_tag / 名札", "saddle / サドル",
            "lead / リード", "compass / コンパス", "clock / 時計", "map / 地図",
            "spyglass / 望遠鏡", "brush / ブラシ", "goat_horn / ヤギの角笛",
            "bucket / バケツ", "water_bucket / 水入りバケツ", "lava_bucket / 溶岩入りバケツ",
            "milk_bucket / 牛乳入りバケツ", "powder_snow_bucket / 粉雪入りバケツ",
            "flint_and_steel / 火打石と打ち金", "shears / ハサミ", "bone_meal / 骨粉",
            "wheat_seeds / 小麦の種", "wheat / 小麦", "sugar_cane / サトウキビ", "bamboo / 竹",
            "egg / 卵", "snowball / 雪玉", "gunpowder / 火薬", "slime_ball / スライムボール",
            "honey_bottle / ハチミツ入りの瓶", "honeycomb / ハニカム",
            "music_disc_cat / レコード(cat)", "music_disc_13 / レコード(13)",
            "creeper_spawn_egg / クリーパーのスポーンエッグ", "villager_spawn_egg / 村人のスポーンエッグ",
        });

        private static void ColourCodes() => Guard(() =>
        {
            var codes = new (string Code, string Name, Color Colour)[]
            {
                ("§0", "black / 黒", Colors.Black),
                ("§1", "dark_blue / 濃い青", Color.FromRgb(0x00, 0x00, 0xAA)),
                ("§2", "dark_green / 濃い緑", Color.FromRgb(0x00, 0xAA, 0x00)),
                ("§3", "dark_aqua / 濃い水色", Color.FromRgb(0x00, 0xAA, 0xAA)),
                ("§4", "dark_red / 濃い赤", Color.FromRgb(0xAA, 0x00, 0x00)),
                ("§5", "dark_purple / 濃い紫", Color.FromRgb(0xAA, 0x00, 0xAA)),
                ("§6", "gold / 金", Color.FromRgb(0xFF, 0xAA, 0x00)),
                ("§7", "gray / 灰", Color.FromRgb(0xAA, 0xAA, 0xAA)),
                ("§8", "dark_gray / 濃い灰", Color.FromRgb(0x55, 0x55, 0x55)),
                ("§9", "blue / 青", Color.FromRgb(0x55, 0x55, 0xFF)),
                ("§a", "green / 緑", Color.FromRgb(0x55, 0xFF, 0x55)),
                ("§b", "aqua / 水色", Color.FromRgb(0x55, 0xFF, 0xFF)),
                ("§c", "red / 赤", Color.FromRgb(0xFF, 0x55, 0x55)),
                ("§d", "light_purple / 明るい紫", Color.FromRgb(0xFF, 0x55, 0xFF)),
                ("§e", "yellow / 黄", Color.FromRgb(0xFF, 0xFF, 0x55)),
                ("§f", "white / 白", Colors.White),
                ("§l", "bold / 太字", Colors.White),
                ("§o", "italic / 斜体", Colors.White),
                ("§n", "underline / 下線", Colors.White),
                ("§m", "strikethrough / 取り消し線", Colors.White),
                ("§k", "obfuscated / 難読化", Colors.White),
                ("§r", "reset / リセット", Colors.White),
            };
            // §k/§m/§n are Java-only; Bedrock ignores them. Say so in the
            // window title area via the list itself is complex, so the
            // copy confirmation carries the note for those three.

            var root = new DockPanel { Margin = new Thickness(10) };
            var list = new ListBox { Background = Panel, BorderBrush = Panel };
            foreach (var (code, name, colour) in codes)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Border
                {
                    Width = 22, Height = 22,
                    Margin = new Thickness(2),
                    Background = new SolidColorBrush(colour),
                    BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1)
                });
                row.Children.Add(new TextBlock
                {
                    Text = code + "  " + name,
                    Foreground = Fg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0)
                });
                list.Items.Add(row);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Window win = null;
            buttons.Children.Add(Btn(L("コードをコピー", "Copy code"), () =>
            {
                int sel = list.SelectedIndex;
                if (sel < 0) { Info(L("項目を選んでください。", "Select an item first.")); return; }
                string code = codes[sel].Code;
                Copy(code);
                if (code == "§k" || code == "§m" || code == "§n")
                    Info(L("※このコードはJava版用で、統合版では効きません。",
                           "Note: this code is Java-only; Bedrock ignores it."));
            }, accent: true));
            buttons.Children.Add(Btn(L("閉じる", "Close"), () => win?.Close()));
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            root.Children.Add(list);
            list.MouseDoubleClick += (s, e) =>
            {
                int sel = list.SelectedIndex;
                if (sel >= 0) Copy(codes[sel].Code);
            };
            win = MakeWindow(L("色コード一覧", "Colour codes"), root, 420, 560);
            win.Show();
        });

        private static void DifficultyTable() => MemoList(
            L("難易度・ゲームモード早見表", "Difficulty & game modes"), new[]
        {
            "peaceful / ピースフル — 敵対Mobなし、空腹なし、体力回復",
            "easy / イージー — 敵ダメージ少なめ、空腹で死なない",
            "normal / ノーマル — 標準、空腹で体力0.5まで減る",
            "hard / ハード — 敵ダメージ大、空腹で死ぬ、ゾンビがドア破壊",
            "survival / サバイバル — 素材集め・建築・空腹あり",
            "creative / クリエイティブ — 飛行・無限ブロック・ダメージなし",
            "adventure / アドベンチャー — ブロック破壊制限（マップ配布用）",
            "spectator / スペクテイター — 観戦、壁抜け飛行、干渉不可",
            "/difficulty peaceful|easy|normal|hard",
            "/gamemode survival|creative|adventure|spectator [対象]",
            "/gamerule keepInventory true — 死亡時にアイテム保持",
            "/gamerule doDaylightCycle false — 時間停止",
            "/gamerule mobGriefing false — クリーパー等の地形破壊なし",
        });

        private static void BiomeMemo() => MemoList(L("バイオーム一覧", "Biomes"), new[]
        {
            "plains / 平原", "sunflower_plains / ひまわり平原", "forest / 森",
            "flower_forest / 花の森", "birch_forest / シラカバの森", "dark_forest / 暗い森",
            "taiga / タイガ", "snowy_taiga / 雪のタイガ", "old_growth_pine_taiga / 巨大マツのタイガ",
            "jungle / ジャングル", "sparse_jungle / まばらなジャングル", "bamboo_jungle / 竹林",
            "savanna / サバンナ", "desert / 砂漠", "badlands / 荒野", "eroded_badlands / 浸食された荒野",
            "swamp / 沼地", "mangrove_swamp / マングローブの沼地",
            "snowy_plains / 雪原", "ice_spikes / 樹氷", "frozen_ocean / 凍った海",
            "ocean / 海洋", "deep_ocean / 深海", "warm_ocean / 暖かい海", "lukewarm_ocean / ぬるい海",
            "cold_ocean / 冷たい海", "beach / 砂浜", "stony_shore / 石の海岸",
            "river / 川", "frozen_river / 凍った川",
            "mountains / 山岳（windswept_hills）", "meadow / 草地", "grove / 林",
            "snowy_slopes / 雪の斜面", "jagged_peaks / ギザギザの峰", "frozen_peaks / 凍った峰",
            "stony_peaks / 石の峰", "cherry_grove / サクラの林",
            "mushroom_fields / キノコ島", "dripstone_caves / 鍾乳洞", "lush_caves / 繁茂した洞窟",
            "deep_dark / ディープダーク",
            "nether_wastes / ネザーの荒地", "crimson_forest / 真紅の森", "warped_forest / 歪んだ森",
            "soul_sand_valley / ソウルサンドの谷", "basalt_deltas / 玄武岩の三角州",
            "the_end / ジ・エンド", "end_highlands / エンドの高地", "end_barrens / エンドの不毛地",
            "small_end_islands / 小さなエンド島",
        });

        private static void VillagerMemo() => MemoList(L("村人の取引メモ", "Villager trades"), new[]
        {
            "farmer / 農民 — 小麦・野菜→エメラルド、エメラルド→パン・クッキー・ケーキ",
            "librarian / 司書 — 紙→エメラルド、エメラルド→エンチャント本（修繕等）・本棚・名札",
            "cleric / 聖職者 — 腐った肉→エメラルド、エメラルド→レッドストーン・ラピス・エンダーパール",
            "armorer / 防具鍛冶 — 石炭・鉄→エメラルド、エメラルド→鉄/ダイヤ防具",
            "weaponsmith / 武器鍛冶 — 石炭・鉄→エメラルド、エメラルド→剣・斧（エンチャント付きも）",
            "toolsmith / 道具鍛冶 — 石炭・鉄→エメラルド、エメラルド→ツルハシ・シャベル",
            "butcher / 肉屋 — 生肉→エメラルド、エメラルド→調理済み肉",
            "leatherworker / 革細工師 — 革→エメラルド、エメラルド→革防具・サドル",
            "fisherman / 漁師 — 糸・石炭→エメラルド、エメラルド→調理済み魚・焚き火",
            "fletcher / 矢師 — 棒→エメラルド、エメラルド→矢・弓・クロスボウ",
            "cartographer / 製図家 — 紙→エメラルド、エメラルド→地図・海洋探検家の地図・森の探検家の地図",
            "mason / 石工 — 粘土・石→エメラルド、エメラルド→レンガ・テラコッタ・クォーツ",
            "shepherd / 羊飼い — 羊毛→エメラルド、エメラルド→羊毛・カーペット・絵画",
            "行商人 — 各種アイテムをエメラルドで販売（割高）",
            "コツ: ゾンビ治療で大幅割引、同じ職業でも取引内容は個体ごとに抽選",
        });
    }
}
