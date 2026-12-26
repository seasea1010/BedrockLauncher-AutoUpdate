using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BedrockLauncher.Installer
{
    /// <summary>
    /// Command-line interface, also used by silent installs.
    ///
    ///   BedrockLauncherSetup.exe [/S] [/D=path] [/NoDesktopShortcut]
    ///       [/Launch] [/MigrateData=path] [/Force] [/Log=path]
    ///   BedrockLauncherSetup.exe /Uninstall [/S] [/KeepData|/RemoveData]
    ///   BedrockLauncherSetup.exe /?
    ///
    /// /S            silent: no window, result via exit code + log
    /// /D=path       install folder (must be last for NSIS-style callers;
    ///               quotes supported)
    /// Exit codes: 0 success, 1 failure, 2 cancelled,
    ///             3 payload missing / hash mismatch, 4 bad arguments,
    ///             5 launcher running, 6 unrelated folder without /Force
    /// </summary>
    internal sealed class CommandLineOptions
    {
        public bool Silent;
        public bool Uninstall;
        public bool KeepData = true;
        public bool ShowHelp;
        public string InstallDirectory;
        public bool DesktopShortcut = true;
        public bool LaunchAfter;
        public string MigrateDataFrom;
        public bool Force;
        public string LogPath;
        public string Error;

        public static CommandLineOptions Parse(string[] args)
        {
            var options = new CommandLineOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string lower = arg.ToLowerInvariant();
                string value = null;
                int eq = arg.IndexOf('=');
                if (eq > 0)
                {
                    value = arg.Substring(eq + 1).Trim('"');
                    lower = arg.Substring(0, eq).ToLowerInvariant();
                }

                switch (lower)
                {
                    case "/s":
                    case "/silent":
                    case "--silent":
                        options.Silent = true;
                        break;
                    case "/d":
                    case "/dir":
                    case "--dir":
                        options.InstallDirectory = value ?? NextValue(args, ref i);
                        if (string.IsNullOrWhiteSpace(options.InstallDirectory))
                            options.Error ??= "/D requires a path.";
                        break;
                    case "/nodesktopshortcut":
                    case "--no-desktop-shortcut":
                        options.DesktopShortcut = false;
                        break;
                    case "/launch":
                    case "--launch":
                        options.LaunchAfter = true;
                        break;
                    case "/migratedata":
                    case "--migrate-data":
                        options.MigrateDataFrom = value ?? NextValue(args, ref i);
                        if (string.IsNullOrWhiteSpace(options.MigrateDataFrom))
                            options.Error ??= "/MigrateData requires a path.";
                        break;
                    case "/force":
                    case "--force":
                        options.Force = true;
                        break;
                    case "/log":
                    case "--log":
                        options.LogPath = value ?? NextValue(args, ref i);
                        if (string.IsNullOrWhiteSpace(options.LogPath))
                            options.Error ??= "/Log requires a path.";
                        break;
                    case "/uninstall":
                    case "--uninstall":
                        options.Uninstall = true;
                        break;
                    case "/keepdata":
                        options.KeepData = true;
                        break;
                    case "/removedata":
                        options.KeepData = false;
                        break;
                    case "/?":
                    case "/help":
                    case "--help":
                        options.ShowHelp = true;
                        break;
                    default:
                        options.Error ??= "Unknown argument: " + arg;
                        break;
                }
                // Keep parsing after an error so a later /S is still seen:
                // a silent caller must never get a message box.
            }
            return options;
        }

        private static string NextValue(string[] args, ref int i)
        {
            if (i + 1 >= args.Length) return null;
            // "/D /S" is a missing path, not a folder named /S. Paths that
            // really start with a slash must use the /D=path form.
            string next = args[i + 1];
            if (next.StartsWith("/", StringComparison.Ordinal) ||
                next.StartsWith("--", StringComparison.Ordinal))
                return null;
            i++;
            return next.Trim('"');
        }

        public const string HelpText =
            "BedrockLauncher Setup\r\n" +
            "  /S                  Silent install (exit code + log only)\r\n" +
            "  /D=path             Install folder\r\n" +
            "  /NoDesktopShortcut  Do not create a desktop shortcut\r\n" +
            "  /Launch             Launch BedrockLauncher after installing\r\n" +
            "  /MigrateData=path   Copy an existing data folder in\r\n" +
            "  /Force              Allow installing into a non-empty unrelated folder\r\n" +
            "  /Log=path           Log file path\r\n" +
            "  /Uninstall          Uninstall (with /S, /KeepData, /RemoveData)\r\n" +
            "Exit codes: 0 ok, 1 failure, 2 cancelled, 3 payload problem,\r\n" +
            "            4 bad arguments, 5 launcher running, 6 unrelated folder";
    }

    internal static class SilentRunner
    {
        public static async Task<int> RunAsync(CommandLineOptions options)
        {
            // /Log was already validated and adopted by App startup.
            InstallLog.Write("Silent mode. Args parsed OK.");

            using var cts = new CancellationTokenSource();
            int cancelCount = 0;
            ConsoleCancelEventHandler onCancel = (sender, e) =>
            {
                // First Ctrl+C: roll back instead of dying mid-copy.
                // Second Ctrl+C: let the process die as the user insists.
                if (++cancelCount > 1) return;
                e.Cancel = true;
                InstallLog.Write("Ctrl+C received; cancelling.");
                cts.Cancel();
            };
            try { Console.CancelKeyPress += onCancel; }
            catch { /* no console attached */ }
            try
            {
                if (options.Uninstall)
                    return await RunUninstallAsync(options, cts.Token);
                return await RunInstallAsync(options, cts.Token);
            }
            catch (PayloadException ex)
            {
                InstallLog.Write("Payload problem: " + ex.Message);
                return 3;
            }
            catch (LauncherRunningException ex)
            {
                InstallLog.Write("Launcher running: " + ex.Message);
                return 5;
            }
            catch (UnrelatedFolderException ex)
            {
                InstallLog.Write("Unrelated folder, /Force required: " + ex.Message);
                return 6;
            }
            catch (OperationCanceledException)
            {
                InstallLog.Write("Cancelled.");
                return 2;
            }
            catch (Exception ex)
            {
                InstallLog.Write("Failed: " + ex);
                return 1;
            }
            finally
            {
                try { Console.CancelKeyPress -= onCancel; }
                catch { /* no console attached */ }
            }
        }

        private static async Task<int> RunInstallAsync(
            CommandLineOptions options, CancellationToken cancellationToken)
        {
            if (!InstallerEngine.PayloadPresent)
            {
                InstallLog.Write(Strings.Get("PayloadMissing"));
                return 3;
            }
            // Nobody sees warnings in silent mode, so an unverified payload
            // is refused outright instead of installed with a log note.
            if (string.IsNullOrWhiteSpace(PayloadInfo.PayloadSha256))
            {
                InstallLog.Write("ERROR: no payload hash configured; " +
                                 "refusing silent install of an unverified payload.");
                return 3;
            }
            // Hash first: a corrupt payload is exit 3 regardless of the
            // state of the target folder.
            InstallerEngine.VerifyPayloadHash();

            string installDir = options.InstallDirectory;
            if (string.IsNullOrWhiteSpace(installDir))
            {
                var existing = InstallerEngine.DetectExistingInstall();
                installDir = existing?.Directory ?? InstallerEngine.DefaultInstallDirectory;
            }
            installDir = InstallerEngine.NormalizePath(installDir);

            if (InstallerEngine.IsLauncherRunningFrom(installDir))
            {
                InstallLog.Write("Launcher is running from " + installDir);
                return 5;
            }

            var preflight = InstallerEngine.Preflight(installDir,
                                                      options.MigrateDataFrom);
            if (preflight.UnrelatedFolder && !options.Force)
            {
                InstallLog.Write("Unrelated folder, /Force required: " + installDir);
                return 6;
            }
            if (!preflight.Ok)
            {
                InstallLog.Write("Preflight failed: " +
                                 string.Join(" / ", preflight.Errors));
                return 1;
            }

            var mode = InstallerEngine.IsUpgrade(installDir)
                ? InstallMode.Upgrade : InstallMode.Install;
            var result = await InstallerEngine.InstallAsync(new InstallOptions
            {
                InstallDirectory = installDir,
                CreateDesktopShortcut = options.DesktopShortcut,
                Mode = mode,
                MigrateDataFrom = options.MigrateDataFrom,
                Force = options.Force
            }, progress: null, cancellationToken);

            foreach (string warning in result.Warnings)
                InstallLog.Write("Warning: " + warning);

            if (options.LaunchAfter)
            {
                try
                {
                    string exe = Path.Combine(installDir, PayloadInfo.LauncherExeName);
                    Process.Start(new ProcessStartInfo(exe)
                    {
                        WorkingDirectory = installDir,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    // The install succeeded; a launch failure must not turn
                    // the exit code into "install failed".
                    InstallLog.Write("Warning: launch after install failed: " +
                                     ex.Message);
                }
            }
            InstallLog.Write("Silent install OK: " + result.InstalledVersion);
            return 0;
        }

        private static async Task<int> RunUninstallAsync(
            CommandLineOptions options, CancellationToken cancellationToken)
        {
            string installDir = options.InstallDirectory;
            if (string.IsNullOrWhiteSpace(installDir))
            {
                var existing = InstallerEngine.DetectExistingInstall();
                installDir = existing?.Directory ?? InstallerEngine.DefaultInstallDirectory;
            }
            installDir = InstallerEngine.NormalizePath(installDir);

            if (InstallerEngine.IsLauncherRunningFrom(installDir))
            {
                InstallLog.Write("Launcher is running from " + installDir);
                return 5;
            }

            var warnings = await InstallerEngine.UninstallAsync(
                installDir, options.KeepData, progress: null, cancellationToken);
            foreach (string warning in warnings)
                InstallLog.Write("Warning: " + warning);
            InstallLog.Write("Silent uninstall finished. keepData=" +
                             options.KeepData + " warnings=" + warnings.Count);
            // Partial uninstall (locked files, kept-other entries, ...)
            // is not success; the log says exactly what remains.
            return warnings.Count > 0 ? 1 : 0;
        }
    }
}
