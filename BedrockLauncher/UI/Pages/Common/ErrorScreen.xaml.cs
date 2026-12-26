using BedrockLauncher.UI.Interfaces;
using NLog;
using NLog.Targets;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace BedrockLauncher.UI.Pages.Common
{
    /// <summary>
    /// Логика взаимодействия для ErrorScreen.xaml
    /// </summary>
    public partial class ErrorScreen : Page
    {

        public IDialogHander Handler { get; private set; }

        public ErrorScreen()
        {
            InitializeComponent();
        }

        public ErrorScreen(IDialogHander _hander)
        {
            InitializeComponent();
            Handler = _hander;
        }
        private void ErrorScreenCloseButton_Click(object sender, RoutedEventArgs e) =>
            // As i understand it not only hide error screen overlay, but also clear it from memory
            Handler.SetDialogFrame(null);

        private void ErrorScreenViewCrashButton_Click(object sender, RoutedEventArgs e)
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, LogManager.Configuration.FindTargetByName<FileTarget>("allfile").FileName.Render(LogEventInfo.CreateNullEvent()));
            Process.Start("notepad.exe", logPath);
        }
    }
    public static class ErrorScreenShow
    {
        public static IDialogHander Handler { get; private set; }

        public static void SetHandler(IDialogHander _hander) => Handler = _hander;

        public static async Task<bool> exceptionmsg(string title, Exception error = null)
        {
            if (Handler == null)
            {
                MessageBox.Show(error?.Message ?? title ?? "Error", title ?? "Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return true;
            }

            Application.Current.Dispatcher.Invoke(() =>
            {
                ErrorScreen errorScreen = new ErrorScreen(Handler);
                errorScreen.ErrorType.Text = title ?? string.Empty;
                errorScreen.ErrorText.Text = error?.Message ?? string.Empty;
                if (error != null)
                {
                    errorScreen.ErrorStackTrace.Visibility = Visibility.Visible;
                    errorScreen.ErrorStackTrace.Text = error.ToString();
                }
                Handler.SetDialogFrame(errorScreen);
            });

            while (!Handler.IsErrorDialogEmpty())
            {
                await Task.Delay(1000);
            }

            return true;
        }

        public static async Task<bool> exceptionmsg(Exception error = null)
        {
            if (error == null) return true;
            return await exceptionmsg(error.HResult.ToString(), error);
        }

        public static void errormsg(string title, string message, Exception e = null)
        {
            if (Handler == null)
            {
                MessageBox.Show(e?.Message ?? message ?? "Error", title ?? "Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Application.Current.Dispatcher.Invoke(() =>
            {
                ErrorScreen errorScreen = new ErrorScreen(Handler);
                errorScreen.ErrorType.SetResourceReference(TextBlock.TextProperty, title);
                errorScreen.ErrorText.SetResourceReference(TextBlock.TextProperty, message);
                if (e != null)
                {
                    errorScreen.ErrorStackTrace.Visibility = Visibility.Visible;
                    errorScreen.ErrorStackTrace.Text = e.ToString();
                }
                Handler.SetDialogFrame(errorScreen);
            });
        }
    }
}
