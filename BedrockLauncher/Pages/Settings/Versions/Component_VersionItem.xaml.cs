using BedrockLauncher.Classes;
using BedrockLauncher.UI.Pages.Common;
using BedrockLauncher.ViewModels;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace BedrockLauncher.Pages.Settings.Versions
{
    /// <summary>
    /// Interaction logic for VersionItem.xaml
    /// </summary>
    public partial class Component_VersionItem : UserControl
    {
        public Component_VersionItem()
        {
            InitializeComponent();
        }

        public Visibility ButtonPanelVisibility
        {
            get
            {
                return ButtonPanel != null ? ButtonPanel.Visibility : Visibility.Collapsed;
            }
            set
            {
                if (ButtonPanel != null) ButtonPanel.Visibility = value;
            }
        }

        public static readonly DependencyProperty ButtonPanelVisibilityProperty = DependencyProperty.Register("ButtonPanelVisibility", typeof(Visibility), typeof(Component_VersionItem), new PropertyMetadata(Visibility.Collapsed, new PropertyChangedCallback(ChangePanelVisibility)));

        private static void ChangePanelVisibility(DependencyObject d, DependencyPropertyChangedEventArgs e) => (d as Component_VersionItem).ButtonPanelVisibility = (Visibility)e.NewValue;

        private VersionsPage GetParent() => this.Tag as VersionsPage;

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            var version = button?.DataContext as MCVersion;
            if (version == null) return;
            try { version.OpenDirectory(); }
            catch (System.Exception ex)
            {
                UiFeedback.Warn("フォルダーを開けなかったよ: " + ex.Message,
                    "Could not open the folder: " + ex.Message);
            }
        }

        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            MenuItem button = sender as MenuItem;
            var version = button?.DataContext as MCVersion;
            if (version == null) return;

            // Stop before the confirmation dialog when the game is running;
            // RemovePackage re-checks before deleting anything.
            if (!MainDataModel.Default.PackageManager.EnsureGameNotRunning(
                    "バージョンの削除", "removing the version"))
                return;

            var title = this.FindResource("Dialog_DeleteItem_Title") as string;
            var content = this.FindResource("Dialog_DeleteItem_Text") as string;
            var item = this.FindResource("Dialog_Item_Version_Text") as string;

            var result = await DialogPrompt.ShowDialog_YesNo(title, content, item, version.DisplayName);

            if (result == System.Windows.Forms.DialogResult.Yes)
            {
                await UiFeedback.RunGuarded(async () =>
                {
                    await MainDataModel.Default.PackageManager.RemovePackage(version);
                    await Task.Run(Program.OnApplicationRefresh);
                    GetParent()?.RefreshVersionRows();
                }, "バージョンの削除", "Removing the version");
            }
        }

        private void More_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            var version = button?.DataContext as MCVersion;
            if (button?.ContextMenu == null) return;
            if (this.Tag is VersionsPage page) page.VersionsList.SelectedItem = version;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            button.ContextMenu.DataContext = version;
            button.ContextMenu.IsOpen = true;
        }

        private async void Repair_Click(object sender, RoutedEventArgs e)
        {
            var version = (sender as FrameworkElement)?.DataContext as MCVersion;
            if (version == null) return;

            // Stop before the confirmation dialog when the game is running;
            // the repair itself (InstallGdkPackage / DownloadPackage)
            // re-checks before replacing anything.
            if (!MainDataModel.Default.PackageManager.EnsureGameNotRunning(
                    "バージョンの修復", "repairing the version"))
                return;

            var result = await DialogPrompt.ShowDialog_YesNo(
                UiFeedback.T("バージョンを修復", "Repair version"),
                UiFeedback.T("「{0}」を再ダウンロードして修復するよ。時間がかかることがあるけど、続ける？",
                             "Re-download and repair \"{0}\"? This can take a while."),
                version.DisplayName);
            if (result == System.Windows.Forms.DialogResult.Yes)
                MainDataModel.Default.RepairVersion(version);
        }

        private void ContextMenu_Closed(object sender, RoutedEventArgs e)
        {

        }
    }
}
