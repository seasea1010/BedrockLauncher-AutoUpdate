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
        public static bool IsJapanese =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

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
