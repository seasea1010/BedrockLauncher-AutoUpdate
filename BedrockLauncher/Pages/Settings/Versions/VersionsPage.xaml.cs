using BedrockLauncher.Handlers;
using BedrockLauncher.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using OpenFileDialog = System.Windows.Forms.OpenFileDialog;

namespace BedrockLauncher.Pages.Settings.Versions
{
    public partial class VersionsPage : Page
    {
        public VersionsPage()
        {
            this.DataContext = MainDataModel.Default;
            InitializeComponent();
        }

        private void Page_Initialized(object sender, EventArgs e)
        {

        }

        private void RefreshVersionsList(object sender, RoutedEventArgs e)
        {
            Properties.LauncherSettings.Default.Save();
            this.Dispatcher.Invoke(() =>
            {
                if (VersionsList != null) Handlers.FilterSortingHandler.Refresh(VersionsList.ItemsSource);
            });
        }

        public void RefreshVersionRows() => this.Dispatcher.Invoke(() =>
        {
            foreach (var ver in MainDataModel.Default.Versions) ver.UpdateFolderSize();
            if (VersionsList != null) Handlers.FilterSortingHandler.Refresh(VersionsList.ItemsSource);
        });

        private async void PageHost_Loaded(object sender, RoutedEventArgs e)
        {
            // Refresh on every visit (sizes / newly added versions), and
            // retry the initial load when the list is still empty: a
            // one-shot flag used to leave a failed first load showing
            // the empty panel forever.
            if (MainDataModel.Default.Versions.Count == 0)
                await UiFeedback.RunGuarded(() => Task.Run(Program.OnApplicationRefresh),
                    "バージョン一覧の取得", "Loading the version list");

            foreach (var ver in MainDataModel.Default.Versions) ver.UpdateFolderSize();
            RefreshVersionsList(sender, e);
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            // SetCurrentValue: direct assignment would destroy the
            // IsVersionsUpdating binding on these buttons.
            RefreshButton.SetCurrentValue(Button.IsEnabledProperty, false);
            AddButton.SetCurrentValue(Button.IsEnabledProperty, false);
            try
            {
                await UiFeedback.RunGuarded(async () =>
                {
                    await Task.Run(Program.OnApplicationRefresh);
                    foreach (var ver in MainDataModel.Default.Versions) ver.UpdateFolderSize();
                    RefreshVersionsList(sender, e);
                }, "バージョン一覧の更新", "Refreshing the version list");
            }
            finally
            {
                RefreshButton.SetCurrentValue(Button.IsEnabledProperty, true);
                AddButton.SetCurrentValue(Button.IsEnabledProperty, true);
            }
        }

        private void CollectionViewSource_Filter(object sender, FilterEventArgs e) => e.Accepted = FilterSortingHandler.Filter_VersionList(e.Item);

        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog()
            {
                Filter = "Minecraft Packages (*.appx;*.msix;*.msixbundle)|*.appx;*.msix;*.msixbundle|APPX Files (*.appx)|*.appx|MSIX Files (*.msix;*.msixbundle)|*.msix;*.msixbundle"
            };

            if (ofd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                string fileToImport = ofd.FileName;
                AddButton.SetCurrentValue(Button.IsEnabledProperty, false);
                RefreshButton.SetCurrentValue(Button.IsEnabledProperty, false);
                try
                {
                    await UiFeedback.RunGuarded(async () =>
                    {
                        await MainDataModel.Default.PackageManager.AddPackage(fileToImport);
                        await Task.Run(Program.OnApplicationRefresh);
                        foreach (var ver in MainDataModel.Default.Versions) ver.UpdateFolderSize();
                        RefreshVersionsList(sender, e);
                    }, "パッケージの取り込み", "Importing the package");
                }
                finally
                {
                    AddButton.SetCurrentValue(Button.IsEnabledProperty, true);
                    RefreshButton.SetCurrentValue(Button.IsEnabledProperty, true);
                }
            }
        }
    }
}