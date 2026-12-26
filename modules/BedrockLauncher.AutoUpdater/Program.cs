using BedrockLauncher.Core;
using Newtonsoft.Json;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BedrockLauncher.AutoUpdater
{
    /// <summary>
    /// Standalone BedrockLauncher updater. It lives in data/autoupdate so it
    /// survives launcher updates: applying an upstream release replaces the
    /// launcher itself, but this updater (and its scheduled task) keeps
    /// checking for and installing future releases.
    ///
    /// Modes:
    ///   --check      exit 10 when an update is available, 0 otherwise
    ///   --scheduled  install a newer release if the launcher is not running
    ///   --apply      install a newer release (optionally --wait-pid/--relaunch)
    ///   --force      install the latest release even if it is not newer
    ///
    /// The installed build is a local fork: an upstream release replaces
    /// it wholesale and its added features disappear. Scheduled/apply
    /// installs therefore require the consent marker the launcher writes
    /// after the user explicitly confirms (fork-replace-consent.json);
    /// without it the update is skipped and the user is notified once
    /// per version. --force is an explicit manual command and bypasses
    /// the marker.
    /// </summary>
    internal static class Program
    {
        // per_page=100: with only 10 entries a run of prereleases could push
        // the newest stable release out of the window entirely.
        private const string ReleasesApiUrl = "https://api.github.com/repos/BedrockLauncher/BedrockLauncher/releases?per_page=100";
        private const string LauncherExeName = "BedrockLauncher.exe";
        private const long MaxZipBytes = 2L * 1024 * 1024 * 1024;
        private const long MaxExtractedBytes = 4L * 1024 * 1024 * 1024;

        /// <summary>Set on the relaunched launcher after a failed/no-op update
        /// so its startup check does not immediately retry and loop.</summary>
        internal const string SkipAutoUpdateOnceEnv = "BEDROCKLAUNCHER_SKIP_AUTOUPDATE_ONCE";

        private static string _installDir;
        private static string _autoUpdateDir;
        private static string _logPath;
        private static ProgressForm _form;
        private static bool _launcherLaunched;
        private static readonly object LogLock = new object();

        private static readonly bool IsJapanese =
            System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "ja";

        /// <summary>Japanese UI text on Japanese Windows, English otherwise.</summary>
        private static string L(string english, string japanese) => IsJapanese ? japanese : english;

        [STAThread]
        private static int Main(string[] args)
        {
            var options = Options.Parse(args);
            _installDir = ResolveInstallDirectory(options.InstallDir);
            _autoUpdateDir = Path.Combine(_installDir, AutoUpdatePlanner.DataFolderName, "autoupdate");
            _logPath = Path.Combine(_autoUpdateDir, "autoupdate.log");

            bool showUi = options.Mode == "apply" || options.Mode == "force";
            if (showUi)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                _form = new ProgressForm();
            }

            int exitCode = 1;
            var work = Task.Run(async () =>
            {
                try
                {
                    exitCode = await RunAsync(options);
                }
                catch (Exception ex)
                {
                    // RunAsync handles its own errors; this is a last resort so
                    // the progress window can never hang on a faulted task.
                    try { Log("Updater failed unexpectedly: " + ex); } catch { }
                    exitCode = 1;
                }
                finally
                {
                    CloseProgressForm();
                }
            });

            try
            {
                if (_form != null)
                    Application.Run(_form);
                work.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                try { Log("Updater failed unexpectedly: " + ex); } catch { }
                exitCode = 1;
            }

            return exitCode;
        }

        private static void CloseProgressForm()
        {
            ProgressForm form = _form;
            if (form == null) return;
            try
            {
                if (form.IsDisposed) return;
                if (form.InvokeRequired)
                    form.BeginInvoke(new Action(() => { form.AllowClose = true; form.Close(); }));
                else
                {
                    form.AllowClose = true;
                    form.Close();
                }
            }
            catch { /* window already gone */ }
        }

        /// <summary>Trims trailing separators without turning a drive root
        /// ("C:\\") into a drive-relative path ("C:").</summary>
        private static string NormalizeDirectory(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full) ?? string.Empty;
            string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }

        private static string ResolveInstallDirectory(string explicitDir)
        {
            if (!string.IsNullOrWhiteSpace(explicitDir))
                return NormalizeDirectory(explicitDir);

            // Installed layout: <install>/data/autoupdate/BedrockLauncher.AutoUpdater.exe
            string baseDir = NormalizeDirectory(AppContext.BaseDirectory);
            DirectoryInfo parent = Directory.GetParent(baseDir);
            if (parent != null
                && string.Equals(parent.Name, AutoUpdatePlanner.DataFolderName, StringComparison.OrdinalIgnoreCase)
                && parent.Parent != null)
                return NormalizeDirectory(parent.Parent.FullName);

            // Bundled layout: <install>/autoupdate/... (double-clicking the
            // bundled copy must not treat the autoupdate folder as the install).
            if (parent != null
                && string.Equals(Path.GetFileName(baseDir), "autoupdate", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(parent.FullName, LauncherExeName)))
                return NormalizeDirectory(parent.FullName);

            return baseDir;
        }

        private static async Task<int> RunAsync(Options options)
        {
            try
            {
                Directory.CreateDirectory(_autoUpdateDir);
            }
            catch (Exception ex)
            {
                RelaunchIfRequested(options);
                ShowError(options, L("BedrockLauncher auto-update could not create its data folder:\n", "自動更新用のデータフォルダーを作成できませんでした：\n") + ex.Message);
                return 1;
            }

            // Two layers against concurrent updaters: a named mutex (same
            // session) and a lock file in data/autoupdate. The lock file is
            // the authoritative one: it also covers other logon sessions and
            // the same folder reached through a junction or alias path,
            // where the path-derived mutex name would differ.
            Mutex mutex = null;
            bool ownsMutex = false;
            FileStream lockStream = null;
            try
            {
                bool interactive = options.Mode == "apply" || options.Mode == "force";
                // A manual update must not silently vanish because a
                // scheduled run is in progress: the launcher has already
                // exited expecting a relaunch. Wait for the other run, then
                // continue (it will usually find everything up to date and
                // relaunch). Scheduled/check runs just step aside.
                TimeSpan waitBudget = interactive ? TimeSpan.FromMinutes(20) : TimeSpan.Zero;
                DateTime deadline = DateTime.UtcNow + waitBudget;
                bool reportedWaiting = false;

                try
                {
                    mutex = new Mutex(false, "BedrockLauncherAutoUpdate-" + HashText(_installDir.ToLowerInvariant()));
                    try
                    {
                        ownsMutex = mutex.WaitOne(TimeSpan.Zero);
                        if (!ownsMutex && waitBudget > TimeSpan.Zero)
                        {
                            Report(L("Waiting for another update to finish...", "別の更新が終わるのを待っています..."), null);
                            ownsMutex = mutex.WaitOne(waitBudget);
                        }
                    }
                    catch (AbandonedMutexException) { ownsMutex = true; }
                }
                catch (Exception ex)
                {
                    // e.g. the mutex was created by an elevated instance and
                    // cannot be opened from here. The lock file still guards.
                    Log("Could not use the updater mutex (" + ex.Message + "); relying on the lock file.");
                    mutex?.Dispose();
                    mutex = null;
                    ownsMutex = false;
                }
                if (mutex != null && !ownsMutex)
                {
                    // Do not relaunch here: the other updater may be
                    // mid-install, and starting the launcher over a
                    // half-copied install is worse than leaving it closed.
                    Log("Another updater instance is already running; exiting.");
                    ShowError(options, L("Another BedrockLauncher update is already in progress. Wait for it to finish, then start BedrockLauncher again.",
                                          "別の BedrockLauncher 更新がすでに実行中です。終わるのを待ってから、BedrockLauncher を起動し直してください。"));
                    return 2;
                }

                while (lockStream == null)
                {
                    lockStream = TryAcquireLockFile();
                    if (lockStream != null) break;
                    if (DateTime.UtcNow >= deadline)
                    {
                        Log("Another updater instance holds the lock file; exiting.");
                        ShowError(options, L("Another BedrockLauncher update is already in progress. Wait for it to finish, then start BedrockLauncher again.",
                                              "別の BedrockLauncher 更新がすでに実行中です。終わるのを待ってから、BedrockLauncher を起動し直してください。"));
                        return 2;
                    }
                    if (!reportedWaiting)
                    {
                        reportedWaiting = true;
                        Report(L("Waiting for another update to finish...", "別の更新が終わるのを待っています..."), null);
                    }
                    await Task.Delay(500);
                }

                if (!await RecoverIncompleteUpdateAsync(options))
                {
                    RelaunchIfRequested(options);
                    return options.Mode == "check" ? 0 : 2;
                }
                return await RunCoreAsync(options);
            }
            catch (Exception ex)
            {
                Log("Updater failed: " + ex);
                RelaunchIfRequested(options);
                ShowError(options, L("BedrockLauncher auto-update failed:\n", "自動更新に失敗しました：\n") + ex.Message
                                   + L("\n\nDetails were written to:\n", "\n\n詳しい記録はこちらにあります：\n") + _logPath);
                return 1;
            }
            finally
            {
                lockStream?.Dispose();
                if (ownsMutex)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
                mutex?.Dispose();
            }
        }

        private static FileStream TryAcquireLockFile()
        {
            string lockPath = Path.Combine(_autoUpdateDir, "updater.lock");
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (UnauthorizedAccessException)
            {
                // A read-only lock file left behind must not block updates.
                try
                {
                    if (File.Exists(lockPath))
                        File.SetAttributes(lockPath, File.GetAttributes(lockPath) & ~FileAttributes.ReadOnly);
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) { return null; }
            }
            catch (IOException)
            {
                return null; // held by another updater instance
            }
        }

        /// <summary>
        /// The launcher exits before starting a manual update, so every
        /// outcome other than a successful install must bring it back.
        /// Relaunching after a failure sets a one-shot environment flag so
        /// the fork build's startup check shows the update button instead of
        /// retrying the same install in a loop. (An upstream build simply
        /// ignores the flag.)
        /// </summary>
        private static void RelaunchIfRequested(Options options)
        {
            if (options == null || !options.Relaunch || _launcherLaunched) return;
            if (options.Mode != "apply" && options.Mode != "force") return;
            try
            {
                if (IsLauncherRunning())
                {
                    Log("Launcher is already running; not relaunching.");
                    return;
                }
                LaunchLauncher(skipAutoUpdateOnce: true);
            }
            catch (Exception ex)
            {
                Log("Could not relaunch BedrockLauncher: " + ex.Message);
            }
        }

        /// <summary>Pads a version to four components. System.Version treats
        /// a missing revision as -1, so "2026.12.26" would compare as older
        /// than "2026.12.26.0" and never equal the exe's file version.</summary>
        private static Version NormalizeVersion(Version version)
        {
            if (version == null) return null;
            return new Version(version.Major, version.Minor,
                Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
        }

        private static string NormalizeVersionString(string value)
        {
            return AutoUpdatePlanner.TryParseVersion(value, out Version parsed)
                ? NormalizeVersion(parsed).ToString()
                : value;
        }

        private static async Task<int> RunCoreAsync(Options options)
        {
            try
            {
                return await RunCoreInnerAsync(options);
            }
            catch
            {
                RelaunchIfRequested(options);
                throw;
            }
        }

        private static async Task<int> RunCoreInnerAsync(Options options)
        {
            if (Directory.GetParent(_installDir) == null)
                throw new InvalidOperationException("Refusing to update a launcher installed in a drive root folder.");

            string currentVersion = GetInstalledVersion();
            Log($"Mode={options.Mode}, install={_installDir}, current version={currentVersion ?? "unknown"}");

            GithubReleaseInfo release = await FetchLatestStableReleaseAsync();
            if (release == null)
            {
                Log("No stable release found.");
                RelaunchIfRequested(options);
                return 0;
            }

            GithubAsset asset = AutoUpdatePlanner.SelectZipAsset(release);
            bool newer = AutoUpdatePlanner.IsNewer(currentVersion, NormalizeVersionString(release.tag_name));
            Log($"Latest stable release={release.tag_name}, newer={newer}, asset={asset?.name ?? "none"}");

            if (options.Mode == "check")
                return newer && asset != null && AutoUpdatePlanner.GetExpectedSha256(asset) != null
                       && !IsFailedVersion(release.tag_name) ? 10 : 0;

            if (!newer && options.Mode != "force")
            {
                Log("Launcher is already up to date.");
                RelaunchIfRequested(options);
                return 0;
            }

            if (asset == null)
                throw new InvalidOperationException("The latest release has no downloadable launcher zip.");
            ValidateAssetForRelease(release, asset);
            if (AutoUpdatePlanner.GetExpectedSha256(asset) == null)
                throw new InvalidOperationException(
                    "The latest release asset has no SHA-256 digest, so it will not be installed automatically.");

            if (options.Mode != "force" && IsFailedVersion(release.tag_name))
            {
                Log($"Version {release.tag_name} failed to install before; skipping automatic retry. Use manual update to try again.");
                RelaunchIfRequested(options);
                return 2;
            }

            if (options.Mode != "force" && !HasForkReplaceConsent(release.tag_name, currentVersion))
            {
                // Never silently replace the fork build with the official
                // release: its added features would vanish. The launcher
                // asks the user and writes the consent marker on Yes.
                Log($"No fork-replacement consent for {release.tag_name}; skipping install. " +
                    "Open BedrockLauncher and use \"Get Updates\" to confirm.");
                if (options.Mode == "scheduled")
                    NotifyUpdateNeedsConfirmationOnce(release.tag_name, currentVersion);
                RelaunchIfRequested(options);
                return 2;
            }

            if (options.Mode == "scheduled" && IsLauncherRunning())
            {
                Log("Launcher is running; postponing scheduled update.");
                return 2;
            }

            if (options.WaitPid > 0)
                await WaitForProcessExitAsync(options.WaitPid, options.WaitStartTicks, TimeSpan.FromSeconds(120));

            if (!await WaitForLauncherExitAsync(TimeSpan.FromSeconds(60)))
            {
                Log("Another launcher instance from this folder is still running; aborting without changes.");
                ShowError(options, L("BedrockLauncher is still running, so the update was postponed. Close BedrockLauncher and try again.",
                                      "BedrockLauncher がまだ起動しているため、更新を延期しました。BedrockLauncher を閉じてからもう一度試してください。"));
                RelaunchIfRequested(options);
                return 2;
            }

            EnsureWritable(_installDir);
            EnsureFreeSpace(asset);

            // Only failures after a verified download blacklist the version,
            // and only non-transient ones: network hiccups, locked files and
            // disk-full must remain retryable on the next check.
            bool recordFailureOnError = false;
            // Unique per run: a leftover staging folder from a crashed run
            // must never be reused and have its stale files installed.
            string stagingDir = Path.Combine(_autoUpdateDir,
                "staging-" + Sanitize(release.tag_name) + "-" + Guid.NewGuid().ToString("N"));
            string payloadDir = Path.Combine(stagingDir, "payload");
            Directory.CreateDirectory(payloadDir);

            try
            {
                // Fixed local name: the asset name comes from the network and
                // must never be able to steer the download path.
                string zipPath = Path.Combine(stagingDir, "update.zip");
                Report(L($"Downloading BedrockLauncher {release.tag_name}...", $"BedrockLauncher {release.tag_name} をダウンロードしています..."), 0);
                await DownloadAsync(asset, zipPath);
                VerifyDownload(asset, zipPath);
                recordFailureOnError = true;

                Report(L("Extracting update...", "更新ファイルを展開しています..."), null);
                ExtractZipSafely(zipPath, payloadDir);
                string payloadRoot = FindPayloadRoot(payloadDir)
                    ?? throw new InvalidOperationException("The update package does not contain " + LauncherExeName + " in the expected layout.");

                Report(L("Installing update...", "更新をインストールしています..."), null);
                Journal journal = ApplyPayload(payloadRoot, release.tag_name);

                if (options.Relaunch)
                {
                    Report(L("Restarting BedrockLauncher...", "BedrockLauncher を再起動しています..."), null);
                    int? crashExitCode = LaunchLauncherAndCheckSurvival();
                    if (crashExitCode.HasValue)
                    {
                        Log($"Updated launcher exited immediately with code {crashExitCode.Value}; rolling back.");
                        bool rolledBack = Rollback(journal);
                        RecordFailedVersion(release.tag_name, "Updated launcher exited immediately with code " + crashExitCode.Value);
                        // The crashed process is gone; bring the old version
                        // back without an immediate auto-retry.
                        _launcherLaunched = false;
                        RelaunchIfRequested(options);
                        ShowError(options,
                            L($"BedrockLauncher {release.tag_name} did not start correctly, so the previous version was restored.\n\nDetails:\n",
                              $"BedrockLauncher {release.tag_name} が正常に起動しなかったため、前のバージョンに戻しました。\n\n詳しい記録はこちらにあります：\n") + _logPath
                            + (rolledBack ? "" : L("\n\nRestoring the previous version did not fully succeed; it will be retried on the next update check.",
                                                    "\n\n前のバージョンへの復元が完全には成功しませんでした。次回の更新チェックで再試行します。")));
                        return 1;
                    }
                }

                WriteJournalTerminal(new Journal { Phase = "completed", Version = release.tag_name });
                ClearFailedVersion(release.tag_name);
                Log($"Update to {release.tag_name} completed. Previous files are backed up in {BackupDirectory}.");
                Report(L("Update complete.", "更新が完了しました。"), 100);
                return 0;
            }
            catch (Exception ex)
            {
                // ApplyPayload rolls itself back on failure; download/extract
                // failures happen before anything in the install folder moves.
                if (recordFailureOnError && !IsTransientFailure(ex))
                    RecordFailedVersion(release.tag_name, ex.Message);
                throw;
            }
            finally
            {
                SafeDeleteDirectory(stagingDir);
            }
        }

        private static bool IsTransientFailure(Exception ex)
        {
            // Locked files (antivirus, a still-closing launcher), permission
            // hiccups and disk-full are properties of this moment, not of
            // the release; blacklisting the version for them would silently
            // stop all future automatic updates to it.
            return ex is IOException || ex is UnauthorizedAccessException || ex is TimeoutException;
        }

        private static void ValidateAssetForRelease(GithubReleaseInfo release, GithubAsset asset)
        {
            if (string.IsNullOrEmpty(asset.name)
                || asset.name.IndexOfAny(new[] { '/', '\\' }) >= 0
                || !string.Equals(asset.name, Path.GetFileName(asset.name), StringComparison.Ordinal))
                throw new InvalidOperationException("The release asset has an unsafe file name.");
            if (asset.size < 0 || asset.size > MaxZipBytes)
                throw new InvalidOperationException("The release asset has an implausible size.");
            if (!AutoUpdatePlanner.IsOfficialDownloadUrl(asset.browser_download_url))
                throw new InvalidOperationException("The release asset download URL is not an official GitHub release URL.");

            // The URL must belong to this release and this asset, not merely
            // to some release of the repository.
            var uri = new Uri(asset.browser_download_url);
            string expectedPath = "/BedrockLauncher/BedrockLauncher/releases/download/"
                                  + release.tag_name + "/" + asset.name;
            if (!string.Equals(Uri.UnescapeDataString(uri.AbsolutePath), expectedPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The release asset download URL does not match the release tag and asset name.");
        }

        // ---------- release fetching ----------

        /// <summary>
        /// HTTP client that never follows redirects on its own: every hop is
        /// validated by SendWithAllowedRedirectsAsync, so a redirect can
        /// never downgrade to plain HTTP or wander to an unrelated host.
        /// </summary>
        private static HttpClient CreateHttpClient(TimeSpan timeout)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip
                                         | System.Net.DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.TryParseAdd("BedrockLauncher-AutoUpdate");
            return client;
        }

        private static bool IsGitHubWebHost(Uri uri)
        {
            return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                   && (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsDownloadHost(Uri uri)
        {
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
            // Release downloads redirect from github.com to GitHub's asset CDN.
            return string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(uri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                   || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<HttpResponseMessage> SendWithAllowedRedirectsAsync(
            HttpClient client, string url, Func<Uri, bool> isAllowed, CancellationToken cancellationToken)
        {
            string current = url;
            for (int hop = 0; hop <= 5; hop++)
            {
                if (!Uri.TryCreate(current, UriKind.Absolute, out Uri uri) || !isAllowed(uri))
                    throw new InvalidOperationException("Refusing to fetch a disallowed URL: " + current);

                HttpResponseMessage response = await client.GetAsync(
                    uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                int status = (int)response.StatusCode;
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                {
                    Uri location = response.Headers.Location;
                    response.Dispose();
                    if (location == null)
                        throw new HttpRequestException("Redirect without a Location header from " + current);
                    current = new Uri(uri, location).ToString();
                    continue;
                }
                return response;
            }
            throw new HttpRequestException("Too many redirects fetching " + url);
        }

        private static async Task<string> GetStringWithLimitAsync(
            HttpClient client, string url, long maxBytes, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendWithAllowedRedirectsAsync(
                client, url, IsGitHubWebHost, cancellationToken);
            response.EnsureSuccessStatusCode();
            using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var memory = new MemoryStream();
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
            {
                if (memory.Length + read > maxBytes)
                    throw new InvalidOperationException("Response from " + url + " is unexpectedly large.");
                memory.Write(buffer, 0, read);
            }
            return Encoding.UTF8.GetString(memory.ToArray());
        }

        private static async Task<GithubReleaseInfo> FetchLatestStableReleaseAsync()
        {
            using var client = CreateHttpClient(TimeSpan.FromSeconds(60));
            client.DefaultRequestHeaders.Accept.TryParseAdd("application/vnd.github+json");
            using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(120));

            try
            {
                string json = await GetStringWithLimitAsync(
                    client, ReleasesApiUrl, 32L * 1024 * 1024, overall.Token);
                var releases = JsonConvert.DeserializeObject<List<GithubReleaseInfo>>(json);
                return AutoUpdatePlanner.SelectLatestStableRelease(releases);
            }
            catch (Exception apiError)
            {
                // api.github.com can be unreachable (rate limit, DNS
                // filtering, firewall) while github.com works. Fall back
                // to github.com itself, which also carries the asset
                // SHA-256 digest on the expanded-assets page.
                Log("GitHub API failed (" + apiError.Message + "); trying the github.com fallback.");
                return await FetchLatestViaAtomAsync(client, overall.Token);
            }
        }

        /// <summary>
        /// Fallback when the API is unreachable. The Atom feed alone cannot
        /// tell prereleases from stable releases, so the primary signal is
        /// github.com's own /releases/latest redirect, which by definition
        /// points at the newest stable (non-prerelease, non-draft) release.
        /// Only if that endpoint misbehaves do we scan Atom candidates and
        /// exclude tags whose release page shows a Pre-release badge.
        /// </summary>
        private static async Task<GithubReleaseInfo> FetchLatestViaAtomAsync(
            HttpClient client, CancellationToken cancellationToken)
        {
            const string repoWeb = "https://github.com/BedrockLauncher/BedrockLauncher";

            List<(string Tag, DateTime Updated)> atomTags = null;
            try
            {
                string atom = await GetStringWithLimitAsync(
                    client, repoWeb + "/releases.atom", 8L * 1024 * 1024, cancellationToken);
                atomTags = ParseAtomReleaseTags(atom);
            }
            catch (Exception ex)
            {
                Log("Atom feed fetch failed: " + ex.Message);
            }

            string latestTag = await FetchLatestStableTagViaRedirectAsync(client, repoWeb, cancellationToken);
            DateTime publishedAt = DateTime.UtcNow;

            if (latestTag != null)
            {
                var match = atomTags?.FirstOrDefault(t =>
                    string.Equals(t.Tag, latestTag, StringComparison.OrdinalIgnoreCase));
                if (match.HasValue && match.Value.Tag != null)
                    publishedAt = match.Value.Updated;
            }
            else if (atomTags != null && atomTags.Count > 0)
            {
                Log("releases/latest redirect unavailable; scanning Atom candidates with Pre-release badge checks.");
                foreach (var candidate in atomTags
                             .OrderByDescending(t => NormalizeVersion(
                                 AutoUpdatePlanner.TryParseVersion(t.Tag, out var v) ? v : new Version(0, 0)))
                             .Take(10))
                {
                    if (await IsPrereleaseTagPageAsync(client, repoWeb, candidate.Tag, cancellationToken))
                    {
                        Log("Atom fallback: skipping prerelease " + candidate.Tag);
                        continue;
                    }
                    latestTag = candidate.Tag;
                    publishedAt = candidate.Updated;
                    break;
                }
            }

            if (latestTag == null)
                throw new InvalidOperationException("No stable release found via the github.com fallback.");

            string assetsHtml = await GetStringWithLimitAsync(
                client, repoWeb + "/releases/expanded_assets/" + Uri.EscapeDataString(latestTag),
                8L * 1024 * 1024, cancellationToken);
            GithubAsset asset = ParseExpandedAssets(assetsHtml, latestTag)
                ?? throw new InvalidOperationException(
                    "No zip asset with a SHA-256 digest found for " + latestTag + ".");

            Log("github.com fallback found latest stable release " + latestTag);
            return new GithubReleaseInfo
            {
                name = latestTag,
                tag_name = latestTag,
                html_url = repoWeb + "/releases/tag/" + Uri.EscapeDataString(latestTag),
                prerelease = false,
                published_at = publishedAt,
                assets = new[] { asset }
            };
        }

        private static async Task<string> FetchLatestStableTagViaRedirectAsync(
            HttpClient client, string repoWeb, CancellationToken cancellationToken)
        {
            try
            {
                using HttpResponseMessage response = await client.GetAsync(
                    repoWeb + "/releases/latest",
                    HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                int status = (int)response.StatusCode;
                if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308)
                {
                    Log("releases/latest returned HTTP " + status + " instead of a redirect.");
                    return null;
                }
                Uri location = response.Headers.Location;
                if (location == null) return null;
                Uri absolute = new Uri(new Uri(repoWeb + "/"), location);
                if (!IsGitHubWebHost(absolute)) return null;

                var match = Regex.Match(absolute.AbsolutePath,
                    @"^/BedrockLauncher/BedrockLauncher/releases/tag/([^/]+)$");
                if (!match.Success) return null;
                string tag = Uri.UnescapeDataString(match.Groups[1].Value);
                return IsPlainVersionTag(tag) ? tag : null;
            }
            catch (Exception ex)
            {
                Log("releases/latest lookup failed: " + ex.Message);
                return null;
            }
        }

        private static async Task<bool> IsPrereleaseTagPageAsync(
            HttpClient client, string repoWeb, string tag, CancellationToken cancellationToken)
        {
            try
            {
                string html = await GetStringWithLimitAsync(
                    client, repoWeb + "/releases/tag/" + Uri.EscapeDataString(tag),
                    8L * 1024 * 1024, cancellationToken);
                // The badge is a label element whose whole text is
                // "Pre-release"; release notes mentioning the word inline
                // do not match this shape.
                return Regex.IsMatch(html, @">\s*Pre-release\s*<");
            }
            catch (Exception ex)
            {
                // Cannot confirm the tag is stable: treat it as a prerelease
                // rather than risk installing one.
                Log("Could not check release page for " + tag + " (" + ex.Message + "); skipping it.");
                return true;
            }
        }

        /// <summary>Tags the fallback may install: plain numeric versions
        /// only. A suffix such as "-beta" is excluded even though version
        /// parsing would strip it.</summary>
        private static bool IsPlainVersionTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return false;
            string text = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                ? tag.Substring(1) : tag;
            return Regex.IsMatch(text, @"^[0-9]+(\.[0-9]+){1,3}$")
                   && AutoUpdatePlanner.TryParseVersion(tag, out _);
        }

        private static List<(string Tag, DateTime Updated)> ParseAtomReleaseTags(string atom)
        {
            var result = new List<(string, DateTime)>();
            XDocument document = XDocument.Parse(atom);
            XNamespace ns = "http://www.w3.org/2005/Atom";
            foreach (XElement entry in document.Descendants(ns + "entry"))
            {
                // Only the entry's own alternate link counts. Release notes
                // inside <content> can link to other releases and must not
                // be mistaken for release entries.
                string href = entry.Elements(ns + "link")
                    .Where(link => link.Attribute("rel") == null
                                   || link.Attribute("rel").Value == "alternate")
                    .Select(link => link.Attribute("href")?.Value)
                    .FirstOrDefault(value => value != null);
                if (href == null) continue;

                var match = Regex.Match(href,
                    @"^https://github\.com/BedrockLauncher/BedrockLauncher/releases/tag/([^/?#]+)$");
                if (!match.Success) continue;
                string tag = Uri.UnescapeDataString(match.Groups[1].Value);
                if (!IsPlainVersionTag(tag)) continue;
                if (result.Any(t => string.Equals(t.Item1, tag, StringComparison.OrdinalIgnoreCase)))
                    continue;

                DateTime updated = DateTime.UtcNow;
                string updatedText = entry.Element(ns + "updated")?.Value;
                if (DateTime.TryParse(updatedText, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTime parsed))
                    updated = parsed;
                result.Add((tag, updated));
            }
            return result;
        }

        /// <summary>
        /// Extracts the launcher zip and its SHA-256 digest from the
        /// expanded-assets HTML. Each asset's digest is looked up only in
        /// the markup segment belonging to that asset (up to the next asset
        /// link), so a digest can never be borrowed from a neighbouring
        /// asset that happens to have one.
        /// </summary>
        private static GithubAsset ParseExpandedAssets(string assetsHtml, string tag)
        {
            var linkMatches = Regex.Matches(assetsHtml,
                @"href=""(/BedrockLauncher/BedrockLauncher/releases/download/([^/""]+)/([^""]+))""");
            GithubAsset exact = null;
            GithubAsset fallback = null;

            for (int i = 0; i < linkMatches.Count; i++)
            {
                Match link = linkMatches[i];
                if (!string.Equals(Uri.UnescapeDataString(link.Groups[2].Value), tag,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                string fileName = Uri.UnescapeDataString(link.Groups[3].Value);
                if (!fileName.StartsWith("BedrockLauncher", StringComparison.OrdinalIgnoreCase)
                    || !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    || fileName.IndexOfAny(new[] { '/', '\\' }) >= 0)
                    continue;

                int segmentStart = link.Index + link.Length;
                int segmentEnd = i + 1 < linkMatches.Count ? linkMatches[i + 1].Index : assetsHtml.Length;
                int nextLink = assetsHtml.IndexOf("href=\"", segmentStart, StringComparison.Ordinal);
                if (nextLink >= 0 && nextLink < segmentEnd)
                    segmentEnd = nextLink;
                string segment = assetsHtml.Substring(segmentStart, segmentEnd - segmentStart);
                var digestMatch = Regex.Match(segment, @"sha256:([a-fA-F0-9]{64})");
                if (!digestMatch.Success) continue;

                var asset = new GithubAsset
                {
                    name = fileName,
                    browser_download_url = "https://github.com" + link.Groups[1].Value,
                    digest = "sha256:" + digestMatch.Groups[1].Value.ToLowerInvariant(),
                    size = 0 // exact size is not published on this page
                };
                if (string.Equals(fileName, "BedrockLauncher-" + tag + ".zip",
                        StringComparison.OrdinalIgnoreCase))
                    exact = asset;
                else
                    fallback ??= asset;
            }
            return exact ?? fallback;
        }

        private static string GetInstalledVersion()
        {
            string exePath = Path.Combine(_installDir, LauncherExeName);
            try
            {
                if (File.Exists(exePath))
                {
                    string fileVersion = FileVersionInfo.GetVersionInfo(exePath).FileVersion;
                    if (AutoUpdatePlanner.TryParseVersion(fileVersion, out Version parsed)
                        && NormalizeVersion(parsed) > new Version(0, 0, 0, 0))
                        return NormalizeVersion(parsed).ToString();
                    // A 0.0.0.0 file version carries no information; fall
                    // through to the journal instead of reinstalling the
                    // same release on every scheduled run.
                }
            }
            catch (Exception ex)
            {
                Log("Could not read launcher version from exe: " + ex.Message);
            }

            Journal journal = ReadJournal();
            if (journal?.Phase == "completed" && AutoUpdatePlanner.TryParseVersion(journal.Version, out Version journalVersion))
                return NormalizeVersion(journalVersion).ToString();

            return "0.0.0.0";
        }

        // ---------- download / extract ----------

        private static async Task DownloadAsync(GithubAsset asset, string zipPath)
        {
            using var client = CreateHttpClient(TimeSpan.FromMinutes(15));
            using var overall = new CancellationTokenSource(TimeSpan.FromMinutes(15));

            // Hard cap while streaming: a misbehaving or hostile response
            // must not fill the disk before size/hash verification runs.
            long cap = asset.size > 0 ? asset.size : MaxZipBytes;

            using HttpResponseMessage response = await SendWithAllowedRedirectsAsync(
                client, asset.browser_download_url, IsDownloadHost, overall.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength.HasValue
                && response.Content.Headers.ContentLength.Value > cap)
                throw new InvalidOperationException("Download is larger than the expected update size.");

            string partialPath = zipPath + ".partial";
            using (Stream source = await response.Content.ReadAsStreamAsync(overall.Token))
            using (var destination = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int lastPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length, overall.Token)) > 0)
                {
                    totalRead += read;
                    if (totalRead > cap)
                        throw new InvalidOperationException("Download exceeded the expected update size.");
                    await destination.WriteAsync(buffer, 0, read, overall.Token);
                    if (asset.size > 0)
                    {
                        int percent = (int)(totalRead * 100 / asset.size);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            Report(L($"Downloading BedrockLauncher update... {percent}%", $"更新をダウンロードしています... {percent}%"), percent);
                        }
                    }
                }
                destination.Flush(flushToDisk: true);
            }

            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(partialPath, zipPath);
        }

        private static void VerifyDownload(GithubAsset asset, string zipPath)
        {
            long actualSize = new FileInfo(zipPath).Length;
            if (actualSize == 0)
                throw new InvalidOperationException("Downloaded update is empty.");
            if (asset.size > 0 && actualSize != asset.size)
                throw new InvalidOperationException(
                    $"Downloaded update size mismatch (expected {asset.size} bytes, got {actualSize}).");

            string expectedHash = AutoUpdatePlanner.GetExpectedSha256(asset)
                ?? throw new InvalidOperationException("The release asset has no SHA-256 digest.");
            using var stream = File.OpenRead(zipPath);
            using SHA256 sha256 = SHA256.Create();
            string actualHash = Convert.ToHexString(sha256.ComputeHash(stream)).ToLowerInvariant();
            if (!string.Equals(actualHash, expectedHash, StringComparison.Ordinal))
                throw new InvalidOperationException("Downloaded update failed SHA-256 verification.");
            Log("SHA-256 verification passed.");
        }

        private static void ExtractZipSafely(string zipPath, string payloadDir)
        {
            const int maxEntries = 50000;

            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count > maxEntries)
                throw new InvalidOperationException("Update package contains too many files.");

            // Validate every entry before extracting anything.
            var planned = new List<(ZipArchiveEntry Entry, string TargetPath, bool IsDirectory)>();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fileTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalUncompressed = 0;

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.Length < 0)
                    throw new InvalidOperationException("Update package contains an invalid entry size.");
                totalUncompressed += entry.Length;
                if (totalUncompressed > MaxExtractedBytes)
                    throw new InvalidOperationException("Update package is unexpectedly large when extracted.");

                ValidateEntryName(entry.FullName);
                if (!AutoUpdatePlanner.TryGetSafeExtractionPath(payloadDir, entry.FullName, out string targetPath))
                    throw new InvalidOperationException("Update package contains an unsafe path: " + entry.FullName);
                if (!seenTargets.Add(targetPath))
                    throw new InvalidOperationException("Update package contains duplicate paths: " + entry.FullName);

                bool isDirectory = string.IsNullOrEmpty(entry.Name);
                if (!isDirectory)
                    fileTargets.Add(targetPath);
                planned.Add((entry, targetPath, isDirectory));
            }

            // A file entry must not also be an ancestor of another entry.
            foreach (var item in planned)
            {
                string ancestor = Path.GetDirectoryName(item.TargetPath);
                while (ancestor != null && ancestor.Length > payloadDir.Length)
                {
                    if (fileTargets.Contains(ancestor))
                        throw new InvalidOperationException(
                            "Update package contains conflicting file/folder paths: " + item.Entry.FullName);
                    ancestor = Path.GetDirectoryName(ancestor);
                }
            }

            // Extracted payload plus the backup of the current files.
            EnsureFreeSpaceForBytes(totalUncompressed * 2, "extracting the update");

            foreach (var (entry, targetPath, isDirectory) in planned)
            {
                if (isDirectory)
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                // Stream with a byte count instead of ExtractToFile so the
                // declared entry size is enforced on the actual data, not
                // just on the zip headers.
                using Stream source = entry.Open();
                using var destination = new FileStream(
                    targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                byte[] buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    if (written > entry.Length)
                        throw new InvalidOperationException(
                            "Update package entry is larger than declared: " + entry.FullName);
                    destination.Write(buffer, 0, read);
                }
                if (written != entry.Length)
                    throw new InvalidOperationException(
                        "Update package entry is truncated: " + entry.FullName);
            }
        }

        private static void ValidateEntryName(string entryFullName)
        {
            string[] reserved = { "CON", "PRN", "AUX", "NUL",
                "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
            foreach (string segment in entryFullName.Replace('\\', '/').Split('/'))
            {
                if (segment.Length == 0) continue;
                if (segment == "." || segment == "..")
                    throw new InvalidOperationException("Update package contains an unsafe path: " + entryFullName);
                if (segment.Contains(':'))
                    throw new InvalidOperationException("Update package contains an unsafe path: " + entryFullName);
                if (segment.EndsWith(".") || segment.EndsWith(" "))
                    throw new InvalidOperationException("Update package contains an unsafe path: " + entryFullName);
                string baseName = segment.Split('.')[0];
                if (reserved.Contains(baseName, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Update package contains a reserved file name: " + entryFullName);
            }
        }

        /// <summary>
        /// The payload root is either the zip root or a single top-level
        /// folder containing the launcher. Anything else (exe buried deeper,
        /// inside data/, or several candidate folders) is rejected instead
        /// of guessing, because guessing wrong could copy a partial payload
        /// over the install or bypass the preserved-folder rules.
        /// </summary>
        private static string FindPayloadRoot(string payloadDir)
        {
            if (File.Exists(Path.Combine(payloadDir, LauncherExeName)))
                return payloadDir;

            var candidates = Directory.EnumerateDirectories(payloadDir)
                .Where(dir => File.Exists(Path.Combine(dir, LauncherExeName)))
                .Where(dir => !AutoUpdatePlanner.IsPreservedEntryName(Path.GetFileName(dir)))
                .ToList();
            return candidates.Count == 1 ? candidates[0] : null;
        }

        // ---------- apply / rollback ----------

        private static string BackupDirectory => Path.Combine(_installDir, AutoUpdatePlanner.BackupFolderName);
        private static string JournalPath => Path.Combine(_autoUpdateDir, "state.json");
        private static string FailedMarkerPath => Path.Combine(_autoUpdateDir, "last-failed.json");

        private static Journal ApplyPayload(string payloadRoot, string version)
        {
            List<string> relativeFiles = Directory
                .EnumerateFiles(payloadRoot, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(payloadRoot, path))
                .Where(relative => !IsPreservedRelativePath(relative))
                .ToList();
            if (!relativeFiles.Any(relative =>
                    string.Equals(relative, LauncherExeName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The update package does not contain " + LauncherExeName + " at its root.");

            PreflightApplyTargets(relativeFiles);

            var journal = new Journal
            {
                Phase = "backup",
                Version = version,
                OverwrittenFiles = relativeFiles.Where(relative => File.Exists(Path.Combine(_installDir, relative))).ToList(),
                AddedFiles = relativeFiles.Where(relative => !File.Exists(Path.Combine(_installDir, relative))).ToList()
            };
            // The journal must be durable before anything moves; if it
            // cannot be written, abort with the install untouched.
            WriteJournal(journal);

            try
            {
                if (!SafeDeleteDirectory(BackupDirectory) && Directory.Exists(BackupDirectory))
                    throw new IOException("Could not clear the previous backup folder: " + BackupDirectory);
                Directory.CreateDirectory(BackupDirectory);
                foreach (string relative in journal.OverwrittenFiles)
                {
                    string backupPath = Path.Combine(BackupDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath));
                    CopyFileWithRetry(Path.Combine(_installDir, relative), backupPath);
                }

                // From here on the backup is complete, so a crash can be
                // rolled back safely. Before this point the install folder
                // is untouched and recovery must not restore anything (the
                // backup may be a truncated copy).
                journal.Phase = "copy";
                WriteJournal(journal);

                foreach (string relative in relativeFiles)
                {
                    string targetPath = Path.Combine(_installDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                    CopyFileWithRetry(Path.Combine(payloadRoot, relative), targetPath);
                }

                string installedVersion = GetInstalledVersion();
                if (AutoUpdatePlanner.TryParseVersion(installedVersion, out Version installed)
                    && AutoUpdatePlanner.TryParseVersion(version, out Version expected)
                    && NormalizeVersion(installed) > new Version(0, 0, 0, 0)
                    && NormalizeVersion(installed) != NormalizeVersion(expected))
                {
                    throw new InvalidOperationException(
                        $"Installed version check failed (expected {version}, found {installedVersion}).");
                }

                return journal;
            }
            catch (Exception ex)
            {
                Log("Apply failed, rolling back: " + ex.Message);
                if (!Rollback(journal))
                    throw new InvalidOperationException(
                        "Installing the update failed and restoring the previous version did not fully succeed. "
                        + "Restoration will be retried on the next update check. Original error: " + ex.Message, ex);
                throw;
            }
        }

        /// <summary>
        /// Checks the install folder can actually receive the payload
        /// before the journal is written: no folder where a file must go,
        /// no file where a folder must go, and no junction/symlink on the
        /// way that would redirect writes outside the install folder.
        /// </summary>
        private static void PreflightApplyTargets(List<string> relativeFiles)
        {
            foreach (string relative in relativeFiles)
            {
                if (!IsSafeRelativePath(relative))
                    throw new InvalidOperationException("Update package contains an unsafe path: " + relative);

                string targetPath = Path.Combine(_installDir, relative);
                if (Directory.Exists(targetPath))
                    throw new IOException("A folder exists where the update needs to place a file: " + relative);

                string current = _installDir;
                string[] segments = relative.Split(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                for (int i = 0; i < segments.Length - 1; i++)
                {
                    current = Path.Combine(current, segments[i]);
                    if (File.Exists(current))
                        throw new IOException("A file exists where the update needs a folder: " + relative);
                    if (Directory.Exists(current)
                        && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException(
                            "Refusing to update through a link/junction inside the install folder: " + relative);
                }
                if (File.Exists(targetPath)
                    && (File.GetAttributes(targetPath) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(
                        "Refusing to overwrite a link inside the install folder: " + relative);
            }
        }

        /// <summary>
        /// A journal entry is only ever a plain relative path inside the
        /// install folder. The journal file itself lives in a user-writable
        /// folder, so its contents are re-validated before any delete or
        /// restore based on them.
        /// </summary>
        private static bool IsSafeRelativePath(string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative))
                return false;
            string[] segments = relative.Split(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (segments.Any(segment => segment.Length == 0 || segment == "." || segment == ".."
                                        || segment.Contains(':')))
                return false;
            return !AutoUpdatePlanner.IsPreservedEntryName(segments[0]);
        }

        /// <summary>
        /// Restores the pre-update state. Returns false when restoration is
        /// incomplete; the journal then stays in the "copy" phase so the
        /// next run retries instead of treating a mixed install as settled.
        /// </summary>
        private static bool Rollback(Journal journal)
        {
            if (journal == null) return true;

            if (journal.Phase == "backup")
            {
                // The install folder was never touched and the backup may
                // be truncated. Restoring or deleting anything here would
                // do more harm than the interruption did.
                WriteJournalTerminal(new Journal { Phase = "rolled-back", Version = journal.Version });
                Log("Interrupted before installation began; nothing to restore.");
                return true;
            }

            bool complete = true;

            foreach (string relative in journal.AddedFiles ?? new List<string>())
            {
                if (!IsSafeRelativePath(relative))
                {
                    Log("Rollback skipping unsafe journal entry: " + relative);
                    complete = false;
                    continue;
                }
                try
                {
                    string path = Path.Combine(_installDir, relative);
                    if (File.Exists(path))
                    {
                        ClearReadOnly(path);
                        File.Delete(path);
                    }
                    PruneEmptyDirectories(Path.GetDirectoryName(path));
                }
                catch (Exception ex)
                {
                    Log("Rollback could not delete added file " + relative + ": " + ex.Message);
                    complete = false;
                }
            }

            foreach (string relative in journal.OverwrittenFiles ?? new List<string>())
            {
                if (!IsSafeRelativePath(relative))
                {
                    Log("Rollback skipping unsafe journal entry: " + relative);
                    complete = false;
                    continue;
                }
                try
                {
                    string backupPath = Path.Combine(BackupDirectory, relative);
                    if (!File.Exists(backupPath))
                    {
                        Log("Rollback backup is missing for " + relative);
                        complete = false;
                        continue;
                    }
                    string targetPath = Path.Combine(_installDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                    CopyFileWithRetry(backupPath, targetPath);
                }
                catch (Exception ex)
                {
                    Log("Rollback could not restore " + relative + ": " + ex.Message);
                    complete = false;
                }
            }

            if (complete)
            {
                WriteJournalTerminal(new Journal { Phase = "rolled-back", Version = journal.Version });
                Log("Rollback finished. Previous version files remain in " + BackupDirectory);
            }
            else
            {
                Log("Rollback incomplete; keeping the journal so restoration is retried next run.");
            }
            return complete;
        }

        private static void PruneEmptyDirectories(string directory)
        {
            try
            {
                while (directory != null
                       && directory.Length > _installDir.Length
                       && directory.StartsWith(_installDir + Path.DirectorySeparatorChar,
                           StringComparison.OrdinalIgnoreCase)
                       && Directory.Exists(directory)
                       && !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory, recursive: false);
                    directory = Path.GetDirectoryName(directory);
                }
            }
            catch { /* best effort */ }
        }

        /// <summary>
        /// Handles a journal left by an interrupted update. Returns false
        /// when this run should step aside (launcher running, restoration
        /// deferred) instead of proceeding on a possibly mixed install.
        /// </summary>
        private static async Task<bool> RecoverIncompleteUpdateAsync(Options options)
        {
            Journal journal = ReadJournal();
            if (journal == null) return true;
            if (journal.Phase != "backup" && journal.Phase != "copy") return true;

            Log($"Found incomplete update to {journal.Version} (phase {journal.Phase}).");

            if (journal.Phase == "copy" && IsLauncherRunning())
            {
                bool interactive = options.Mode == "apply" || options.Mode == "force";
                if (!interactive)
                {
                    // Never restore files underneath a running launcher.
                    Log("Launcher is running; deferring restoration of the interrupted update.");
                    return false;
                }
                if (options.WaitPid > 0)
                    await WaitForProcessExitAsync(options.WaitPid, options.WaitStartTicks, TimeSpan.FromSeconds(120));
                if (!await WaitForLauncherExitAsync(TimeSpan.FromSeconds(60)))
                {
                    Log("Launcher is still running; deferring restoration of the interrupted update.");
                    return false;
                }
            }

            if (!Rollback(journal))
                throw new InvalidOperationException(
                    "A previous update was interrupted and restoring the previous version did not fully succeed. "
                    + "Details were written to " + _logPath);

            // An interruption (power loss, shutdown, task time limit) is
            // not evidence that the release is broken, and the install has
            // been restored cleanly, so the version stays retryable.
            Log("Interrupted update rolled back; the version remains eligible for automatic retry.");
            return true;
        }

        private static bool IsPreservedRelativePath(string relativePath)
        {
            string firstSegment = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            return AutoUpdatePlanner.IsPreservedEntryName(firstSegment);
        }

        private static void ClearReadOnly(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }
            }
            catch { /* the copy below will surface any real problem */ }
        }

        private static void CopyFileWithRetry(string source, string destination)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    ClearReadOnly(destination);
                    File.Copy(source, destination, overwrite: true);
                    // A read-only payload file must not make the next update
                    // (or a rollback) fail to overwrite it.
                    ClearReadOnly(destination);
                    return;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 20)
                {
                    Log($"Retry {attempt} copying {Path.GetFileName(destination)}: {ex.Message}");
                    Thread.Sleep(500);
                }
            }
        }

        // ---------- process handling ----------

        private static bool IsLauncherRunning() => GetLauncherProcesses().Count > 0;

        private static List<Process> GetLauncherProcesses()
        {
            string prefix = _installDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? _installDir
                : _installDir + Path.DirectorySeparatorChar;
            var result = new List<Process>();
            foreach (Process process in Process.GetProcessesByName("BedrockLauncher"))
            {
                try
                {
                    string path = process.MainModule?.FileName;
                    if (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        result.Add(process);
                    else
                        process.Dispose();
                }
                catch
                {
                    // The path cannot be read (for example an elevated
                    // launcher seen from a non-elevated updater). It might
                    // be this install, and copying over a running launcher
                    // is worse than postponing, so count it as running.
                    result.Add(process);
                }
            }
            return result;
        }

        private static async Task<bool> WaitForLauncherExitAsync(TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                List<Process> processes = GetLauncherProcesses();
                int count = processes.Count;
                foreach (Process process in processes) process.Dispose();
                if (count == 0) return true;
                if (DateTime.UtcNow > deadline) return false;
                await Task.Delay(500);
            }
        }

        private static async Task WaitForProcessExitAsync(int pid, long startTicks, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                Process process;
                try { process = Process.GetProcessById(pid); }
                catch (ArgumentException) { return; }

                using (process)
                {
                    if (startTicks > 0)
                    {
                        try
                        {
                            if (process.StartTime.ToUniversalTime().Ticks != startTicks)
                                return; // PID was reused; the launcher already exited.
                        }
                        catch
                        {
                            // Start time unreadable (elevation mismatch).
                            // Fall through to the deadline instead of
                            // assuming the launcher has exited; the
                            // folder-wide check afterwards is the backstop.
                            if (process.HasExited) return;
                        }
                    }
                    else if (process.HasExited)
                    {
                        return;
                    }
                }

                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException("BedrockLauncher did not exit in time for the update.");
                await Task.Delay(250);
            }
        }

        private static Process StartLauncherProcess(bool skipAutoUpdateOnce)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(_installDir, LauncherExeName),
                WorkingDirectory = _installDir,
                UseShellExecute = false
            };
            if (skipAutoUpdateOnce)
                startInfo.EnvironmentVariables[SkipAutoUpdateOnceEnv] = "1";
            try
            {
                return Process.Start(startInfo);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 740)
            {
                // The launcher manifest asks for elevation; shell execution
                // can honour that (the skip-once flag cannot be passed then,
                // but a failed-version marker still prevents a retry loop).
                Log("Launcher requires elevation; relaunching via the shell.");
                return Process.Start(new ProcessStartInfo
                {
                    FileName = startInfo.FileName,
                    WorkingDirectory = _installDir,
                    UseShellExecute = true
                });
            }
        }

        private static void LaunchLauncher(bool skipAutoUpdateOnce)
        {
            using Process process = StartLauncherProcess(skipAutoUpdateOnce);
            _launcherLaunched = true;
        }

        /// <summary>
        /// Launches the updated launcher and watches it briefly. Returns an
        /// exit code when it died immediately (including failing to launch
        /// at all), so the caller can roll back; null when it survived.
        /// </summary>
        private static int? LaunchLauncherAndCheckSurvival()
        {
            Process process;
            try
            {
                process = StartLauncherProcess(skipAutoUpdateOnce: false);
            }
            catch (Exception ex)
            {
                Log("Updated launcher could not be launched: " + ex.Message);
                return -1;
            }
            if (process == null) return -1;
            _launcherLaunched = true;

            using (process)
            {
                // Poll instead of one sleep so a fast crash is reported
                // fast, while a slow-starting crash still gets caught.
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        if (process.HasExited)
                            return process.ExitCode != 0 ? process.ExitCode : (int?)null;
                    }
                    catch { return null; /* exit state unavailable; assume it started */ }
                    Thread.Sleep(250);
                }
                return null;
            }
        }

        // ---------- bookkeeping ----------

        private class Journal
        {
            public string Phase { get; set; }
            public string Version { get; set; }
            public List<string> OverwrittenFiles { get; set; } = new List<string>();
            public List<string> AddedFiles { get; set; } = new List<string>();
        }

        private static Journal ReadJournal()
        {
            try
            {
                if (!File.Exists(JournalPath)) return null;
                return JsonConvert.DeserializeObject<Journal>(File.ReadAllText(JournalPath));
            }
            catch (Exception ex)
            {
                // A corrupt journal means a previous run died mid-write.
                // Writes are atomic now, so this should be unreachable; if
                // it happens, say so in the log instead of silently
                // treating a possibly mixed install as settled.
                Log("Update journal is unreadable and will be ignored: " + ex.Message);
                return null;
            }
        }

        /// <summary>Atomic file replacement: write a temp file in the same
        /// folder, flush it to disk, then swap it in. A crash can leave the
        /// old or the new contents, never a torn file.</summary>
        private static void WriteFileAtomically(string path, string contents)
        {
            string tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.Write(contents);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                if (File.Exists(path))
                    File.Replace(tempPath, path, null);
                else
                    File.Move(tempPath, path);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        /// <summary>Writes the journal and throws on failure. Used for the
        /// backup/copy phases, where proceeding without a durable journal
        /// would make a crash unrecoverable.</summary>
        private static void WriteJournal(Journal journal)
        {
            WriteFileAtomically(JournalPath, JsonConvert.SerializeObject(journal, Formatting.Indented));
        }

        /// <summary>
        /// Writes a terminal journal (completed / rolled-back). If that
        /// keeps failing, the journal is deleted instead: leaving a "copy"
        /// journal behind would make the next run roll back a finished
        /// update. The installed version is read from the exe anyway.
        /// </summary>
        private static void WriteJournalTerminal(Journal journal)
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    WriteJournal(journal);
                    return;
                }
                catch (Exception ex)
                {
                    Log($"Could not write terminal update journal (attempt {attempt}): " + ex.Message);
                    Thread.Sleep(250);
                }
            }
            try
            {
                if (File.Exists(JournalPath)) File.Delete(JournalPath);
                Log("Deleted the update journal because it could not be finalized.");
            }
            catch (Exception ex)
            {
                Log("Could not delete the update journal either: " + ex.Message);
            }
        }

        private static string ForkReplaceConsentPath =>
            Path.Combine(_autoUpdateDir, "fork-replace-consent.json");
        private static string UpdateNotifiedPath =>
            Path.Combine(_autoUpdateDir, "update-notified.json");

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

        /// <summary>
        /// Whether the user explicitly agreed to replace the fork build.
        /// Consent names one upstream version. Once the installed build
        /// is at or past that version the fork is already gone, so later
        /// official updates may proceed automatically again; a rollback
        /// to the fork (installed version below the consented one) needs
        /// fresh consent for any other version.
        /// </summary>
        private static bool HasForkReplaceConsent(string releaseTag, string currentVersion)
        {
            string consented = ReadMarkerVersion(ForkReplaceConsentPath);
            if (string.IsNullOrEmpty(consented)) return false;
            if (string.Equals(consented, releaseTag, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!AutoUpdatePlanner.TryParseVersion(currentVersion, out _)
                || !AutoUpdatePlanner.TryParseVersion(consented, out _))
                return false;
            return !AutoUpdatePlanner.IsNewer(
                NormalizeVersionString(currentVersion), NormalizeVersionString(consented));
        }

        /// <summary>Scheduled runs have no launcher UI, so tell the user
        /// once per version why nothing was installed.</summary>
        private static void NotifyUpdateNeedsConfirmationOnce(string releaseTag, string currentVersion)
        {
            try
            {
                if (string.Equals(ReadMarkerVersion(UpdateNotifiedPath), releaseTag,
                        StringComparison.OrdinalIgnoreCase))
                    return;
                WriteFileAtomically(UpdateNotifiedPath, JsonConvert.SerializeObject(new
                {
                    version = releaseTag,
                    notifiedAt = DateTimeOffset.Now.ToString("o")
                }));
                try { Application.EnableVisualStyles(); } catch { /* already enabled */ }
                MessageBox.Show(
                    L($"BedrockLauncher {releaseTag} is available (current version {currentVersion}).\n\n" +
                      "This is a customized build, and installing the official release would replace it completely and remove its added features, so it was not installed automatically.\n\n" +
                      "Open BedrockLauncher and use \"Get Updates\" if you want to install it.",
                      $"BedrockLauncher {releaseTag} が利用できます（現在のバージョン {currentVersion}）。\n\n" +
                      "このビルドはカスタム版で、本家版をインストールすると丸ごと置き換わり、追加機能が全部消えてしまうため、自動ではインストールしませんでした。\n\n" +
                      "インストールしたい場合は BedrockLauncher を開いて「アップデートを入手」を使ってください。"),
                    L("BedrockLauncher Auto-Update", "BedrockLauncher 自動更新"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("Could not notify about pending update: " + ex.Message);
            }
        }

        private static bool IsFailedVersion(string version)
        {
            try
            {
                if (!File.Exists(FailedMarkerPath)) return false;
                var marker = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(FailedMarkerPath));
                return marker != null
                       && marker.TryGetValue("version", out string failed)
                       && string.Equals(failed, version, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void RecordFailedVersion(string version, string error)
        {
            try
            {
                WriteFileAtomically(FailedMarkerPath, JsonConvert.SerializeObject(new
                {
                    version,
                    failedAt = DateTimeOffset.Now.ToString("o"),
                    error
                }, Formatting.Indented));
            }
            catch (Exception ex) { Log("Could not record failed version: " + ex.Message); }
        }

        private static void ClearFailedVersion(string version)
        {
            try
            {
                if (IsFailedVersion(version) && File.Exists(FailedMarkerPath))
                    File.Delete(FailedMarkerPath);
            }
            catch { /* best effort */ }
        }

        // ---------- misc helpers ----------

        private static void EnsureWritable(string directory)
        {
            string probe = Path.Combine(directory, ".autoupdate-write-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(probe, "test");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "The launcher folder is not writable, so it cannot update itself in place. " +
                    "Move BedrockLauncher to a writable folder or update manually. (" + ex.Message + ")", ex);
            }
            finally
            {
                try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            }
        }

        private static void EnsureFreeSpace(GithubAsset asset)
        {
            // Download + extracted payload + backup of the old files. When
            // the size is unknown (github.com fallback), assume a generous
            // package; the exact extracted size is checked again later.
            long zipBytes = asset.size > 0 ? asset.size : 300L * 1024 * 1024;
            EnsureFreeSpaceForBytes(zipBytes * 3, "downloading and installing the update");
        }

        private static void EnsureFreeSpaceForBytes(long needed, string purpose)
        {
            try
            {
                string root = Path.GetPathRoot(_installDir);
                if (string.IsNullOrEmpty(root)) return;
                var drive = new DriveInfo(root);
                if (!drive.IsReady) return;
                if (drive.AvailableFreeSpace < needed)
                    throw new IOException(
                        $"Not enough free disk space for {purpose} (need about {needed / (1024 * 1024)} MB, "
                        + $"have about {drive.AvailableFreeSpace / (1024 * 1024)} MB).");
            }
            catch (IOException) { throw; }
            catch (Exception ex) { Log("Free-space check skipped: " + ex.Message); }
        }

        /// <summary>
        /// Deletes a folder tree without ever following links/junctions:
        /// a link entry is removed itself, never its target. Read-only
        /// files are cleared first. Never throws; returns whether the
        /// folder is gone, so callers that must have a clean folder (the
        /// backup) can check, and cleanup paths cannot mask the real error.
        /// </summary>
        private static bool SafeDeleteDirectory(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return true;
                DeleteDirectoryTree(directory);
                return !Directory.Exists(directory);
            }
            catch (Exception ex)
            {
                Log("Could not delete " + directory + ": " + ex.Message);
                return false;
            }
        }

        private static void DeleteDirectoryTree(string directory)
        {
            var info = new DirectoryInfo(directory);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(directory, recursive: false);
                return;
            }

            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if ((attributes & FileAttributes.Directory) != 0)
                        Directory.Delete(entry, recursive: false);
                    else
                        File.Delete(entry);
                }
                else if ((attributes & FileAttributes.Directory) != 0)
                {
                    DeleteDirectoryTree(entry);
                }
                else
                {
                    ClearReadOnly(entry);
                    File.Delete(entry);
                }
            }
            ClearReadOnly(directory);
            Directory.Delete(directory, recursive: false);
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return "update";
            foreach (char invalid in Path.GetInvalidFileNameChars())
                value = value.Replace(invalid, '_');
            return value;
        }

        private static string HashText(string text)
        {
            using SHA256 sha256 = SHA256.Create();
            return Convert.ToHexString(sha256.ComputeHash(Encoding.UTF8.GetBytes(text))).Substring(0, 16);
        }

        private static void Report(string message, int? percent)
        {
            Log(message);
            ProgressForm form = _form;
            if (form == null) return;
            try
            {
                if (!form.IsDisposed && form.IsHandleCreated)
                    form.BeginInvoke(new Action(() => form.SetProgress(message, percent)));
            }
            catch { /* progress display must never break updating */ }
        }

        private static void Log(string message)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(_autoUpdateDir);
                    // Keep the log bounded; scheduled checks run for years.
                    var logInfo = new FileInfo(_logPath);
                    if (logInfo.Exists && logInfo.Length > 5L * 1024 * 1024)
                    {
                        string oldPath = _logPath + ".old";
                        if (File.Exists(oldPath)) File.Delete(oldPath);
                        File.Move(_logPath, oldPath);
                    }
                    File.AppendAllText(_logPath,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
                }
            }
            catch { /* logging must never break updating */ }
        }

        private static void ShowError(Options options, string message)
        {
            // Scheduled runs stay quiet unless an install was actually attempted;
            // that path rethrows into RunAsync with Mode=scheduled, so only show
            // for interactive modes and let the log carry scheduled failures.
            if (options.Mode == "apply" || options.Mode == "force")
            {
                try { MessageBox.Show(message, L("BedrockLauncher Auto-Update", "BedrockLauncher 自動更新"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                catch { /* no desktop session */ }
            }
        }

        private class Options
        {
            public string Mode { get; set; } = "check";
            public string InstallDir { get; set; }
            public int WaitPid { get; set; }
            public long WaitStartTicks { get; set; }
            public bool Relaunch { get; set; }

            public static Options Parse(string[] args)
            {
                var options = new Options();
                for (int i = 0; i < args.Length; i++)
                {
                    switch (args[i].ToLowerInvariant())
                    {
                        case "--check": options.Mode = "check"; break;
                        case "--scheduled": options.Mode = "scheduled"; break;
                        case "--apply": options.Mode = "apply"; break;
                        case "--force": options.Mode = "force"; break;
                        case "--relaunch": options.Relaunch = true; break;
                        case "--install-dir" when i + 1 < args.Length: options.InstallDir = args[++i]; break;
                        case "--wait-pid" when i + 1 < args.Length:
                            int.TryParse(args[++i], out int pid); options.WaitPid = pid; break;
                        case "--wait-start-ticks" when i + 1 < args.Length:
                            long.TryParse(args[++i], out long ticks); options.WaitStartTicks = ticks; break;
                    }
                }
                return options;
            }
        }

        private class ProgressForm : Form
        {
            private readonly Label _label;
            private readonly ProgressBar _bar;

            /// <summary>Only the updater itself may close the window, when
            /// the work is done. Closing it mid-update (Alt+F4) used to
            /// leave the update running invisibly.</summary>
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public bool AllowClose { get; set; }

            protected override void OnFormClosing(FormClosingEventArgs e)
            {
                if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
                    e.Cancel = true;
                base.OnFormClosing(e);
            }

            public ProgressForm()
            {
                Text = L("BedrockLauncher Auto-Update", "BedrockLauncher 自動更新");
                Width = 440;
                Height = 150;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                ControlBox = false;
                StartPosition = FormStartPosition.CenterScreen;

                _label = new Label { Left = 16, Top = 16, Width = 392, Height = 44, Text = L("Updating BedrockLauncher...", "BedrockLauncher を更新しています...") };
                _bar = new ProgressBar { Left = 16, Top = 68, Width = 392, Height = 22, Style = ProgressBarStyle.Marquee };
                Controls.Add(_label);
                Controls.Add(_bar);
            }

            public void SetProgress(string message, int? percent)
            {
                if (IsDisposed) return;
                _label.Text = message;
                if (percent.HasValue)
                {
                    _bar.Style = ProgressBarStyle.Continuous;
                    _bar.Value = Math.Max(0, Math.Min(100, percent.Value));
                }
                else
                {
                    _bar.Style = ProgressBarStyle.Marquee;
                }
            }
        }
    }
}
