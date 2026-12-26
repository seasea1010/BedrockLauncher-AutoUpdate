using BedrockLauncher.ViewModels;
using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace BedrockLauncher.Pages.Settings.General.Components
{
    /// <summary>
    /// Language picker shared by the Welcome, Waiting and General Settings
    /// screens. Every instance lists the same languages (including ja-JP)
    /// plus an Auto entry that follows the OS display language.
    /// </summary>
    public partial class LanguageCombobox : ComboBox
    {
        private bool _suppressSelectionChanged;

        public LanguageCombobox()
        {
            InitializeComponent();
            SelectionChanged += LanguageCombobox_SelectionChanged;
        }

        private void LanguageCombobox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionChanged) return;
            var item = this.SelectedItem as BedrockLauncher.Localization.Language.LanguageDefinition;
            if (item == null) return;

            string saved = BedrockLauncher.Localization.Language.LanguageManager.SavedLanguage;
            bool savedIsAuto = string.IsNullOrWhiteSpace(saved) || saved == "none" ||
                               saved == BedrockLauncher.Localization.Language.LanguageManager.AutoLocale;
            if (savedIsAuto && item.Locale == BedrockLauncher.Localization.Language.LanguageManager.AutoLocale) return;
            if (!savedIsAuto && string.Equals(saved, item.Locale, StringComparison.OrdinalIgnoreCase)) return;

            BedrockLauncher.Localization.Language.LanguageManager.SetLanguage(item.Locale);
            MainDataModel.Default.ProgressBarState.PlayButtonLanguageChanged = !MainDataModel.Default.ProgressBarState.PlayButtonLanguageChanged;
            Program.OnApplicationRefresh();
        }

        private void ReloadLang()
        {
            var items = BedrockLauncher.Localization.Language.LanguageManager.GetResourceDictonaries();

            var auto = new BedrockLauncher.Localization.Language.LanguageDefinition(
                BedrockLauncher.Localization.Language.LanguageManager.AutoLocale, string.Empty, false);
            var autoName = BedrockLauncher.Localization.Language.LanguageManager.GetResource("Language_Auto") as string;
            auto.Name = string.IsNullOrEmpty(autoName) || autoName == "Language_Auto"
                ? "Auto (match OS)"
                : autoName;
            items.Insert(0, auto);

            // Official-launcher display format: "日本語 - 日本" instead of
            // "日本語（日本）" (display only; locales are untouched).
            foreach (var item in items)
            {
                if (string.IsNullOrEmpty(item.Name) ||
                    item.Locale == BedrockLauncher.Localization.Language
                        .LanguageManager.AutoLocale) continue;
                item.Name = item.Name
                    .Replace("（", " - ").Replace("）", string.Empty)
                    .Replace(" (", " - ").Replace(")", string.Empty)
                    .Trim();
            }

            string saved = BedrockLauncher.Localization.Language.LanguageManager.SavedLanguage;
            bool savedIsAuto = string.IsNullOrWhiteSpace(saved) || saved == "none" ||
                               saved == BedrockLauncher.Localization.Language.LanguageManager.AutoLocale;

            _suppressSelectionChanged = true;
            try
            {
                this.ItemsSource = items;
                if (savedIsAuto)
                {
                    this.SelectedItem = auto;
                }
                else
                {
                    // Unknown saved locale: show English as the fallback
                    // display, but do not overwrite the saved choice.
                    this.SelectedItem =
                        items.FirstOrDefault(x => string.Equals(x.Locale, saved, StringComparison.OrdinalIgnoreCase)) ??
                        items.FirstOrDefault(x => x.Locale == "en-US") ??
                        auto;
                }
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
        }

        private void LanguageCombobox_Initialized(object sender, EventArgs e)
        {

        }

        private void LanguageCombobox_Loaded(object sender, RoutedEventArgs e)
        {
            if (LicenseManager.UsageMode != LicenseUsageMode.Designtime) ReloadLang();
        }
    }
}
