using System;
using System.Windows;
using System.Windows.Threading;

namespace BedrockLauncher.Installer
{
    public partial class App : System.Windows.Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            // Never fail silently.
            DispatcherUnhandledException += OnUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    InstallLog.Write("Unhandled: " + ex);
                    MessageBox.Show(ex.ToString(), Strings.Get("ErrorTitle"),
                                    MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
            base.OnStartup(e);

            var options = CommandLineOptions.Parse(e.Args);
            if (!string.IsNullOrWhiteSpace(options.LogPath))
            {
                string logError = InstallLog.TrySetPath(options.LogPath);
                if (logError != null)
                {
                    InstallLog.Write("Bad /Log path: " + logError);
                    if (options.Silent)
                    {
                        // A silent run whose log cannot be written would
                        // fail invisibly; treat it as bad arguments.
                        Shutdown(4);
                        return;
                    }
                    MessageBox.Show("Bad /Log path: " + logError,
                                    Strings.Get("ErrorTitle"),
                                    MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            if (options.Error != null)
            {
                InstallLog.Write("Bad arguments: " + options.Error);
                if (!options.Silent)
                {
                    MessageBox.Show(options.Error + "\n\n" + CommandLineOptions.HelpText,
                                    Strings.Get("ErrorTitle"),
                                    MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                Shutdown(4);
                return;
            }
            if (options.ShowHelp)
            {
                if (options.Silent)
                    InstallLog.Write(CommandLineOptions.HelpText);
                else
                    MessageBox.Show(CommandLineOptions.HelpText,
                                    Strings.Get("WindowTitle"),
                                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            if (options.Silent)
            {
                int exitCode = await SilentRunner.RunAsync(options);
                Shutdown(exitCode);
                return;
            }

            var window = new MainWindow(options);
            MainWindow = window;
            window.Show();
        }

        private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            InstallLog.Write("Unhandled (dispatcher): " + e.Exception);
            MessageBox.Show(e.Exception.ToString(), Strings.Get("ErrorTitle"),
                            MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
