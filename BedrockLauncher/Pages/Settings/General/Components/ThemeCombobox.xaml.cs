using BedrockLauncher.ViewModels;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BedrockLauncher.Pages.Settings.General.Components
{
    /// <summary>
    /// Interaction logic for ThemeCombobox.xaml
    /// </summary>
    public partial class ThemeCombobox : ComboBox
    {
        public ThemeCombobox()
        {
            InitializeComponent();
            // Rebuild on every show: custom theme files added while the
            // launcher runs, and theme changes made from the About page
            // switcher, must be reflected here instead of a stale list /
            // stale selection from first initialization.
            Loaded += (s, e) =>
            {
                try { ThemeCombobox_Initialized(s, e); }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.WriteLine("Theme list refresh failed: " + ex);
                }
            };
        }

        private bool _initializing;

        private void ThemeCombobox_DropDownClosed(object sender, EventArgs e) => SaveSelection();

        // Keyboard selection never opens/closes the dropdown, so also save on
        // selection change; otherwise the choice silently reverts.
        protected override void OnSelectionChanged(SelectionChangedEventArgs e)
        {
            base.OnSelectionChanged(e);
            if (!_initializing) SaveSelection();
        }

        private void SaveSelection()
        {
            var item = this.SelectedItem as ComboBoxItem;
            if (item?.Tag == null) return;
            if (Properties.LauncherSettings.Default.CurrentTheme == item.Tag.ToString()) return;
            Properties.LauncherSettings.Default.CurrentTheme = item.Tag.ToString();
            Properties.LauncherSettings.Default.Save();
        }

        private void GenerateItems()
        {
            AddItem("LatestUpdate", Brushes.Yellow);
            foreach (var entry in Constants.Themes) AddItem(entry.Key);
            GetCustomItems();

            void GetCustomItems()
            {
                DirectoryInfo directoryInfo = Directory.CreateDirectory(MainDataModel.Default.FilePaths.ThemesFolder);
                foreach (var file in directoryInfo.GetFiles())
                {
                    if (file.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                    {
                        AddItem(file.Name, Brushes.LightYellow, true);
                    }
                }
            }


            void AddItem(string tag, Brush brush = null, bool isCustom = false)
            {
                var item = new ComboBoxItem();
                item.VerticalContentAlignment = System.Windows.VerticalAlignment.Center;

                var customString = Application.Current.TryFindResource("ThemeEntries_Custom") ?? "Custom";

                if (brush != null) item.Foreground = brush;
                if (isCustom)
                {
                    item.Tag = string.Format("{0}{1}", Constants.ThemesCustomPrefix, tag);
                    item.Content = string.Format("{0} - {1}", customString.ToString(), tag);
                }
                else
                {
                    item.Tag = tag;
                    item.SetResourceReference(ComboBoxItem.ContentProperty, "ThemeEntries_" + tag);
                }
                this.Items.Add(item);
            }
        }

        private void ThemeCombobox_Initialized(object sender, EventArgs e)
        {
            _initializing = true;
            try
            {
            this.Items.Clear();
            GenerateItems();

            var items = this.Items.Cast<ComboBoxItem>().Select(x => x).ToList();

            string currentTheme = Properties.LauncherSettings.Default.CurrentTheme;


            if (items.Exists(x => x.Tag.ToString() == currentTheme))
            {
                this.SelectedItem = items.Where(x => x.Tag.ToString() == currentTheme).FirstOrDefault();
            }
            else
            {
                // The saved theme no longer exists (deleted custom file).
                // Persist the fallback we display; otherwise the combo
                // shows LatestUpdate while the setting keeps the dead
                // theme, and re-selecting the displayed item fires no
                // SelectionChanged, so it could never be applied.
                this.SelectedItem = items.Where(x => x.Tag.ToString() == "LatestUpdate").FirstOrDefault();
                Properties.LauncherSettings.Default.CurrentTheme = "LatestUpdate";
                Properties.LauncherSettings.Default.Save();
            }
            }
            finally { _initializing = false; }
        }
    }
}
