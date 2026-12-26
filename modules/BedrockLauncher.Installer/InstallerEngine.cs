using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace BedrockLauncher.Installer
{
    internal enum InstallMode { Install, Upgrade, Repair }

    internal sealed class InstallOptions
    {
        public string InstallDirectory;
        public bool CreateDesktopShortcut = true;
        public InstallMode Mode = InstallMode.Install;
        /// <summary>Existing data folder (zip/manual install) to copy in.</summary>
        public string MigrateDataFrom;
        /// <summary>Silent mode: proceed into an unrelated non-empty folder.</summary>
        public bool Force;
    }

    internal sealed class InstallProgress
    {
        public double Fraction;      // 0..1
        public string CurrentFile;
        public bool Copying;
        public bool RollingBack;
    }

    internal sealed class InstallResult
    {
        public string InstalledDirectory;
        public string InstalledVersion;
        public string LogPath;
        public bool PayloadHashVerified;
        /// <summary>Non-fatal problems (shortcut fallback, log copy, ...).</summary>
        public List<string> Warnings = new List<string>();
    }

    internal sealed class ExistingInstall
    {
        public string Directory;
        public string Version;
        public bool FromRegistry;
    }

    internal sealed class PreflightResult
    {
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();
        /// <summary>Folder exists, has no launcher, and holds unrelated files.</summary>
        public bool UnrelatedFolder;
        public int UnrelatedFileCount;
        public long UnrelatedBytes;
        public bool Ok => Errors.Count == 0;
    }

    /// <summary>Payload missing or unverifiable (silent exit code 3).</summary>
    internal class PayloadException : Exception
    {
        public PayloadException(string message) : base(message) { }
    }

    internal sealed class PayloadHashMismatchException : PayloadException
    {
        public PayloadHashMismatchException(string message) : base(message) { }
    }

    /// <summary>Launcher/updater running from the folder (exit code 5).</summary>
    internal sealed class LauncherRunningException : Exception
    {
        public LauncherRunningException(string message) : base(message) { }
    }

    /// <summary>Unrelated non-empty folder without Force (exit code 6).</summary>
    internal sealed class UnrelatedFolderException : Exception
    {
        public UnrelatedFolderException(string message) : base(message) { }
    }

    /// <summary>
    /// Per-user install/upgrade/repair/uninstall engine.
    ///
    /// Transactional: before any existing file is replaced or removed it is
    /// moved into a backup folder inside the install directory (same volume,
    /// so moves are cheap), and every added file / created folder is
    /// journaled. On failure or cancellation the journal is rolled back so
    /// the previous installation is restored byte for byte. The data folder
    /// is never deleted or overwritten (migration copies INTO it only when
    /// it holds no files yet, and that copy is journaled too).
    ///
    /// Only files this installer placed (recorded in install-manifest.txt)
    /// are ever swept on upgrade or deleted on uninstall; unknown files the
    /// user put in the folder are preserved. Junctions/symlinks inside the
    /// folder are never followed for deletion or writing.
    /// </summary>
    internal static class InstallerEngine
    {
        public static string DefaultInstallDirectory
        {
            get
            {
                string local = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(local))
                {
                    string profile = Environment.GetFolderPath(
                        Environment.SpecialFolder.UserProfile);
                    local = string.IsNullOrWhiteSpace(profile)
                        ? Path.GetTempPath()
                        : Path.Combine(profile, "AppData", "Local");
                }
                return Path.Combine(local, "Programs", "BedrockLauncher");
            }
        }

        public static bool IsUpgrade(string installDirectory)
        {
            if (string.IsNullOrWhiteSpace(installDirectory)) return false;
            try
            {
                var exe = new FileInfo(Path.Combine(
                    NormalizePath(installDirectory), PayloadInfo.LauncherExeName));
                return exe.Exists && exe.Length > 0;
            }
            catch { return false; }
        }

        // ---------- path helpers ----------

        /// <summary>
        /// Trims whitespace/quotes, expands %VAR% references, makes the path
        /// absolute and drops trailing separators (except at a root).
        /// </summary>
        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Path is empty.");
            string full = Path.GetFullPath(
                Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            string root = Path.GetPathRoot(full) ?? "";
            if (full.Length > root.Length)
                full = full.TrimEnd(Path.DirectorySeparatorChar,
                                    Path.AltDirectorySeparatorChar);
            return full;
        }

        private static bool PathsEqual(string a, string b)
        {
            try
            {
                return string.Equals(NormalizePath(a), NormalizePath(b),
                                     StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>True when child is strictly inside parent.</summary>
        private static bool IsUnder(string parent, string child)
        {
            string p = NormalizePath(parent);
            string c = NormalizePath(child);
            if (p.Length >= c.Length) return false;
            return c.StartsWith(p.TrimEnd('\\') + "\\",
                                StringComparison.OrdinalIgnoreCase);
        }

        private static string RelativeTo(string root, string path) =>
            Path.GetRelativePath(NormalizePath(root), NormalizePath(path));

        private static bool IsReparsePoint(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// Lists files under root without following junctions/symlinked
        /// folders (which could point anywhere, or loop) and without dying
        /// on inaccessible subfolders. incomplete is set when part of the
        /// tree could not be read, so callers can fail safe.
        /// </summary>
        private static List<string> SafeEnumerateFiles(string root, out bool incomplete)
        {
            var files = new List<string>();
            incomplete = false;
            if (!Directory.Exists(root)) return files;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir))
                        files.Add(file);
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        if (IsReparsePoint(sub)) continue; // never follow links
                        stack.Push(sub);
                    }
                }
                catch (Exception ex)
                {
                    incomplete = true;
                    InstallLog.Write("Enumeration incomplete at " + dir +
                                     ": " + ex.Message);
                }
            }
            return files;
        }

        /// <summary>All subfolders under root; link folders are listed but not entered.</summary>
        private static List<string> SafeEnumerateDirectories(string root, out bool incomplete)
        {
            var dirs = new List<string>();
            incomplete = false;
            if (!Directory.Exists(root)) return dirs;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        dirs.Add(sub);
                        if (!IsReparsePoint(sub)) stack.Push(sub);
                    }
                }
                catch (Exception ex)
                {
                    incomplete = true;
                    InstallLog.Write("Enumeration incomplete at " + dir +
                                     ": " + ex.Message);
                }
            }
            return dirs;
        }

        private static void DeleteFileRobust(string path)
        {
            if (!File.Exists(path)) return;
            try { File.SetAttributes(path, FileAttributes.Normal); }
            catch { /* delete below reports the real problem */ }
            File.Delete(path);
        }

        /// <summary>Chunked copy so cancellation lands inside big files too.</summary>
        private static long CopyStream(Stream source, Stream target,
                                       long maxBytes, CancellationToken token)
        {
            byte[] buffer = new byte[1024 * 1024];
            long total = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                total += read;
                if (maxBytes >= 0 && total > maxBytes)
                    throw new InvalidDataException(
                        "Payload entry is larger than its declared size.");
                target.Write(buffer, 0, read);
            }
            return total;
        }

        private static readonly HashSet<string> ReservedNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5",
                "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5",
                "LPT6", "LPT7", "LPT8", "LPT9"
            };

        /// <summary>
        /// Rejects relative paths that Windows would reinterpret: ".." and
        /// "." segments (./data would slip past the data guard), absolute or
        /// drive-relative paths, alternate data streams (file:stream),
        /// reserved device names, trailing dots/spaces (data. == data),
        /// empty segments and invalid characters. Throws InvalidDataException.
        /// </summary>
        private static void ValidateRelativePath(string relative)
        {
            string shown = relative ?? "(null)";
            if (string.IsNullOrWhiteSpace(relative) ||
                relative.StartsWith("/", StringComparison.Ordinal) ||
                relative.StartsWith("\\", StringComparison.Ordinal) ||
                Regex.IsMatch(relative, "^[A-Za-z]:"))
                throw new InvalidDataException("Unsafe payload path: " + shown);

            foreach (string segment in relative.Split('/'))
            {
                if (segment.Length == 0 || segment == "." || segment == ".." ||
                    segment.Length > 255 ||
                    segment.EndsWith(".", StringComparison.Ordinal) ||
                    segment.EndsWith(" ", StringComparison.Ordinal) ||
                    segment.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0 ||
                    segment.Any(ch => ch < 32))
                    throw new InvalidDataException("Unsafe payload path: " + shown);
                string baseName = segment.Split('.')[0];
                if (ReservedNames.Contains(baseName))
                    throw new InvalidDataException("Unsafe payload path: " + shown);
            }
        }

        /// <summary>
        /// Reads install-manifest.txt. Returns null when there is no usable
        /// manifest (pre-manifest install); invalid lines are skipped.
        /// Paths use backslash separators, relative to the install folder.
        /// </summary>
        private static HashSet<string> ReadManifest(string installDir)
        {
            string path = Path.Combine(installDir, PayloadInfo.ManifestName);
            if (!File.Exists(path)) return null;
            try
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(path))
                {
                    string entry = line.Trim().Replace('\\', '/');
                    if (entry.Length == 0) continue;
                    try { ValidateRelativePath(entry); }
                    catch
                    {
                        InstallLog.Write("Ignoring invalid manifest line: " + line);
                        continue;
                    }
                    if (IsDataPath(entry)) continue;
                    set.Add(entry.Replace('/', '\\'));
                }
                return set;
            }
            catch (Exception ex)
            {
                InstallLog.Write("Reading manifest failed: " + ex.Message);
                return null;
            }
        }

        public static bool PayloadPresent => OpenPayload() != null;

        private static Stream OpenPayload()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var stream = assembly.GetManifestResourceStream("payload.zip");
            if (stream != null) return stream;
            string name = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
            return name == null ? null : assembly.GetManifestResourceStream(name);
        }

        // ---------- payload inspection ----------

        private static string _cachedPayloadVersion;
        private static string _cachedPayloadHash;
        private static long _cachedPayloadSize = -2;

        /// <summary>Uncompressed payload size in bytes, or -1 when unknown.</summary>
        public static long PayloadUncompressedSize()
        {
            if (_cachedPayloadSize != -2) return _cachedPayloadSize;
            try
            {
                using var stream = OpenPayload();
                if (stream == null) return _cachedPayloadSize = -1;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    // Saturate instead of overflowing on a crafted header;
                    // an absurd declared size then fails the space check.
                    if (entry.Length < 0 || total > long.MaxValue - entry.Length)
                        return _cachedPayloadSize = long.MaxValue / 4;
                    total += entry.Length;
                }
                return _cachedPayloadSize = total;
            }
            catch { return _cachedPayloadSize = -1; }
        }

        /// <summary>SHA-256 (hex, lower case) of the embedded payload, or null.</summary>
        public static string PayloadSha256()
        {
            if (_cachedPayloadHash != null) return _cachedPayloadHash;
            try
            {
                using var stream = OpenPayload();
                if (stream == null) return null;
                using var sha = SHA256.Create();
                byte[] hash = sha.ComputeHash(stream);
                return _cachedPayloadHash =
                    BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
            catch (Exception ex)
            {
                InstallLog.Write("Payload hash failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// True when a hash constant is configured and matches. Throws
        /// PayloadHashMismatchException on mismatch; returns false (with a
        /// log entry) when no constant is configured, so the UI can warn
        /// instead of silently skipping verification.
        /// </summary>
        public static bool VerifyPayloadHash()
        {
            string expected = (PayloadInfo.PayloadSha256 ?? "").Trim().ToLowerInvariant();
            string actual = PayloadSha256();
            if (actual == null)
                throw new PayloadException(Strings.Get("PayloadMissing"));
            InstallLog.Write("Payload SHA-256: " + actual);
            if (expected.Length == 0)
            {
                InstallLog.Write("WARNING: no expected payload hash configured; " +
                                 "payload integrity is NOT verified.");
                return false;
            }
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                InstallLog.Write("ERROR: payload hash mismatch. Expected " + expected);
                throw new PayloadHashMismatchException(
                    Strings.Format("PayloadHashMismatch", expected, actual));
            }
            InstallLog.Write("Payload hash verified.");
            return true;
        }

        /// <summary>
        /// Version read from BedrockLauncher.exe inside the payload
        /// (FileVersion), falling back to the PayloadInfo constant.
        /// </summary>
        public static string PayloadVersion()
        {
            if (_cachedPayloadVersion != null) return _cachedPayloadVersion;
            string version = null;
            string tempExe = null;
            try
            {
                using var stream = OpenPayload();
                if (stream != null)
                {
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    string strip = DetectStripPrefix(zip);
                    var entry = zip.Entries.FirstOrDefault(e =>
                        string.Equals(RelativePath(e.FullName, strip),
                                      PayloadInfo.LauncherExeName,
                                      StringComparison.OrdinalIgnoreCase));
                    if (entry != null && entry.Length > 0 &&
                        entry.Length <= 1024L * 1024 * 1024)
                    {
                        tempExe = Path.Combine(Path.GetTempPath(),
                            "BedrockLauncherSetup-version-" + Guid.NewGuid().ToString("N") + ".exe");
                        using (var source = entry.Open())
                        using (var target = File.Create(tempExe))
                            CopyStream(source, target, entry.Length,
                                       CancellationToken.None);
                        var info = FileVersionInfo.GetVersionInfo(tempExe);
                        version = !string.IsNullOrWhiteSpace(info.FileVersion)
                            ? info.FileVersion.Trim()
                            : info.ProductVersion?.Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                InstallLog.Write("Reading payload version failed: " + ex.Message);
            }
            finally
            {
                try { if (tempExe != null && File.Exists(tempExe)) File.Delete(tempExe); }
                catch { /* temp leftover */ }
            }
            if (string.IsNullOrWhiteSpace(version))
            {
                version = PayloadInfo.PayloadVersion;
                InstallLog.Write("Payload version fell back to constant: " + version);
            }
            else
            {
                InstallLog.Write("Payload version (from exe): " + version);
            }
            return _cachedPayloadVersion = version;
        }

        // ---------- existing installation detection ----------

        /// <summary>
        /// Looks for an existing install in the HKCU uninstall registry entry
        /// first, then the default folder. Returns null when none is found.
        /// </summary>
        public static ExistingInstall DetectExistingInstall()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PayloadInfo.UninstallRegistryKey);
                string location = key?.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(location))
                {
                    // Registry values may be quoted, contain %VAR% or be
                    // relative; only trust an absolute folder with the exe.
                    string normalized = null;
                    try
                    {
                        string expanded = Environment.ExpandEnvironmentVariables(
                            location.Trim().Trim('"'));
                        if (Path.IsPathRooted(expanded))
                            normalized = NormalizePath(expanded);
                    }
                    catch { /* fall through to the default folder */ }
                    if (normalized != null && IsUpgrade(normalized))
                    {
                        return new ExistingInstall
                        {
                            Directory = normalized,
                            // The exe on disk wins over a possibly stale
                            // registry version (manual/zip updates).
                            Version = ReadExeVersion(normalized)
                                      ?? key.GetValue("DisplayVersion") as string,
                            FromRegistry = true
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                InstallLog.Write("Registry detection failed: " + ex.Message);
            }

            string fallback = DefaultInstallDirectory;
            if (IsUpgrade(fallback))
            {
                return new ExistingInstall
                {
                    Directory = fallback,
                    Version = ReadExeVersion(fallback),
                    FromRegistry = false
                };
            }
            return null;
        }

        public static string ReadExeVersion(string directory)
        {
            try
            {
                string exe = Path.Combine(directory, PayloadInfo.LauncherExeName);
                if (!File.Exists(exe)) return null;
                var info = FileVersionInfo.GetVersionInfo(exe);
                return !string.IsNullOrWhiteSpace(info.FileVersion)
                    ? info.FileVersion.Trim() : info.ProductVersion?.Trim();
            }
            catch { return null; }
        }

        // ---------- environment checks ----------

        public static long FreeSpaceBytes(string directory)
        {
            try
            {
                string root = Path.GetPathRoot(NormalizePath(directory));
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return -1; }
        }

        /// <summary>
        /// True when the launcher, its auto-updater, or anything else runs
        /// from inside this folder. Replacing files under a running process
        /// is unsafe even though Windows lets us rename a running exe.
        /// A BedrockLauncher process whose path cannot be read (elevated /
        /// another session) is treated as running from here when this
        /// folder holds an exe: blocking is safer than corrupting it, and
        /// the user can close it and retry.
        /// </summary>
        public static bool IsLauncherRunningFrom(string installDirectory)
        {
            var confirmed = GetRunningProcessesFrom(installDirectory,
                                                    out bool unreadableSuspect);
            foreach (var process in confirmed) process.Dispose();
            return confirmed.Count > 0 || unreadableSuspect;
        }

        /// <summary>
        /// Processes confirmed (by executable path) to run from inside
        /// this folder. The caller owns and must dispose them.
        /// <paramref name="unreadableSuspect"/> is set when a
        /// BedrockLauncher process exists whose path cannot be read
        /// (elevated / another session) while this folder holds an exe:
        /// it might be this copy, so installs block, but it is never
        /// signalled because it might equally be a different copy.
        /// </summary>
        private static List<Process> GetRunningProcessesFrom(
            string installDirectory, out bool unreadableSuspect)
        {
            unreadableSuspect = false;
            var result = new List<Process>();
            string installDir;
            try { installDir = NormalizePath(installDirectory); }
            catch { return result; }
            string targetExe = Path.Combine(installDir, PayloadInfo.LauncherExeName);
            int selfId = Process.GetCurrentProcess().Id;

            foreach (var process in Process.GetProcesses())
            {
                bool keep = false;
                try
                {
                    if (process.Id == selfId) continue;
                    string path = null;
                    try { path = process.MainModule?.FileName; }
                    catch
                    {
                        bool exited = true;
                        try { exited = process.HasExited; } catch { }
                        if (!exited &&
                            string.Equals(process.ProcessName, "BedrockLauncher",
                                          StringComparison.OrdinalIgnoreCase) &&
                            File.Exists(targetExe))
                            unreadableSuspect = true;
                        continue;
                    }
                    if (string.IsNullOrEmpty(path)) continue;
                    string full;
                    try { full = NormalizePath(path); }
                    catch { continue; }
                    if (PathsEqual(full, targetExe) || IsUnder(installDir, full))
                    {
                        result.Add(process);
                        keep = true;
                    }
                }
                catch { /* process vanished mid-scan */ }
                finally { if (!keep) process.Dispose(); }
            }
            return result;
        }

        /// <summary>
        /// Sends a normal close signal (WM_CLOSE to every top-level
        /// window, i.e. the same as clicking the window's X button) to
        /// every process confirmed to run from this folder, then waits
        /// up to <paramref name="timeout"/> for them to exit. Never
        /// force-kills: if the launcher refuses (game running, a
        /// confirmation dialog, ...) it simply stays open and this
        /// returns false so the caller can ask again. Processes whose
        /// path cannot be read are not signalled (see
        /// GetRunningProcessesFrom), and a windowless process (e.g. a
        /// console auto-updater) cannot receive WM_CLOSE, so it also
        /// just times out into the retry dialog.
        /// </summary>
        public static async Task<bool> RequestCloseAndWaitAsync(
            string installDirectory, TimeSpan timeout)
        {
            var processes = GetRunningProcessesFrom(installDirectory, out _);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.HasExited) continue;
                        int signalled = PostCloseToProcessWindows(process.Id);
                        if (signalled == 0)
                        {
                            // No top-level window found (hidden to tray
                            // with no window, or windowless): fall back
                            // to the main-window handle if there is one.
                            try { process.CloseMainWindow(); } catch { }
                        }
                        InstallLog.Write(
                            "Sent close signal to process {0} ({1}), {2} window(s).",
                            process.Id, SafeProcessName(process), signalled);
                    }
                    catch { /* process vanished; the wait below decides */ }
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }

            var deadline = DateTime.UtcNow + timeout;
            while (IsLauncherRunningFrom(installDirectory))
            {
                if (DateTime.UtcNow >= deadline)
                {
                    InstallLog.Write(
                        "Launcher still running after close signal; not force-closing.");
                    return false;
                }
                await Task.Delay(250).ConfigureAwait(false);
            }
            return true;
        }

        private static string SafeProcessName(Process process)
        {
            try { return process.ProcessName; }
            catch { return "?"; }
        }

        private const uint WmClose = 0x0010;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc,
                                               IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd,
                                                            out uint processId);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg,
                                               IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Posts WM_CLOSE to every top-level window of the process
        /// (visible or hidden, so a tray-hidden launcher is reached
        /// too). Returns how many windows were signalled.
        /// </summary>
        private static int PostCloseToProcessWindows(int processId)
        {
            int signalled = 0;
            try
            {
                EnumWindows((hWnd, _) =>
                {
                    GetWindowThreadProcessId(hWnd, out uint ownerId);
                    if (ownerId == (uint)processId &&
                        PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero))
                        signalled++;
                    return true;
                }, IntPtr.Zero);
            }
            catch { /* signalling is best-effort; the wait decides */ }
            return signalled;
        }

        public static bool IsDotNet10DesktopRuntimePresent()
        {
            var roots = new List<string>();
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
                roots.Add(Path.Combine(programFiles, "dotnet"));
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
                roots.Add(Path.Combine(localAppData, "Microsoft", "dotnet"));
            string dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrEmpty(dotnetRoot)) roots.Add(dotnetRoot);

            foreach (string root in roots)
            {
                try
                {
                    string shared = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
                    if (!Directory.Exists(shared)) continue;
                    foreach (string dir in Directory.EnumerateDirectories(shared))
                    {
                        string name = Path.GetFileName(dir);
                        // An empty leftover version folder is not a runtime.
                        if (Version.TryParse(name.Split('-')[0], out var version) &&
                            version.Major >= 10 &&
                            (File.Exists(Path.Combine(dir, "PresentationFramework.dll")) ||
                             File.Exists(Path.Combine(dir, "WindowsBase.dll"))))
                            return true;
                    }
                }
                catch { /* keep looking */ }
            }

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App");
                if (key != null)
                {
                    foreach (string name in key.GetValueNames())
                    {
                        if (Version.TryParse(name.Split('-')[0], out var version) &&
                            version.Major >= 10)
                            return true;
                    }
                }
            }
            catch { /* not present */ }

            return false;
        }

        /// <summary>Path to winget.exe when available, else null.</summary>
        public static string FindWinget()
        {
            try
            {
                string localAppData =
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string candidate = Path.Combine(localAppData,
                    "Microsoft", "WindowsApps", "winget.exe");
                if (Path.IsPathRooted(candidate) && File.Exists(candidate))
                    return candidate;

                string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string dir in pathVar.Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    // Only absolute PATH entries: a relative entry (or an
                    // empty one meaning "current folder") would let a
                    // planted winget.exe next to the setup run instead.
                    string expanded = Environment.ExpandEnvironmentVariables(
                        dir.Trim().Trim('"'));
                    if (!Path.IsPathRooted(expanded)) continue;
                    candidate = Path.Combine(expanded, "winget.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch (Exception ex)
            {
                InstallLog.Write("winget lookup failed: " + ex.Message);
            }
            return null;
        }

        /// <summary>
        /// Starts winget in a visible console so the user sees exactly what
        /// runs. Caller must have obtained user confirmation first.
        /// </summary>
        public static void StartWingetRuntimeInstall(string wingetPath)
        {
            // The id is a compile-time constant, but validate it before it
            // is concatenated into a command line so a future edit cannot
            // turn it into argument injection.
            if (!Regex.IsMatch(PayloadInfo.WingetRuntimeId ?? "",
                               "^[A-Za-z0-9][A-Za-z0-9._-]*$"))
                throw new InvalidOperationException("Invalid winget package id.");
            string args = "install --id " + PayloadInfo.WingetRuntimeId +
                          " -e --accept-source-agreements --accept-package-agreements";
            InstallLog.Write("Starting: " + wingetPath + " " + args);
            Process.Start(new ProcessStartInfo(wingetPath, args)
            {
                UseShellExecute = true
            });
        }

        /// <summary>
        /// Locations that must never be an install folder: drive/share roots
        /// and well-known folders themselves. Installing (and especially
        /// uninstalling) there would put program files among the user's own
        /// files at the top level.
        /// </summary>
        private static bool IsDangerousInstallDirectory(string installDir)
        {
            string root = Path.GetPathRoot(installDir) ?? "";
            if (PathsEqual(installDir, root)) return true;
            foreach (var folder in new[]
            {
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.System,
                Environment.SpecialFolder.CommonApplicationData
            })
            {
                string path = Environment.GetFolderPath(folder);
                if (!string.IsNullOrWhiteSpace(path) && PathsEqual(installDir, path))
                    return true;
            }
            string local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local) &&
                PathsEqual(installDir, Path.Combine(local, "Programs")))
                return true;
            return false;
        }

        private static HashSet<string> _cachedPayloadPaths;

        /// <summary>Relative payload file paths (backslash form), or null.</summary>
        private static HashSet<string> PayloadRelativePaths()
        {
            if (_cachedPayloadPaths != null) return _cachedPayloadPaths;
            try
            {
                using var stream = OpenPayload();
                if (stream == null) return null;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                string strip = DetectStripPrefix(zip);
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in zip.Entries)
                {
                    string relative;
                    try { relative = RelativePath(entry.FullName, strip); }
                    catch { continue; }
                    if (relative == null || relative.EndsWith("/", StringComparison.Ordinal))
                        continue;
                    if (IsDataPath(relative)) continue;
                    set.Add(relative.Replace('/', '\\'));
                }
                return _cachedPayloadPaths = set;
            }
            catch { return null; }
        }

        /// <summary>
        /// Resolves a migration source: accepts the data folder itself or a
        /// launcher folder containing data/. Returns the data folder path
        /// (which may not exist).
        /// </summary>
        private static string ResolveMigrateSource(string sourceDataDir)
        {
            string source = NormalizePath(sourceDataDir);
            if (!string.Equals(Path.GetFileName(source),
                               PayloadInfo.DataFolderName,
                               StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(Path.Combine(source, PayloadInfo.DataFolderName)))
            {
                source = Path.Combine(source, PayloadInfo.DataFolderName);
            }
            return source;
        }

        private static long DirectorySizeEstimate(string dir)
        {
            long total = 0;
            foreach (string file in SafeEnumerateFiles(dir, out _))
            {
                try { total += new FileInfo(file).Length; }
                catch { /* estimate only */ }
            }
            return total;
        }

        // ---------- preflight ----------

        /// <summary>
        /// Real checks, not guesses, and no side effects: the install folder
        /// is NOT created here (validating a location must not leave an
        /// empty folder behind). Writes / renames / reads back / deletes a
        /// probe file in the folder itself, or in its nearest existing
        /// ancestor when it does not exist yet. Checks free space for the
        /// payload, the backup of files that will actually be replaced or
        /// swept, migrated data, and temp staging -- combined when staging
        /// and install share a volume. Flags any folder that holds files
        /// which are not ours so the UI can warn before touching it.
        /// </summary>
        public static PreflightResult Preflight(string installDirectory,
                                                string migrateDataFrom = null)
        {
            var result = new PreflightResult();
            string installDir;
            try
            {
                installDir = NormalizePath(installDirectory);
            }
            catch (Exception ex)
            {
                result.Errors.Add(ex.Message);
                return result;
            }

            if (IsDangerousInstallDirectory(installDir))
            {
                result.Errors.Add(Strings.Format("DangerousPath", installDir));
                return result;
            }
            if (installDir.Length > 240)
            {
                result.Errors.Add(Strings.Format("PathTooLong",
                    installDir, installDir.Length));
                return result;
            }
            if (File.Exists(installDir))
            {
                result.Errors.Add(Strings.Format("PathIsFile", installDir));
                return result;
            }
            string dataPath = Path.Combine(installDir, PayloadInfo.DataFolderName);
            if (File.Exists(dataPath))
            {
                result.Errors.Add(Strings.Format("DataPathIsFile", dataPath));
                return result;
            }

            bool existed = Directory.Exists(installDir);
            string probeDir = installDir;
            while (!Directory.Exists(probeDir))
            {
                string parent = Path.GetDirectoryName(probeDir);
                if (string.IsNullOrEmpty(parent)) { probeDir = null; break; }
                probeDir = parent;
            }
            if (probeDir == null)
            {
                result.Errors.Add(Strings.Format("PathNotWritable", installDir));
                return result;
            }
            string probe = Path.Combine(probeDir,
                ".bedrocklauncher-setup-probe-" + Guid.NewGuid().ToString("N"));
            string probeMoved = probe + ".moved";
            try
            {
                File.WriteAllText(probe, "ok");
                File.Move(probe, probeMoved);
                string readBack = File.ReadAllText(probeMoved);
                if (readBack != "ok")
                    result.Errors.Add(Strings.Format("PathNotWritable", installDir));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                result.Errors.Add(Strings.Format("PathNotWritable", installDir));
                InstallLog.Write("Preflight probe failed: " + ex.Message);
                return result;
            }
            finally
            {
                // A probe that cannot be deleted (antivirus lock) is not a
                // reason to refuse the install; just log the leftover.
                foreach (string leftover in new[] { probe, probeMoved })
                {
                    try { if (File.Exists(leftover)) File.Delete(leftover); }
                    catch (Exception ex)
                    {
                        InstallLog.Write("Probe cleanup failed: " + leftover +
                                         ": " + ex.Message);
                    }
                }
            }

            long required = PayloadUncompressedSize();
            long backupEstimate = 0;
            if (existed && required > 0)
            {
                // Only files that will be replaced (payload names) or swept
                // (previous manifest) get backed up; unknown files stay.
                var replaceable = PayloadRelativePaths();
                var manifest = ReadManifest(installDir);
                bool incomplete;
                foreach (string file in SafeEnumerateFiles(installDir, out incomplete))
                {
                    string relative = RelativeTo(installDir, file);
                    if (IsDataPath(relative.Replace('\\', '/'))) continue;
                    bool willBackup =
                        (replaceable != null && replaceable.Contains(relative)) ||
                        (manifest != null && manifest.Contains(relative)) ||
                        (replaceable == null && manifest == null);
                    if (!willBackup) continue;
                    try { backupEstimate += new FileInfo(file).Length; }
                    catch { /* estimate only */ }
                }
                if (incomplete && backupEstimate == 0)
                    backupEstimate = required; // unknown: assume the worst
            }
            long migrateEstimate = 0;
            if (!string.IsNullOrWhiteSpace(migrateDataFrom))
            {
                try
                {
                    string source = ResolveMigrateSource(migrateDataFrom);
                    if (Directory.Exists(source) &&
                        (!Directory.Exists(dataPath) ||
                         !Directory.EnumerateFileSystemEntries(dataPath).Any()))
                        migrateEstimate = DirectorySizeEstimate(source);
                }
                catch { /* migration itself reports problems later */ }
            }

            long free = FreeSpaceBytes(installDir);
            string tempDir = Path.GetTempPath();
            long tempFree = FreeSpaceBytes(tempDir);
            bool sameVolume = string.Equals(
                Path.GetPathRoot(installDir), Path.GetPathRoot(tempDir),
                StringComparison.OrdinalIgnoreCase);
            long installNeeded = required + backupEstimate + migrateEstimate +
                                 100L * 1024 * 1024;
            long tempNeeded = required + 50L * 1024 * 1024;
            if (required > 0 && free >= 0)
            {
                long combined = sameVolume
                    ? installNeeded + tempNeeded : installNeeded;
                if (free < combined)
                    result.Errors.Add(Strings.Format("NotEnoughSpace",
                        FormatBytes(combined), FormatBytes(free)));
            }
            if (required > 0 && !sameVolume && tempFree >= 0 && tempFree < tempNeeded)
            {
                result.Errors.Add(Strings.Format("NotEnoughTempSpace",
                    FormatBytes(tempNeeded), FormatBytes(tempFree)));
            }

            // Unrelated-folder guard: no launcher exe, but anything that is
            // not ours. Even a few files matter -- the user may have picked
            // the wrong folder, and program files would be mixed into it.
            if (existed && !IsUpgrade(installDir))
            {
                var files = SafeEnumerateFiles(installDir, out bool filesIncomplete)
                    .Where(f => !IsDataPath(RelativeTo(installDir, f).Replace('\\', '/')))
                    .Where(f => !IsInstallerOwnedFile(RelativeTo(installDir, f)))
                    .ToList();
                var dirs = SafeEnumerateDirectories(installDir, out bool dirsIncomplete)
                    .Where(d => !IsDataPath(RelativeTo(installDir, d).Replace('\\', '/')))
                    .ToList();
                result.UnrelatedFileCount = files.Count + dirs.Count;
                result.UnrelatedBytes = files.Sum(f =>
                {
                    try { return new FileInfo(f).Length; }
                    catch { return 0L; }
                });
                if (result.UnrelatedFileCount > 0 || filesIncomplete || dirsIncomplete)
                {
                    result.UnrelatedFolder = true;
                    result.Warnings.Add(Strings.Format("UnrelatedFolder",
                        installDir, result.UnrelatedFileCount,
                        FormatBytes(result.UnrelatedBytes)));
                }
            }

            InstallLog.Write("Preflight " + installDir + ": ok=" + result.Ok +
                             " unrelated=" + result.UnrelatedFolder +
                             " free=" + free + " needed=" + installNeeded +
                             " tempNeeded=" + tempNeeded +
                             " sameVolume=" + sameVolume);
            return result;
        }

        /// <summary>Root-level files the installer itself creates.</summary>
        private static bool IsInstallerOwnedFile(string relative) =>
            string.Equals(relative, PayloadInfo.UninstallBatName,
                          StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, PayloadInfo.InstallLogName,
                          StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relative, PayloadInfo.ManifestName,
                          StringComparison.OrdinalIgnoreCase);

        // ---------- transaction journal ----------

        private sealed class Journal
        {
            public string InstallDir;
            public string BackupDir;
            public readonly List<string> AddedFiles = new List<string>();
            public readonly List<string> BackedUpFiles = new List<string>();
            public readonly List<string> CreatedDirs = new List<string>();
            /// <summary>Pre-existing empty folders pruned by the sweep.</summary>
            public readonly List<string> PrunedDirs = new List<string>();
            private readonly HashSet<string> _backedUpSet =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _placedSet =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public void EnsureDirectory(string dir)
            {
                if (Directory.Exists(dir)) return;
                if (File.Exists(dir))
                    throw new IOException(
                        "A file blocks the folder that should be created: " + dir);
                // Record every level before creating any of them, so a
                // half-created chain is still pruned on rollback (pruning
                // only removes folders that are empty).
                string current = dir;
                while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
                {
                    if (!CreatedDirs.Contains(current, StringComparer.OrdinalIgnoreCase))
                        CreatedDirs.Add(current);
                    current = Path.GetDirectoryName(current);
                }
                Directory.CreateDirectory(dir);
            }

            /// <summary>
            /// Refuses to write through a junction/symlink inside the
            /// install folder: the target could be anywhere on disk. The
            /// install folder itself may be a link (the user chose it).
            /// </summary>
            private void CheckNoReparseAncestors(string destination)
            {
                string relative = RelativeTo(InstallDir, destination);
                string current = InstallDir;
                string[] parts = relative.Split('\\');
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    current = Path.Combine(current, parts[i]);
                    if (Directory.Exists(current) && IsReparsePoint(current))
                        throw new InvalidOperationException(
                            "Refusing to write through a link inside the " +
                            "install folder: " + current);
                }
            }

            /// <summary>Move an existing install file into the backup area.</summary>
            public void BackupExisting(string relative)
            {
                string source = Path.Combine(InstallDir, relative);
                if (!File.Exists(source)) return;
                if (!_backedUpSet.Add(relative))
                    throw new InvalidOperationException(
                        "File was already backed up once: " + relative);
                string destination = Path.Combine(BackupDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                if (File.Exists(destination))
                    throw new InvalidOperationException(
                        "Backup slot already occupied: " + relative);
                File.Move(source, destination);
                BackedUpFiles.Add(relative);
            }

            /// <summary>Place a staged file, journaling add vs replace.</summary>
            public void PlaceFile(string stagedSource, string relative,
                                  CancellationToken cancellationToken)
            {
                if (!_placedSet.Add(relative))
                    throw new InvalidOperationException(
                        "File was already placed once: " + relative);
                string destination = Path.Combine(InstallDir, relative);
                if (Directory.Exists(destination))
                    throw new IOException(
                        "A folder blocks the file that should be placed: " +
                        destination);
                CheckNoReparseAncestors(destination);
                EnsureDirectory(Path.GetDirectoryName(destination));
                if (File.Exists(destination))
                    BackupExisting(relative);
                else if (!AddedFiles.Contains(relative, StringComparer.OrdinalIgnoreCase))
                    AddedFiles.Add(relative);
                using var source = new FileStream(stagedSource, FileMode.Open,
                                                  FileAccess.Read, FileShare.Read);
                using var target = new FileStream(destination, FileMode.CreateNew,
                                                  FileAccess.Write, FileShare.None);
                CopyStream(source, target, -1, cancellationToken);
            }

            /// <summary>
            /// Undo everything: delete added files, move backed-up files
            /// back, recreate pruned folders, delete the backup area, then
            /// prune folders we created. Returns problems encountered; when
            /// non-empty the backup folder is left in place and its path is
            /// part of the report so nothing is silently lost.
            /// </summary>
            public List<string> Rollback(IProgress<InstallProgress> progress)
            {
                var problems = new List<string>();
                int total = AddedFiles.Count + BackedUpFiles.Count;
                int done = 0;

                foreach (string relative in AddedFiles)
                {
                    try
                    {
                        string path = Path.Combine(InstallDir, relative);
                        if (File.Exists(path)) DeleteFileRobust(path);
                    }
                    catch (Exception ex) { problems.Add(relative + ": " + ex.Message); }
                    done++;
                    ReportRollback(progress, done, total, relative);
                }

                foreach (string relative in BackedUpFiles)
                {
                    try
                    {
                        string backup = Path.Combine(BackupDir, relative);
                        string destination = Path.Combine(InstallDir, relative);
                        if (!File.Exists(backup))
                        {
                            problems.Add(relative + ": backup copy is missing");
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(destination));
                        if (File.Exists(destination)) DeleteFileRobust(destination);
                        File.Move(backup, destination);
                    }
                    catch (Exception ex) { problems.Add(relative + ": " + ex.Message); }
                    done++;
                    ReportRollback(progress, done, total, relative);
                }

                foreach (string dir in PrunedDirs)
                {
                    try { Directory.CreateDirectory(dir); }
                    catch (Exception ex) { problems.Add(dir + ": " + ex.Message); }
                }

                if (problems.Count == 0)
                {
                    try { DeleteBackupTree(); }
                    catch (Exception ex) { problems.Add("backup cleanup: " + ex.Message); }
                }
                else
                {
                    InstallLog.Write("Rollback incomplete; backup kept at " + BackupDir);
                }

                // Prune last: the install folder itself only becomes empty
                // once the backup area inside it is gone.
                foreach (string dir in CreatedDirs.OrderByDescending(d => d.Length))
                {
                    try
                    {
                        if (Directory.Exists(dir) && !IsReparsePoint(dir) &&
                            !Directory.EnumerateFileSystemEntries(dir).Any())
                            Directory.Delete(dir);
                    }
                    catch { /* non-empty or locked: leave it */ }
                }
                return problems;
            }

            private static void ReportRollback(IProgress<InstallProgress> progress,
                                               int done, int total, string file)
            {
                progress?.Report(new InstallProgress
                {
                    Fraction = total > 0 ? (double)done / total : 1,
                    CurrentFile = file.Replace('\\', '/'),
                    RollingBack = true
                });
            }

            private void DeleteBackupTree()
            {
                if (!Directory.Exists(BackupDir)) return;
                foreach (string file in SafeEnumerateFiles(BackupDir, out _))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); }
                    catch { /* delete below reports it */ }
                }
                Directory.Delete(BackupDir, recursive: true);
            }

            /// <summary>
            /// Deletes the backup area. Throws on failure; the caller turns
            /// that into a warning instead of rolling back a good install.
            /// </summary>
            public void Commit() => DeleteBackupTree();
        }

        // ---------- install ----------

        public static async Task<InstallResult> InstallAsync(
            InstallOptions options, IProgress<InstallProgress> progress,
            CancellationToken cancellationToken)
        {
            string installDir = NormalizePath(options.InstallDirectory);
            var result = new InstallResult
            {
                InstalledDirectory = installDir,
                LogPath = InstallLog.LogPath
            };
            InstallLog.Write("=== Install start: mode=" + options.Mode +
                             " dir=" + installDir +
                             " desktopShortcut=" + options.CreateDesktopShortcut +
                             " migrateDataFrom=" + (options.MigrateDataFrom ?? "-"));

            // Verify before anything is extracted or written.
            result.PayloadHashVerified = VerifyPayloadHash();
            if (!result.PayloadHashVerified)
                result.Warnings.Add(Strings.Get("PayloadHashUnverified"));
            result.InstalledVersion = PayloadVersion();

            var preflight = Preflight(installDir, options.MigrateDataFrom);
            if (!preflight.Ok)
                throw new InvalidOperationException(string.Join("\n", preflight.Errors));
            if (preflight.UnrelatedFolder && !options.Force)
                throw new UnrelatedFolderException(
                    string.Join("\n", preflight.Warnings));
            if (IsLauncherRunningFrom(installDir))
                throw new LauncherRunningException(Strings.Get("RunningBody"));

            string stagingDir = Path.Combine(
                Path.GetTempPath(), "BedrockLauncherSetup-" + Guid.NewGuid().ToString("N"));
            var journal = new Journal
            {
                InstallDir = installDir,
                BackupDir = Path.Combine(installDir,
                    ".setup-backup-" + Guid.NewGuid().ToString("N"))
            };
            bool committed = false;

            try
            {
                Directory.CreateDirectory(stagingDir);
                long totalBytes = await Task.Run(
                    () => ExtractPayload(stagingDir, progress, cancellationToken),
                    cancellationToken);

                string stagedExe = Path.Combine(stagingDir, PayloadInfo.LauncherExeName);
                if (!File.Exists(stagedExe))
                    throw new InvalidDataException(
                        "The payload does not contain " + PayloadInfo.LauncherExeName + ".");
                string stagedExeHash = ComputeFileHash(stagedExe);

                // Re-check right before touching the folder: the launcher
                // may have been started while the payload was extracting.
                if (IsLauncherRunningFrom(installDir))
                    throw new LauncherRunningException(Strings.Get("RunningBody"));

                journal.EnsureDirectory(installDir);
                Directory.CreateDirectory(journal.BackupDir);

                List<string> stagedFiles = null;
                await Task.Run(() =>
                {
                    stagedFiles = CopyIntoPlace(stagingDir, journal, progress,
                                                cancellationToken);
                    if (!string.IsNullOrWhiteSpace(options.MigrateDataFrom))
                        MigrateData(options.MigrateDataFrom, journal, result,
                                    cancellationToken);
                }, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                // Post-copy verification before committing: every staged
                // file must be present at full size and the exe must hash
                // to the staged copy, otherwise roll back.
                foreach (string relative in stagedFiles)
                {
                    string installed = Path.Combine(installDir, relative);
                    long stagedLength = new FileInfo(
                        Path.Combine(stagingDir, relative)).Length;
                    if (!File.Exists(installed) ||
                        new FileInfo(installed).Length != stagedLength)
                        throw new InvalidDataException(Strings.Get("VerifyFailed"));
                }
                string installedExe = Path.Combine(installDir, PayloadInfo.LauncherExeName);
                if (ComputeFileHash(installedExe) != stagedExeHash)
                    throw new InvalidDataException(Strings.Get("VerifyFailed"));
                InstallLog.Write("Installed exe verified: " +
                                 ReadExeVersion(installDir));

                progress?.Report(new InstallProgress { Fraction = 1, CurrentFile = null });

                // Point of no return. Commit first: a backup-cleanup
                // failure after this must never roll back a good install,
                // and cancellation from here on is ignored by design.
                try { journal.Commit(); }
                catch (Exception ex)
                {
                    result.Warnings.Add(Strings.Format("BackupCleanupFailed",
                        journal.BackupDir, ex.Message));
                    InstallLog.Write("Backup cleanup failed: " + ex.Message);
                }
                committed = true;
                InstallLog.Write("=== Install committed: " + installDir +
                                 " version=" + result.InstalledVersion);

                // Finishing steps are non-transactional but never silent:
                // failures become warnings the UI shows.
                try { WriteUninstallBat(installDir); }
                catch (Exception ex)
                {
                    result.Warnings.Add(Strings.Format("UninstallBatFailed", ex.Message));
                    InstallLog.Write("uninstall.bat failed: " + ex.Message);
                }

                try { WriteManifest(installDir, stagedFiles); }
                catch (Exception ex)
                {
                    result.Warnings.Add(Strings.Format("ManifestWriteFailed", ex.Message));
                    InstallLog.Write("Manifest write failed: " + ex.Message);
                }

                CreateShortcutWithFallback(
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                        "BedrockLauncher.lnk"),
                    installDir, result);
                if (options.CreateDesktopShortcut)
                {
                    CreateShortcutWithFallback(
                        Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                            "BedrockLauncher.lnk"),
                        installDir, result);
                }

                try { RegisterUninstallEntry(installDir, totalBytes, result.InstalledVersion); }
                catch (Exception ex)
                {
                    result.Warnings.Add(Strings.Format("RegistryFailed", ex.Message));
                    InstallLog.Write("Registry entry failed: " + ex.Message);
                }

                if (InstallLog.LastError != null)
                    result.Warnings.Add(Strings.Format("LogWriteFailed",
                                                       InstallLog.LastError));
                foreach (string warning in result.Warnings)
                    InstallLog.Write("Warning: " + warning);

                string logCopyError = InstallLog.CopyInto(installDir);
                if (logCopyError != null)
                    result.Warnings.Add(Strings.Format("LogCopyFailed", logCopyError));
                return result;
            }
            catch (Exception ex)
            {
                if (committed)
                {
                    // The install itself is done; a finishing-step surprise
                    // must not turn it into a reported failure.
                    InstallLog.Write("Finishing step failed after commit: " + ex);
                    result.Warnings.Add(ex.Message);
                    return result;
                }
                bool cancelled = ex is OperationCanceledException ||
                                 cancellationToken.IsCancellationRequested;
                InstallLog.Write(cancelled
                    ? "=== Install cancelled; rolling back."
                    : "=== Install failed; rolling back. " + ex);
                var problems = journal.Rollback(progress);
                if (problems.Count > 0)
                {
                    throw new InvalidOperationException(
                        Strings.Format("RollbackIncomplete", journal.BackupDir,
                                       string.Join("\n", problems)), ex);
                }
                InstallLog.Write("Rollback complete; previous state restored.");
                if (cancelled && !(ex is LauncherRunningException))
                    throw new OperationCanceledException(
                        Strings.Get("InstallCancelled"));
                throw;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(stagingDir))
                        Directory.Delete(stagingDir, recursive: true);
                }
                catch (Exception ex)
                {
                    InstallLog.Write("Staging cleanup failed: " + stagingDir +
                                     ": " + ex.Message);
                }
            }
        }

        private static string ComputeFileHash(string path)
        {
            using var stream = new FileStream(path, FileMode.Open,
                                              FileAccess.Read, FileShare.Read);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream))
                .Replace("-", "").ToLowerInvariant();
        }

        private static void WriteManifest(string installDir, List<string> stagedFiles)
        {
            string path = Path.Combine(installDir, PayloadInfo.ManifestName);
            if (File.Exists(path))
                File.SetAttributes(path, FileAttributes.Normal);
            var lines = stagedFiles
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
            InstallLog.Write("Manifest written: " + lines.Length + " files.");
        }

        /// <summary>
        /// Extracts payload.zip into staging. Handles both layouts: files at
        /// the zip root, or one top-level folder containing the exe.
        /// data/ and uninstall.bat entries are always skipped (after path
        /// validation, so disguised variants like ./data or data./ cannot
        /// slip past). Zip-slip, absolute/drive-relative paths, alternate
        /// data streams, reserved names, trailing dots/spaces, duplicate
        /// entries and file/folder conflicts are rejected, and each entry
        /// is capped at its declared size while decompressing. Symlink
        /// entries become plain files; links are never created.
        /// </summary>
        private static long ExtractPayload(string stagingDir,
                                           IProgress<InstallProgress> progress,
                                           CancellationToken cancellationToken)
        {
            using var stream = OpenPayload()
                ?? throw new PayloadException(Strings.Get("PayloadMissing"));
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

            string stripPrefix = DetectStripPrefix(zip);
            var entries = new List<(ZipArchiveEntry Entry, string Relative)>();
            foreach (var entry in zip.Entries)
            {
                string relative = RelativePath(entry.FullName, stripPrefix);
                if (relative == null) continue; // the top folder itself
                bool isDirectory = relative.EndsWith("/", StringComparison.Ordinal);
                ValidateRelativePath(isDirectory
                    ? relative.TrimEnd('/') : relative);
                if (IsDataPath(relative)) continue;
                if (string.Equals(relative, PayloadInfo.UninstallBatName,
                                  StringComparison.OrdinalIgnoreCase))
                    continue;
                entries.Add((entry, relative));
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dirPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (entry, relative) in entries)
            {
                bool isDirectory = relative.EndsWith("/", StringComparison.Ordinal) ||
                                   string.IsNullOrEmpty(entry.Name);
                string path = relative.TrimEnd('/');
                if (!seen.Add(path))
                    throw new InvalidDataException(
                        "Duplicate payload entry: " + entry.FullName);
                string[] parts = path.Split('/');
                for (int i = 1; i < parts.Length; i++)
                {
                    string ancestor = string.Join("/", parts.Take(i));
                    if (filePaths.Contains(ancestor))
                        throw new InvalidDataException(
                            "Payload entry conflicts with a file: " + entry.FullName);
                    dirPaths.Add(ancestor);
                }
                if (isDirectory)
                {
                    if (filePaths.Contains(path))
                        throw new InvalidDataException(
                            "Payload entry conflicts with a file: " + entry.FullName);
                    dirPaths.Add(path);
                }
                else
                {
                    if (dirPaths.Contains(path))
                        throw new InvalidDataException(
                            "Payload entry conflicts with a folder: " + entry.FullName);
                    filePaths.Add(path);
                }
            }

            long total = 0;
            foreach (var (entry, _) in entries)
            {
                if (entry.Length < 0 || total > long.MaxValue - entry.Length)
                    throw new InvalidDataException("Payload is implausibly large.");
                total += entry.Length;
            }
            long done = 0;
            string stagingRoot = NormalizePath(stagingDir)
                .TrimEnd('\\') + "\\";

            foreach (var (entry, relative) in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string destination = Path.GetFullPath(
                    Path.Combine(stagingDir, relative.Replace('/', '\\')));
                if (!destination.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Payload entry escapes the install folder: " + entry.FullName);

                if (relative.EndsWith("/", StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                using (var source = entry.Open())
                using (var target = new FileStream(destination, FileMode.CreateNew,
                                                   FileAccess.Write, FileShare.None))
                {
                    long written = CopyStream(source, target, entry.Length,
                                              cancellationToken);
                    if (written != entry.Length)
                        throw new InvalidDataException(
                            "Payload entry size mismatch: " + entry.FullName);
                }

                done += entry.Length;
                progress?.Report(new InstallProgress
                {
                    Fraction = total > 0 ? (double)done / total * 0.7 : 0.7,
                    CurrentFile = relative,
                    Copying = false
                });
            }
            InstallLog.Write("Extracted " + entries.Count + " entries, " + total + " bytes.");
            return total;
        }

        private static string DetectStripPrefix(ZipArchive zip)
        {
            var names = zip.Entries
                .Select(e => e.FullName.Replace('\\', '/'))
                .ToList();
            if (names.Any(n => string.Equals(n, PayloadInfo.LauncherExeName,
                                             StringComparison.OrdinalIgnoreCase)))
                return string.Empty;

            var topFolders = names
                .Where(n => n.Contains("/"))
                .Select(n => n.Substring(0, n.IndexOf('/')))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (topFolders.Count == 1 &&
                names.Any(n => string.Equals(
                    n, topFolders[0] + "/" + PayloadInfo.LauncherExeName,
                    StringComparison.OrdinalIgnoreCase)))
                return topFolders[0] + "/";

            return string.Empty;
        }

        /// <summary>
        /// Entry name relative to the payload root, or null for the top
        /// folder entry itself. Anything outside the top folder, or with a
        /// dangerous shape, throws instead of being silently dropped: a
        /// malformed payload must not produce a partial install.
        /// </summary>
        private static string RelativePath(string entryName, string stripPrefix)
        {
            string name = entryName.Replace('\\', '/');
            if (!string.IsNullOrEmpty(stripPrefix))
            {
                if (string.Equals(name, stripPrefix, StringComparison.OrdinalIgnoreCase))
                    return null;
                if (!name.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Payload entry outside the top folder: " + entryName);
                name = name.Substring(stripPrefix.Length);
            }
            if (name.Length == 0) return null;
            return name;
        }

        private static bool IsDataPath(string relativePath)
        {
            string first = relativePath.Split('/')[0];
            return string.Equals(first, PayloadInfo.DataFolderName,
                                 StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Places staged files through the journal and moves stale files
        /// from the previous version into the backup area (not deleted, so
        /// rollback can restore them). Only files listed in the previous
        /// install manifest are swept; unknown files and the data folder
        /// are never touched. Returns the staged relative paths.
        /// </summary>
        private static List<string> CopyIntoPlace(string stagingDir, Journal journal,
                                                  IProgress<InstallProgress> progress,
                                                  CancellationToken cancellationToken)
        {
            string installDir = journal.InstallDir;
            var stagedFiles = SafeEnumerateFiles(stagingDir, out _)
                .Select(f => RelativeTo(stagingDir, f))
                .ToList();
            var stagedSet = new HashSet<string>(stagedFiles,
                                                StringComparer.OrdinalIgnoreCase);
            var manifest = ReadManifest(installDir);

            int done = 0;
            foreach (string relative in stagedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                journal.PlaceFile(Path.Combine(stagingDir, relative), relative,
                                  cancellationToken);
                done++;
                progress?.Report(new InstallProgress
                {
                    Fraction = 0.7 + (stagedFiles.Count > 0
                        ? (double)done / stagedFiles.Count * 0.25 : 0.25),
                    CurrentFile = relative.Replace('\\', '/'),
                    Copying = true
                });
            }

            int preserved = 0;
            var sweptDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string backupName = Path.GetFileName(journal.BackupDir);
            foreach (string existing in SafeEnumerateFiles(installDir, out _))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = RelativeTo(installDir, existing);
                string firstSegment = relative.Split('\\')[0];
                if (string.Equals(firstSegment, backupName,
                                  StringComparison.OrdinalIgnoreCase))
                    continue; // our own backup area for this run
                if (IsDataPath(relative.Replace('\\', '/'))) continue;
                if (IsInstallerOwnedFile(relative)) continue;
                if (stagedSet.Contains(relative)) continue;
                bool leftoverBackup = firstSegment.StartsWith(
                    ".setup-backup-", StringComparison.OrdinalIgnoreCase);
                if (leftoverBackup ||
                    (manifest != null && manifest.Contains(relative)))
                {
                    journal.BackupExisting(relative);
                    InstallLog.Write("Stale file backed up: " + relative);
                    string dir = Path.GetDirectoryName(existing);
                    while (dir != null && IsUnder(installDir, dir))
                    {
                        sweptDirs.Add(dir);
                        dir = Path.GetDirectoryName(dir);
                    }
                }
                else
                {
                    preserved++;
                }
            }
            if (preserved > 0)
                InstallLog.Write("Preserved " + preserved +
                                 " unknown file(s) in the install folder.");
            if (manifest == null)
                InstallLog.Write("No previous manifest; nothing swept.");

            // Prune only folders emptied by the sweep (journaled, so
            // rollback recreates them). Pre-existing empty folders and
            // link folders are left alone.
            foreach (string dir in sweptDirs.OrderByDescending(d => d.Length))
            {
                if (IsDataPath(RelativeTo(installDir, dir).Replace('\\', '/')))
                    continue;
                try
                {
                    if (Directory.Exists(dir) && !IsReparsePoint(dir) &&
                        !Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        Directory.Delete(dir);
                        journal.PrunedDirs.Add(dir);
                    }
                }
                catch { /* ignore */ }
            }
            return stagedFiles;
        }

        /// <summary>
        /// Copies an existing data folder (from a zip/manual install) into
        /// the install folder. Copy, never move: the source stays intact.
        /// Refuses to merge into a data folder that already holds files;
        /// that becomes a warning instead of a silent overwrite. Links in
        /// the source are skipped with a warning, never followed.
        /// </summary>
        private static void MigrateData(string sourceDataDir, Journal journal,
                                        InstallResult result,
                                        CancellationToken cancellationToken)
        {
            string source;
            try { source = ResolveMigrateSource(sourceDataDir); }
            catch (Exception ex)
            {
                result.Warnings.Add(Strings.Format("MigrateSourceMissing",
                                                   sourceDataDir));
                InstallLog.Write("Migration source invalid: " + ex.Message);
                return;
            }
            if (!Directory.Exists(source))
            {
                result.Warnings.Add(Strings.Format("MigrateSourceMissing", source));
                InstallLog.Write("Migration source missing: " + source);
                return;
            }

            string targetData = Path.Combine(journal.InstallDir,
                                             PayloadInfo.DataFolderName);
            // A source inside the install folder would have been swept or
            // would copy onto itself; a source containing the install
            // folder is just as tangled. Skip with a warning.
            if ((IsUnder(journal.InstallDir, source) &&
                 !PathsEqual(source, targetData)) ||
                IsUnder(source, journal.InstallDir))
            {
                result.Warnings.Add(Strings.Format("MigrateOverlap", source));
                InstallLog.Write("Migration skipped; source overlaps install: " +
                                 source);
                return;
            }
            if (Directory.Exists(targetData) && IsReparsePoint(targetData))
            {
                result.Warnings.Add(Strings.Format("MigrateSkippedExisting",
                                                   targetData));
                InstallLog.Write("Migration skipped; data is a link: " + targetData);
                return;
            }
            if (Directory.Exists(targetData) &&
                SafeEnumerateDirectories(targetData, out _).Any(IsReparsePoint))
            {
                result.Warnings.Add(Strings.Format("MigrateSkippedExisting",
                                                   targetData));
                InstallLog.Write("Migration skipped; data contains a link: " +
                                 targetData);
                return;
            }
            if (Directory.Exists(targetData) &&
                SafeEnumerateFiles(targetData, out _).Count > 0)
            {
                result.Warnings.Add(Strings.Format("MigrateSkippedExisting", targetData));
                InstallLog.Write("Migration skipped; data already exists at " + targetData);
                return;
            }

            int copied = 0;
            int skippedLinks = 0;
            foreach (string dir in SafeEnumerateDirectories(source, out _))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsReparsePoint(dir)) { skippedLinks++; continue; }
                string relative = Path.Combine(PayloadInfo.DataFolderName,
                                               RelativeTo(source, dir));
                journal.EnsureDirectory(Path.Combine(journal.InstallDir, relative));
            }
            bool incomplete;
            foreach (string file in SafeEnumerateFiles(source, out incomplete))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsReparsePoint(file)) { skippedLinks++; continue; }
                string relative = Path.Combine(PayloadInfo.DataFolderName,
                                               RelativeTo(source, file));
                journal.PlaceFile(file, relative, cancellationToken);
                copied++;
            }
            if (skippedLinks > 0)
                result.Warnings.Add(Strings.Format("MigrateReparseSkipped",
                                                   skippedLinks));
            if (incomplete)
                result.Warnings.Add(Strings.Format("MigrateSourceMissing",
                    source + " (partly unreadable)"));
            InstallLog.Write("Migrated " + copied + " data files from " + source);
        }

        // ---------- shortcuts ----------

        /// <summary>
        /// Creates a .lnk via WScript.Shell late binding. On failure the
        /// error is logged, surfaced as a warning, and a .url fallback is
        /// written next to where the shortcut would have been.
        /// </summary>
        private static void CreateShortcutWithFallback(string shortcutPath,
                                                       string installDir,
                                                       InstallResult result)
        {
            // An empty special-folder path would otherwise drop the
            // shortcut into the current working directory.
            string shortcutDir = Path.GetDirectoryName(shortcutPath);
            if (string.IsNullOrWhiteSpace(shortcutDir) ||
                !Path.IsPathRooted(shortcutDir))
            {
                result.Warnings.Add(Strings.Format("ShortcutFailed",
                    shortcutPath, "special folder not found"));
                InstallLog.Write("Shortcut skipped, no folder for: " + shortcutPath);
                return;
            }
            try
            {
                Directory.CreateDirectory(shortcutDir);
                CreateShortcut(shortcutPath, installDir);
                InstallLog.Write("Shortcut created: " + shortcutPath);
            }
            catch (Exception ex)
            {
                InstallLog.Write("Shortcut failed (" + shortcutPath + "): " + ex.Message);
                string fallback = Path.ChangeExtension(shortcutPath, ".url");
                try
                {
                    string exe = Path.Combine(installDir, PayloadInfo.LauncherExeName);
                    // Percent-encoded file URI + UTF-8 so non-ASCII user
                    // names and spaces survive (ASCII would mangle them).
                    File.WriteAllText(fallback,
                        "[InternetShortcut]\r\nURL=" + new Uri(exe).AbsoluteUri +
                        "\r\nIconFile=" + exe +
                        "\r\nIconIndex=0\r\n", new UTF8Encoding(false));
                    result.Warnings.Add(Strings.Format("ShortcutFallback",
                        shortcutPath, ex.Message, fallback));
                }
                catch (Exception fallbackEx)
                {
                    result.Warnings.Add(Strings.Format("ShortcutFailed",
                        shortcutPath, ex.Message + " / " + fallbackEx.Message));
                }
            }
        }

        private static void CreateShortcut(string shortcutPath, string installDir)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell")
                ?? throw new InvalidOperationException("WScript.Shell is not available.");
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic shortcut = null;
            try
            {
                shortcut = shell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = Path.Combine(installDir, PayloadInfo.LauncherExeName);
                shortcut.WorkingDirectory = installDir;
                shortcut.IconLocation = Path.Combine(installDir, PayloadInfo.LauncherExeName) + ",0";
                shortcut.Description = "Minecraft Bedrock Launcher";
                shortcut.Save();
            }
            finally
            {
                if (shortcut != null) Marshal.ReleaseComObject(shortcut);
                Marshal.ReleaseComObject(shell);
            }
        }

        /// <summary>Target of an existing .lnk, or null when unreadable.</summary>
        private static string ReadShortcutTarget(string shortcutPath)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return null;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic shortcut = null;
                try
                {
                    shortcut = shell.CreateShortcut(shortcutPath);
                    return shortcut.TargetPath as string;
                }
                finally
                {
                    if (shortcut != null) Marshal.ReleaseComObject(shortcut);
                    Marshal.ReleaseComObject(shell);
                }
            }
            catch { return null; }
        }

        private static void RegisterUninstallEntry(string installDir, long payloadBytes,
                                                   string version)
        {
            using var key = Registry.CurrentUser.CreateSubKey(PayloadInfo.UninstallRegistryKey);
            if (key == null)
                throw new InvalidOperationException("Could not create the uninstall registry entry.");
            key.SetValue("DisplayName", PayloadInfo.ProductName);
            key.SetValue("DisplayVersion", version ?? PayloadInfo.PayloadVersion);
            key.SetValue("Publisher", PayloadInfo.Publisher);
            key.SetValue("InstallLocation", installDir);
            key.SetValue("UninstallString",
                "\"" + Path.Combine(installDir, PayloadInfo.UninstallBatName) + "\"");
            key.SetValue("QuietUninstallString",
                "\"" + Path.Combine(installDir, PayloadInfo.UninstallBatName) + "\" /S");
            key.SetValue("DisplayIcon",
                "\"" + Path.Combine(installDir, PayloadInfo.LauncherExeName) + "\",0");
            if (payloadBytes > 0)
                key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, payloadBytes / 1024),
                             RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        }

        // ---------- uninstall ----------

        /// <summary>
        /// Writes uninstall.bat (ASCII only, CRLF). Safety properties:
        /// refuses to run from a drive/share root or a folder without
        /// BedrockLauncher.exe (so a copied bat cannot wipe an unrelated
        /// folder); deletes only manifest-listed files plus known installer
        /// files when a manifest exists; checks the running state by exact
        /// path; only removes shortcuts/registry/task that point at this
        /// install; defaults to keeping data even if the prompt fails;
        /// verifies what remains and exits non-zero when something does;
        /// delayed self/folder deletion carries a per-install marker so a
        /// quick reinstall in the same folder is not deleted by the old
        /// uninstaller. Supports /S (quiet, keeps data unless /RemoveData
        /// is also given) for QuietUninstallString.
        ///
        /// A separate uninstaller exe was considered and rejected: the setup
        /// exe embeds the payload, so copying it into the install folder
        /// would double disk usage for a rare operation. The maintenance
        /// page in this installer (upgrade / repair / uninstall) covers the
        /// GUI path; the bat covers the registry path.
        /// </summary>
        private static void WriteUninstallBat(string installDir)
        {
            string marker = "BedrockLauncherUninstall-" +
                            Guid.NewGuid().ToString("N");
            string[] lines =
            {
                "@echo off",
                "setlocal",
                "rem " + marker,
                "title Uninstall BedrockLauncher",
                "set \"LOG=%TEMP%\\BedrockLauncher-uninstall.log\"",
                "echo [%DATE% %TIME%] Uninstall started from %~dp0 >> \"%LOG%\"",
                "set \"BLDIR=%~dp0\"",
                "set QUIET=0",
                "set KEEP=1",
                "set EXITCODE=0",
                ":parseargs",
                "if \"%~1\"==\"\" goto argsdone",
                "if /I \"%~1\"==\"/S\" set QUIET=1",
                "if /I \"%~1\"==\"/silent\" set QUIET=1",
                "if /I \"%~1\"==\"/RemoveData\" set KEEP=0",
                "if /I \"%~1\"==\"/KeepData\" set KEEP=1",
                "shift",
                "goto parseargs",
                ":argsdone",
                "if /I \"%~dp0\"==\"%~d0\\\" goto guardfail",
                "if not exist \"%~dp0BedrockLauncher.exe\" goto noexe",
                "call :checkrunning",
                "if errorlevel 1 goto running",
                "if \"%QUIET%\"==\"1\" goto proceed",
                "echo BedrockLauncher uninstaller",
                "echo.",
                "choice /C YN /M \"Keep your data folder (worlds and settings)\"",
                "if errorlevel 2 if not errorlevel 3 set KEEP=0",
                ":proceed",
                "call :checkrunning",
                "if errorlevel 1 goto running",
                "schtasks /Query /TN \"BedrockLauncher AutoUpdate\" /XML > \"%TEMP%\\BedrockLauncher-task.xml\" 2>nul",
                "if errorlevel 1 goto taskdone",
                "findstr /I /L /C:\"%BLDIR%\" \"%TEMP%\\BedrockLauncher-task.xml\" >nul 2>&1",
                "if not errorlevel 1 goto taskdelete",
                "echo Note: auto-update task points elsewhere, kept. >> \"%LOG%\"",
                "goto taskdone",
                ":taskdelete",
                "schtasks /Delete /TN \"BedrockLauncher AutoUpdate\" /F >nul 2>&1",
                "if not errorlevel 1 goto taskdone",
                "echo Note: auto-update task could not be deleted. Remove \"BedrockLauncher AutoUpdate\" in Task Scheduler if it remains. >> \"%LOG%\"",
                "if \"%QUIET%\"==\"0\" echo Note: the auto-update task could not be deleted. If it remains, remove \"BedrockLauncher AutoUpdate\" in Task Scheduler.",
                "set EXITCODE=1",
                ":taskdone",
                "del /f /q \"%TEMP%\\BedrockLauncher-task.xml\" >nul 2>&1",
                "set \"DESKTOP=%USERPROFILE%\\Desktop\"",
                "for /f \"tokens=2*\" %%A in ('reg query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\User Shell Folders\" /v Desktop 2^>nul') do set \"DESKTOP=%%B\"",
                "call set \"DESKTOP=%DESKTOP%\"",
                "set \"PROGRAMS=%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\"",
                "for /f \"tokens=2*\" %%A in ('reg query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\User Shell Folders\" /v Programs 2^>nul') do set \"PROGRAMS=%%B\"",
                "call set \"PROGRAMS=%PROGRAMS%\"",
                "call :delshortcut \"%PROGRAMS%\\BedrockLauncher.lnk\"",
                "call :delshortcut \"%PROGRAMS%\\BedrockLauncher.url\"",
                "call :delshortcut \"%DESKTOP%\\BedrockLauncher.lnk\"",
                "call :delshortcut \"%DESKTOP%\\BedrockLauncher.url\"",
                "set \"REGLOC=\"",
                "for /f \"tokens=2*\" %%A in ('reg query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BedrockLauncher\" /v InstallLocation 2^>nul') do set \"REGLOC=%%B\"",
                "if \"%REGLOC%\"==\"\" goto regdone",
                "call set \"REGLOC=%REGLOC%\"",
                "set \"HERE=%~dp0\"",
                "if \"%HERE:~-1%\"==\"\\\" set \"HERE=%HERE:~0,-1%\"",
                "if \"%REGLOC:~-1%\"==\"\\\" set \"REGLOC=%REGLOC:~0,-1%\"",
                "if /I not \"%REGLOC%\"==\"%HERE%\" goto regother",
                "reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BedrockLauncher\" /f >nul 2>&1",
                "if not errorlevel 1 goto regdone",
                "echo Note: uninstall registry entry could not be deleted. >> \"%LOG%\"",
                "if \"%QUIET%\"==\"0\" echo Note: the uninstall registry entry could not be deleted.",
                "set EXITCODE=1",
                "goto regdone",
                ":regother",
                "echo Note: registry entry points to %REGLOC%, kept. >> \"%LOG%\"",
                ":regdone",
                "set MODE=legacy",
                "if exist \"%~dp0" + PayloadInfo.ManifestName + "\" goto manifestmode",
                "if \"%KEEP%\"==\"1\" goto legacykeep",
                "echo Removing BedrockLauncher and its data...",
                "cd /d \"%TEMP%\"",
                "start \"\" /min cmd /c \"for /L %%I in (1,1,6) do (ping -n 2 127.0.0.1 >nul & findstr /C:\\\"" + marker + "\\\" \\\"%~dp0uninstall.bat\\\" >nul 2>&1 & if errorlevel 1 exit & rmdir /s /q \\\"%~dp0\\\" 2>nul & if not exist \\\"%~dp0\\\" exit) & echo Could not fully delete %~dp0 - some files may be locked. Delete the folder manually. & if \\\"%QUIET%\\\"==\\\"0\\\" pause\"",
                "echo Done. Removal finishes in the background; a message appears if anything remains.",
                "echo Log: %LOG%",
                "if \"%QUIET%\"==\"0\" ping -n 3 127.0.0.1 >nul",
                "exit /b %EXITCODE%",
                ":legacykeep",
                "echo Removing BedrockLauncher (keeping the data folder)...",
                "for /d %%D in (\"%~dp0.setup-backup-*\") do rmdir /s /q \"%%D\"",
                "for /d %%D in (\"%~dp0*\") do if /I not \"%%~nxD\"==\"data\" rmdir /s /q \"%%D\"",
                "for %%F in (\"%~dp0*\") do if /I not \"%%~nxF\"==\"uninstall.bat\" del /f /q \"%%F\"",
                "goto verify",
                ":manifestmode",
                "set MODE=manifest",
                "echo Removing BedrockLauncher...",
                "for /f \"usebackq delims=\" %%F in (\"%~dp0" + PayloadInfo.ManifestName + "\") do call :delfile \"%%F\"",
                "for /d %%D in (\"%~dp0.setup-backup-*\") do rmdir /s /q \"%%D\"",
                "del /f /q \"%~dp0install.log\" >nul 2>&1",
                "del /f /q \"%~dp0" + PayloadInfo.ManifestName + "\" >nul 2>&1",
                "if \"%KEEP%\"==\"0\" rmdir /s /q \"%~dp0data\"",
                "if \"%KEEP%\"==\"0\" if exist \"%~dp0data\" set EXITCODE=1",
                "for /f \"delims=\" %%D in ('dir /ad /b /s \"%~dp0\" 2^>nul ^| sort /r') do call :prunedir \"%%D\"",
                ":verify",
                "set REMAIN=0",
                "for %%F in (\"%~dp0*\") do if /I not \"%%~nxF\"==\"uninstall.bat\" set REMAIN=1",
                "for /d %%D in (\"%~dp0*\") do call :checkremain \"%%~nxD\"",
                "if \"%REMAIN%\"==\"0\" goto verifyok",
                "echo Some files remain in %~dp0 (your own files are kept on purpose; locked program files may also remain).",
                "echo [%DATE% %TIME%] Files remain in %~dp0 >> \"%LOG%\"",
                "if \"%MODE%\"==\"legacy\" set EXITCODE=1",
                ":verifyok",
                "if \"%KEEP%\"==\"0\" goto removedata-note",
                "echo Done. Your worlds and settings are still in:",
                "echo   %~dp0data",
                "echo [%DATE% %TIME%] Kept data at %~dp0data >> \"%LOG%\"",
                "if \"%QUIET%\"==\"1\" goto selfdel",
                "echo Delete that folder yourself if you no longer need it.",
                "choice /C YN /M \"Open the folder that contains your data\"",
                "if errorlevel 2 goto selfdel",
                "start \"\" explorer.exe \"%~dp0\"",
                "goto selfdel",
                ":removedata-note",
                "echo Done.",
                ":selfdel",
                "start \"\" /min cmd /c \"ping -n 2 127.0.0.1 >nul & findstr /C:\\\"" + marker + "\\\" \\\"%~f0\\\" >nul 2>&1 & if not errorlevel 1 del /f /q \\\"%~f0\\\"\"",
                "exit /b %EXITCODE%",
                ":guardfail",
                "echo Refusing to uninstall from a drive or share root: %~dp0",
                "echo [%DATE% %TIME%] Aborted: root folder >> \"%LOG%\"",
                "if \"%QUIET%\"==\"0\" pause",
                "exit /b 1",
                ":noexe",
                "echo BedrockLauncher.exe was not found in %~dp0, so this folder does not look like a BedrockLauncher install. Nothing was deleted.",
                "echo [%DATE% %TIME%] Aborted: no exe in %~dp0 >> \"%LOG%\"",
                "if \"%QUIET%\"==\"0\" pause",
                "exit /b 1",
                ":running",
                "echo BedrockLauncher is still running from this folder.",
                "echo Close the launcher first, then run this uninstaller again.",
                "echo [%DATE% %TIME%] Aborted: launcher running >> \"%LOG%\"",
                "if \"%QUIET%\"==\"0\" pause",
                "exit /b 1",
                ":checkrunning",
                "powershell -NoProfile -NonInteractive -Command \"if (Get-Process -Name BedrockLauncher,BedrockLauncher.AutoUpdater -ErrorAction SilentlyContinue | Where-Object { -not $_.Path -or $_.Path.StartsWith($env:BLDIR, [StringComparison]::OrdinalIgnoreCase) }) { exit 1 } else { exit 0 }\" >nul 2>&1",
                "set RC=%ERRORLEVEL%",
                "if %RC% GEQ 2 goto checkfallback",
                "exit /b %RC%",
                ":checkfallback",
                "tasklist /FI \"IMAGENAME eq BedrockLauncher.exe\" 2>nul | find /I \"BedrockLauncher.exe\" >nul",
                "exit /b %ERRORLEVEL%",
                ":delshortcut",
                "if not exist \"%~1\" goto :eof",
                "set \"SC=%~1\"",
                "if /I \"%~x1\"==\".url\" goto delurl",
                "powershell -NoProfile -NonInteractive -Command \"$s=(New-Object -ComObject WScript.Shell).CreateShortcut($env:SC); if (-not $s.TargetPath) { exit 2 }; if ($s.TargetPath.StartsWith($env:BLDIR, [StringComparison]::OrdinalIgnoreCase)) { exit 0 } else { exit 1 }\" >nul 2>&1",
                "if errorlevel 1 if not errorlevel 2 goto shortcutother",
                "goto shortcutdelete",
                ":delurl",
                "findstr /I /L /C:\"IconFile=%BLDIR%\" \"%~1\" >nul 2>&1",
                "if errorlevel 1 goto shortcutother",
                ":shortcutdelete",
                "del /f /q \"%~1\" >nul 2>&1",
                "if not exist \"%~1\" goto :eof",
                "echo Note: shortcut could not be deleted: %~1 >> \"%LOG%\"",
                "if \"%QUIET%\"==\"0\" echo Note: shortcut could not be deleted: %~1",
                "set EXITCODE=1",
                "goto :eof",
                ":shortcutother",
                "echo Note: shortcut points elsewhere, kept: %~1 >> \"%LOG%\"",
                "goto :eof",
                ":delfile",
                "set \"REL=%~1\"",
                "if \"%REL%\"==\"\" goto :eof",
                "if not \"%REL%\"==\"%REL:..=%\" goto :eof",
                "if \"%REL:~0,1%\"==\"\\\" goto :eof",
                "if not \"%REL%\"==\"%REL::=%\" goto :eof",
                "del /f /q \"%~dp0%REL%\" >nul 2>&1",
                "if not exist \"%~dp0%REL%\" goto :eof",
                "echo Note: could not delete %REL% >> \"%LOG%\"",
                "set EXITCODE=1",
                "goto :eof",
                ":prunedir",
                "set \"P=%~1\"",
                "if not \"%P%\"==\"%P:\\data\\=%\" goto :eof",
                "if /I \"%~nx1\"==\"data\" goto :eof",
                "rmdir \"%P%\" 2>nul",
                "goto :eof",
                ":checkremain",
                "if \"%KEEP%\"==\"1\" if /I \"%~1\"==\"data\" goto :eof",
                "set REMAIN=1",
                "goto :eof",
            };
            string content = string.Join("\r\n", lines) + "\r\n";
            string path = Path.Combine(installDir, PayloadInfo.UninstallBatName);
            if (File.Exists(path))
                File.SetAttributes(path, FileAttributes.Normal);
            File.WriteAllText(path, content, Encoding.ASCII);
        }


        /// <summary>
        /// GUI/silent uninstall. The setup exe does not live in the install
        /// folder, so files can be deleted directly and verified, instead
        /// of the bat's delayed deletion.
        ///
        /// Safety: refuses dangerous locations; when the folder holds no
        /// launcher exe, only known installer files are removed and
        /// everything else is kept (with a warning); when a manifest
        /// exists, only manifest files plus known installer files (and
        /// data, when not keeping it) are deleted, so unknown user files
        /// survive. Shortcuts, the registry entry and the auto-update task
        /// are only removed when they point at this install. Links inside
        /// the folder are deleted as links, never followed. Once deletion
        /// starts it is not cancellable -- a half-uninstalled state with a
        /// "restored" message would be worse than finishing.
        /// </summary>
        public static async Task<List<string>> UninstallAsync(
            string installDir, bool keepData,
            IProgress<InstallProgress> progress, CancellationToken cancellationToken)
        {
            var warnings = new List<string>();
            installDir = NormalizePath(installDir);
            InstallLog.Write("=== Uninstall start: " + installDir + " keepData=" + keepData);

            if (IsDangerousInstallDirectory(installDir))
                throw new InvalidOperationException(
                    Strings.Format("UninstallNotInstall", installDir));
            if (IsLauncherRunningFrom(installDir))
                throw new LauncherRunningException(Strings.Get("RunningBody"));
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Run(() =>
            {
                DeleteAutoUpdateTask(installDir, warnings);
                DeleteShortcuts(installDir, warnings);
                DeleteRegistryEntry(installDir, warnings);

                if (!Directory.Exists(installDir)) return;

                bool hasExe = IsUpgrade(installDir);
                var manifest = ReadManifest(installDir);
                if (!hasExe)
                    warnings.Add(Strings.Format("UninstallKnownOnly", installDir));

                var files = SafeEnumerateFiles(installDir, out bool incomplete);
                var toDelete = new List<string>();
                foreach (string file in files)
                {
                    string relative = RelativeTo(installDir, file);
                    bool isData = IsDataPath(relative.Replace('\\', '/'));
                    if (isData)
                    {
                        if (!keepData) toDelete.Add(file);
                        continue;
                    }
                    if (relative.Split('\\')[0].StartsWith(
                            ".setup-backup-", StringComparison.OrdinalIgnoreCase))
                    {
                        toDelete.Add(file);
                    }
                    else if (!hasExe)
                    {
                        if (IsInstallerOwnedFile(relative)) toDelete.Add(file);
                    }
                    else if (manifest != null)
                    {
                        if (manifest.Contains(relative) ||
                            IsInstallerOwnedFile(relative))
                            toDelete.Add(file);
                    }
                    else
                    {
                        toDelete.Add(file); // pre-manifest install: legacy sweep
                    }
                }
                if (incomplete)
                    warnings.Add(Strings.Format("UninstallRemains", installDir));

                var deletedDirs = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                int done = 0;
                foreach (string file in toDelete)
                {
                    try
                    {
                        DeleteFileRobust(file);
                        string dir = Path.GetDirectoryName(file);
                        while (dir != null && IsUnder(installDir, dir))
                        {
                            deletedDirs.Add(dir);
                            dir = Path.GetDirectoryName(dir);
                        }
                    }
                    catch (Exception ex)
                    {
                        warnings.Add(file + ": " + ex.Message);
                    }
                    done++;
                    progress?.Report(new InstallProgress
                    {
                        Fraction = toDelete.Count > 0
                            ? (double)done / toDelete.Count : 1,
                        CurrentFile = RelativeTo(installDir, file).Replace('\\', '/'),
                        Copying = true
                    });
                }

                // Prune folders emptied by the deletion, plus link folders
                // themselves (deleting a junction removes the link, not
                // its target). Unknown empty folders are kept in manifest
                // mode; legacy mode prunes everything empty.
                foreach (string dir in SafeEnumerateDirectories(installDir, out _)
                             .OrderByDescending(d => d.Length))
                {
                    string relative = RelativeTo(installDir, dir);
                    bool isData = IsDataPath(relative.Replace('\\', '/'));
                    if (keepData && isData) continue;
                    try
                    {
                        if (IsReparsePoint(dir))
                        {
                            if (hasExe && (manifest == null ||
                                           deletedDirs.Contains(dir) || isData))
                                Directory.Delete(dir, recursive: false);
                            continue;
                        }
                        bool candidate = manifest == null && hasExe ||
                                         deletedDirs.Contains(dir) ||
                                         (!keepData && isData);
                        if (candidate && Directory.Exists(dir) &&
                            !Directory.EnumerateFileSystemEntries(dir).Any())
                            Directory.Delete(dir);
                    }
                    catch { /* reported via remaining check below */ }
                }

                if (!keepData)
                {
                    try
                    {
                        if (Directory.Exists(installDir) &&
                            !Directory.EnumerateFileSystemEntries(installDir).Any())
                            Directory.Delete(installDir);
                    }
                    catch { /* below */ }
                }

                if (Directory.Exists(installDir))
                {
                    var remaining = SafeEnumerateFiles(installDir, out _)
                        .Where(f => !keepData ||
                                    !IsDataPath(RelativeTo(installDir, f)
                                                    .Replace('\\', '/')))
                        .ToList();
                    // In manifest/known-only mode, remaining unknown files
                    // were preserved on purpose; only warn when program
                    // files we meant to delete are still there, or in
                    // legacy mode where everything should be gone.
                    bool programRemains = remaining.Any(f =>
                    {
                        string relative = RelativeTo(installDir, f);
                        return IsInstallerOwnedFile(relative) ||
                               (manifest != null && manifest.Contains(relative)) ||
                               (manifest == null && hasExe) ||
                               (!keepData && IsDataPath(
                                   relative.Replace('\\', '/')));
                    });
                    if (programRemains)
                        warnings.Add(Strings.Format("UninstallRemains", installDir));
                    else if (remaining.Count > 0)
                        InstallLog.Write("Preserved " + remaining.Count +
                                         " unknown file(s) in " + installDir);
                }
            });

            InstallLog.Write("=== Uninstall finished with " + warnings.Count + " warnings.");
            foreach (string warning in warnings)
                InstallLog.Write("Warning: " + warning);
            return warnings;
        }

        private static (int ExitCode, string Output) RunProcessCapture(
            string fileName, string arguments, int timeoutMs)
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { /* already gone */ }
                throw new TimeoutException(fileName + " timed out.");
            }
            string output = stdout.GetAwaiter().GetResult() +
                            stderr.GetAwaiter().GetResult();
            return (proc.ExitCode, output);
        }

        private static void DeleteAutoUpdateTask(string installDir,
                                                 List<string> warnings)
        {
            try
            {
                var (queryCode, xml) = RunProcessCapture("schtasks.exe",
                    "/Query /TN \"" + PayloadInfo.AutoUpdateTaskName + "\" /XML",
                    15000);
                if (queryCode != 0)
                {
                    InstallLog.Write("Auto-update task not present.");
                    return;
                }
                string expandedXml = Environment.ExpandEnvironmentVariables(xml);
                if (expandedXml.IndexOf(installDir,
                                        StringComparison.OrdinalIgnoreCase) < 0)
                {
                    warnings.Add(Strings.Get("TaskKeptOther"));
                    InstallLog.Write("Auto-update task points elsewhere; kept.");
                    return;
                }
                var (deleteCode, _) = RunProcessCapture("schtasks.exe",
                    "/Delete /TN \"" + PayloadInfo.AutoUpdateTaskName + "\" /F",
                    15000);
                if (deleteCode != 0)
                    warnings.Add(Strings.Get("TaskDeleteFailed"));
            }
            catch (Exception ex)
            {
                warnings.Add(Strings.Format("TaskDeleteError", ex.Message));
            }
        }

        private static void DeleteShortcuts(string installDir,
                                            List<string> warnings)
        {
            foreach (string shortcut in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                             "BedrockLauncher.lnk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                             "BedrockLauncher.url"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                             "BedrockLauncher.lnk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                             "BedrockLauncher.url")
            })
            {
                if (string.IsNullOrWhiteSpace(Path.GetDirectoryName(shortcut)) ||
                    !File.Exists(shortcut))
                    continue;
                try
                {
                    bool ours;
                    if (shortcut.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    {
                        string text = File.ReadAllText(shortcut);
                        ours = text.IndexOf("IconFile=" + installDir,
                                            StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    else
                    {
                        string target = ReadShortcutTarget(shortcut);
                        ours = target == null ||
                               (Path.IsPathRooted(target) &&
                                (PathsEqual(Path.GetDirectoryName(target) ?? "",
                                            installDir) ||
                                 IsUnder(installDir, target)));
                    }
                    if (!ours)
                    {
                        warnings.Add(Strings.Format("ShortcutKeptOther", shortcut));
                        continue;
                    }
                    DeleteFileRobust(shortcut);
                }
                catch (Exception ex)
                {
                    warnings.Add(Strings.Format("ShortcutDeleteFailed",
                                                shortcut, ex.Message));
                }
            }
        }

        private static void DeleteRegistryEntry(string installDir,
                                                List<string> warnings)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                           PayloadInfo.UninstallRegistryKey))
                {
                    if (key == null) return;
                    string location = key.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(location))
                    {
                        string expanded = Environment.ExpandEnvironmentVariables(
                            location.Trim().Trim('"'));
                        if (Path.IsPathRooted(expanded) &&
                            !PathsEqual(expanded, installDir))
                        {
                            warnings.Add(Strings.Get("RegistryKeptOther"));
                            return;
                        }
                    }
                }
                Registry.CurrentUser.DeleteSubKeyTree(
                    PayloadInfo.UninstallRegistryKey, throwOnMissingSubKey: false);
            }
            catch (Exception ex)
            {
                warnings.Add(Strings.Format("RegistryFailed", ex.Message));
            }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "-";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return value.ToString(unit == 0 ? "0" : "0.0") + " " + units[unit];
        }
    }
}
