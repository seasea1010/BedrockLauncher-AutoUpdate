using BedrockLauncher.Core;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Xml.Linq;

namespace BedrockLauncher.Handlers
{
    public class UpdateHandler
    {
        #region Definitions

        public List<GithubReleaseInfo> Notes
        {
            get
            {
                var list = new List<GithubReleaseInfo>();
                list.AddRange(ReleaseNotes);
                list.AddRange(PrereleaseNotes);
                list.AddRange(BetaNotes);
                list.Sort((x, y) => y.published_at.CompareTo(x.published_at));
                return list;
            }
        }
        private List<GithubReleaseInfo> ReleaseNotes { get; set; } = new List<GithubReleaseInfo>();
        private List<GithubReleaseInfo> PrereleaseNotes { get; set; } = new List<GithubReleaseInfo>();
        private List<GithubReleaseInfo> BetaNotes { get; set; } = new List<GithubReleaseInfo>();

        /// <summary>Newest stable release from the main repository, set by CheckForUpdatesAsync.</summary>
        public GithubReleaseInfo LatestStableRelease { get; private set; }

        /// <summary>Why the last release check failed, for display. Null when it succeeded.</summary>
        public string LastCheckError { get; private set; }

        private int _updateInstallStarted;
        private readonly SemaphoreSlim _checkLock = new SemaphoreSlim(1, 1);

        /// <summary>Localized UI string with an English fallback.</summary>
        private static string L(string key, string fallback)
        {
            var value = Localization.Language.LanguageManager.GetResource(key) as string;
            return string.IsNullOrEmpty(value) || value == key ? fallback : value;
        }

        private static string L(string key, string fallback, params object[] args)
        {
            try { return string.Format(L(key, fallback), args); }
            catch { return string.Format(fallback, args); }
        }

        #endregion

        #region Accessors

        public string GetLatestTag()
        {
            // Only stable main-repository releases count as updates; beta
            // repository entries must not trigger the update button.
            return LatestStableRelease?.tag_name ?? string.Empty;
        }

        public string CurrentVersion
        {
            get
            {
                var assembly = System.Reflection.Assembly.GetEntryAssembly()
                               ?? System.Reflection.Assembly.GetExecutingAssembly();
                Version version = assembly.GetName().Version;
                return version == null ? "0.0.0.0" : NormalizeVersion(version).ToString();
            }
        }

        /// <summary>Pads a version to four components. System.Version treats
        /// a missing revision as -1, so "2026.12.26" would compare as older
        /// than "2026.12.26.0".</summary>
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

        #endregion

        #region Update Checking

        public async Task<bool> CheckForUpdatesAsync(bool onLoad = false)
        {
            if (onLoad && Debugger.IsAttached && !Constants.Debugging.CheckForUpdatesOnLoad) return false;
            Trace.WriteLine("Checking for updates");

            // Startup and manual checks must not mutate the lists together.
            await _checkLock.WaitAsync();
            try
            {
                // Release and beta are independent: one failing (rate limit,
                // outage) must not discard the other or the previous results.
                var releaseTask = FetchNotesAsync(GithubAPI.RELEASE_URL);
                var betaTask = FetchNotesAsync(GithubAPI.BETA_URL);
                var releaseNotes = await releaseTask;
                var betaNotes = await betaTask;

                if (releaseNotes != null)
                {
                    ReleaseNotes = releaseNotes.Where(x => !x.prerelease).ToList();
                    PrereleaseNotes = releaseNotes.Where(x => x.prerelease).ToList();
                    foreach (var entry in ReleaseNotes) entry.isBeta = false;
                    foreach (var entry in PrereleaseNotes) entry.isBeta = false;
                    LatestStableRelease = AutoUpdatePlanner.SelectLatestStableRelease(ReleaseNotes);
                    LastCheckError = null;
                }
                else
                {
                    // api.github.com is unreachable for some users (rate
                    // limit, DNS filtering, firewall) while github.com
                    // itself works. Fall back to the releases Atom feed
                    // plus the expanded-assets page, which carries the
                    // asset SHA-256 digest.
                    var fallback = await FetchLatestViaAtomAsync();
                    if (fallback != null)
                    {
                        LatestStableRelease = fallback;
                        // The fallback succeeded, so the API error is no
                        // longer the last check's outcome.
                        LastCheckError = null;
                        if (!ReleaseNotes.Any(entry => string.Equals(
                                entry.tag_name, fallback.tag_name, StringComparison.OrdinalIgnoreCase)))
                            ReleaseNotes.Insert(0, fallback);
                    }
                }
                if (betaNotes != null)
                {
                    BetaNotes = betaNotes;
                    foreach (var entry in BetaNotes) entry.isBeta = true;
                }

                if (LatestStableRelease == null && LastCheckError == null)
                    LastCheckError = "No stable release was found.";
                if (releaseNotes == null && LatestStableRelease == null)
                    return false;
                return CompareUpdate();
            }
            finally
            {
                _checkLock.Release();
            }
        }

        private async Task<List<GithubReleaseInfo>> FetchNotesAsync(string url)
        {
            try
            {
                return await GetUpdateNotes(url);
            }
            catch (Exception err)
            {
                Trace.WriteLine("Update check failed for " + url + "\nError:" + err.Message);
                if (url == GithubAPI.RELEASE_URL)
                    LastCheckError = err.Message;
                return null;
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
        private async Task<GithubReleaseInfo> FetchLatestViaAtomAsync()
        {
            const string repoWeb = "https://github.com/BedrockLauncher/BedrockLauncher";
            try
            {
                using var client = CreateGitHubClient();
                using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(60));

                List<(string Tag, DateTime Updated)> atomTags = null;
                try
                {
                    string atom = await GetStringWithLimitAsync(
                        client, repoWeb + "/releases.atom", 8L * 1024 * 1024, overall.Token);
                    atomTags = ParseAtomReleaseTags(atom);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Atom feed fetch failed: " + ex.Message);
                }

                string latestTag = await FetchLatestStableTagViaRedirectAsync(client, repoWeb, overall.Token);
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
                    Trace.WriteLine("releases/latest redirect unavailable; scanning Atom candidates with Pre-release badge checks.");
                    foreach (var candidate in atomTags
                                 .OrderByDescending(t => NormalizeVersion(
                                     AutoUpdatePlanner.TryParseVersion(t.Tag, out var v) ? v : new Version(0, 0)))
                                 .Take(10))
                    {
                        if (await IsPrereleaseTagPageAsync(client, repoWeb, candidate.Tag, overall.Token))
                        {
                            Trace.WriteLine("Atom fallback: skipping prerelease " + candidate.Tag);
                            continue;
                        }
                        latestTag = candidate.Tag;
                        publishedAt = candidate.Updated;
                        break;
                    }
                }

                if (latestTag == null)
                {
                    Trace.WriteLine("Atom fallback: no stable release found.");
                    LastCheckError = (LastCheckError ?? "GitHub API failed") +
                                     " / fallback: no stable release found";
                    return null;
                }

                string assetsHtml = await GetStringWithLimitAsync(
                    client, repoWeb + "/releases/expanded_assets/" + Uri.EscapeDataString(latestTag),
                    8L * 1024 * 1024, overall.Token);
                GithubAsset asset = ParseExpandedAssets(assetsHtml, latestTag);
                if (asset == null)
                {
                    Trace.WriteLine("Atom fallback: no zip asset with digest for " + latestTag);
                    LastCheckError = (LastCheckError ?? "GitHub API failed") +
                                     " / fallback: no zip asset with a SHA-256 digest for " + latestTag;
                    return null;
                }

                Trace.WriteLine("Update check used the github.com fallback; latest stable is " + latestTag);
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
            catch (Exception ex)
            {
                Trace.WriteLine("Atom fallback failed: " + ex.Message);
                LastCheckError = (LastCheckError ?? "GitHub API failed") +
                                 " / fallback: " + ex.Message;
                return null;
            }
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
                    Trace.WriteLine("releases/latest returned HTTP " + status + " instead of a redirect.");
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
                Trace.WriteLine("releases/latest lookup failed: " + ex.Message);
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
                Trace.WriteLine("Could not check release page for " + tag + " (" + ex.Message + "); skipping it.");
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

        /// <summary>
        /// HTTP client that never follows redirects on its own: every hop
        /// is validated, so a redirect can never downgrade to plain HTTP
        /// or wander to an unrelated host.
        /// </summary>
        private static HttpClient CreateGitHubClient()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip
                                         | System.Net.DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.TryParseAdd("BedrockLauncher-AutoUpdate");
            client.DefaultRequestHeaders.Accept.TryParseAdd("application/vnd.github+json");
            return client;
        }

        private static bool IsGitHubWebHost(Uri uri)
        {
            return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                   && (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<HttpResponseMessage> SendWithAllowedRedirectsAsync(
            HttpClient client, string url, CancellationToken cancellationToken)
        {
            string current = url;
            for (int hop = 0; hop <= 5; hop++)
            {
                if (!Uri.TryCreate(current, UriKind.Absolute, out Uri uri) || !IsGitHubWebHost(uri))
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
                client, url, cancellationToken);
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

        #endregion

        #region Auto-update

        /// <summary>
        /// Startup entry point: keeps the standalone updater and its
        /// scheduled task in sync with the AutoUpdate setting, then installs
        /// a newer release immediately when one is available.
        /// Returns true when the updater was started and this process should exit.
        /// </summary>
        public async Task<bool> TryAutoUpdateOnStartupAsync()
        {
            try
            {
                return await TryAutoUpdateOnStartupCoreAsync();
            }
            catch (Exception ex)
            {
                // A failed update check must never take startup down with it.
                Trace.WriteLine("Auto-update startup check failed: " + ex);
                return false;
            }
        }

        private async Task<bool> TryAutoUpdateOnStartupCoreAsync()
        {
            bool autoUpdateEnabled = Properties.LauncherSettings.Default.AutoUpdate;
            // Set by the updater when it relaunches this build after a
            // failed or no-op update, so startup does not retry the same
            // install immediately and loop. The update button is still
            // shown for a manual retry.
            bool skipAutoInstallOnce = string.Equals(
                Environment.GetEnvironmentVariable("BEDROCKLAUNCHER_SKIP_AUTOUPDATE_ONCE"),
                "1", StringComparison.Ordinal);

            string taskError = await Task.Run(() => AutoUpdater.SyncScheduledTask(autoUpdateEnabled));
            if (taskError != null && AutoUpdater.ShouldWarnAboutTaskFailure())
            {
                // Warn on registration failure and on removal failure
                // alike: a task that could not be deleted keeps updating
                // even though the setting is off.
                MessageBox.Show(
                    L(autoUpdateEnabled ? "Update_TaskRegisterFailed" : "Update_TaskRemoveFailed",
                        autoUpdateEnabled
                            ? "BedrockLauncher could not register its automatic update task, so updates will only be checked while this version is installed."
                            : "BedrockLauncher could not remove its automatic update task, so it may keep updating in the background. You can delete the \"BedrockLauncher AutoUpdate\" task in Task Scheduler.") + "\n\n"
                    + taskError,
                    L("AutoUpdate_Title", "BedrockLauncher Auto-Update"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (!await CheckForUpdatesAsync(true)) return false;
            if (LastCheckError != null)
            {
                // The "newer" verdict rests on a stale result from an
                // earlier check; never confirm/install against a version
                // this check could not verify. Offer the button instead.
                Trace.WriteLine("Auto-update: check failed, not auto-installing on stale data: " + LastCheckError);
                MainViewModel.Default.UpdateButton.ShowUpdateButton();
                return false;
            }
            RecordUpdateAvailableNotification();

            if (!autoUpdateEnabled || skipAutoInstallOnce)
            {
                MainViewModel.Default.UpdateButton.ShowUpdateButton();
                if (autoUpdateEnabled) ShowUpdateAvailableToast();
                return false;
            }

            GithubAsset asset = AutoUpdatePlanner.SelectZipAsset(LatestStableRelease);
            if (!AutoUpdatePlanner.ShouldAutoInstall(CurrentVersion, LatestStableRelease, AutoUpdater.GetLastFailedVersion())
                || AutoUpdatePlanner.GetExpectedSha256(asset) == null)
            {
                // Newer release exists but auto-install is not allowed for
                // it (already failed once, or no SHA-256 digest to verify
                // against); offer it manually instead of exiting into an
                // updater that would refuse anyway.
                MainViewModel.Default.UpdateButton.ShowUpdateButton();
                ShowUpdateAvailableToast();
                return false;
            }

            // Installing the official release erases this fork build and
            // all its added features, so even with automatic updates on
            // it needs an explicit Yes first. A version the user already
            // declined only gets the button and a toast.
            if (string.Equals(AutoUpdater.GetDeclinedVersion(), LatestStableRelease.tag_name,
                    StringComparison.OrdinalIgnoreCase))
            {
                MainViewModel.Default.UpdateButton.ShowUpdateButton();
                ShowUpdateAvailableToast();
                return false;
            }
            if (!ConfirmReplaceWithUpstream())
            {
                AutoUpdater.RecordDeclinedVersion(LatestStableRelease.tag_name);
                MainViewModel.Default.UpdateButton.ShowUpdateButton();
                return false;
            }

            Trace.WriteLine("Auto-update: user confirmed replacing this build with " + LatestStableRelease.tag_name);
            return StartUpdaterAndExit(force: false);
        }

        /// <summary>
        /// This build is a local fork. Installing an upstream release
        /// replaces it wholesale: Japanese localization, Easter eggs, the
        /// toolbox and every other fork-only feature disappear (only the
        /// standalone updater in data/autoupdate survives). Every path
        /// that can install an upstream release must say so and ask first;
        /// nothing may replace the fork silently.
        /// </summary>
        private static string ForkLossWarning() => L("Update_ForkLossWarning",
            "Note: this is a customized build. Installing the official release replaces it completely, and the added features (Japanese localization, Easter eggs, toolbox, etc.) will be gone.");

        /// <summary>Asks before replacing this fork build with the official
        /// release; records consent for the standalone updater on Yes.</summary>
        private bool ConfirmReplaceWithUpstream()
        {
            RecordUpdateAvailableNotification();
            MessageBoxResult answer = MessageBox.Show(
                L("Update_ConfirmUpstream",
                    "BedrockLauncher {0} is available (current version {1}).\n\n{2}\n\nDownload and install the official release now?",
                    LatestStableRelease.tag_name, CurrentVersion, ForkLossWarning()),
                L("Update_Title", "BedrockLauncher Updates"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return false;
            AutoUpdater.RecordForkReplaceConsent(LatestStableRelease.tag_name);
            return true;
        }

        /// <summary>
        /// Records "a newer launcher release exists" in the notification
        /// centre (data/notifications.json), once per version: startup,
        /// manual-check, confirm-dialog and toast paths all call this
        /// and the de-duplication key keeps it to a single entry.
        /// Notify never throws; failures are logged/toasted there, so
        /// update flow is unaffected.
        /// </summary>
        private void RecordUpdateAvailableNotification()
        {
            if (LatestStableRelease == null ||
                string.IsNullOrEmpty(LatestStableRelease.tag_name))
                return;
            string tag = LatestStableRelease.tag_name;
            ToolboxFeatures7.Notify(
                ExtraL10n.T(
                    $"ランチャー更新: BedrockLauncher {tag} が利用できます（現在 {CurrentVersion}）",
                    $"Launcher update: BedrockLauncher {tag} is available (current {CurrentVersion})"),
                dedupeKey: "launcher-update:" + tag);
        }

        /// <summary>In-app toast (bottom-right inside the window) warning
        /// that a newer official release exists but was not installed.</summary>
        private void ShowUpdateAvailableToast()
        {
            RecordUpdateAvailableNotification();
            try
            {
                InAppToast.Show(
                    L("Update_ToastTitle", "Official update available"),
                    L("Update_ToastBody",
                        "BedrockLauncher {0} is available. Installing it replaces this customized build and removes its added features, so it was not installed automatically.",
                        LatestStableRelease.tag_name),
                    seconds: 8, iconGlyph: "\u2191");
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Update toast failed: " + ex.Message);
            }
        }

        /// <summary>Manual "check for updates" with visible feedback.</summary>
        public async Task CheckManuallyAsync()
        {
            try
            {
                await CheckManuallyCoreAsync();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Manual update check failed: " + ex);
                MessageBox.Show(
                    L("Update_CheckFailed", "Could not check for updates. Check your internet connection and try again.") +
                    "\n\n" + ex.Message,
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task CheckManuallyCoreAsync()
        {
            bool updateAvailable = await CheckForUpdatesAsync();
            if (LastCheckError != null)
            {
                // This check failed; any LatestStableRelease is stale
                // data from an earlier check and must not be presented
                // as the current state.
                MessageBox.Show(
                    L("Update_CheckFailed", "Could not check for updates. Check your internet connection and try again.") +
                    "\n\n" + LastCheckError,
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (updateAvailable && LatestStableRelease != null)
            {
                RecordUpdateAvailableNotification();
                MainViewModel.Default.UpdateButton.ShowUpdateButton();
                MessageBox.Show(
                    L("Update_Available", "BedrockLauncher {0} is available (current version {1}).\n\nUse \"Get Updates\" to download and install it now.", LatestStableRelease.tag_name, CurrentVersion)
                    + "\n\n" + ForkLossWarning(),
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (LatestStableRelease != null && LastCheckError == null)
            {
                // Current build is the same as or newer than the official
                // latest: there is nothing to get, and downgrading or
                // reinstalling would only erase the fork features.
                bool newerThanUpstream = AutoUpdatePlanner.IsNewer(
                    NormalizeVersionString(LatestStableRelease.tag_name), CurrentVersion);
                MessageBox.Show(
                    newerThanUpstream
                        ? L("Update_NewerThanUpstream", "This build ({0}) is already newer than the latest official release ({1}). There is nothing to download.", CurrentVersion, LatestStableRelease.tag_name)
                        : L("Update_UpToDate", "BedrockLauncher is up to date (version {0}).", CurrentVersion),
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    L("Update_CheckFailed", "Could not check for updates. Check your internet connection and try again.") +
                    (string.IsNullOrEmpty(LastCheckError) ? "" : "\n\n" + LastCheckError),
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// Manual update button: downloads and installs the latest release
        /// through the standalone updater instead of opening the release page.
        /// </summary>
        public async void UpdateButton_Click(object sender, RoutedEventArgs e) =>
            await UpdateButtonAsync(sender, e);

        /// <summary>Awaitable form of <see cref="UpdateButton_Click"/> so
        /// callers (About page) can keep their busy state until the check
        /// and any confirmation dialog have really finished.</summary>
        public async Task UpdateButtonAsync(object sender, RoutedEventArgs e)
        {
            try
            {
                // Always recheck: the updater installs whatever is newest
                // when it runs, so the version shown in the confirmation
                // dialog must not be a stale one from hours ago.
                await CheckForUpdatesAsync();

                if (LatestStableRelease == null || LastCheckError != null)
                {
                    MessageBox.Show(
                        L("Update_CheckFailedOpenPage", "Could not check for updates. Opening the releases page instead."),
                        L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    JemExtensions.WebExtensions.LaunchWebLink(Constants.UPDATES_RELEASE_PAGE);
                    return;
                }

                bool newer = AutoUpdatePlanner.IsNewer(CurrentVersion, NormalizeVersionString(LatestStableRelease.tag_name));
                if (!newer)
                {
                    // Same as or newer than the official latest. Never
                    // offer a downgrade or reinstall here: replacing this
                    // fork build with the official one would erase all
                    // its added features for nothing.
                    bool newerThanUpstream = AutoUpdatePlanner.IsNewer(
                        NormalizeVersionString(LatestStableRelease.tag_name), CurrentVersion);
                    MessageBox.Show(
                        newerThanUpstream
                            ? L("Update_NewerThanUpstream", "This build ({0}) is already newer than the latest official release ({1}). There is nothing to download.", CurrentVersion, LatestStableRelease.tag_name)
                            : L("Update_SameAsUpstream", "This build is already the latest official version ({0}). There is nothing to download.", CurrentVersion),
                        L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                GithubAsset asset = AutoUpdatePlanner.SelectZipAsset(LatestStableRelease);
                if (asset == null || AutoUpdatePlanner.GetExpectedSha256(asset) == null)
                {
                    // The updater would refuse this release anyway; do not
                    // exit the launcher just to find that out.
                    MessageBox.Show(
                        L("Update_NoVerifiedDownload", "The latest release has no verified download (missing zip or SHA-256 digest), so it cannot be installed automatically. Opening the releases page instead."),
                        L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    JemExtensions.WebExtensions.LaunchWebLink(Constants.UPDATES_RELEASE_PAGE);
                    return;
                }

                if (!ConfirmReplaceWithUpstream()) return;

                StartUpdaterAndExit(force: false);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Manual update failed: " + ex);
                MessageBox.Show(
                    L("Update_StartFailed", "Could not start the update:\n{0}", ex.Message),
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private bool StartUpdaterAndExit(bool force)
        {
            if (Interlocked.Exchange(ref _updateInstallStarted, 1) == 1)
                return true; // Already handing over to the updater.

            if (MainDataModel.Default.PackageManager.isGameRunning)
            {
                Interlocked.Exchange(ref _updateInstallStarted, 0);
                MessageBox.Show(
                    L("Update_GameRunning", "Minecraft is running, so BedrockLauncher will not update right now. Close the game and try again."),
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Information);
                MainViewModel.Default.UpdateButton.ShowUpdateButton();
                return false;
            }

            if (!AutoUpdater.StartUpdate(force, out string error))
            {
                Interlocked.Exchange(ref _updateInstallStarted, 0);
                MessageBox.Show(
                    L("Update_UpdaterStartFailed", "Could not start the auto-updater:\n{0}\n\nOpening the releases page instead.", error),
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
                JemExtensions.WebExtensions.LaunchWebLink(Constants.UPDATES_RELEASE_PAGE);
                return false;
            }

            try
            {
                Properties.LauncherSettings.Default.Save();
            }
            catch (Exception ex)
            {
                // The updater is already waiting for this process to exit;
                // a settings-save failure must not strand it.
                Trace.WriteLine("Auto-update: could not save settings before exit: " + ex.Message);
            }
            try
            {
                Application.Current?.Dispatcher.Invoke(() => Application.Current.Shutdown());
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Auto-update: shutdown failed: " + ex);
                Interlocked.Exchange(ref _updateInstallStarted, 0);
                MessageBox.Show(
                    L("Update_StartFailed", "Could not start the update:\n{0}", ex.Message),
                    L("Update_Title", "BedrockLauncher Updates"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        #endregion

        private bool CompareUpdate()
        {
            string onlineTag = GetLatestTag();
            string localTag = CurrentVersion;
            Trace.WriteLine("Current tag: " + localTag);
            Trace.WriteLine("Latest tag: " + onlineTag);

            bool newer = IsVersionNewer(localTag, NormalizeVersionString(onlineTag));
            if (newer) Trace.WriteLine("New version available!");
            return newer;
        }

        public bool IsVersionNewer(string localVersionStr, string remoteVersionStr)
        {
            return AutoUpdatePlanner.IsNewer(
                NormalizeVersionString(localVersionStr), NormalizeVersionString(remoteVersionStr));
        }

        private async Task<List<GithubReleaseInfo>> GetUpdateNotes(string url)
        {
            using (var client = CreateGitHubClient())
            using (var response = await SendWithAllowedRedirectsAsync(
                       client, url, CancellationToken.None))
            {
                if (!response.IsSuccessStatusCode)
                {
                    string detail = string.Empty;
                    try
                    {
                        string body = await response.Content.ReadAsStringAsync();
                        detail = body.Length > 200 ? body.Substring(0, 200) : body;
                    }
                    catch { /* status alone is enough */ }
                    throw new HttpRequestException(
                        $"GitHub API returned {(int)response.StatusCode} {response.ReasonPhrase}. {detail}");
                }

                using Stream stream = await response.Content.ReadAsStreamAsync();
                using var memory = new MemoryStream();
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    if (memory.Length + read > 32L * 1024 * 1024)
                        throw new InvalidOperationException("GitHub API response is unexpectedly large.");
                    memory.Write(buffer, 0, read);
                }
                string json = Encoding.UTF8.GetString(memory.ToArray());
                return JsonConvert.DeserializeObject<List<GithubReleaseInfo>>(json)
                       ?? new List<GithubReleaseInfo>();
            }
        }
    }
}
