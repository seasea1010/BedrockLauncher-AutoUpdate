using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using BedrockLauncher.Classes;
using BedrockLauncher.Pages.Play.Installations;
using BedrockLauncher.Pages.Preview.Installation;
using BedrockLauncher.UI.Pages.Common;
using BedrockLauncher.ViewModels;

namespace BedrockLauncher.Pages.Play.Installations.Components
{
    /// <summary>
    /// Interaction logic for InstallationItem.xaml
    /// </summary>
    public partial class InstallationItem : UserControl
    {
        public InstallationItem()
        {
            InitializeComponent();
        }

        public Visibility ButtonPanelVisibility
        {
            get
            {
                return ButtonPanel != null ? ButtonPanel.Visibility : Visibility.Hidden;
            }
            set
            {
                if (ButtonPanel != null) ButtonPanel.Visibility = value;
            }
        }

        public static readonly DependencyProperty ButtonPanelVisibilityProperty = DependencyProperty.Register("ButtonPanelVisibility", typeof(Visibility), typeof(InstallationItem), new PropertyMetadata(Visibility.Collapsed, new PropertyChangedCallback(ChangePanelVisibility)));

        private static void ChangePanelVisibility(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            (d as InstallationItem).ButtonPanelVisibility = (Visibility)e.NewValue;
        }

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            var installation = (sender as FrameworkElement)?.DataContext as BLInstallation;
            if (installation == null) return;
            try { installation.OpenDirectory(); }
            catch (Exception ex)
            {
                UiFeedback.Warn("フォルダーを開けなかったよ: " + ex.Message,
                    "Could not open the folder: " + ex.Message);
            }
        }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            var installation = (sender as FrameworkElement)?.DataContext as BLInstallation;
            bool KeepLauncherOpen = Properties.LauncherSettings.Default.KeepLauncherOpen;
            MainDataModel.Default.Play(MainDataModel.Default.Config.CurrentProfile, installation, KeepLauncherOpen, false);
        }

        private async void DeleteInstallationButton_Click(object sender, RoutedEventArgs e)
        {
            //TODO: Improve Localization Handling
            var title = this.FindResource("Dialog_DeleteItem_Title") as string;
            var content = this.FindResource("Dialog_DeleteItem_Text") as string;
            var item = this.FindResource("Dialog_Item_Installation_Text") as string;
            var optional = this.FindResource("Dialog_Item_Optional_DeleteInstallationData") as string;

            MenuItem button = sender as MenuItem;
            var installation = button?.DataContext as BLInstallation;
            if (installation == null) return;
            var result = await DialogPrompt.ShowDialog_YesNo_Optional(title, content, optional, true, item, installation.DisplayName_Full);

            if (result.Item1 == System.Windows.Forms.DialogResult.Yes)
            {
                MainDataModel.Default.Config.Installation_Delete(installation, result.Item2);
            }
        }

        private void More_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            var installation = button?.DataContext as BLInstallation;
            if (button?.ContextMenu == null) return;
            if (this.Tag is Pages.Play.Installations.InstallationsScreen screen)
                screen.InstallationsList.SelectedItem = installation;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            button.ContextMenu.DataContext = installation;
            button.ContextMenu.IsOpen = true;
        }

        private void ContextMenu_Closed(object sender, RoutedEventArgs e)
        {
            // The item may already be gone from the list (e.g. deleted), in which case its Tag binding is cleared.
            if (this.Tag is Pages.Play.Installations.InstallationsScreen screen)
                screen.InstallationsList.SelectedItem = null;
        }

        private void EditInstallationButton_Click(object sender, RoutedEventArgs e)
        {
            MenuItem button = sender as MenuItem;
            var installation = button?.DataContext as BLInstallation;
            if (installation == null) return;
            ViewModels.MainViewModel.Default.SetOverlayFrame(new EditInstallationScreen(installation));
        }

        private void DuplicateInstallationButton_Click(object sender, RoutedEventArgs e)
        {
            MenuItem button = sender as MenuItem;
            var installation = button?.DataContext as BLInstallation;
            if (installation == null) return;
            try
            {
                MainDataModel.Default.Config.Installation_Clone(installation);
                UiFeedback.Info("「" + installation.DisplayName_Full + "」を複製したよ。",
                    "Duplicated \"" + installation.DisplayName_Full + "\".");
            }
            catch (Exception ex)
            {
                UiFeedback.Warn("複製できなかったよ: " + ex.Message,
                    "Could not duplicate: " + ex.Message);
            }
        }

        private void MoveUp_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            var installation = button?.DataContext as BLInstallation;
            if (installation == null) return;
            MainDataModel.Default.Config.Installation_MoveUp(installation);
        }

        private void MoveDown_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            var installation = button?.DataContext as BLInstallation;
            if (installation == null) return;
            MainDataModel.Default.Config.Installation_MoveDown(installation);
        }

        private void UpdateButtonVisibility()
        {
            if (Properties.LauncherSettings.Default.InstallationsSortMode == Enums.InstallationSort.None)
            {
                MoveUp.Visibility = Visibility.Visible;
                MoveDown.Visibility = Visibility.Visible;
            }
            else
            {
                MoveUp.Visibility = Visibility.Collapsed;
                MoveDown.Visibility = Visibility.Collapsed;
            }
        }

        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateButtonVisibility();
        }

        private void InstallInstallationButton_Click(object sender, RoutedEventArgs e)
        {
            MenuItem button = sender as MenuItem;
            var installation = button?.DataContext as BLInstallation;
            if (installation == null) return;
            MainDataModel.Default.Install(MainDataModel.Default.Config.CurrentProfile, installation);
        }

        private async void BackupInstallationButton_Click(object sender, RoutedEventArgs e)
        {
            var installation = (sender as FrameworkElement)?.DataContext as BLInstallation;
            if (installation == null) return;
            await UiFeedback.RunGuarded(
                () => Handlers.InstallationBackupHandler.BackupAsync(installation),
                "起動構成のバックアップ", "Backing up the installation");
        }

        private async void RestoreInstallationButton_Click(object sender, RoutedEventArgs e)
        {
            var installation = (sender as FrameworkElement)?.DataContext as BLInstallation;
            if (installation == null) return;
            await UiFeedback.RunGuarded(
                () => Handlers.InstallationBackupHandler.RestoreAsync(installation),
                "起動構成の復元", "Restoring the installation");
        }
        private static string FeatureText(string key, string fallback) =>
            BedrockLauncher.Localization.Language.LanguageManager.GetResource(key) as string ?? fallback;

        private void WorldsButton_Click(object sender, RoutedEventArgs e) =>
            OpenInstallationData(sender, InstallationDataTab.Worlds);

        private void ScreenshotsButton_Click(object sender, RoutedEventArgs e) =>
            OpenInstallationData(sender, InstallationDataTab.Screenshots);

        private void PacksButton_Click(object sender, RoutedEventArgs e) =>
            OpenInstallationData(sender, InstallationDataTab.Packs);

        private static void OpenInstallationData(object sender, InstallationDataTab tab)
        {
            var installation = (sender as MenuItem)?.DataContext as BLInstallation;
            if (installation == null) return;
            ViewModels.MainViewModel.Default.SetOverlayFrame(
                new InstallationDataScreen(installation, tab));
        }

        private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var installation = (sender as MenuItem)?.DataContext as BLInstallation;
            if (installation == null) return;
            try
            {
                installation.OpenDirectory();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format(FeatureText("Feature_OpenDataFolder_Failed_Text",
                        "The data folder could not be opened: {0}"), ex.Message),
                    FeatureText("Feature_OpenDataFolder", "Open data folder"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CreateDesktopShortcutButton_Click(object sender, RoutedEventArgs e)
        {
            var installation = (sender as MenuItem)?.DataContext as BLInstallation;
            if (installation == null) return;
            try
            {
                string exePath = Environment.ProcessPath
                    ?? Path.Combine(AppContext.BaseDirectory, "BedrockLauncher.exe");
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string fileName = installation.DisplayName_Full;
                foreach (char c in Path.GetInvalidFileNameChars())
                    fileName = fileName.Replace(c, '_');
                if (string.IsNullOrWhiteSpace(fileName)) fileName = "Minecraft";
                string shortcutPath = Path.Combine(desktop, fileName.TrimEnd('.', ' ') + ".lnk");

                // UUIDs instead of names, so renaming the profile or the
                // installation does not break the shortcut.
                string arguments = "--launch \"" +
                    Properties.LauncherSettings.Default.CurrentProfileUUID + "\" \"" +
                    installation.InstallationUUID + "\"";

                // WScript.Shell via late binding: no extra reference needed.
                Type shellType = Type.GetTypeFromProgID("WScript.Shell")
                    ?? throw new InvalidOperationException("WScript.Shell is not available.");
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic shortcut = shell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = exePath;
                shortcut.Arguments = arguments;
                shortcut.WorkingDirectory = Path.GetDirectoryName(exePath);
                shortcut.IconLocation = exePath + ",0";
                shortcut.Description = installation.DisplayName_Full;
                shortcut.Save();

                MessageBox.Show(
                    string.Format(FeatureText("Feature_CreateDesktopShortcut_Done_Text",
                        "Shortcut created on the desktop: {0}"), Path.GetFileName(shortcutPath)),
                    FeatureText("Feature_CreateDesktopShortcut", "Create desktop shortcut"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format(FeatureText("Feature_CreateDesktopShortcut_Failed_Text",
                        "The shortcut could not be created: {0}"), ex.Message),
                    FeatureText("Feature_CreateDesktopShortcut", "Create desktop shortcut"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

    }
}
