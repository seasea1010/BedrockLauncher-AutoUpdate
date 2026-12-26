using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BedrockLauncher.Core
{
    /// <summary>
    /// Pure decision logic for launcher self-updates. Kept free of WPF and
    /// network dependencies so it can be unit tested directly.
    /// </summary>
    public static class AutoUpdatePlanner
    {
        /// <summary>Folder inside the install directory that must never be overwritten.</summary>
        public const string DataFolderName = "data";

        /// <summary>Folder inside the install directory holding the previous version for rollback.</summary>
        public const string BackupFolderName = ".bedrocklauncher-backup";

        public static bool TryParseVersion(string value, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(value)) return false;

            string text = value.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(1);

            // Tags may carry a suffix such as "-beta"; only the numeric part compares.
            int suffixIndex = text.IndexOf('-');
            if (suffixIndex > 0) text = text.Substring(0, suffixIndex);

            return Version.TryParse(text, out version);
        }

        public static bool IsNewer(string currentVersion, string candidateVersion)
        {
            return TryParseVersion(currentVersion, out Version current)
                   && TryParseVersion(candidateVersion, out Version candidate)
                   && candidate > current;
        }

        /// <summary>
        /// Picks the newest stable release from the main repository list.
        /// Beta-repository entries (isBeta) and prereleases never auto-install,
        /// and the winner is chosen by version number, not list order.
        /// </summary>
        public static GithubReleaseInfo SelectLatestStableRelease(IEnumerable<GithubReleaseInfo> releases)
        {
            if (releases == null) return null;

            GithubReleaseInfo best = null;
            Version bestVersion = null;

            foreach (GithubReleaseInfo release in releases)
            {
                if (release == null || release.prerelease || release.isBeta) continue;
                if (!TryParseVersion(release.tag_name, out Version version)) continue;
                if (bestVersion == null || version > bestVersion)
                {
                    best = release;
                    bestVersion = version;
                }
            }

            return best;
        }

        /// <summary>
        /// Picks the downloadable launcher zip from a release. Only HTTPS
        /// downloads from the official GitHub release area are accepted.
        /// </summary>
        public static GithubAsset SelectZipAsset(GithubReleaseInfo release)
        {
            if (release?.assets == null) return null;

            List<GithubAsset> candidates = release.assets
                .Where(asset => asset != null
                                && !string.IsNullOrEmpty(asset.name)
                                && asset.name.StartsWith("BedrockLauncher", StringComparison.OrdinalIgnoreCase)
                                && asset.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                                && IsOfficialDownloadUrl(asset.browser_download_url))
                .ToList();

            if (candidates.Count == 0) return null;

            string exactName = "BedrockLauncher-" + release.tag_name + ".zip";
            GithubAsset exact = candidates.FirstOrDefault(
                asset => string.Equals(asset.name, exactName, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            // Fall back to the largest matching zip; the release normally ships exactly one.
            return candidates.OrderByDescending(asset => asset.size).First();
        }

        public static bool IsOfficialDownloadUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
            return uri.AbsolutePath.StartsWith(
                "/BedrockLauncher/BedrockLauncher/releases/download/",
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether startup may install this release without asking. A version
        /// that already failed once is skipped so a broken update cannot loop
        /// on every launch; manual update remains available.
        /// </summary>
        public static bool ShouldAutoInstall(string currentVersion, GithubReleaseInfo release, string lastFailedVersion)
        {
            if (release == null) return false;
            if (!IsNewer(currentVersion, release.tag_name)) return false;
            if (!string.IsNullOrEmpty(lastFailedVersion)
                && string.Equals(lastFailedVersion, release.tag_name, StringComparison.OrdinalIgnoreCase))
                return false;
            return SelectZipAsset(release) != null;
        }

        /// <summary>Returns the expected lowercase SHA-256 hex digest, or null when absent/invalid.</summary>
        public static string GetExpectedSha256(GithubAsset asset)
        {
            string digest = asset?.digest;
            if (string.IsNullOrWhiteSpace(digest)) return null;

            const string prefix = "sha256:";
            if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;

            string hex = digest.Substring(prefix.Length).Trim().ToLowerInvariant();
            if (hex.Length != 64) return null;
            foreach (char c in hex)
            {
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isHex) return null;
            }
            return hex;
        }

        /// <summary>
        /// Resolves a zip entry to a path inside the destination directory,
        /// rejecting absolute paths and ".." escapes (zip-slip).
        /// </summary>
        public static bool TryGetSafeExtractionPath(string destinationDirectory, string entryFullName, out string targetPath)
        {
            targetPath = null;
            if (string.IsNullOrEmpty(destinationDirectory) || string.IsNullOrEmpty(entryFullName)) return false;

            string normalizedEntry = entryFullName.Replace('\\', '/');
            if (normalizedEntry.StartsWith("/", StringComparison.Ordinal)) return false;
            if (normalizedEntry.Length >= 2 && normalizedEntry[1] == ':') return false;

            string destinationFull = Path.GetFullPath(destinationDirectory);
            string combined = Path.GetFullPath(Path.Combine(destinationFull, normalizedEntry.Replace('/', Path.DirectorySeparatorChar)));

            string destinationWithSeparator = destinationFull.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? destinationFull
                : destinationFull + Path.DirectorySeparatorChar;

            if (!combined.StartsWith(destinationWithSeparator, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(combined, destinationFull, StringComparison.OrdinalIgnoreCase))
                return false;

            targetPath = combined;
            return true;
        }

        /// <summary>Top-level install-directory entries the updater must leave untouched.</summary>
        public static bool IsPreservedEntryName(string name)
        {
            return string.Equals(name, DataFolderName, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(name, BackupFolderName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
