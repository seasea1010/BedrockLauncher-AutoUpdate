using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BedrockLauncher.Classes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// LeviLamina (LiteLDev/LeviLamina) client support, in the same
    /// per-installation toggle framework as ModLoader / ForceCloseOreUI.
    ///
    /// How LeviLamina actually loads on the client (verified against the
    /// official docs and the lip.toml of LiteLDev/LeviLamina, 2026-12-26):
    ///  - LeviLamina is never installed by itself; LeviLauncher / lip install
    ///    it together with its dependencies for one exact game version.
    ///  - The client zip contains mods/LeviLamina/{LeviLamina.dll,
    ///    manifest.json} with manifest type "preload-native".
    ///  - Dependencies (client side of lip.toml): PreLoader (PreLoader.dll
    ///    next to the exe), PeEditor (patches Minecraft.Windows.exe's import
    ///    table in place: `PeEditor.exe -mb --exe Minecraft.Windows.exe
    ///    --inplace`, leaving Minecraft.Windows.exe.bak), CrashLogger
    ///    (mods/LeviLamina/CrashLogger.exe), levilamina-loc
    ///    (mods/LeviLamina/lang/), bedrock-runtime-data (bedrock_runtime_data
    ///    next to the exe).
    ///  - Each LeviLamina release supports exactly one game version
    ///    (the github.com/LiteLDev/minecraft dependency in lip.toml).
    ///
    /// This integration mirrors that layout: it downloads the same packages
    /// from LiteLDev GitHub releases, deploys them with the same
    /// hash-recorded, foreign-file-preserving sync as the DLL mods, backs
    /// the game exe up before PeEditor patches it, and restores the exe and
    /// removes only our files when the toggle is off. If no LeviLamina
    /// release matches the installation's game version, it says so and
    /// launches without it instead of guessing.
    /// </summary>
    public static partial class ModLoaderIntegration
    {
        private const long MaxPackageBytes = 100L * 1024 * 1024;
        private const string LeviExeBackupName = "Minecraft.Windows.exe.bedrocklauncher-backup";

        // ------------------------------------------------------------ toggle

        public static bool GetLeviLaminaToggle(string installationUuid)
        {
            if (string.IsNullOrEmpty(installationUuid)) return false;
            lock (Gate)
            {
                var store = LoadStore(out bool corrupt);
                WarnStoreCorruptOnce(corrupt);
                var entry = (store["installations"] as JObject)?[installationUuid] as JObject;
                return entry?.Value<bool?>("leviLamina") ?? false;
            }
        }

        public static void SetLeviLaminaToggle(string installationUuid, bool enabled)
        {
            if (string.IsNullOrEmpty(installationUuid))
                throw new ArgumentException("Installation UUID is empty.", nameof(installationUuid));
            lock (Gate)
            {
                var store = LoadStore(out bool corrupt);
                var installations = Section(store, "installations");
                var entry = installations[installationUuid] as JObject ?? new JObject();
                entry["leviLamina"] = enabled;
                installations[installationUuid] = entry;
                SaveStore(store);
                WarnStoreCorruptOnce(corrupt);
            }
        }

        // ------------------------------------------------------------ cache

        private sealed class LeviPackage
        {
            public string Tag;              // LeviLamina tag, e.g. v26.60.14
            public string GameVersion;      // e.g. 1.26.60
            public string CacheDir;         // extracted staging folder
            public List<string> Files;      // relative paths, '/'-separated
        }

        private static string LeviCacheRoot => Path.Combine(CacheDir, "levilamina");

        /// <summary>
        /// Makes sure a LeviLamina build matching <paramref name="version"/>
        /// is downloaded and staged. Returns null on success, otherwise a
        /// user-facing error (including "no matching release").
        /// </summary>
        private static async Task<string> EnsureLeviCacheAsync(MCVersion version, bool forceRefresh)
        {
            try
            {
                if (!Version.TryParse(version?.Name, out var gameVersion))
                    return L("Mod_LeviBadVersion",
                        "この起動構成のゲームバージョンを判定できないため、LeviLaminaを配置できません。",
                        "Could not determine this installation's game version, so LeviLamina cannot be placed.");

                string wanted = $"{gameVersion.Major}.{gameVersion.Minor}.{Math.Max(gameVersion.Build, 0)}";

                lock (Gate)
                {
                    var cached = ReadLeviCacheRecord();
                    if (!forceRefresh && cached != null && cached.GameVersion == wanted &&
                        cached.Files.All(f => File.Exists(Path.Combine(cached.CacheDir, f.Replace('/', Path.DirectorySeparatorChar)))))
                        return null;
                }

                SetProgress(L("Mod_LeviChecking",
                    "対応するLeviLaminaを確認中…", "Checking for a matching LeviLamina…"));

                var match = await FindMatchingLeviReleaseAsync(wanted);
                if (match == null)
                    return string.Format(L("Mod_LeviNoMatch",
                        "ゲームバージョン {0} に対応するLeviLaminaが見つかりませんでした（各LeviLaminaは対応ゲームバージョンが1つだけです）。対応バージョンは https://levimc.org/LeviLamina/versions/ で確認できます。",
                        "No LeviLamina release matches game version {0} (each LeviLamina supports exactly one game version). See https://levimc.org/LeviLamina/versions/ for the supported versions."),
                        wanted);

                SetProgress(string.Format(L("Mod_Downloading", "{0} をダウンロード中…", "Downloading {0}…"),
                    "LeviLamina " + match.Tag));
                var package = await DownloadLeviPackageAsync(match);

                lock (Gate)
                {
                    var store = LoadStore(out _);
                    var cache = Section(store, "cache");
                    cache["leviLamina"] = new JObject
                    {
                        ["tag"] = package.Tag,
                        ["gameVersion"] = package.GameVersion,
                        ["files"] = new JArray(package.Files),
                        ["downloadedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
                    };
                    SaveStore(store);
                }
                Trace.WriteLine($"ModLoaderIntegration: staged LeviLamina {package.Tag} for game {wanted}.");
                return null;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ModLoaderIntegration: LeviLamina prepare failed: " + ex);
                return "LeviLamina: " + ex.Message;
            }
            finally
            {
                SetProgress(null);
            }
        }

        private static LeviPackage ReadLeviCacheRecord()
        {
            var store = LoadStore(out _);
            var entry = (store["cache"] as JObject)?["leviLamina"] as JObject;
            if (entry == null) return null;
            string tag = entry.Value<string>("tag");
            if (string.IsNullOrEmpty(tag)) return null;
            return new LeviPackage
            {
                Tag = tag,
                GameVersion = entry.Value<string>("gameVersion"),
                CacheDir = Path.Combine(LeviCacheRoot, tag),
                Files = (entry["files"] as JArray)?.Values<string>().ToList() ?? new List<string>()
            };
        }

        private sealed class LeviRelease
        {
            public string Tag;
            public string GameVersion;
            public Dictionary<string, string> Deps; // repo name -> version spec
        }

        /// <summary>
        /// Walks recent LeviLamina tags and reads each tag's lip.toml to find
        /// one whose client-side minecraft dependency matches. Nothing is
        /// guessed: the version mapping comes from the repository itself.
        /// </summary>
        private static async Task<LeviRelease> FindMatchingLeviReleaseAsync(string wantedGameVersion)
        {
            using var client = CreateClient();
            string atom = await GetStringCheckedAsync(client,
                "https://github.com/LiteLDev/LeviLamina/releases.atom");
            var tags = Regex.Matches(atom, @"/LiteLDev/LeviLamina/releases/tag/([^""<\s]+)")
                .Cast<Match>()
                .Select(m => Uri.UnescapeDataString(m.Groups[1].Value))
                .Distinct()
                .Take(12)
                .ToList();

            foreach (string tag in tags)
            {
                string lipToml;
                try
                {
                    lipToml = await GetStringCheckedAsync(client,
                        $"https://raw.githubusercontent.com/LiteLDev/LeviLamina/{Uri.EscapeDataString(tag)}/lip.toml");
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"ModLoaderIntegration: lip.toml for {tag} unreadable: {ex.Message}");
                    continue;
                }

                var deps = ParseClientDeps(lipToml);
                if (deps == null) continue;
                if (!deps.TryGetValue("minecraft", out string game) &&
                    !deps.TryGetValue("bds", out game))
                    continue;
                if (game == wantedGameVersion)
                    return new LeviRelease { Tag = tag, GameVersion = game, Deps = deps };
            }
            return null;
        }

        /// <summary>Extracts the client-side dependency table from lip.toml.</summary>
        private static Dictionary<string, string> ParseClientDeps(string lipToml)
        {
            // Variants are [[variants.""]] blocks; find the one whose
            // side = "client", then its [variants."".deps] table.
            var blocks = Regex.Split(lipToml, @"(?=\[\[variants\.)");
            foreach (string block in blocks)
            {
                if (!Regex.IsMatch(block, @"side\s*=\s*""client""")) continue;
                var depsMatch = Regex.Match(block,
                    @"\[variants\.""\""\.deps\](.*?)(?=\n\[|\z)", RegexOptions.Singleline);
                if (!depsMatch.Success) continue;
                var deps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in Regex.Matches(depsMatch.Groups[1].Value,
                             @"""github\.com/LiteLDev/([^""]+)""\s*=\s*""([^""]+)"""))
                    deps[m.Groups[1].Value] = m.Groups[2].Value;
                return deps.Count > 0 ? deps : null;
            }
            return null;
        }

        /// <summary>Resolves a lip version spec ("1.16.8", "1.4.*") to a tag.</summary>
        private static async Task<string> ResolveDepTagAsync(HttpClient client, string repo, string spec)
        {
            if (!spec.Contains("*")) return "v" + spec.TrimStart('v');
            string prefix = "v" + spec.Replace("*", "").TrimEnd('.');
            string atom = await GetStringCheckedAsync(client,
                $"https://github.com/LiteLDev/{repo}/releases.atom");
            var tags = Regex.Matches(atom,
                    $@"/LiteLDev/{Regex.Escape(repo)}/releases/tag/([^""<\s]+)")
                .Cast<Match>()
                .Select(m => Uri.UnescapeDataString(m.Groups[1].Value))
                .Where(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return tags
                .OrderByDescending(t => ParseTagVersion(t), Comparer<Version>.Default)
                .FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"No {repo} release matches '{spec}'.");
        }

        private static async Task<LeviPackage> DownloadLeviPackageAsync(LeviRelease release)
        {
            string staging = Path.Combine(LeviCacheRoot, release.Tag);
            string tmpStaging = staging + ".tmp-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(tmpStaging);
            var files = new List<string>();
            try
            {
                using var client = CreateClient();

                async Task AddFromZipAsync(string repo, string tag, string assetName,
                    Func<string, string> mapEntry)
                {
                    byte[] zip = await DownloadReleaseAssetAsync(client, repo, tag, assetName);
                    ExtractMapped(zip, tmpStaging, mapEntry, files);
                }

                // LeviLamina itself: LeviLamina/ -> mods/LeviLamina/
                // (the .pdb is skipped; it is large and not needed to play)
                await AddFromZipAsync("LeviLamina", release.Tag,
                    $"levilamina-{release.Tag}-client-release-windows-x64.zip",
                    entry => entry.StartsWith("LeviLamina/", StringComparison.OrdinalIgnoreCase) &&
                             !entry.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                        ? "mods/" + entry
                        : null);

                string Dep(string repo) =>
                    release.Deps.TryGetValue(repo, out string spec) ? spec : null;

                if (Dep("PreLoader") is string preSpec)
                {
                    string tag = await ResolveDepTagAsync(client, "PreLoader", preSpec);
                    await AddFromZipAsync("PreLoader", tag,
                        $"preloader-{tag}-windows-x64.zip",
                        entry => entry.EndsWith("/PreLoader.dll", StringComparison.OrdinalIgnoreCase) ||
                                 entry.Equals("PreLoader.dll", StringComparison.OrdinalIgnoreCase)
                            ? "PreLoader.dll" : null);
                }

                if (Dep("PeEditor") is string peSpec)
                {
                    string tag = await ResolveDepTagAsync(client, "PeEditor", peSpec);
                    await AddFromZipAsync("PeEditor", tag, "peeditor-windows-x64.zip",
                        entry => entry.EndsWith("PeEditor.exe", StringComparison.OrdinalIgnoreCase)
                            ? "PeEditor.exe" : null);
                }

                if (Dep("CrashLogger") is string crashSpec)
                {
                    string tag = await ResolveDepTagAsync(client, "CrashLogger", crashSpec);
                    await AddFromZipAsync("CrashLogger", tag, "CrashLogger-windows-x64.zip",
                        entry => entry.EndsWith("CrashLogger.exe", StringComparison.OrdinalIgnoreCase)
                            ? "mods/LeviLamina/CrashLogger.exe" : null);
                }

                if (Dep("bedrock-runtime-data") is string dataSpec)
                {
                    string tag = await ResolveDepTagAsync(client, "bedrock-runtime-data", dataSpec);
                    await AddFromZipAsync("bedrock-runtime-data", tag,
                        $"bedrock-runtime-data-{tag}-windows-x64.zip",
                        entry => entry.Equals("bedrock_runtime_data", StringComparison.OrdinalIgnoreCase)
                            ? "bedrock_runtime_data" : null);
                }

                if (Dep("levilamina-loc") is string locSpec)
                {
                    // type = "self" in its lip.toml: the language packs ship
                    // in the repository archive, lang/ -> mods/LeviLamina/lang/
                    string tag = await ResolveDepTagAsync(client, "levilamina-loc", locSpec);
                    byte[] zip = await DownloadCheckedAsync(client,
                        $"https://github.com/LiteLDev/levilamina-loc/archive/refs/tags/{Uri.EscapeDataString(tag)}.zip",
                        "levilamina-loc");
                    ExtractMapped(zip, tmpStaging, entry =>
                    {
                        var m = Regex.Match(entry, @"^[^/]+/lang/(.+)$");
                        return m.Success && !m.Groups[1].Value.EndsWith("/")
                            ? "mods/LeviLamina/lang/" + m.Groups[1].Value
                            : null;
                    }, files);
                }

                foreach (string required in new[]
                         { "mods/LeviLamina/LeviLamina.dll", "mods/LeviLamina/manifest.json",
                           "PreLoader.dll", "PeEditor.exe" })
                {
                    if (!files.Contains(required))
                        throw new InvalidOperationException(
                            $"LeviLamina package is missing {required}; refusing to deploy an incomplete set.");
                }

                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                Directory.Move(tmpStaging, staging);
                return new LeviPackage
                {
                    Tag = release.Tag,
                    GameVersion = release.GameVersion,
                    CacheDir = staging,
                    Files = files
                };
            }
            catch
            {
                try { if (Directory.Exists(tmpStaging)) Directory.Delete(tmpStaging, true); } catch { }
                throw;
            }
        }

        private static void ExtractMapped(byte[] zipBytes, string staging,
            Func<string, string> mapEntry, List<string> files)
        {
            using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith("/")) continue;
                string dest = mapEntry(name);
                if (dest == null) continue;
                // Destination paths are ours, but never trust them blindly.
                if (dest.Contains("..") || Path.IsPathRooted(dest))
                    throw new InvalidOperationException("Unsafe path in package: " + dest);
                total += entry.Length;
                if (total > MaxPackageBytes * 3)
                    throw new InvalidOperationException("Package extracts to an unreasonable size.");
                string target = Path.Combine(staging, dest.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var input = entry.Open())
                using (var output = File.Create(target))
                    input.CopyTo(output);
                if (!files.Contains(dest)) files.Add(dest);
            }
        }

        /// <summary>
        /// Downloads one release asset, verifying the sha256 digest printed
        /// on the expanded_assets page when present (same approach as the
        /// DLL mods).
        /// </summary>
        private static async Task<byte[]> DownloadReleaseAssetAsync(
            HttpClient client, string repo, string tag, string assetName)
        {
            string html = await GetStringCheckedAsync(client,
                $"https://github.com/LiteLDev/{repo}/releases/expanded_assets/{Uri.EscapeDataString(tag)}");
            var match = Regex.Match(html,
                @"href=""(/LiteLDev/" + Regex.Escape(repo) + @"/releases/download/" +
                Regex.Escape(Uri.EscapeDataString(tag)) + "/" +
                Regex.Escape(assetName) + @")""",
                RegexOptions.IgnoreCase);
            if (!match.Success)
                throw new InvalidOperationException(
                    $"{repo} {tag} has no '{assetName}' asset.");
            string tail = html.Substring(match.Index, Math.Min(4000, html.Length - match.Index));
            var digest = Regex.Match(tail, @"sha256:([a-f0-9]{64})", RegexOptions.IgnoreCase);

            byte[] bytes = await DownloadCheckedAsync(client,
                "https://github.com" + match.Groups[1].Value, repo + " " + assetName);
            if (digest.Success)
            {
                string actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                if (actual != digest.Groups[1].Value.ToLowerInvariant())
                    throw new InvalidOperationException(
                        $"{repo} {assetName}: SHA-256 mismatch. The file was discarded.");
            }
            return bytes;
        }

        private static async Task<byte[]> DownloadCheckedAsync(HttpClient client, string url, string what)
        {
            for (int hop = 0; hop <= 5; hop++)
            {
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    throw new InvalidOperationException(
                        "GitHub rate-limited the download (HTTP 429). Try again later.");
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 &&
                    response.Headers.Location != null)
                {
                    var next = new Uri(new Uri(url), response.Headers.Location);
                    if (next.Scheme != Uri.UriSchemeHttps ||
                        !(next.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                          next.Host.Equals("codeload.github.com", StringComparison.OrdinalIgnoreCase) ||
                          next.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                          next.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException($"Refusing to follow a redirect to {next.Host}.");
                    url = next.ToString();
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException(
                        $"GitHub returned HTTP {(int)response.StatusCode} for {what}.");
                if (response.Content.Headers.ContentLength is long length && length > MaxPackageBytes)
                    throw new InvalidOperationException($"{what} is unexpectedly large ({length} bytes).");

                using var stream = await response.Content.ReadAsStreamAsync();
                using var memory = new MemoryStream();
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    memory.Write(buffer, 0, read);
                    if (memory.Length > MaxPackageBytes)
                        throw new InvalidOperationException($"{what} exceeded the size limit while downloading.");
                }
                return memory.ToArray();
            }
            throw new InvalidOperationException("Too many redirects while downloading " + what + ".");
        }

        // ------------------------------------------------------------ folder sync

        /// <summary>
        /// Deploys or removes the LeviLamina file set in the game folder and
        /// patches/restores Minecraft.Windows.exe. Called from SyncFolder
        /// under Gate. Only hash-recorded files of ours are ever removed;
        /// foreign files are moved aside and restored (DeployFile /
        /// RemoveDeployed), and the exe is only restored when it is exactly
        /// the patched file we produced.
        /// </summary>
        private static void SyncLeviLamina(JObject store, JObject record, string exeDir, bool enabled)
        {
            void Persist() => SaveStore(store);
            string exePath = Path.Combine(exeDir, "Minecraft.Windows.exe");
            string backupPath = Path.Combine(exeDir, LeviExeBackupName);

            if (!enabled)
            {
                // Restore the exe first so the game never starts patched
                // without its loader files.
                string patchedHash = record.Value<string>("leviExePatchedHash");
                if (patchedHash != null && File.Exists(exePath) && File.Exists(backupPath))
                {
                    if (Sha256Of(exePath) == patchedHash)
                    {
                        CopyAtomically(backupPath, exePath);
                        File.Delete(backupPath);
                        Trace.WriteLine("ModLoaderIntegration: restored Minecraft.Windows.exe from backup.");
                    }
                    else
                    {
                        Trace.WriteLine(
                            "ModLoaderIntegration: Minecraft.Windows.exe changed since patching; " +
                            "leaving it and the backup alone.");
                    }
                }
                record["leviExePatchedHash"] = null;
                record["leviExeOriginalHash"] = null;
                Persist();

                foreach (string rel in DeployedLeviFiles(record))
                {
                    RemoveDeployed(record, LeviSlot(rel),
                        Path.Combine(exeDir, rel.Replace('/', Path.DirectorySeparatorChar)), Persist);
                }
                record["leviFiles"] = new JArray();
                record["leviTag"] = null;
                Persist();
                return;
            }

            var package = ReadLeviCacheRecord();
            if (package == null || package.Files.Count == 0)
                throw new InvalidOperationException(
                    "LeviLamina is not downloaded yet. Toggle it on and press Play while online.");

            // Remove files from a previous LeviLamina version that are no
            // longer part of the set.
            foreach (string rel in DeployedLeviFiles(record).Except(package.Files))
            {
                RemoveDeployed(record, LeviSlot(rel),
                    Path.Combine(exeDir, rel.Replace('/', Path.DirectorySeparatorChar)), Persist);
            }

            foreach (string rel in package.Files)
            {
                string target = Path.Combine(exeDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                DeployFile(record, LeviSlot(rel),
                    Path.Combine(package.CacheDir, rel.Replace('/', Path.DirectorySeparatorChar)),
                    target, Persist);
            }
            record["leviFiles"] = new JArray(package.Files);
            record["leviTag"] = package.Tag;
            Persist();

            // Patch the exe unless it is already exactly our patched file.
            string currentHash = Sha256Of(exePath);
            if (record.Value<string>("leviExePatchedHash") == currentHash)
                return;

            if (!File.Exists(backupPath))
            {
                // First patch: keep a pristine copy of whatever exe is
                // there now (could already be patched by LeviLauncher;
                // then this backup is that state and OFF returns to it).
                File.Copy(exePath, backupPath);
                record["leviExeOriginalHash"] = currentHash;
                Persist();
            }

            string peEditor = Path.Combine(exeDir, "PeEditor.exe");
            var start = new ProcessStartInfo(peEditor, "-mb --exe Minecraft.Windows.exe --inplace")
            {
                WorkingDirectory = exeDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = Process.Start(start))
            {
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(60000))
                {
                    try { process.Kill(); } catch { }
                    throw new InvalidOperationException("PeEditor timed out while patching Minecraft.Windows.exe.");
                }
                Trace.WriteLine($"ModLoaderIntegration: PeEditor exit {process.ExitCode}: {output} {error}");
                if (process.ExitCode != 0)
                {
                    // Put the exe back exactly as it was.
                    try { CopyAtomically(backupPath, exePath); } catch { }
                    throw new InvalidOperationException(
                        $"PeEditor failed (exit {process.ExitCode}): {error.Trim()} {output.Trim()}".Trim());
                }
            }

            record["leviExePatchedHash"] = Sha256Of(exePath);
            Persist();
            Trace.WriteLine($"ModLoaderIntegration: LeviLamina {package.Tag} deployed and exe patched in '{exeDir}'.");
        }

        private static List<string> DeployedLeviFiles(JObject record) =>
            (record["leviFiles"] as JArray)?.Values<string>().ToList() ?? new List<string>();

        private static string LeviSlot(string relativePath) =>
            "levi:" + relativePath.Replace('/', '_').Replace('\\', '_');
    }
}
