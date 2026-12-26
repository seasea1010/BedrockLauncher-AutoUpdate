using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BedrockLauncher.ViewModels;
using FolderBrowserEx;
using System.Diagnostics;
using System.IO;

namespace BedrockLauncher.Pages.Settings.General
{
    /// <summary>
    /// Логика взаимодействия для GeneralSettingsPage.xaml
    /// </summary>
    public partial class GeneralSettingsPage : Page
    {


        private bool TEMP_PortableModeState;
        private string TEMP_FixedDirectoryState = string.Empty;
        private bool _pathStateInitialized;

        public GeneralSettingsPage()
        {
            InitializeComponent();
        }

        private void Page_Initialized(object sender, EventArgs e)
        {

        }

        private async void BackupButton_Click(object sender, RoutedEventArgs e) =>
            await RunBackup(BackupButton, UpdateProcessor.Enums.VersionType.Release);

        private async void BackupPreviewButton_Click(object sender, RoutedEventArgs e) =>
            await RunBackup(BackupPreviewButton, UpdateProcessor.Enums.VersionType.Preview);

        private async Task RunBackup(Button button, UpdateProcessor.Enums.VersionType type)
        {
            // SetCurrentValue keeps the AllowEditing binding alive;
            // assigning IsEnabled directly would destroy it, leaving the
            // button permanently enabled during later progress states.
            button.SetCurrentValue(Button.IsEnabledProperty, false);
            try
            {
                await UiFeedback.RunGuarded(
                    () => Handlers.SaveDataRecoveryHandler.BackupAsync(type),
                    "セーブデータのバックアップ", "Backing up save data");
            }
            finally { button.SetCurrentValue(Button.IsEnabledProperty, true); }
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            // Initialize the pending path state once. Loaded fires on
            // every visit to this tab; re-reading the saved settings
            // each time silently discarded a portable-mode/path change
            // the user had made but not yet applied with Restart.
            if (!_pathStateInitialized)
            {
                _pathStateInitialized = true;
                TEMP_PortableModeState = Properties.LauncherSettings.Default.PortableMode;
                TEMP_FixedDirectoryState = Properties.LauncherSettings.Default.FixedDirectory;
            }

            portableModeCheckBox.IsChecked = TEMP_PortableModeState;

            UpdateDirectoryPathTextbox();
            RefreshExtraFeatures();
            RefreshAutoBackupToggle();
        }

        // Extra features (servers / version notify / play time); strings are
        // code-side ja/en via ExtraL10n, no language files involved.
        private void RefreshExtraFeatures()
        {
            try
            {
                ExtraFeaturesHeader.Text = Handlers.ExtraL10n.T("便利機能", "Extra features");
                ServersButton.Content = Handlers.ExtraL10n.T("サーバー一覧を開く", "Open server list");
                VersionNotifyCheckBox.Content = Handlers.ExtraL10n.T(
                    "新しいマイクラの正式版が出たら通知する",
                    "Notify when a new Minecraft release is available");
                VersionNotifyCheckBox.IsChecked = Handlers.VersionWatch.Enabled;
                PlayTimeHeader.Text = Handlers.ExtraL10n.T("プレイ時間", "Play time");

                PlayTimePanel.Children.Clear();
                var entries = Handlers.PlayTimeTracker.LoadAll();
                if (entries.Count == 0)
                {
                    PlayTimePanel.Children.Add(new TextBlock
                    {
                        Text = Handlers.ExtraL10n.T(
                            "まだ記録がないよ。ランチャーを開いたままプレイすると記録されるよ。",
                            "No records yet. Play with the launcher kept open to record time."),
                        Foreground = System.Windows.Media.Brushes.Gray,
                        FontSize = 13,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                foreach (var entry in entries)
                {
                    string last = entry.LastPlayed.HasValue
                        ? entry.LastPlayed.Value.ToString("yyyy/MM/dd HH:mm")
                        : "-";
                    PlayTimePanel.Children.Add(new TextBlock
                    {
                        Text = $"{entry.DisplayName}　{Handlers.PlayTimeTracker.FormatDuration(entry.TotalSeconds)}" +
                               Handlers.ExtraL10n.T($"（{entry.Sessions}回起動・最終プレイ: {last}）",
                                                    $" ({entry.Sessions} sessions, last played: {last})"),
                        Foreground = System.Windows.Media.Brushes.WhiteSmoke,
                        FontSize = 13,
                        Margin = new Thickness(0, 0, 0, 4),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("GeneralSettings extra features failed: " + ex);
                PlayTimePanel.Children.Clear();
                PlayTimePanel.Children.Add(new TextBlock
                {
                    Text = Handlers.ExtraL10n.T("プレイ時間を読み込めなかった: ", "Could not load play time: ") + ex.Message,
                    Foreground = System.Windows.Media.Brushes.OrangeRed,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        private void ServersButton_Click(object sender, RoutedEventArgs e) =>
            ViewModels.MainViewModel.Default.SetOverlayFrame(new ServersPage());

        private void VersionNotifyCheckBox_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Handlers.VersionWatch.Enabled = VersionNotifyCheckBox.IsChecked == true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Version notify toggle failed: " + ex);
                MessageBox.Show(
                    Handlers.ExtraL10n.T("設定を保存できなかった: ", "Could not save the setting: ") + ex.Message,
                    "BedrockLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
                RefreshExtraFeatures();
            }
        }

        private void Checkbox_Click(object sender, RoutedEventArgs e) => Properties.LauncherSettings.Default.Save();

        // Auto backup toggle lives in the Backups section (it used to be
        // buried in the launcher-settings checkbox list, where it was hard
        // to find). Default is OFF; while off, nothing backs up on its own.
        private void RefreshAutoBackupToggle()
        {
            bool on = Properties.LauncherSettings.Default.AutoBackupBeforePlay;
            AutoBackupCheckBox.IsChecked = on;
            AutoBackupCheckBox.Content = Handlers.ExtraL10n.T(
                "自動バックアップ（プレイ前にセーブデータを保存）",
                "Automatic backup (save data before playing)");
            AutoBackupDescription.Text = on
                ? Handlers.ExtraL10n.T(
                    "オン: プレイのたびに backups\\auto へ zip 保存します。オフにすると自動では一切バックアップしません。",
                    "On: zips save data into backups\\auto before every play. Turn it off and nothing backs up automatically.")
                : Handlers.ExtraL10n.T(
                    "オフ（既定）: 自動では一切バックアップしません。下のボタンは押したときだけ動く手動バックアップです。",
                    "Off (default): nothing backs up automatically. The buttons below are manual and only run when pressed.");
        }

        private void AutoBackupCheckBox_Click(object sender, RoutedEventArgs e)
        {
            Properties.LauncherSettings.Default.AutoBackupBeforePlay =
                AutoBackupCheckBox.IsChecked == true;
            Properties.LauncherSettings.Default.Save();
            RefreshAutoBackupToggle();
        }

        private void CrowdinButton_Click(object sender, RoutedEventArgs e) => JemExtensions.WebExtensions.LaunchWebLink("https://crowdin.com/project/bedrocklauncher");

        private void useFixedInstallLocation_Click(object sender, RoutedEventArgs e)
        {
            // get and save value of checkbox
            switch (portableModeCheckBox.IsChecked)
            {
                case true:
                    TEMP_PortableModeState = true;
                    break;
                case false:
                    TEMP_PortableModeState = false;
                    break;
            }

            UpdateDirectoryPathTextbox();
        }

        private void UpdateDirectoryPathTextbox()
        {
            if (TEMP_PortableModeState)
            {
                StorageDirectoryTextBox.IsEnabled = false;
                StorageDirectoryTextBox.Text = "%PORTABLE%";
                PathBox.IsEnabled = false;
            }
            else
            {
                StorageDirectoryTextBox.IsEnabled = true;
                PathBox.IsEnabled = true;

                if (TEMP_FixedDirectoryState != string.Empty)
                {
                    StorageDirectoryTextBox.Text = TEMP_FixedDirectoryState;
                }
                else
                {
                    StorageDirectoryTextBox.Text = MainDataModel.Default.FilePaths.DefaultLocation;
                }
            }
        }

        private void BrowseForDirectory()
        {
            string initial = StorageDirectoryTextBox.Text;
            if (string.IsNullOrWhiteSpace(initial) || !Directory.Exists(initial))
                initial = MainDataModel.Default.FilePaths.DefaultLocation;
            FolderBrowserDialog dialog = new FolderBrowserDialog()
            {
                InitialFolder = initial
            };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                TEMP_FixedDirectoryState = dialog.SelectedFolder;
            }
        }

        private void ResetDirectoryToDefault() => TEMP_FixedDirectoryState = string.Empty;

        private void BrowseDirectoryButton_Click(object sender, RoutedEventArgs e)
        {
            BrowseForDirectory();
            UpdateDirectoryPathTextbox();
        }

        private void ResetDirectoryButton_Click(object sender, RoutedEventArgs e)
        {
            ResetDirectoryToDefault();
            UpdateDirectoryPathTextbox();
        }

        private void RestartButton_Click(object sender, RoutedEventArgs e)
        {
            string oldLocation = MainDataModel.Default.FilePaths.CurrentLocation;
            bool locationChanges =
                Properties.LauncherSettings.Default.PortableMode != TEMP_PortableModeState ||
                (!TEMP_PortableModeState &&
                 !string.Equals(Properties.LauncherSettings.Default.FixedDirectory ?? string.Empty,
                                TEMP_FixedDirectoryState ?? string.Empty, StringComparison.OrdinalIgnoreCase));
            if (locationChanges)
            {
                // Data is not moved automatically; say where it stays.
                var answer = System.Windows.MessageBox.Show(
                    string.Format(
                        BedrockLauncher.Localization.Language.LanguageManager.GetResource("GeneralSettingsScreen_PathChangeNotice_Text") as string
                            ?? "Existing profiles and save data stay in the old folder:\n{0}\n\nContinue?",
                        oldLocation),
                    BedrockLauncher.Localization.Language.LanguageManager.GetResource("GeneralSettingsScreen_PathChangeNotice_Title") as string
                        ?? "Storage location",
                    System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
                if (answer != System.Windows.MessageBoxResult.Yes) return;
            }

            if (!locationChanges)
            {
                var answer = System.Windows.MessageBox.Show(
                    UiFeedback.T("保存場所は変わってないよ。それでも再起動する？",
                                 "The storage location has not changed. Restart anyway?"),
                    "BedrockLauncher",
                    System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
                if (answer != System.Windows.MessageBoxResult.Yes) return;
            }

            Properties.LauncherSettings.Default.PortableMode = TEMP_PortableModeState;
            Properties.LauncherSettings.Default.FixedDirectory = TEMP_FixedDirectoryState;
            Properties.LauncherSettings.Default.Save();

            string path = Environment.ProcessPath
                          ?? Path.Combine(AppContext.BaseDirectory, "BedrockLauncher.exe");
            try
            {
                var startInfo = new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    Verb = "open"
                };
                Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                // Do not shut down if the new instance could not start:
                // the user would be left with no launcher at all.
                UiFeedback.Warn("再起動できなかったよ（設定は保存済み）: " + ex.Message,
                    "Could not restart (settings were saved): " + ex.Message);
                return;
            }
            Application.Current.Shutdown();
        }
    }
}