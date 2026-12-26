using System;
using System.IO;
using System.Text;

namespace BedrockLauncher.Installer
{
    /// <summary>
    /// Append-only install log. Always written under %TEMP% first (so it
    /// exists even when the install folder is unwritable or rolled back),
    /// and copied into the install folder as install.log on success.
    /// Logging failures never break the install, but they are remembered
    /// and surfaced in the result instead of being swallowed.
    /// </summary>
    internal static class InstallLog
    {
        private static readonly object Gate = new object();
        private static string _path;
        private static string _lastError;

        public static string LogPath
        {
            get
            {
                lock (Gate)
                {
                    if (_path == null)
                    {
                        // PID included: two installers started in the same
                        // second must not interleave into one file.
                        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                        _path = Path.Combine(Path.GetTempPath(),
                            "BedrockLauncherSetup-" + stamp + "-" +
                            System.Diagnostics.Process.GetCurrentProcess().Id + ".log");
                    }
                    return _path;
                }
            }
        }

        public static string LastError
        {
            get { lock (Gate) return _lastError; }
        }

        /// <summary>Redirect the log (silent mode /Log=path).</summary>
        public static void SetPath(string path)
        {
            lock (Gate) _path = path;
        }

        /// <summary>
        /// Validates a /Log path by actually appending to it (creating the
        /// parent folder if needed) before adopting it, so a bad path is
        /// reported up front instead of silently losing the whole log.
        /// Returns null on success, an error message otherwise; the previous
        /// log path stays in effect on failure.
        /// </summary>
        public static string TrySetPath(string path)
        {
            try
            {
                string full = Path.GetFullPath(
                    Environment.ExpandEnvironmentVariables((path ?? "").Trim().Trim('"')));
                if (Directory.Exists(full))
                    return "Log path is a folder: " + full;
                string parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                File.AppendAllText(full, "", Encoding.UTF8);
                lock (Gate) _path = full;
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public static void Write(string message)
        {
            lock (Gate)
            {
                try
                {
                    string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " +
                                  message + Environment.NewLine;
                    File.AppendAllText(LogPath, line, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                }
            }
        }

        public static void Write(string format, params object[] args)
        {
            string message;
            try { message = string.Format(format, args); }
            catch { message = format; }
            Write(message);
        }

        /// <summary>
        /// Copies the temp log into the install folder. Returns an error
        /// message on failure, null on success.
        /// </summary>
        public static string CopyInto(string installDir)
        {
            try
            {
                string destination = Path.Combine(installDir, PayloadInfo.InstallLogName);
                if (string.Equals(Path.GetFullPath(LogPath),
                                  Path.GetFullPath(destination),
                                  StringComparison.OrdinalIgnoreCase))
                    return null; // /Log already pointed at the destination
                if (File.Exists(destination))
                    File.SetAttributes(destination, FileAttributes.Normal);
                File.Copy(LogPath, destination, overwrite: true);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}
