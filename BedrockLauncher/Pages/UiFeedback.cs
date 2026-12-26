using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;

namespace BedrockLauncher.Pages
{
    /// <summary>
    /// Small shared helper so UI actions never fail silently: every
    /// "pressed but nothing happened" path shows a reason in the
    /// current UI language (Japanese / English).
    /// </summary>
    internal static class UiFeedback
    {
        private static bool _isJapaneseCache;
        private static DateTime _isJapaneseCacheAt = DateTime.MinValue;

        /// <summary>
        /// Japanese when the launcher's own language choice is Japanese
        /// (or Auto on a Japanese OS), English otherwise. Basing this on
        /// the OS culture alone left every code-built JA/EN string in
        /// Japanese after the user switched the launcher to English.
        /// Cached briefly because SavedLanguage reads a file.
        /// </summary>
        public static bool IsJapanese
        {
            get
            {
                if (DateTime.UtcNow - _isJapaneseCacheAt <
                    TimeSpan.FromSeconds(2))
                    return _isJapaneseCache;
                bool ja;
                try
                {
                    string saved = BedrockLauncher.Localization.Language
                        .LanguageManager.SavedLanguage;
                    if (string.IsNullOrWhiteSpace(saved) ||
                        saved == "none" ||
                        saved == BedrockLauncher.Localization.Language
                            .LanguageManager.AutoLocale)
                        ja = CultureInfo.CurrentUICulture
                            .TwoLetterISOLanguageName == "ja";
                    else
                        ja = saved.StartsWith("ja",
                            StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    ja = CultureInfo.CurrentUICulture
                        .TwoLetterISOLanguageName == "ja";
                }
                _isJapaneseCache = ja;
                _isJapaneseCacheAt = DateTime.UtcNow;
                return ja;
            }
        }

        public static string T(string ja, string en) => IsJapanese ? ja : en;

        public static void Warn(string ja, string en, string titleJa = "BedrockLauncher", string titleEn = "BedrockLauncher")
        {
            try
            {
                MessageBox.Show(T(ja, en), T(titleJa, titleEn),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("UiFeedback.Warn failed: " + ex);
            }
        }

        public static void Info(string ja, string en)
        {
            try
            {
                MessageBox.Show(T(ja, en), "BedrockLauncher",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("UiFeedback.Info failed: " + ex);
            }
        }

        /// <summary>Run an async UI action; exceptions become a visible dialog instead of a crash or silence.</summary>
        public static async Task RunGuarded(Func<Task> action, string whatJa, string whatEn)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(whatEn + " failed: " + ex);
                Warn(whatJa + "に失敗したよ: " + ex.Message,
                     whatEn + " failed: " + ex.Message);
            }
        }
    }
}
