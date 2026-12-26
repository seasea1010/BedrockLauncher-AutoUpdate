using BedrockLauncher.Pages.Settings.General;
using System.Globalization;
using BedrockLauncher.Pages.Settings.Versions;
using BedrockLauncher.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using Windows.UI.ApplicationSettings;

namespace BedrockLauncher.Pages.Settings
{
    public partial class SettingsTabs : Page
    {
        public GeneralSettingsPage generalSettingsPage = new GeneralSettingsPage();
        public VersionsPage versionsSettingsPage = new VersionsPage();
        public AboutPage aboutPage = new AboutPage();
        public AchievementsPage achievementsPage = new AchievementsPage();

        private Navigator Navigator { get; set; } = new Navigator();

        public SettingsTabs()
        {
            InitializeComponent();
            bool ja = CultureInfo.CurrentUICulture
                .TwoLetterISOLanguageName == "ja";
            AchievementsButton.Content = ja ? "実績" : "Achievements";
            AchievementsToolTip.Content = AchievementsButton.Content;
            ButtonManager_Base(GeneralButton.Name);
        }

        #region Navigation

        public void ResetButtonManager(string buttonName) => this.Dispatcher.Invoke(() =>
        {
            // just all buttons list
            // ya i know this is really bad, i need to learn mvvm instead of doing this shit
            // but this works fine, at least
            List<ToggleButton> toggleButtons = new List<ToggleButton>() {
                GeneralButton,
                VersionsButton,
                AboutButton,
                AchievementsButton
                                                                      };

            foreach (ToggleButton button in toggleButtons) { button.IsChecked = false; }

            if (toggleButtons.Exists(x => x.Name == buttonName))
            {
                toggleButtons.Where(x => x.Name == buttonName).FirstOrDefault().IsChecked = true;
            }
        });

        public void ButtonManager(object sender, RoutedEventArgs e) => this.Dispatcher.Invoke(() =>
        {
            var toggleButton = sender as ToggleButton;
            string name = toggleButton.Name;
            Task.Run(() => ButtonManager_Base(name));
        });
        public void ButtonManager_Base(string senderName) => this.Dispatcher.Invoke(() =>
        {
            ResetButtonManager(senderName);

            if (senderName == GeneralButton.Name) NavigateToGeneralPage();
            else if (senderName == VersionsButton.Name) NavigateToVersionsPage();
            else if (senderName == AboutButton.Name) NavigateToAboutPage();
            else if (senderName == AchievementsButton.Name) NavigateToAchievementsPage();
        });

        public void NavigateToGeneralPage()
        {
            Navigator.UpdatePageIndex(0);
            Task.Run(() => Navigator.Navigate(SettingsScreenFrame, generalSettingsPage));
        }

        public void NavigateToVersionsPage()
        {
            Navigator.UpdatePageIndex(1);
            Task.Run(() => Navigator.Navigate(SettingsScreenFrame, versionsSettingsPage));
        }

        public void NavigateToAboutPage()
        {
            Navigator.UpdatePageIndex(2);
            Task.Run(() => Navigator.Navigate(SettingsScreenFrame, aboutPage));
        }

        public void NavigateToAchievementsPage()
        {
            Navigator.UpdatePageIndex(3);
            Task.Run(() => Navigator.Navigate(SettingsScreenFrame, achievementsPage));
        }

        #endregion

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {

        }
    }

}