using BedrockLauncher.Classes;
using BedrockLauncher.UpdateProcessor.Extensions;
using BedrockLauncher.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

namespace BedrockLauncher.Pages.Preview.Installation
{


    public partial class EditInstallationScreen : Page
    {

        private bool IsEditMode = false;

        public EditInstallationsPageViewModel ViewModel { get; set; } = new EditInstallationsPageViewModel();


        public EditInstallationScreen(BLInstallation i = null)
        {
            this.DataContext = ViewModel;
            InitializeComponent();
            if (i != null) UpdateEditingFields(i);
            else UpdateAddingFields();
        }
        private void UpdateAddingFields() => InstallationIconSelect.Init();

        private void UpdateEditingFields(BLInstallation i)
        {
            IsEditMode = true;

            ViewModel.SelectedVersionUUID = i.VersionUUID;
            ViewModel.InstallationName = i.DisplayName;
            ViewModel.SelectedUUID = i.InstallationUUID;

            InstallationIconSelect.Init(i);

            var (modLoader, forceCloseOreUi) =
                Handlers.ModLoaderIntegration.GetToggles(i.InstallationUUID);
            ModLoaderCheckBox.IsChecked = modLoader;
            ForceCloseOreUiCheckBox.IsChecked = forceCloseOreUi;
            LeviLaminaCheckBox.IsChecked =
                Handlers.ModLoaderIntegration.GetLeviLaminaToggle(i.InstallationUUID);

            Header.SetResourceReference(TextBlock.TextProperty, "EditInstallationScreen_AltTitle");
            CreateButton.SetResourceReference(Button.ContentProperty, "EditInstallationScreen_AltCreateButton");
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => ViewModels.MainViewModel.Default.SetOverlayFrame(null);

        private void CreateButton_Click(object sender, RoutedEventArgs e)
        {
            if (IsEditMode) UpdateInstallation();
            else CreateInstallation();
        }

        private MCVersion GetVersion(string uuid) => MainDataModel.Default.Versions.Where(x => x.UUID == uuid).FirstOrDefault();

        private bool ValidateVersionSelection()
        {
            if (GetVersion(ViewModel.SelectedVersionUUID) != null) return true;
            System.Windows.MessageBox.Show(
                BedrockLauncher.Localization.Language.LanguageManager.GetResource("EditInstallationScreen_NoVersionSelected_Text") as string
                    ?? "Choose a version first. If the version list is empty, check your connection and refresh.",
                BedrockLauncher.Localization.Language.LanguageManager.GetResource("EditInstallationScreen_NoVersionSelected_Title") as string
                    ?? "No version selected",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return false;
        }

        // ForceCloseOreUI is a ModLoader DLL, so it forces ModLoader on;
        // turning ModLoader off turns ForceCloseOreUI off with it.
        private void ModLoaderCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (ModLoaderCheckBox.IsChecked != true)
                ForceCloseOreUiCheckBox.IsChecked = false;
        }

        private void ForceCloseOreUiCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (ForceCloseOreUiCheckBox.IsChecked == true)
                ModLoaderCheckBox.IsChecked = true;
        }

        private bool SaveModToggles(string installationUuid)
        {
            try
            {
                Handlers.ModLoaderIntegration.SetToggles(
                    installationUuid,
                    ModLoaderCheckBox.IsChecked == true,
                    ForceCloseOreUiCheckBox.IsChecked == true);
                Handlers.ModLoaderIntegration.SetLeviLaminaToggle(
                    installationUuid,
                    LeviLaminaCheckBox.IsChecked == true);
                return true;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    ex.Message,
                    BedrockLauncher.Localization.Language.LanguageManager.GetResource("Mod_Title") as string
                        ?? "DLL mods",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return false;
            }
        }

        private void UpdateInstallation()
        {
            if (!ValidateVersionSelection()) return;
            bool ok = MainDataModel.Default.Config.Installation_Edit(ViewModel.SelectedUUID, ViewModel.InstallationName, GetVersion(ViewModel.SelectedVersionUUID), ViewModel.InstallationName, InstallationIconSelect.IconPath, InstallationIconSelect.IsIconCustom);
            if (ok && SaveModToggles(ViewModel.SelectedUUID))
                MainViewModel.Default.SetOverlayFrame(null);
        }

        private void CreateInstallation()
        {
            if (!ValidateVersionSelection()) return;
            // Installation_Create does not return the new UUID, so diff the
            // installation list to find the one that was just added.
            var before = new HashSet<string>(
                (MainDataModel.Default.Config.CurrentInstallations ?? Enumerable.Empty<BLInstallation>())
                    .Select(x => x.InstallationUUID));
            MainDataModel.Default.Config.Installation_Create(ViewModel.InstallationName, GetVersion(ViewModel.SelectedVersionUUID), ViewModel.InstallationName, InstallationIconSelect.IconPath, InstallationIconSelect.IsIconCustom);
            var created = (MainDataModel.Default.Config.CurrentInstallations ?? Enumerable.Empty<BLInstallation>())
                .FirstOrDefault(x => !before.Contains(x.InstallationUUID));
            if (created != null)
                SaveModToggles(created.InstallationUUID);
            else if (ModLoaderCheckBox.IsChecked == true || ForceCloseOreUiCheckBox.IsChecked == true || LeviLaminaCheckBox.IsChecked == true)
                System.Windows.MessageBox.Show(
                    BedrockLauncher.Localization.Language.LanguageManager.GetResource("Mod_CreateSaveFailed") as string
                        ?? "The installation was created, but the mod toggles could not be saved. Open the installation's edit screen to set them again.",
                    BedrockLauncher.Localization.Language.LanguageManager.GetResource("Mod_Title") as string
                        ?? "DLL mods",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            MainViewModel.Default.SetOverlayFrame(null);
        }



        private void CloseButton_Click(object sender, RoutedEventArgs e) => ViewModels.MainViewModel.Default.SetOverlayFrame(null);

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {

        }

        private void CollectionViewSource_Filter(object sender, FilterEventArgs e)
        {
            if (e.Item is MCVersion)
            {
                var version = (e.Item as MCVersion);
                if (version.PackageType == BedrockLauncher.UpdateProcessor.Enums.PackageType.UWP) e.Accepted = true;
                else if (VersionDbExtensions.DoesVersionArchMatch(Constants.CurrentArchitecture, version.Architecture)) e.Accepted = true;
                else if (ViewModel.SelectedVersionUUID == version.UUID) e.Accepted = true;
                else e.Accepted = false;
            }
            else e.Accepted = false;
        }

        private void RefreshVersions() => Dispatcher.Invoke(() =>
                                                   {
                                                       Handlers.FilterSortingHandler.Refresh(InstallationVersionSelect.ItemsSource);
                                                   });

        private async void MoreVersionsButton_Click(object sender, RoutedEventArgs e)
        {
            var window = new EditInstallationVersionSelectScreen();
            ViewModels.MainViewModel.Default.SetDialogFrame(window);
            string result = await window.GetVersionUUID();
            if (!string.IsNullOrWhiteSpace(result))
            {
                ViewModel.SelectedVersionUUID = result;
                RefreshVersions();
                InstallationVersionSelect.SelectedValue = result;
            }
        }
    }
}
