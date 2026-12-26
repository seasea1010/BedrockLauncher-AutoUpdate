using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BedrockLauncher.Classes;
using BedrockLauncher.UpdateProcessor.Classes;
using BedrockLauncher.UpdateProcessor.Enums;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Java-edition-launcher-style crash report for Bedrock.
    ///
    /// Detection: PackageHandler.Play records the launch context here and
    /// AttachGameProcess hands us the game process. When the launcher stays
    /// open we watch the process in-process. When the launcher is set to
    /// close on launch, a hidden copy of this exe (--crash-watch) waits for
    /// the game to exit instead, and on a crash it relaunches the launcher
    /// with --crash-report so the report still appears.
    ///
    /// A crash is: a non-zero exit code, or a session shorter than
    /// LauncherSettings.CrashReportShortSessionSeconds (default 20s, 0
    /// disables the short-session rule). Killing the game from the launcher
    /// suppresses the report. Reports are kept in data/crash-reports/.
    /// </summary>
    public static class CrashReport
    {
        public const string WatchArgument = "--crash-watch";
        public const string ShowArgument = "--crash-report";

        private static bool Ja =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
        private static string T(string ja, string en) => Ja ? ja : en;

        private static bool Enabled =>
            Properties.LauncherSettings.Default.CrashReportEnabled;

        private static string ReportsFolder
        {
            get
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "data", "crash-reports");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        // ---------------------------------------------------------- context

        internal sealed class Context
        {
            public string ProfileUuid { get; set; }
            public string ProfileName { get; set; }
            public string InstallationUuid { get; set; }
            public string InstallationName { get; set; }
            public string VersionName { get; set; }
            public string VersionTypeName { get; set; }
            public string PackageTypeName { get; set; }
            public string DataPath { get; set; }
            public bool KeepLauncherOpen { get; set; }
            public bool LaunchEditor { get; set; }
            public bool ModLoader { get; set; }
            public bool ForceCloseOreUi { get; set; }
            public DateTime LaunchTimeLocal { get; set; }
            public int[] BaselinePids { get; set; } = Array.Empty<int>();
            public bool WatcherSpawned { get; set; }
            public bool Suppressed { get; set; }
        }

        private static readonly object Gate = new object();
        private static Context _context;

        /// <summary>Called from PackageHandler.Play before launching.</summary>
        public static void NotePlayContext(BLProfile profile, MCVersion version,
            string dirPath, bool keepLauncherOpen, bool launchEditor)
        {
            try
            {
                var ctx = new Context
                {
                    ProfileUuid = profile?.UUID,
                    ProfileName = profile?.Name,
                    VersionName = version?.Name,
                    VersionTypeName = version?.Type.ToString(),
                    PackageTypeName = version?.PackageType.ToString(),
                    DataPath = dirPath,
                    KeepLauncherOpen = keepLauncherOpen,
                    LaunchEditor = launchEditor,
                    LaunchTimeLocal = DateTime.Now,
                    BaselinePids = SafeGamePids()
                };
                ResolveInstallation(ctx, dirPath);
                if (!string.IsNullOrEmpty(ctx.InstallationUuid))
                {
                    var (modLoader, oreUi) =
                        ModLoaderIntegration.GetToggles(ctx.InstallationUuid);
                    ctx.ModLoader = modLoader;
                    ctx.ForceCloseOreUi = oreUi;
                }
                lock (Gate) _context = ctx;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport.NotePlayContext failed: " + ex.Message);
            }
        }

        private static void ResolveInstallation(Context ctx, string dirPath)
        {
            try
            {
                string wanted = NormalizePath(dirPath);
                foreach (var p in MainDataModel.Default.Config.profiles.Values)
                {
                    foreach (var inst in p.Installations ??
                                 Enumerable.Empty<BLInstallation>())
                    {
                        string candidate = MainDataModel.Default.FilePaths
                            .GetInstallationPackageDataPath(p.UUID, inst.DirectoryName_Full);
                        if (NormalizePath(candidate) == wanted)
                        {
                            ctx.ProfileUuid = p.UUID;
                            ctx.ProfileName = p.Name;
                            ctx.InstallationUuid = inst.InstallationUUID;
                            ctx.InstallationName = inst.DisplayName_Full;
                            return;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport resolve failed: " + ex.Message);
            }
            ctx.InstallationName = string.IsNullOrEmpty(dirPath)
                ? "Minecraft"
                : Path.GetFileName(dirPath.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try { path = Path.GetFullPath(path); } catch { }
            return path.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar).ToLowerInvariant();
        }

        private static int[] SafeGamePids()
        {
            try
            {
                return Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME)
                    .Select(p => { int id = p.Id; p.Dispose(); return id; })
                    .ToArray();
            }
            catch { return Array.Empty<int>(); }
        }

        /// <summary>The user killed the game from the launcher: not a crash.</summary>
        public static void SuppressCurrentSession()
        {
            lock (Gate) { if (_context != null) _context.Suppressed = true; }
        }

        // ------------------------------------------------------ in-process

        /// <summary>Called from AttachGameProcess (launcher stays open).</summary>
        public static void OnGameAttached(Process process)
        {
            try
            {
                if (!Enabled || process == null) return;
                Context ctx;
                lock (Gate) ctx = _context;
                if (ctx == null) return;

                DateTime attachLocal = DateTime.Now;
                process.EnableRaisingEvents = true;
                process.Exited += async (sender, e) =>
                {
                    try
                    {
                        var p = (Process)sender;
                        int? exitCode = SafeExitCode(p);
                        DateTime startLocal = SafeStartTime(p) ?? ctx.LaunchTimeLocal;
                        DateTime exitLocal = SafeExitTime(p) ?? DateTime.Now;
                        // Give the game a moment to flush crash files.
                        await Task.Delay(3000).ConfigureAwait(false);
                        HandleExit(ctx, exitCode, startLocal, exitLocal,
                            showDialog: true);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("CrashReport exit handling failed: " + ex);
                    }
                };
                Trace.WriteLine($"CrashReport watching game process {process.Id} " +
                    $"(attached {attachLocal:HH:mm:ss})");
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport.OnGameAttached failed: " + ex.Message);
            }
        }

        // --------------------------------------------------------- watcher

        /// <summary>
        /// Launcher is about to close after launch: hand watching over to a
        /// hidden copy of this exe. pid 0 means "find the new game process".
        /// </summary>
        public static void SpawnWatcherIfNeeded(int pid)
        {
            try
            {
                if (!Enabled) return;
                Context ctx;
                lock (Gate)
                {
                    ctx = _context;
                    if (ctx == null || ctx.WatcherSpawned || ctx.Suppressed) return;
                    ctx.WatcherSpawned = true;
                }
                string watchFile = Path.Combine(ReportsFolder,
                    ".watch-" + Guid.NewGuid().ToString("N") + ".json");
                var payload = new JObject
                {
                    ["pid"] = pid,
                    ["context"] = JObject.FromObject(ctx)
                };
                File.WriteAllText(watchFile, payload.ToString(Formatting.None));

                string exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe))
                {
                    Trace.WriteLine("CrashReport: no process path for watcher.");
                    return;
                }
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                psi.ArgumentList.Add(WatchArgument);
                psi.ArgumentList.Add(watchFile);
                Process.Start(psi)?.Dispose();
                Trace.WriteLine("CrashReport watcher spawned (pid " + pid + ").");
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport.SpawnWatcher failed: " + ex);
            }
        }

        /// <summary>
        /// Entry point for --crash-watch, called from Program.Main before the
        /// single-instance mutex and before any WPF startup. Returns true
        /// when this process was a watcher and should exit.
        /// </summary>
        public static bool TryRunWatcher(string[] args)
        {
            if (args == null) return false;
            int i = Array.IndexOf(args, WatchArgument);
            if (i < 0 || i + 1 >= args.Length) return false;
            try { RunWatcher(args[i + 1]); }
            catch (Exception ex)
            {
                try
                {
                    File.AppendAllText(Path.Combine(ReportsFolder, "watcher.log"),
                        DateTime.Now.ToString("o") + " " + ex + Environment.NewLine);
                }
                catch { }
            }
            return true;
        }

        private static void RunWatcher(string watchFile)
        {
            var payload = JObject.Parse(File.ReadAllText(watchFile));
            int pid = (int?)payload["pid"] ?? 0;
            var ctx = payload["context"]?.ToObject<Context>() ?? new Context();
            try { File.Delete(watchFile); } catch { }

            Process game = null;
            if (pid > 0)
            {
                try { game = Process.GetProcessById(pid); } catch { game = null; }
            }
            if (game == null)
            {
                // UWP launch: find the game process that was not running
                // before launch. Wait up to two minutes for it to appear.
                var baseline = new HashSet<int>(ctx.BaselinePids ?? Array.Empty<int>());
                var deadline = DateTime.Now.AddMinutes(2);
                while (game == null && DateTime.Now < deadline)
                {
                    foreach (var candidate in
                        Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME))
                    {
                        if (!baseline.Contains(candidate.Id)) { game = candidate; break; }
                        candidate.Dispose();
                    }
                    if (game == null) Thread.Sleep(1000);
                }
            }
            if (game == null) return; // game never appeared; nothing to report

            using (game)
            {
                DateTime startLocal = SafeStartTime(game) ?? ctx.LaunchTimeLocal;
                try { game.WaitForExit(); }
                catch
                {
                    while (!SafeHasExited(game)) Thread.Sleep(1000);
                }
                int? exitCode = SafeExitCode(game);
                DateTime exitLocal = SafeExitTime(game) ?? DateTime.Now;
                Thread.Sleep(3000); // let crash files flush
                HandleExit(ctx, exitCode, startLocal, exitLocal,
                    showDialog: false);
            }
        }

        // ------------------------------------------------------- evaluation

        internal sealed class Report
        {
            public string InstallationName { get; set; }
            public string InstallationUuid { get; set; }
            public string ProfileUuid { get; set; }
            public string VersionName { get; set; }
            public string PackageTypeName { get; set; }
            public int? ExitCode { get; set; }
            public DateTime StartLocal { get; set; }
            public DateTime ExitLocal { get; set; }
            public double RuntimeSeconds { get; set; }
            public string Reason { get; set; }
            public bool ModLoader { get; set; }
            public bool ForceCloseOreUi { get; set; }
            public string LogFile { get; set; }
            public string LogTail { get; set; }
            public List<string> SearchedPlaces { get; set; } = new List<string>();
            public List<string> FoundFiles { get; set; } = new List<string>();
            public string SavedTxtPath { get; set; }
        }

        private static void HandleExit(Context ctx, int? exitCode,
            DateTime startLocal, DateTime exitLocal, bool showDialog)
        {
            if (ctx.Suppressed) return;
            double runtime = Math.Max(0, (exitLocal - startLocal).TotalSeconds);
            int shortSeconds = Math.Clamp(
                Properties.LauncherSettings.Default.CrashReportShortSessionSeconds,
                0, 3600);

            string reason = null;
            if (exitCode.HasValue && exitCode.Value != 0)
                reason = T($"終了コード {exitCode.Value} で終了しました",
                           $"Exited with code {exitCode.Value}");
            else if (shortSeconds > 0 && runtime < shortSeconds)
                reason = T($"起動から{runtime:0}秒で終了しました",
                           $"Exited {runtime:0}s after launch");
            if (reason == null) return; // normal exit

            var report = new Report
            {
                InstallationName = ctx.InstallationName ?? "Minecraft",
                InstallationUuid = ctx.InstallationUuid,
                ProfileUuid = ctx.ProfileUuid,
                VersionName = ctx.VersionName,
                PackageTypeName = ctx.PackageTypeName,
                ExitCode = exitCode,
                StartLocal = startLocal,
                ExitLocal = exitLocal,
                RuntimeSeconds = runtime,
                Reason = reason,
                ModLoader = ctx.ModLoader,
                ForceCloseOreUi = ctx.ForceCloseOreUi
            };
            CollectCrashFiles(ctx, report);
            SaveReport(report);

            // Record in the notification centre too (also from the
            // watcher process, before it relaunches the launcher).
            // Notify never throws; failures are logged/toasted there.
            ToolboxFeatures7.Notify(
                T("クラッシュレポート: ", "Crash report: ") +
                report.InstallationName +
                (string.IsNullOrEmpty(report.VersionName)
                    ? ""
                    : " (" + report.VersionName + ")") +
                " — " + reason +
                (report.SavedTxtPath == null
                    ? T("（レポート保存に失敗）", " (report save failed)")
                    : " [" + Path.GetFileName(report.SavedTxtPath) + "]"));

            if (showDialog)
            {
                var app = Application.Current;
                app?.Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        var main = app.MainWindow;
                        if (main != null)
                        {
                            if (main.WindowState == WindowState.Minimized)
                                main.WindowState = WindowState.Normal;
                            main.Activate();
                        }
                        ShowReportWindow(report);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("CrashReport dialog failed: " + ex);
                    }
                });
            }
            else
            {
                // Relaunch the launcher showing this report.
                try
                {
                    string exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe) && report.SavedTxtPath != null)
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = exe,
                            UseShellExecute = false
                        };
                        psi.ArgumentList.Add(ShowArgument);
                        psi.ArgumentList.Add(report.SavedTxtPath);
                        Process.Start(psi)?.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("CrashReport relaunch failed: " + ex.Message);
                }
            }
        }

        private static int? SafeExitCode(Process p)
        {
            try { return p.ExitCode; } catch { return null; }
        }

        private static DateTime? SafeStartTime(Process p)
        {
            try { return p.StartTime; } catch { return null; }
        }

        private static DateTime? SafeExitTime(Process p)
        {
            try { return p.ExitTime; } catch { return null; }
        }

        private static bool SafeHasExited(Process p)
        {
            try { return p.HasExited; } catch { return true; }
        }

        // ----------------------------------------------------- crash files

        private static void CollectCrashFiles(Context ctx, Report report)
        {
            var candidates = new List<string>();
            string localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            string appData = Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData);

            void AddDir(string path)
            {
                if (string.IsNullOrEmpty(path)) return;
                if (!report.SearchedPlaces.Contains(path))
                    report.SearchedPlaces.Add(path);
                candidates.Add(path);
            }

            // Installation data. GDK keeps logs at the packageData root
            // (the linked %APPDATA%\Minecraft Bedrock folder) and per-account
            // data under Users\<id>\games\com.mojang; UWP packageData is
            // com.mojang itself. Search every root.
            if (!string.IsNullOrEmpty(ctx.DataPath))
            {
                AddDir(Path.Combine(ctx.DataPath, "crashpad", "reports"));
                AddDir(Path.Combine(ctx.DataPath, "logs"));
                AddDir(ctx.DataPath);
                foreach (string root in InstallationDataPaths
                             .FindComMojangFolders(ctx.DataPath))
                {
                    AddDir(Path.Combine(root, "crashpad", "reports"));
                    AddDir(Path.Combine(root, "logs"));
                }
                string parent = Path.GetDirectoryName(
                    ctx.DataPath.TrimEnd(Path.DirectorySeparatorChar));
                if (!string.IsNullOrEmpty(parent))
                {
                    AddDir(Path.Combine(parent, "crashpad", "reports"));
                    AddDir(Path.Combine(parent, "logs"));
                }
            }

            // UWP package folders (Release / Preview families).
            foreach (VersionType type in new[]
                     { VersionType.Release, VersionType.Preview, VersionType.Beta })
            {
                string family;
                try { family = Constants.GetPackageFamily(type); }
                catch { continue; }
                string localState = Path.Combine(localAppData, "Packages",
                    family, "LocalState");
                AddDir(Path.Combine(localState, "crashpad", "reports"));
                AddDir(Path.Combine(localState, "logs"));
                AddDir(Path.Combine(localState, "games", "com.mojang", "logs"));
                AddDir(Path.Combine(localAppData, "Packages", family, "AC",
                    "crashpad", "reports"));
            }

            // GDK data folders.
            foreach (string name in new[]
                     { "Minecraft Bedrock", "Minecraft Bedrock Preview" })
            {
                AddDir(Path.Combine(appData, name, "crashpad", "reports"));
                AddDir(Path.Combine(appData, name, "logs"));
                AddDir(Path.Combine(appData, name));
            }

            AddDir(Path.Combine(localAppData, "CrashDumps"));

            var windowStart = report.StartLocal.AddMinutes(-2);
            var windowEnd = report.ExitLocal.AddMinutes(5);
            var found = new List<FileInfo>();
            foreach (string dir in candidates.Distinct())
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        string name = Path.GetFileName(file);
                        if (!LooksLikeCrashFile(name)) continue;
                        var info = new FileInfo(file);
                        if (info.LastWriteTime >= windowStart &&
                            info.LastWriteTime <= windowEnd)
                            found.Add(info);
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("CrashReport search failed in " + dir +
                        ": " + ex.Message);
                }
            }

            found = found.OrderByDescending(f => f.LastWriteTime).ToList();
            report.FoundFiles = found.Select(f => f.FullName).ToList();

            // Prefer a readable text log for the detail view.
            var textFile = found.FirstOrDefault(f =>
                IsTextExtension(f.Extension) && f.Length > 0);
            if (textFile != null)
            {
                report.LogFile = textFile.FullName;
                report.LogTail = ReadTail(textFile.FullName, 64 * 1024);
            }
        }

        private static bool LooksLikeCrashFile(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("crash") || n.Contains("contentlog") ||
                   n.EndsWith(".dmp") ||
                   (n.EndsWith(".log") && n.Contains("minecraft"));
        }

        private static bool IsTextExtension(string ext)
        {
            ext = (ext ?? "").ToLowerInvariant();
            return ext == ".log" || ext == ".txt" || ext == ".json";
        }

        private static string ReadTail(string path, int maxBytes)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long start = Math.Max(0, stream.Length - maxBytes);
                stream.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[stream.Length - start];
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = stream.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                string text = Encoding.UTF8.GetString(buffer, 0, read);
                if (start > 0)
                    text = T("…（末尾のみ表示）\n", "… (showing the tail only)\n") + text;
                return text;
            }
            catch (Exception ex)
            {
                return T("ログを読めませんでした: ", "Could not read the log: ") +
                       ex.Message;
            }
        }

        // ------------------------------------------------------------ save

        private static void SaveReport(Report report)
        {
            try
            {
                string baseName = "crash-" +
                    report.ExitLocal.ToString("yyyy-MM-dd_HH.mm.ss",
                        CultureInfo.InvariantCulture);
                string txtPath = Path.Combine(ReportsFolder, baseName + ".txt");
                string jsonPath = Path.Combine(ReportsFolder, baseName + ".json");
                int suffix = 1;
                while (File.Exists(txtPath))
                {
                    suffix++;
                    txtPath = Path.Combine(ReportsFolder,
                        baseName + "-" + suffix + ".txt");
                    jsonPath = Path.Combine(ReportsFolder,
                        baseName + "-" + suffix + ".json");
                }
                File.WriteAllText(txtPath, BuildReportText(report),
                    new UTF8Encoding(false));
                report.SavedTxtPath = txtPath;
                File.WriteAllText(jsonPath,
                    JObject.FromObject(report).ToString(Formatting.Indented),
                    new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport save failed: " + ex);
            }
        }

        private static string BuildReportText(Report r)
        {
            var sb = new StringBuilder();
            sb.AppendLine("---- Minecraft Crash Report ----");
            sb.AppendLine("Time: " + r.ExitLocal.ToString(
                "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("Description: " + r.Reason);
            sb.AppendLine();
            sb.AppendLine("-- Details --");
            sb.AppendLine("Installation: " + r.InstallationName);
            sb.AppendLine("Minecraft version: " + (r.VersionName ?? "?") +
                          " (" + (r.PackageTypeName ?? "?") + ")");
            sb.AppendLine("Exit code: " +
                (r.ExitCode.HasValue
                    ? r.ExitCode.Value + " (0x" +
                      ((uint)r.ExitCode.Value).ToString("X8",
                          CultureInfo.InvariantCulture) + ")"
                    : "unknown"));
            sb.AppendLine("Runtime: " + FormatRuntime(r.RuntimeSeconds));
            sb.AppendLine("Started: " + r.StartLocal.ToString(
                "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("Mods: ModLoader=" + (r.ModLoader ? "on" : "off") +
                          ", ForceCloseOreUI=" +
                          (r.ForceCloseOreUi ? "on" : "off"));
            sb.AppendLine();
            sb.AppendLine("-- Crash files found --");
            if (r.FoundFiles.Count == 0) sb.AppendLine("(none)");
            foreach (string f in r.FoundFiles) sb.AppendLine(f);
            sb.AppendLine();
            sb.AppendLine("-- Searched places --");
            foreach (string p in r.SearchedPlaces) sb.AppendLine(p);
            try
            {
                var analysis = CrashAnalyzer.Analyze(
                    (r.Reason ?? "") + "\n" + (r.LogTail ?? ""),
                    new CrashAnalyzer.Context
                    {
                        ExitCode = r.ExitCode,
                        RuntimeSeconds = r.RuntimeSeconds,
                        GameVersion = r.VersionName,
                        ModLoader = r.ModLoader,
                        ForceCloseOreUi = r.ForceCloseOreUi,
                        SourceName = r.LogFile
                    });
                sb.AppendLine();
                sb.Append(analysis.ToText());
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport analysis failed: " +
                    ex.Message);
            }
            if (!string.IsNullOrEmpty(r.LogTail))
            {
                sb.AppendLine();
                sb.AppendLine("-- Log tail (" + r.LogFile + ") --");
                sb.AppendLine(r.LogTail);
            }
            return sb.ToString();
        }

        private static string FormatRuntime(double seconds)
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
            if (ts.TotalHours >= 1)
                return T($"{(int)ts.TotalHours}時間{ts.Minutes}分{ts.Seconds}秒",
                         $"{(int)ts.TotalHours}h {ts.Minutes}m {ts.Seconds}s");
            if (ts.TotalMinutes >= 1)
                return T($"{ts.Minutes}分{ts.Seconds}秒",
                         $"{ts.Minutes}m {ts.Seconds}s");
            return T($"{ts.Seconds}秒", $"{ts.Seconds}s");
        }

        // ------------------------------------------------------------ show

        /// <summary>Show a saved report (from --crash-report or history).</summary>
        public static void ShowSavedReport(string txtPath)
        {
            try
            {
                Report report = null;
                string jsonPath = Path.ChangeExtension(txtPath, ".json");
                if (File.Exists(jsonPath))
                {
                    try
                    {
                        report = JObject.Parse(File.ReadAllText(jsonPath))
                            .ToObject<Report>();
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("CrashReport json unreadable: " +
                            ex.Message);
                    }
                }
                if (report == null)
                {
                    report = new Report
                    {
                        InstallationName = "Minecraft",
                        ExitLocal = File.Exists(txtPath)
                            ? File.GetLastWriteTime(txtPath) : DateTime.Now,
                        LogFile = txtPath,
                        LogTail = File.Exists(txtPath)
                            ? ReadTail(txtPath, 64 * 1024)
                            : T("レポートファイルが見つかりませんでした。",
                                "The report file was not found.")
                    };
                }
                report.SavedTxtPath = txtPath;
                ShowReportWindow(report);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport.ShowSavedReport failed: " + ex);
                MessageBox.Show(
                    T("クラッシュレポートを開けませんでした:\n",
                      "Could not open the crash report:\n") + ex.Message,
                    "BedrockLauncher");
            }
        }

        private static readonly FontFamily UiFont = new FontFamily(
            "/BedrockLauncher;component/Resources/fonts/#Noto Sans");
        private static SolidColorBrush Brush(string hex) =>
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

        private static Button MakeButton(string text, bool green)
        {
            var button = new Button
            {
                Content = text,
                FontFamily = UiFont,
                FontSize = 14,
                Foreground = Brushes.White,
                Background = green ? Brush("#3C8527") : Brush("#333333"),
                BorderBrush = green ? Brush("#2A5F1B") : Brush("#4A4A4A"),
                BorderThickness = new Thickness(1, 1, 1, green ? 3 : 1),
                Padding = new Thickness(18, 8, 18, 8),
                Cursor = Cursors.Hand
            };
            button.MouseEnter += (s, e) =>
                button.Background = green ? Brush("#4CA63A") : Brush("#404040");
            button.MouseLeave += (s, e) =>
                button.Background = green ? Brush("#3C8527") : Brush("#333333");
            return button;
        }

        private static TextBlock MakeText(string text, double size = 14,
            bool bold = false, string color = "#FFFFFF")
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Foreground = Brush(color),
                TextWrapping = TextWrapping.Wrap
            };
        }

        private static void ShowReportWindow(Report r)
        {
            var window = new Window
            {
                Title = T("クラッシュレポート", "Crash report"),
                Width = 660,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 860,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = Brush("#262626"),
                FontFamily = UiFont,
                ShowInTaskbar = true,
                Topmost = true
            };
            window.Loaded += (s, e) => window.Topmost = false;

            var root = new Border
            {
                BorderBrush = Brush("#3A3A3A"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(28, 18, 28, 22)
            };
            var stack = new StackPanel();
            root.Child = stack;
            window.Content = root;

            // Title row: centered title, X at the right (official layout).
            var titleGrid = new Grid();
            var title = MakeText(T("クラッシュレポート", "Crash report"), 24, true);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            titleGrid.Children.Add(title);
            var closeX = new Button
            {
                Content = "✕",
                FontSize = 16,
                Foreground = Brushes.White,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Hand,
                Padding = new Thickness(6, 2, 6, 2)
            };
            closeX.Click += (s, e) => window.Close();
            titleGrid.Children.Add(closeX);
            stack.Children.Add(titleGrid);

            // Message inset box (official wording).
            var messageBox = new Border
            {
                Background = Brush("#1B1B1B"),
                BorderBrush = Brush("#3A3A3A"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 22, 0, 0)
            };
            messageBox.Child = MakeText(
                T("ゲームの予期せぬクラッシュが発生しました。この問題に対処するためのレポートが作成されました。",
                  "The game crashed unexpectedly. A report was created to help us fix the issue."),
                15);
            stack.Children.Add(messageBox);

            // Meta line under the message.
            string exitText = r.ExitCode.HasValue
                ? r.ExitCode.Value.ToString(CultureInfo.InvariantCulture)
                : T("不明", "unknown");
            var meta = MakeText(
                $"{r.InstallationName}　Minecraft {r.VersionName ?? "?"}　" +
                T($"終了コード: {exitText}　実行時間: {FormatRuntime(r.RuntimeSeconds)}　" +
                  $"{r.ExitLocal:yyyy/MM/dd HH:mm:ss}",
                  $"Exit code: {exitText}　Runtime: {FormatRuntime(r.RuntimeSeconds)}　" +
                  $"{r.ExitLocal:yyyy/MM/dd HH:mm:ss}"),
                12, false, "#BDBDBD");
            meta.Margin = new Thickness(2, 10, 2, 0);
            stack.Children.Add(meta);

            if (r.ModLoader || r.ForceCloseOreUi)
            {
                var mods = new List<string>();
                if (r.ModLoader) mods.Add("ModLoader");
                if (r.ForceCloseOreUi) mods.Add("ForceCloseOreUI");
                var modNote = MakeText(
                    T($"DLL mod（{string.Join("、", mods)}）が有効でした。modが原因の可能性があります。",
                      $"DLL mods were enabled ({string.Join(", ", mods)}). A mod may have caused this."),
                    12, false, "#FFD479");
                modNote.Margin = new Thickness(2, 6, 2, 0);
                stack.Children.Add(modNote);
            }

            // Estimated causes (automatic crash-log analysis).
            try
            {
                var analysis = CrashAnalyzer.Analyze(
                    (r.Reason ?? "") + "\n" + (r.LogTail ?? ""),
                    new CrashAnalyzer.Context
                    {
                        ExitCode = r.ExitCode,
                        RuntimeSeconds = r.RuntimeSeconds,
                        GameVersion = r.VersionName,
                        ModLoader = r.ModLoader,
                        ForceCloseOreUi = r.ForceCloseOreUi,
                        SourceName = r.LogFile
                    });
                Action disableMods = null;
                if ((r.ModLoader || r.ForceCloseOreUi) &&
                    !string.IsNullOrEmpty(r.InstallationUuid))
                {
                    disableMods = () =>
                    {
                        ModLoaderIntegration.SetToggles(
                            r.InstallationUuid, false, false);
                        window.Close();
                        PlayAgain(r);
                    };
                }
                stack.Children.Add(CrashAnalyzer.BuildAnalysisPanel(
                    analysis, disableMods, () =>
                    {
                        string target = r.LogFile != null &&
                                        File.Exists(r.LogFile)
                            ? "/select,\"" + r.LogFile + "\""
                            : "\"" + ReportsFolder + "\"";
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = target,
                            UseShellExecute = true
                        })?.Dispose();
                    }));
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport analysis panel failed: " +
                    ex.Message);
            }

            // "Show details" bar (official layout), collapsed at first.
            var detailsPanel = new StackPanel { Visibility = Visibility.Collapsed };
            var detailsButton = new Button
            {
                Content = T("詳細を表示　∨", "Show details　∨"),
                FontFamily = UiFont,
                FontSize = 14,
                Foreground = Brushes.White,
                Background = Brush("#333333"),
                BorderBrush = Brush("#3A3A3A"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0, 10, 0, 10),
                Margin = new Thickness(0, 14, 0, 0),
                Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            detailsButton.Click += (s, e) =>
            {
                bool open = detailsPanel.Visibility == Visibility.Visible;
                detailsPanel.Visibility =
                    open ? Visibility.Collapsed : Visibility.Visible;
                detailsButton.Content = open
                    ? T("詳細を表示　∨", "Show details　∨")
                    : T("詳細を隠す　∧", "Hide details　∧");
            };
            stack.Children.Add(detailsButton);
            stack.Children.Add(detailsPanel);

            // Details: exit code / description, then log tabs.
            var detailText = MakeText(
                T($"終了コード: {exitText}\n説明: {r.Reason ?? "-"}\n" +
                  $"起動構成: {r.InstallationName}\n" +
                  $"バージョン: Minecraft {r.VersionName ?? "?"} ({r.PackageTypeName ?? "?"})\n" +
                  $"開始: {r.StartLocal:yyyy/MM/dd HH:mm:ss}　" +
                  $"終了: {r.ExitLocal:yyyy/MM/dd HH:mm:ss}　" +
                  $"実行時間: {FormatRuntime(r.RuntimeSeconds)}",
                  $"Exit code: {exitText}\nDescription: {r.Reason ?? "-"}\n" +
                  $"Installation: {r.InstallationName}\n" +
                  $"Version: Minecraft {r.VersionName ?? "?"} ({r.PackageTypeName ?? "?"})\n" +
                  $"Started: {r.StartLocal:yyyy/MM/dd HH:mm:ss}　" +
                  $"Exited: {r.ExitLocal:yyyy/MM/dd HH:mm:ss}　" +
                  $"Runtime: {FormatRuntime(r.RuntimeSeconds)}"),
                13);
            detailText.Margin = new Thickness(2, 12, 2, 0);
            detailsPanel.Children.Add(detailText);

            var tabs = new TabControl
            {
                Margin = new Thickness(0, 12, 0, 0),
                Background = Brush("#1B1B1B"),
                BorderBrush = Brush("#3A3A3A"),
                FontFamily = UiFont
            };
            string logBody = !string.IsNullOrEmpty(r.LogTail)
                ? r.LogTail
                : T("クラッシュログは見つかりませんでした。\n" +
                    "探した場所は「探した場所」タブを見てね。",
                    "No crash log was found.\n" +
                    "See the \"Searched places\" tab for where we looked.");
            if (!string.IsNullOrEmpty(r.LogFile))
                logBody = r.LogFile + "\n\n" + logBody;
            tabs.Items.Add(new TabItem
            {
                Header = T("クラッシュログ", "Crash log"),
                Content = MakeLogBox(logBody)
            });
            var searched = new StringBuilder();
            searched.AppendLine(T("見つかったファイル:", "Files found:"));
            if (r.FoundFiles.Count == 0) searched.AppendLine(T("（なし）", "(none)"));
            foreach (string f in r.FoundFiles) searched.AppendLine(f);
            searched.AppendLine();
            searched.AppendLine(T("探した場所:", "Searched places:"));
            foreach (string p in r.SearchedPlaces) searched.AppendLine(p);
            tabs.Items.Add(new TabItem
            {
                Header = T("探した場所", "Searched places"),
                Content = MakeLogBox(searched.ToString())
            });
            detailsPanel.Children.Add(tabs);

            // Share text, adapted: the report stays on this PC.
            var shareText = MakeText(
                T("レポートはこのPCの data/crash-reports に保存されました。共有する場合は「エラーメッセージをコピー」から全文をコピーできます。",
                  "The report was saved to data/crash-reports on this PC. Use \"Copy Error Message\" to copy the full text for sharing."),
                13, false, "#E0E0E0");
            shareText.Margin = new Thickness(2, 18, 2, 0);
            stack.Children.Add(shareText);

            var alwaysCheck = new CheckBox
            {
                Content = T("クラッシュレポートを常に表示する",
                            "Always show crash reports"),
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = Brushes.White,
                IsChecked = Properties.LauncherSettings.Default.CrashReportEnabled,
                Margin = new Thickness(2, 12, 0, 0),
                Cursor = Cursors.Hand
            };
            alwaysCheck.Click += (s, e) =>
            {
                try
                {
                    Properties.LauncherSettings.Default.CrashReportEnabled =
                        alwaysCheck.IsChecked == true;
                    Properties.LauncherSettings.Default.Save();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("CrashReport setting save failed: " +
                        ex.Message);
                }
            };
            stack.Children.Add(alwaysCheck);

            // Secondary actions.
            var secondary = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
            var copyButton = MakeButton(
                T("エラーメッセージをコピー", "Copy Error Message"), false);
            copyButton.Margin = new Thickness(0, 0, 8, 8);
            copyButton.Click += (s, e) =>
            {
                try
                {
                    string text = r.SavedTxtPath != null &&
                                  File.Exists(r.SavedTxtPath)
                        ? File.ReadAllText(r.SavedTxtPath)
                        : BuildReportText(r);
                    Clipboard.SetText(text);
                    copyButton.Content = T("コピーしました", "Copied");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(T("コピーできませんでした:\n",
                        "Could not copy:\n") + ex.Message, "BedrockLauncher");
                }
            };
            secondary.Children.Add(copyButton);

            var folderButton = MakeButton(
                T("フォルダーを開く", "Open folder"), false);
            folderButton.Margin = new Thickness(0, 0, 8, 8);
            folderButton.Click += (s, e) =>
            {
                try
                {
                    string target = r.LogFile != null && File.Exists(r.LogFile)
                        ? "/select,\"" + r.LogFile + "\""
                        : "\"" + ReportsFolder + "\"";
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = target,
                        UseShellExecute = true
                    })?.Dispose();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(T("フォルダーを開けませんでした:\n",
                        "Could not open the folder:\n") + ex.Message,
                        "BedrockLauncher");
                }
            };
            secondary.Children.Add(folderButton);

            if ((r.ModLoader || r.ForceCloseOreUi) &&
                !string.IsNullOrEmpty(r.InstallationUuid))
            {
                var modOffButton = MakeButton(
                    T("modを切って再試行", "Retry without mods"), false);
                modOffButton.Margin = new Thickness(0, 0, 8, 8);
                modOffButton.Click += (s, e) =>
                {
                    try
                    {
                        ModLoaderIntegration.SetToggles(
                            r.InstallationUuid, false, false);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(T("modを切れませんでした:\n",
                            "Could not disable the mods:\n") + ex.Message,
                            "BedrockLauncher");
                        return;
                    }
                    window.Close();
                    PlayAgain(r);
                };
                secondary.Children.Add(modOffButton);
            }
            stack.Children.Add(secondary);

            // Bottom row: text "Close" left-of-green, green primary right
            // (official "Don't share" / "Share crash report" placement).
            var bottom = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition
                { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition
                { Width = GridLength.Auto });
            bottom.ColumnDefinitions.Add(new ColumnDefinition
                { Width = GridLength.Auto });
            var closeButton = new Button
            {
                Content = T("閉じる", "Close"),
                FontFamily = UiFont,
                FontSize = 14,
                Foreground = Brushes.White,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(18, 8, 18, 8),
                Cursor = Cursors.Hand
            };
            closeButton.Click += (s, e) => window.Close();
            Grid.SetColumn(closeButton, 1);
            bottom.Children.Add(closeButton);
            var playButton = MakeButton(
                T("もう一度プレイ", "Play again"), true);
            playButton.MinWidth = 200;
            playButton.Click += (s, e) =>
            {
                window.Close();
                PlayAgain(r);
            };
            Grid.SetColumn(playButton, 2);
            bottom.Children.Add(playButton);
            stack.Children.Add(bottom);

            window.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) window.Close();
            };
            window.Show();
            window.Activate();
        }

        private static TextBox MakeLogBox(string text)
        {
            return new TextBox
            {
                Text = text,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas, monospace"),
                FontSize = 11,
                Foreground = Brush("#E0E0E0"),
                Background = Brush("#141414"),
                BorderThickness = new Thickness(0),
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 220,
                Padding = new Thickness(8)
            };
        }

        private static void PlayAgain(Report r)
        {
            try
            {
                var config = MainDataModel.Default.Config;
                BLProfile profile = null;
                BLInstallation installation = null;
                foreach (var p in config.profiles.Values)
                {
                    var found = (p.Installations ??
                                 Enumerable.Empty<BLInstallation>())
                        .FirstOrDefault(i =>
                            i.InstallationUUID == r.InstallationUuid);
                    if (found != null) { profile = p; installation = found; break; }
                }
                if (profile == null || installation == null)
                {
                    MessageBox.Show(
                        T("起動構成が見つからなかったよ。一覧から選んでプレイしてね。",
                          "That installation could not be found. Pick it from the list to play."),
                        "BedrockLauncher");
                    return;
                }
                MainDataModel.Default.Play(profile, installation,
                    Properties.LauncherSettings.Default.KeepLauncherOpen, false);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport.PlayAgain failed: " + ex);
                MessageBox.Show(T("再起動できませんでした:\n",
                    "Could not relaunch:\n") + ex.Message, "BedrockLauncher");
            }
        }

        // --------------------------------------------------------- history

        [ModuleInitializer]
        internal static void RegisterToolboxEntry()
        {
            try
            {
                BedrockLauncher.Pages.Toolbox.ToolboxRegistry.Register(
                    "便利", "Convenience",
                    "クラッシュレポート履歴",
                    "Crash report history",
                    "過去のクラッシュレポート一覧と、表示ON/OFF・短時間終了の判定秒数の設定",
                    "Past crash reports, plus the on/off and short-session threshold settings",
                    ShowHistory);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport toolbox registration failed: " +
                    ex.Message);
            }
        }

        private static void ShowHistory()
        {
            try
            {
                var window = new Window
                {
                    Title = T("クラッシュレポート履歴", "Crash report history"),
                    Width = 620,
                    Height = 520,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Background = Brush("#262626"),
                    FontFamily = UiFont
                };
                var stack = new StackPanel { Margin = new Thickness(18) };
                window.Content = stack;

                var settings = Properties.LauncherSettings.Default;
                var enabledCheck = new CheckBox
                {
                    Content = T("クラッシュ時にレポートを表示する",
                                "Show a report when the game crashes"),
                    Foreground = Brushes.White,
                    FontFamily = UiFont,
                    IsChecked = settings.CrashReportEnabled,
                    Margin = new Thickness(0, 0, 0, 8)
                };
                enabledCheck.Click += (s, e) =>
                {
                    settings.CrashReportEnabled = enabledCheck.IsChecked == true;
                    settings.Save();
                };
                stack.Children.Add(enabledCheck);

                var thresholdRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 0, 0, 12)
                };
                thresholdRow.Children.Add(MakeText(
                    T("短時間終了とみなす秒数（0で無効）: ",
                      "Short-session threshold in seconds (0 = off): "), 13));
                var thresholdBox = new TextBox
                {
                    Text = settings.CrashReportShortSessionSeconds
                        .ToString(CultureInfo.InvariantCulture),
                    Width = 60,
                    FontFamily = UiFont
                };
                thresholdRow.Children.Add(thresholdBox);
                var thresholdSave = MakeButton(T("保存", "Save"), false);
                thresholdSave.Margin = new Thickness(8, 0, 0, 0);
                thresholdSave.Click += (s, e) =>
                {
                    if (int.TryParse(thresholdBox.Text, out int value) &&
                        value >= 0 && value <= 3600)
                    {
                        settings.CrashReportShortSessionSeconds = value;
                        settings.Save();
                        thresholdSave.Content = T("保存しました", "Saved");
                    }
                    else
                    {
                        MessageBox.Show(
                            T("0〜3600の数字を入れてね。",
                              "Enter a number from 0 to 3600."),
                            "BedrockLauncher");
                    }
                };
                thresholdRow.Children.Add(thresholdSave);
                stack.Children.Add(thresholdRow);

                var list = new ListBox
                {
                    Height = 340,
                    Background = Brush("#1B1B1B"),
                    Foreground = Brushes.White,
                    FontFamily = UiFont,
                    BorderBrush = Brush("#3A3A3A")
                };
                var files = Directory.Exists(ReportsFolder)
                    ? Directory.GetFiles(ReportsFolder, "crash-*.txt")
                        .OrderByDescending(f => f).ToList()
                    : new List<string>();
                if (files.Count == 0)
                    list.Items.Add(T("まだクラッシュレポートはないよ。",
                                     "No crash reports yet."));
                foreach (string file in files)
                    list.Items.Add(Path.GetFileName(file));
                list.MouseDoubleClick += (s, e) =>
                {
                    int index = list.SelectedIndex;
                    if (index >= 0 && index < files.Count)
                        ShowSavedReport(files[index]);
                };
                stack.Children.Add(list);

                var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
                var openButton = MakeButton(T("開く", "Open"), true);
                openButton.Margin = new Thickness(0, 0, 8, 8);
                openButton.Click += (s, e) =>
                {
                    int index = list.SelectedIndex;
                    if (index >= 0 && index < files.Count)
                        ShowSavedReport(files[index]);
                    else
                        MessageBox.Show(
                            T("レポートを選んでね。", "Pick a report first."),
                            "BedrockLauncher");
                };
                buttons.Children.Add(openButton);
                var folderButton = MakeButton(
                    T("フォルダーを開く", "Open folder"), false);
                folderButton.Click += (s, e) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = "\"" + ReportsFolder + "\"",
                            UseShellExecute = true
                        })?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message, "BedrockLauncher");
                    }
                };
                buttons.Children.Add(folderButton);
                stack.Children.Add(buttons);

                window.Show();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashReport history failed: " + ex);
                MessageBox.Show(T("履歴を開けませんでした:\n",
                    "Could not open the history:\n") + ex.Message,
                    "BedrockLauncher");
            }
        }
    }
}
