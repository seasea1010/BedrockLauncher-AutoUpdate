using BedrockLauncher.Core;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Launcher-side half of auto-update. The real work is done by the
    /// standalone BedrockLauncher.AutoUpdater program, which is copied into
    /// data/autoupdate (a folder updates never overwrite) and registered as
    /// a Windows scheduled task. That way updates keep working even after an
    /// upstream release replaces this launcher build.
    /// </summary>
    public static class AutoUpdater
    {
        public const string TaskName = "BedrockLauncher AutoUpdate";
        private const string UpdaterExeName = "BedrockLauncher.AutoUpdater.exe";

        public static string InstallDirectory => NormalizeDirectory(AppContext.BaseDirectory);

        /// <summary>Trims trailing separators without turning a drive root
        /// into a drive-relative path.</summary>
        private static string NormalizeDirectory(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full) ?? string.Empty;
            string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }

        /// <summary>Quotes one command-line argument, doubling a trailing
        /// backslash so it cannot escape the closing quote.</summary>
        private static string QuoteArgument(string value)
        {
            if (value.EndsWith("\\", StringComparison.Ordinal))
                value += "\\";
            return "\"" + value + "\"";
        }

        // Startup sync, the settings toggle and a manual update can race
        // each other inside this process; serialize the file copy and the
        // task registration separately (sync -> copy is the only order).
        private static readonly object EnsureLock = new object();
        private static readonly object SyncLock = new object();

        public static string AutoUpdateDirectory =>
            Path.Combine(InstallDirectory, AutoUpdatePlanner.DataFolderName, "autoupdate");

        public static string InstalledUpdaterPath => Path.Combine(AutoUpdateDirectory, UpdaterExeName);

        private static string BundledUpdaterDirectory => Path.Combine(InstallDirectory, "autoupdate");

        private static string TaskRegisteredMarkerPath => Path.Combine(AutoUpdateDirectory, "task-registered.txt");
        private static string TaskFailedMarkerPath => Path.Combine(AutoUpdateDirectory, "task-registration-failed.txt");

        /// <summary>Copies the bundled updater into data/autoupdate when it differs.</summary>
        public static bool EnsureUpdaterInstalled()
        {
            lock (EnsureLock)
            {
                try
                {
                    if (!Directory.Exists(BundledUpdaterDirectory))
                    {
                        Trace.WriteLine("Auto-update: bundled updater folder not found: " + BundledUpdaterDirectory);
                        return File.Exists(InstalledUpdaterPath);
                    }

                    Directory.CreateDirectory(AutoUpdateDirectory);

                    if (IsInstalledUpdaterRunning())
                    {
                        // Replacing files under a running updater would fail
                        // halfway and leave a mixed-version copy behind.
                        // The running copy is usable; the next launch syncs.
                        Trace.WriteLine("Auto-update: updater is running; skipping updater file sync.");
                        return File.Exists(InstalledUpdaterPath);
                    }

                    // Stage every differing file next to its destination
                    // first, verify it, then swap them all in. A crash or
                    // power loss during staging leaves the old updater
                    // fully intact instead of a truncated mix.
                    var staged = new List<(string TempPath, string DestinationPath)>();
                    try
                    {
                        foreach (string sourcePath in EnumerateBundledFiles(BundledUpdaterDirectory))
                        {
                            string relative = Path.GetRelativePath(BundledUpdaterDirectory, sourcePath);
                            string destinationPath = Path.Combine(AutoUpdateDirectory, relative);
                            if (File.Exists(destinationPath) && FilesEqual(sourcePath, destinationPath))
                                continue;

                            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath));
                            string tempPath = destinationPath + ".tmp-" + Guid.NewGuid().ToString("N");
                            File.Copy(sourcePath, tempPath);
                            if (!FilesEqual(sourcePath, tempPath))
                            {
                                File.Delete(tempPath);
                                throw new IOException("Copied updater file failed verification: " + relative);
                            }
                            staged.Add((tempPath, destinationPath));
                        }

                        foreach (var (tempPath, destinationPath) in staged)
                        {
                            if (File.Exists(destinationPath))
                            {
                                ClearReadOnly(destinationPath);
                                File.Replace(tempPath, destinationPath, null);
                            }
                            else
                            {
                                File.Move(tempPath, destinationPath);
                            }
                            Trace.WriteLine("Auto-update: installed updater file "
                                            + Path.GetRelativePath(AutoUpdateDirectory, destinationPath));
                        }
                    }
                    finally
                    {
                        foreach (var (tempPath, _) in staged)
                        {
                            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                        }
                    }
                    return File.Exists(InstalledUpdaterPath);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Auto-update: could not install updater: " + ex);
                    return File.Exists(InstalledUpdaterPath);
                }
            }
        }

        /// <summary>Bundled updater files, recursively, without following
        /// links/junctions out of the bundled folder.</summary>
        private static IEnumerable<string> EnumerateBundledFiles(string directory)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    foreach (string nested in EnumerateBundledFiles(entry))
                        yield return nested;
                }
                else
                {
                    yield return entry;
                }
            }
        }

        private static bool IsInstalledUpdaterRunning()
        {
            foreach (Process process in Process.GetProcessesByName("BedrockLauncher.AutoUpdater"))
            {
                using (process)
                {
                    try
                    {
                        string path = process.MainModule?.FileName;
                        if (path != null && string.Equals(
                                Path.GetFullPath(path), Path.GetFullPath(InstalledUpdaterPath),
                                StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch
                    {
                        // Path unreadable (elevation mismatch): assume it
                        // could be ours and skip the sync this time.
                        return true;
                    }
                }
            }
            return false;
        }

        private static void ClearReadOnly(string path)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
            catch { /* the operation below will surface any real problem */ }
        }

        private static bool FilesEqual(string first, string second)
        {
            var firstInfo = new FileInfo(first);
            var secondInfo = new FileInfo(second);
            if (firstInfo.Length != secondInfo.Length) return false;

            using (SHA256 sha256 = SHA256.Create())
            using (var firstStream = File.OpenRead(first))
            using (var secondStream = File.OpenRead(second))
            {
                byte[] firstHash = sha256.ComputeHash(firstStream);
                byte[] secondHash = sha256.ComputeHash(secondStream);
                return firstHash.SequenceEqual(secondHash);
            }
        }

        /// <summary>Version whose automatic install already failed once, if any.</summary>
        public static string GetLastFailedVersion()
        {
            try
            {
                string markerPath = Path.Combine(AutoUpdateDirectory, "last-failed.json");
                if (!File.Exists(markerPath)) return null;
                var marker = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(markerPath));
                return marker != null && marker.TryGetValue("version", out string version) ? version : null;
            }
            catch
            {
                return null;
            }
        }

        // ----- fork-replacement consent -----
        // This build is a local fork: installing an upstream release
        // replaces it wholesale and every fork-only feature (Japanese
        // localization, Easter eggs, toolbox, ...) disappears. Neither
        // the startup check nor the scheduled task may do that silently,
        // so the launcher records the user's explicit consent for a
        // specific upstream version here, and the standalone updater
        // refuses scheduled/apply installs without it.

        private static string ForkReplaceConsentPath =>
            Path.Combine(AutoUpdateDirectory, "fork-replace-consent.json");
        private static string DeclinedUpdatePath =>
            Path.Combine(AutoUpdateDirectory, "declined-update.json");

        private static string ReadMarkerVersion(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var marker = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path));
                return marker != null && marker.TryGetValue("version", out string version) ? version : null;
            }
            catch { return null; }
        }

        private static void WriteMarkerVersion(string path, string version)
        {
            try
            {
                Directory.CreateDirectory(AutoUpdateDirectory);
                string tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tempPath, JsonConvert.SerializeObject(new
                {
                    version,
                    recordedAt = DateTimeOffset.Now.ToString("o")
                }));
                if (File.Exists(path)) File.Replace(tempPath, path, null);
                else File.Move(tempPath, path);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Auto-update: could not write marker " + path + ": " + ex.Message);
            }
        }

        /// <summary>Records that the user explicitly agreed to replace this
        /// fork build with the given upstream version.</summary>
        public static void RecordForkReplaceConsent(string version) =>
            WriteMarkerVersion(ForkReplaceConsentPath, version);

        /// <summary>Upstream version the user last declined at startup, so
        /// the confirmation dialog is not shown again for it.</summary>
        public static string GetDeclinedVersion() => ReadMarkerVersion(DeclinedUpdatePath);

        public static void RecordDeclinedVersion(string version) =>
            WriteMarkerVersion(DeclinedUpdatePath, version);

        /// <summary>
        /// Starts the standalone updater to install the latest release and
        /// relaunch the launcher. The caller must exit right after this
        /// returns true so the updater can replace the launcher files.
        /// </summary>
        public static bool StartUpdate(bool force, out string error)
        {
            error = null;
            try
            {
                if (!EnsureUpdaterInstalled())
                {
                    error = "The bundled auto-updater program was not found next to BedrockLauncher.exe.";
                    return false;
                }

                Process current = Process.GetCurrentProcess();
                string arguments =
                    (force ? "--force" : "--apply")
                    + " --relaunch"
                    + " --install-dir " + QuoteArgument(InstallDirectory)
                    + " --wait-pid " + current.Id
                    + " --wait-start-ticks " + current.StartTime.ToUniversalTime().Ticks;

                using (Process.Start(new ProcessStartInfo
                {
                    FileName = InstalledUpdaterPath,
                    Arguments = arguments,
                    WorkingDirectory = AutoUpdateDirectory,
                    UseShellExecute = true
                })) { }
                Trace.WriteLine("Auto-update: updater started (" + arguments + ")");
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Auto-update: could not start updater: " + ex);
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Registers or removes the daily/logon scheduled task that keeps the
        /// launcher updated after this build has been replaced by an upstream
        /// release. Returns an error message when registration fails.
        /// </summary>
        public static string SyncScheduledTask(bool enabled)
        {
            lock (SyncLock)
            {
                try
                {
                    Directory.CreateDirectory(AutoUpdateDirectory);
                    return enabled ? RegisterScheduledTask() : RemoveScheduledTask();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Auto-update: scheduled task sync failed: " + ex);
                    return ex.Message;
                }
            }
        }

        private static string RemoveScheduledTask()
        {
            // Always attempt removal, marker or not: the marker can be lost
            // (data folder moved, manual cleanup) while the task itself
            // survives, and a surviving task keeps updating even though
            // the setting is off. Deleting a task that does not exist is
            // harmless; what matters is whether it exists afterwards.
            int deleteCode = RunSchtasks(
                "/delete /tn " + QuoteArgument(TaskName) + " /f", out string output);
            if (RunSchtasks("/query /tn " + QuoteArgument(TaskName), out _) == 0)
            {
                string message = "Could not remove the auto-update scheduled task (schtasks exit code "
                                 + deleteCode + "). " + output.Trim();
                Trace.WriteLine("Auto-update: " + message);
                return message;
            }
            Trace.WriteLine("Auto-update: scheduled task removed (or was not present).");

            if (File.Exists(TaskRegisteredMarkerPath)) File.Delete(TaskRegisteredMarkerPath);
            // A later registration failure should warn again.
            if (File.Exists(TaskFailedMarkerPath)) File.Delete(TaskFailedMarkerPath);
            return null;
        }

        private static string RegisterScheduledTask()
        {
            if (!EnsureUpdaterInstalled())
                return "The bundled auto-updater program was not found next to BedrockLauncher.exe.";

            string markerContent = InstalledUpdaterPath + "|" + InstallDirectory;
            if (File.Exists(TaskRegisteredMarkerPath)
                && File.ReadAllText(TaskRegisteredMarkerPath) == markerContent
                && IsRegisteredTaskCurrent())
            {
                if (File.Exists(TaskFailedMarkerPath)) File.Delete(TaskFailedMarkerPath);
                return null; // Already registered correctly for this location.
            }

            string xmlPath = Path.Combine(AutoUpdateDirectory, "scheduled-task.xml");
            // schtasks expects the task XML in Unicode (UTF-16) encoding.
            File.WriteAllText(xmlPath, BuildTaskXml(), Encoding.Unicode);

            int exitCode = RunSchtasks(
                "/create /tn " + QuoteArgument(TaskName) + " /xml " + QuoteArgument(xmlPath) + " /f",
                out string output);
            if (exitCode != 0)
            {
                string message = "Could not register the auto-update scheduled task (schtasks exit code "
                                 + exitCode + "). " + output.Trim();
                Trace.WriteLine("Auto-update: " + message);
                return message;
            }

            File.WriteAllText(TaskRegisteredMarkerPath, markerContent);
            if (File.Exists(TaskFailedMarkerPath)) File.Delete(TaskFailedMarkerPath);
            Trace.WriteLine("Auto-update: scheduled task registered.");
            return null;
        }

        /// <summary>
        /// The task merely existing is not enough: it may have been edited,
        /// disabled, or left pointing at another install folder. Read its
        /// XML back and check the action and enabled state.
        /// </summary>
        private static bool IsRegisteredTaskCurrent()
        {
            int exitCode = RunSchtasks(
                "/query /tn " + QuoteArgument(TaskName) + " /xml", out string xml);
            if (exitCode != 0 || string.IsNullOrEmpty(xml)) return false;

            try
            {
                XDocument document = XDocument.Parse(xml);
                XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
                string command = document.Descendants(ns + "Exec")
                    .Select(exec => exec.Element(ns + "Command")?.Value)
                    .FirstOrDefault();
                string arguments = document.Descendants(ns + "Exec")
                    .Select(exec => exec.Element(ns + "Arguments")?.Value)
                    .FirstOrDefault();
                string enabledText = document.Descendants(ns + "Settings")
                    .Select(settings => settings.Element(ns + "Enabled")?.Value)
                    .FirstOrDefault();
                // Absent <Enabled> means the schema default: enabled.
                bool taskEnabled = !string.Equals(enabledText, "false", StringComparison.OrdinalIgnoreCase);

                return taskEnabled
                       && string.Equals(command, InstalledUpdaterPath, StringComparison.OrdinalIgnoreCase)
                       && arguments != null
                       && arguments.IndexOf("--scheduled", StringComparison.OrdinalIgnoreCase) >= 0
                       && arguments.IndexOf(InstallDirectory, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Auto-update: could not parse existing task XML: " + ex.Message);
                return false;
            }
        }

        /// <summary>True the first time task registration fails, so the user is told once.</summary>
        public static bool ShouldWarnAboutTaskFailure()
        {
            try
            {
                if (File.Exists(TaskFailedMarkerPath)) return false;
                Directory.CreateDirectory(AutoUpdateDirectory);
                File.WriteAllText(TaskFailedMarkerPath, DateTimeOffset.Now.ToString("o"));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static int RunSchtasks(string arguments, out string output)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (Process process = Process.Start(startInfo))
            {
                // Read both streams concurrently (reading one to the end
                // first can deadlock on a full pipe) and never wait
                // forever: this runs on the startup path.
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000))
                {
                    try { process.Kill(); } catch { }
                    output = "schtasks timed out.";
                    Trace.WriteLine("Auto-update: schtasks timed out: " + arguments);
                    return -1;
                }
                output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
                return process.ExitCode;
            }
        }

        private static string BuildTaskXml()
        {
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            // The SID identifies the user even for Microsoft/AzureAD
            // accounts and after a rename, where DOMAIN\\user can fail.
            string userId;
            try
            {
                userId = WindowsIdentity.GetCurrent().User?.Value
                         ?? Environment.UserDomainName + "\\" + Environment.UserName;
            }
            catch
            {
                userId = Environment.UserDomainName + "\\" + Environment.UserName;
            }

            // Next noon, not today-at-noon-in-the-past (which combined
            // with StartWhenAvailable can fire immediately on registration).
            DateTime nextNoon = DateTime.Today.AddHours(12);
            if (nextNoon <= DateTime.Now) nextNoon = nextNoon.AddDays(1);

            var document = new XDocument(
                new XDeclaration("1.0", "UTF-16", null),
                new XElement(ns + "Task", new XAttribute("version", "1.2"),
                    new XElement(ns + "RegistrationInfo",
                        new XElement(ns + "Description", "Checks for BedrockLauncher updates and installs them when the launcher is not running."),
                        new XElement(ns + "URI", "\\" + TaskName)),
                    new XElement(ns + "Triggers",
                        new XElement(ns + "LogonTrigger",
                            new XElement(ns + "Enabled", "true"),
                            new XElement(ns + "Delay", "PT2M"),
                            new XElement(ns + "UserId", userId)),
                        new XElement(ns + "CalendarTrigger",
                            new XElement(ns + "Enabled", "true"),
                            new XElement(ns + "StartBoundary", nextNoon.ToString("yyyy-MM-ddTHH:mm:ss")),
                            new XElement(ns + "ScheduleByDay",
                                new XElement(ns + "DaysInterval", "1")))),
                    new XElement(ns + "Principals",
                        new XElement(ns + "Principal", new XAttribute("id", "Author"),
                            new XElement(ns + "UserId", userId),
                            new XElement(ns + "LogonType", "InteractiveToken"),
                            new XElement(ns + "RunLevel", "LeastPrivilege"))),
                    new XElement(ns + "Settings",
                        new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                        new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                        new XElement(ns + "StopIfGoingOnBatteries", "false"),
                        new XElement(ns + "AllowHardTerminate", "true"),
                        new XElement(ns + "StartWhenAvailable", "true"),
                        new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                        new XElement(ns + "IdleSettings",
                            new XElement(ns + "StopOnIdleEnd", "false"),
                            new XElement(ns + "RestartOnIdle", "false")),
                        new XElement(ns + "AllowStartOnDemand", "true"),
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "Hidden", "false"),
                        new XElement(ns + "RunOnlyIfIdle", "false"),
                        new XElement(ns + "WakeToRun", "false"),
                        // Long enough for a slow download plus install;
                        // killing the updater mid-copy forces a rollback.
                        new XElement(ns + "ExecutionTimeLimit", "PT1H"),
                        new XElement(ns + "Priority", "7"),
                        // A postponed run (launcher was open at noon) or a
                        // network failure retries later the same day
                        // instead of waiting for the next trigger. The
                        // updater's own failed-version marker still stops
                        // a broken release from looping.
                        new XElement(ns + "RestartOnFailure",
                            new XElement(ns + "Interval", "PT30M"),
                            new XElement(ns + "Count", "3"))),
                    new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                        new XElement(ns + "Exec",
                            new XElement(ns + "Command", InstalledUpdaterPath),
                            new XElement(ns + "Arguments", "--scheduled --install-dir " + QuoteArgument(InstallDirectory)),
                            new XElement(ns + "WorkingDirectory", AutoUpdateDirectory)))));

            return document.Declaration + Environment.NewLine + document.Root;
        }
    }
}
