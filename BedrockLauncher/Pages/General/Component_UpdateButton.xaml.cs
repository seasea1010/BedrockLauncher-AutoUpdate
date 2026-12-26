using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using BedrockLauncher.ViewModels;

namespace BedrockLauncher.Pages.General
{
    /// <summary>
    /// Interaction logic for UpdateButton.xaml
    /// </summary>
    public partial class Component_UpdateButton : Grid
    {
        // Generation counter: a hide animation / timed hide started for
        // an earlier showing must not collapse a later re-showing.
        private int _generation;
        private bool _shown;

        public Component_UpdateButton()
        {
            InitializeComponent();
            this.Visibility = Visibility.Collapsed;
        }
        public void ShowUpdateButton()
        {
            Dispatcher.Invoke(ShowAdvancementButton);
        }
        public async void ShowUpdateButton(int time = 5000)
        {
            ShowAdvancementButton();
            int generation = _generation;
            await Task.Delay(time);
            if (generation == _generation) HideAdvancementButton();
        }
        private void HideAdvancementButton()
        {
            _shown = false;
            int generation = ++_generation;
            if (this.Visibility == Visibility.Visible)
            {
                // hide update 'advancement'
                Storyboard storyboard2 = new Storyboard();
                ThicknessAnimation animation2 = new ThicknessAnimation
                {
                    From = new Thickness(0, 5, 5, 0),
                    To = new Thickness(0, -75, 5, 0),
                    Duration = new Duration(TimeSpan.FromMilliseconds(500))
                };
                storyboard2.Children.Add(animation2);
                storyboard2.Completed += Storyboard2_Completed;
                Storyboard.SetTargetProperty(animation2, new PropertyPath(Border.MarginProperty));
                Storyboard.SetTarget(animation2, this);
                storyboard2.Begin();

            }

            void Storyboard2_Completed(object sender, EventArgs e)
            {
                if (generation == _generation && !_shown)
                    this.Visibility = Visibility.Collapsed;
            }

        }

        private void ShowAdvancementButton()
        {
            _shown = true;
            _generation++;
            {
                // Re-begin the show animation even when a hide animation
                // is still running, so the button ends up on screen.
                this.Visibility = Visibility.Visible;
                // show update 'advancement'
                Storyboard storyboard = new Storyboard();
                ThicknessAnimation animation = new ThicknessAnimation
                {
                    From = new Thickness(0, -75, 5, 0),
                    To = new Thickness(0, 5, 5, 0),
                    BeginTime = TimeSpan.FromSeconds(2),
                    Duration = new Duration(TimeSpan.FromMilliseconds(500))
                };
                storyboard.Children.Add(animation);
                Storyboard.SetTargetProperty(animation, new PropertyPath(Border.MarginProperty));
                Storyboard.SetTarget(animation, this);
                storyboard.Begin();
            }

        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            MainDataModel.Updater.UpdateButton_Click(sender, e);
        }

        private void Button_Click_1(object sender, RoutedEventArgs e)
        {
            Dispatcher.Invoke(HideAdvancementButton);
        }
    }
}
