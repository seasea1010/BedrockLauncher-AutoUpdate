using BedrockLauncher.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace BedrockLauncher.Handlers
{
    public class StartupArgsHandler
    {

        #region Public Accessors
        private static string[] StartupArgs = new string[0];
        public static void SetStartupArgs(string[] args) => StartupArgs = args;
        public static void RunStartupArgs() => PraseArgs(StartupArgs);
        public static void RunPreStartupArgs() => PraseEarlyArgs(StartupArgs);
        #endregion

        #region Messages
        private const string HELP_ARG = "--help";
        private const string NO_WINDOW_ARG = "--nowindow";
        private const string EDITOR_ARG = "--editor";
        private const string LAUNCH_INSTALLATION_ARG = "--launch";
        private const string CLOSE_ON_LAUNCH_ARG = "--closeOnLaunch";
        private const string PRESIST_ON_LAUNCH_ARG = "--keepOpenOnLaunch";
        private const string CONSOLE_ARGS = "--console";
        private const string CRASH_REPORT_ARG = "--crash-report";

        private const string WRONG_ARGUMENT_MESSAGE = "Wrong argument, try --help, argument given:";

        private static List<string> HELP_MESSAGE = new List<string>()
        {
             "Avaliable Arguments:",
             string.Format("{0} - {1}", CONSOLE_ARGS, "Show the console on startup"),
             string.Format("{0} - {1}", HELP_ARG, "Show avaliable arguments"),
             string.Format("{0} - {1}", NO_WINDOW_ARG, "Hide main window from showing up (WARNING: Will only be killable using task manager)"),
             string.Format("{0} - {1}", CLOSE_ON_LAUNCH_ARG, string.Format("Close launcher after launch when using the '{0}' argument", LAUNCH_INSTALLATION_ARG)),
             string.Format("{0} - {1}", PRESIST_ON_LAUNCH_ARG, string.Format("Keep launcher open after launch when using the '{0}' argument", LAUNCH_INSTALLATION_ARG)),
             string.Format("{0} - {1} ({0} {2})", LAUNCH_INSTALLATION_ARG, "Launch installation specified", "<profileName> <installationName>")
        };
        #endregion

        private static bool CloseOnLaunch { get; set; } = false;
        private static bool KeepOpenOnLaunch { get; set; } = false;
        private static bool LaunchEditor { get; set; } = false;

        private static readonly string[] KnownArgs =
        {
            CONSOLE_ARGS, HELP_ARG, NO_WINDOW_ARG, EDITOR_ARG,
            LAUNCH_INSTALLATION_ARG, CLOSE_ON_LAUNCH_ARG, PRESIST_ON_LAUNCH_ARG,
            CRASH_REPORT_ARG
        };

        private static void PraseEarlyArgs(string[] args)
        {
            if (args == null) return;

            for (int i = 0; i < args.Length; i++)
            {
                string argument = args[i];
                switch (argument)
                {
                    case CONSOLE_ARGS:
                        Program.cli.Show();
                        break;
                    case HELP_ARG:
                        Program.cli.Show();
                        ShowHelp();
                        Application.Current?.Shutdown();
                        return;
                    case LAUNCH_INSTALLATION_ARG:
                        i += 2; // profile and installation names follow
                        break;
                    case CRASH_REPORT_ARG:
                        i += 1; // report file path follows
                        break;
                    default:
                        if (KnownArgs.Contains(argument)) break;
                        // Unknown arguments warn but never kill the launcher.
                        InvalidMessage(argument);
                        break;
                }
            }
        }

        private static void PraseArgs(string[] args)
        {
            if (args == null) return;

            for (int i = 0; i < args.Length; i++)
            {
                string argument = args[i];
                switch (argument)
                {
                    case NO_WINDOW_ARG:
                        HideWindow();
                        break;
                    case CLOSE_ON_LAUNCH_ARG:
                        CloseOnLaunch = true;
                        break;
                    case PRESIST_ON_LAUNCH_ARG:
                        KeepOpenOnLaunch = true;
                        break;
                    case EDITOR_ARG:
                        LaunchEditor = true;
                        break;
                    case CRASH_REPORT_ARG:
                        if (i + 1 < args.Length)
                            CrashReport.ShowSavedReport(args[++i]);
                        break;
                    case LAUNCH_INSTALLATION_ARG:
                        if (!LaunchInstallation(args, i))
                        {
                            Console.WriteLine("Could not launch the specified installation. " +
                                              "Usage: --launch <profileName> <installationName>");
                            Application.Current?.Shutdown();
                        }
                        return;
                }
            }
        }

        private static void InvalidMessage(string argument) => Console.WriteLine(string.Format("{0} {1}", WRONG_ARGUMENT_MESSAGE, argument));
        private static void ShowHelp() => Console.WriteLine(String.Join(Environment.NewLine, HELP_MESSAGE));
        private static bool LaunchInstallation(string[] args, int index)
        {
            if (index + 2 >= args.Length) return false;

            var profiles = ViewModels.MainDataModel.Default.Config?.profiles;
            if (profiles == null) return false;

            string profileName = args[index + 1];
            string installationName = args[index + 2];

            // Accept the profile name shown in the UI (as --help documents)
            // as well as its UUID.
            var profile = profiles.Values.FirstOrDefault(x =>
                string.Equals(x.Name, profileName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.UUID, profileName, StringComparison.OrdinalIgnoreCase));
            if (profile?.Installations == null) return false;

            var installation = profile.Installations.FirstOrDefault(x =>
                string.Equals(x.DisplayName, installationName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.DirectoryName, installationName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.InstallationUUID, installationName, StringComparison.OrdinalIgnoreCase));
            if (installation == null) return false;

            bool keepOpen = Properties.LauncherSettings.Default.KeepLauncherOpen;
            if (KeepOpenOnLaunch) keepOpen = true;
            else if (CloseOnLaunch) keepOpen = false;
            ViewModels.MainDataModel.Default.Play(profile, installation, keepOpen, LaunchEditor, false);
            return true;
        }

        private static void HideWindow() => Application.Current?.MainWindow?.Hide();
    }
}
