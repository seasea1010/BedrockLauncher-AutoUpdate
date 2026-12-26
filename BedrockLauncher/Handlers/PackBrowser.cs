using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Pack browser back-end: MCPEDL (HTML parsing, no official API) and
    /// CurseForge (official API, user-supplied key), plus the record of
    /// where each installed pack came from so updates can be checked.
    /// </summary>
    internal static class PackBrowserL10n
    {
        public static bool IsJapanese =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
        public static string T(string ja, string en) => IsJapanese ? ja : en;
    }

    internal sealed class PackListing
    {
        public string Source;            // "mcpedl" / "curseforge"
        public string Id;                // MCPEDL slug or CurseForge mod id
        public string Name;
        public string Author;
        public string Summary;
        public string ThumbnailUrl;
        public string PageUrl;
        public long Downloads;
        public string Category;          // Addons / Texture Packs / ...
        public List<string> GameVersions = new List<string>();
        public DateTime? Updated;
    }

    internal sealed class PackFileChoice
    {
        public string FileName;
        public string DownloadUrl;       // null when no direct link
        public long Size;
        public string Sha1;              // CurseForge hashes (algo 1)
        public string FileId;            // CurseForge file id / MCPEDL file name
        public DateTime? FileDate;
        public List<string> GameVersions = new List<string>();
        public string NoDirectLinkReason;
    }

    internal sealed class PackSourceRecord
    {
        public string InstallationKey;   // profileUUID + "/" + directory name
        public string Source;
        public string SourceId;
        public string PageUrl;
        public string PackName;
        public string ManifestUuid;
        public string ManifestVersion;   // "1.2.3"
        public string FileId;
        public string FileName;
        public DateTime? FileDate;
        public string InstalledFolder;   // folder name under resource/behavior_packs
        public bool UpdateAvailable;
        public string UpdateFileId;
        public string UpdateFileName;
        public DateTime? UpdateFileDate;
    }

    internal sealed class PackBrowserSettings
    {
        /// <summary>
        /// CurseForge API key in plain text, in memory only. It is never
        /// written to disk as-is: PackSourceStore.SaveSettings DPAPI-
        /// encrypts it into <see cref="CurseForgeApiKeyProtected"/>, and
        /// [JsonIgnore] keeps it out of any other serialization (logs /
        /// diagnostics / settings export).
        /// </summary>
        [JsonIgnore]
        public string CurseForgeApiKey = "";

        /// <summary>
        /// Base64 of the DPAPI-encrypted (DataProtectionScope.CurrentUser)
        /// API key, as stored in pack-browser-settings.json. Also
        /// [JsonIgnore]: the store reads/writes this field explicitly, so
        /// serializing the settings object anywhere else leaks neither the
        /// key nor its encrypted blob.
        /// </summary>
        [JsonIgnore]
        public string CurseForgeApiKeyProtected;

        /// <summary>
        /// True when a stored blob exists but could not be decrypted on
        /// this PC / Windows user. The blob is kept untouched until the
        /// user explicitly re-enters or clears the key.
        /// </summary>
        [JsonIgnore]
        public bool CurseForgeApiKeyDecryptFailed;

        public bool AutoCheckUpdates = true;
        public int? CurseForgeGameId;
        public Dictionary<string, int> CurseForgeClassIds = new Dictionary<string, int>();

        /// <summary>Explicit user-initiated removal, including an undecryptable blob.</summary>
        public void ClearCurseForgeApiKey()
        {
            CurseForgeApiKey = "";
            CurseForgeApiKeyProtected = null;
            CurseForgeApiKeyDecryptFailed = false;
        }
    }

    /// <summary>
    /// The stored CurseForge API key could not be decrypted (typically the
    /// data folder was moved to another PC or Windows user). Carries the
    /// rest of the settings so callers can show the error, guide the user
    /// to re-enter the key, and save it without losing other settings or
    /// silently discarding the undecryptable blob.
    /// </summary>
    internal sealed class PackBrowserApiKeyDecryptException : InvalidOperationException
    {
        public PackBrowserSettings Settings { get; }

        public PackBrowserApiKeyDecryptException(string message,
            PackBrowserSettings settings, Exception inner)
            : base(message, inner) => Settings = settings;
    }

    internal static class PackSourceStore
    {
        private static string DataDir =>
            MainDataModel.Default.FilePaths.ExecutableDataDirectory;
        private static string SourcesPath => Path.Combine(DataDir, "pack-sources.json");
        private static string SettingsPath => Path.Combine(DataDir, "pack-browser-settings.json");
        private static readonly object Gate = new object();

        public static List<PackSourceRecord> LoadSources()
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(SourcesPath)) return new List<PackSourceRecord>();
                    return JsonConvert.DeserializeObject<List<PackSourceRecord>>(
                        File.ReadAllText(SourcesPath)) ?? new List<PackSourceRecord>();
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        "pack-sources.json を読めませんでした: ", "Could not read pack-sources.json: ") + ex.Message, ex);
                }
            }
        }

        public static void SaveSources(List<PackSourceRecord> records)
        {
            lock (Gate) WriteAtomic(SourcesPath, JsonConvert.SerializeObject(records, Formatting.Indented));
        }

        public static PackBrowserSettings LoadSettings()
        {
            lock (Gate)
            {
                if (!File.Exists(SettingsPath)) return new PackBrowserSettings();
                var settings = new PackBrowserSettings();
                string legacyPlaintextKey;
                try
                {
                    var token = JToken.Parse(File.ReadAllText(SettingsPath));
                    if (token.Type == JTokenType.Null) return settings;
                    var json = (JObject)token;
                    var autoCheck = json["AutoCheckUpdates"];
                    if (autoCheck != null && autoCheck.Type != JTokenType.Null)
                        settings.AutoCheckUpdates = autoCheck.Value<bool>();
                    var gameId = json["CurseForgeGameId"];
                    if (gameId != null && gameId.Type != JTokenType.Null)
                        settings.CurseForgeGameId = gameId.Value<int>();
                    var classIds = json["CurseForgeClassIds"];
                    if (classIds != null && classIds.Type != JTokenType.Null)
                        settings.CurseForgeClassIds =
                            classIds.ToObject<Dictionary<string, int>>()
                            ?? new Dictionary<string, int>();
                    settings.CurseForgeApiKeyProtected =
                        json["CurseForgeApiKeyProtected"]?.Value<string>();
                    legacyPlaintextKey = json["CurseForgeApiKey"]?.Value<string>();
                }
                catch (Exception ex)
                {
                    // Keep the unreadable file aside: returning defaults and
                    // letting a later save overwrite it would silently lose
                    // the stored API key.
                    try
                    {
                        File.Copy(SettingsPath, SettingsPath + ".corrupt-" +
                            DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: false);
                    }
                    catch { }
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        "pack-browser-settings.json を読めませんでした（コピーを残しました）: ",
                        "Could not read pack-browser-settings.json (a copy was kept): ") + ex.Message, ex);
                }

                if (!string.IsNullOrEmpty(settings.CurseForgeApiKeyProtected))
                {
                    try
                    {
                        settings.CurseForgeApiKey =
                            UnprotectApiKey(settings.CurseForgeApiKeyProtected);
                    }
                    catch (Exception ex) when (ex is CryptographicException
                                                || ex is FormatException)
                    {
                        // Another PC / Windows user (or a damaged blob):
                        // surface it and let the user re-enter the key.
                        // The blob and the file are left exactly as they
                        // are; nothing is silently deleted here.
                        settings.CurseForgeApiKey = "";
                        settings.CurseForgeApiKeyDecryptFailed = true;
                        throw new PackBrowserApiKeyDecryptException(PackBrowserL10n.T(
                            "保存済みのCurseForge APIキーを復号できませんでした。別のPCや別のWindowsユーザーで保存されたキーは読み取れません。CurseForgeタブでキーを再入力して保存してね（保存済みの暗号化キーは消していません）: ",
                            "Could not decrypt the stored CurseForge API key. A key saved on another PC or Windows user cannot be read here. Re-enter and save the key on the CurseForge tab (the stored encrypted key was not deleted): ")
                            + ex.Message, settings, ex);
                    }
                }
                else if (!string.IsNullOrEmpty(legacyPlaintextKey))
                {
                    // Legacy plaintext field: take it as-is (it is not a
                    // blob to decrypt). The next SaveSettings encrypts it
                    // with DPAPI and no longer writes the plaintext field.
                    settings.CurseForgeApiKey = legacyPlaintextKey;
                }
                return settings;
            }
        }

        public static void SaveSettings(PackBrowserSettings settings)
        {
            lock (Gate)
            {
                string plaintext = settings.CurseForgeApiKey?.Trim() ?? "";
                if (plaintext.Length > 0)
                {
                    settings.CurseForgeApiKeyProtected = ProtectApiKey(plaintext);
                    settings.CurseForgeApiKeyDecryptFailed = false;
                }
                else if (!settings.CurseForgeApiKeyDecryptFailed)
                {
                    // No key (never set, or explicitly cleared in the UI):
                    // drop any blob. But when decryption failed and the
                    // user has neither re-entered nor cleared the key yet,
                    // an unrelated save must not silently delete the blob.
                    settings.CurseForgeApiKeyProtected = null;
                }

                var json = new JObject
                {
                    ["AutoCheckUpdates"] = settings.AutoCheckUpdates,
                    ["CurseForgeGameId"] = settings.CurseForgeGameId.HasValue
                        ? new JValue(settings.CurseForgeGameId.Value)
                        : JValue.CreateNull(),
                    ["CurseForgeClassIds"] = JObject.FromObject(
                        settings.CurseForgeClassIds ?? new Dictionary<string, int>()),
                };
                if (!string.IsNullOrEmpty(settings.CurseForgeApiKeyProtected))
                    json["CurseForgeApiKeyProtected"] = settings.CurseForgeApiKeyProtected;
                // Deliberately no plaintext "CurseForgeApiKey" field: this
                // also removes a migrated legacy plaintext key on save.
                WriteAtomic(SettingsPath, json.ToString(Formatting.Indented));
            }
        }

        private static string ProtectApiKey(string plaintext) =>
            Convert.ToBase64String(ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plaintext), null,
                DataProtectionScope.CurrentUser));

        private static string UnprotectApiKey(string protectedBase64) =>
            Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(protectedBase64), null,
                DataProtectionScope.CurrentUser));

        private static void WriteAtomic(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, text);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }

    internal static class PackVersionUtil
    {
        /// <summary>Leading dotted version from a launcher version name, e.g. "1.21.121".</summary>
        public static string ExtractGameVersion(string versionName)
        {
            if (string.IsNullOrWhiteSpace(versionName)) return null;
            var m = Regex.Match(versionName, @"\d+(?:\.\d+){1,3}");
            return m.Success ? m.Value : null;
        }

        public static int[] Parse(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return null;
            var parts = version.Trim().TrimStart('v', 'V').Split('.');
            var nums = new List<int>();
            foreach (string p in parts)
            {
                var m = Regex.Match(p, @"^\d+");
                if (!m.Success) return nums.Count > 0 ? nums.ToArray() : null;
                nums.Add(int.Parse(m.Value, CultureInfo.InvariantCulture));
            }
            return nums.Count > 0 ? nums.ToArray() : null;
        }

        public static int Compare(string a, string b)
        {
            int[] pa = Parse(a), pb = Parse(b);
            if (pa == null || pb == null) return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
            {
                int x = i < pa.Length ? pa[i] : 0;
                int y = i < pb.Length ? pb[i] : 0;
                if (x != y) return x.CompareTo(y);
            }
            return 0;
        }

        /// <summary>
        /// Compatibility of a pack listing with the installation's game
        /// version: "ok" / "unknown" / "ng". A listed version counts as
        /// compatible when it matches exactly or shares major.minor
        /// (Bedrock packs usually keep working across patch releases).
        /// </summary>
        public static string Compatibility(string gameVersion, IEnumerable<string> supported)
        {
            if (string.IsNullOrEmpty(gameVersion) || supported == null) return "unknown";
            var list = supported.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (list.Count == 0) return "unknown";
            int[] gv = Parse(gameVersion);
            foreach (string s in list)
            {
                if (string.Equals(s.Trim(), gameVersion, StringComparison.OrdinalIgnoreCase)) return "ok";
                int[] sv = Parse(s);
                if (gv != null && sv != null && gv.Length >= 2 && sv.Length >= 2 &&
                    gv[0] == sv[0] && gv[1] == sv[1]) return "ok";
            }
            return "ng";
        }
    }

    internal sealed class PackHttp
    {
        private static readonly HttpClient Client = Create();
        private static HttpClient Create()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            client.DefaultRequestHeaders.UserAgent.TryParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) BedrockLauncher");
            return client;
        }

        public static async Task<string> GetStringAsync(string url,
            IDictionary<string, string> headers = null, CancellationToken ct = default)
        {
            using var response = await SendFollowingRedirectsAsync(url, headers, ct);
            // Cap HTML/JSON bodies so a hostile or broken endpoint cannot
            // exhaust memory.
            const long maxBytes = 16L * 1024 * 1024;
            using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
            {
                if (memory.Length + read > maxBytes)
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        "応答が大きすぎます。", "Response is too large."));
                memory.Write(buffer, 0, read);
            }
            return Encoding.UTF8.GetString(memory.ToArray());
        }

        public static async Task<HttpResponseMessage> SendFollowingRedirectsAsync(
            string url, IDictionary<string, string> headers = null, CancellationToken ct = default)
        {
            string current = url;
            string originalHost = Uri.TryCreate(url, UriKind.Absolute, out var firstUri)
                ? firstUri.Host : null;
            for (int hop = 0; hop <= 5; hop++)
            {
                if (!Uri.TryCreate(current, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        "https 以外のURLは開きません: ", "Refusing non-https URL: ") + current);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                // Headers carry the CurseForge API key: never forward them
                // to a different host than the original request target.
                if (headers != null &&
                    string.Equals(uri.Host, originalHost, StringComparison.OrdinalIgnoreCase))
                    foreach (var kv in headers) request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                var response = await Client.SendAsync(request,
                    HttpCompletionOption.ResponseHeadersRead, ct);
                int code = (int)response.StatusCode;
                if (code == 429)
                {
                    response.Dispose();
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        "レート制限（429）に当たったので止めました。しばらく待ってから試してね。",
                        "Rate limited (429); stopped. Please wait a while and try again."));
                }
                if (code >= 300 && code < 400 && response.Headers.Location != null)
                {
                    string next = new Uri(uri, response.Headers.Location).ToString();
                    response.Dispose();
                    current = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    string body = "";
                    try { body = await response.Content.ReadAsStringAsync(ct); } catch { }
                    response.Dispose();
                    throw new InvalidOperationException(
                        $"HTTP {code} {uri.Host}: " +
                        (body.Length > 200 ? body.Substring(0, 200) : body));
                }
                return response;
            }
            throw new InvalidOperationException(PackBrowserL10n.T(
                "リダイレクトが多すぎます: ", "Too many redirects: ") + url);
        }

        /// <summary>Downloads to a temp file with progress; verifies size/SHA-1 when known.</summary>
        public static async Task<string> DownloadToTempAsync(string url, string fileName,
            long expectedSize, string expectedSha1, IProgress<double> progress,
            CancellationToken ct = default)
        {
            string safeName = string.Join("_", (fileName ?? "pack.mcpack")
                .Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "pack.mcpack";
            string dest = Path.Combine(Path.GetTempPath(),
                "BedrockLauncher-packdl-" + Guid.NewGuid().ToString("N"), safeName);
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            const long maxBytes = 500L * 1024 * 1024;
            try
            {
            using var response = await SendFollowingRedirectsAsync(url, null, ct);
            long total = response.Content.Headers.ContentLength ?? expectedSize;
            using (var input = await response.Content.ReadAsStreamAsync(ct))
            using (var output = new FileStream(dest, FileMode.Create, FileAccess.Write))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                {
                    done += read;
                    if (done > maxBytes)
                        throw new InvalidOperationException(PackBrowserL10n.T(
                            "ファイルが大きすぎます（500MB超）。", "File is too large (over 500 MB)."));
                    await output.WriteAsync(buffer, 0, read, ct);
                    if (total > 0) progress?.Report(Math.Min(1.0, (double)done / total));
                }
                if (expectedSize > 0 && done != expectedSize)
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        $"サイズが一致しません（{done} / {expectedSize} バイト）。",
                        $"Size mismatch ({done} / {expectedSize} bytes)."));
            }
            if (!string.IsNullOrWhiteSpace(expectedSha1))
            {
                using var sha = SHA1.Create();
                using var fs = File.OpenRead(dest);
                string actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                if (!string.Equals(actual, expectedSha1.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        "SHA-1 が一致しません。ダウンロードが壊れている可能性があります。",
                        "SHA-1 mismatch; the download may be corrupted."));
            }
            return dest;
            }
            catch
            {
                try { Directory.Delete(Path.GetDirectoryName(dest), true); } catch { }
                throw;
            }
        }
    }

    // ---------------- CurseForge ----------------

    internal static class CurseForgeClient
    {
        private const string Base = "https://api.curseforge.com/v1";

        private static Dictionary<string, string> Headers(string apiKey) =>
            new Dictionary<string, string>
            {
                ["x-api-key"] = apiKey,
                ["Accept"] = "application/json",
            };

        private static async Task<JObject> GetJsonAsync(string url, string apiKey, CancellationToken ct)
        {
            string text = await PackHttp.GetStringAsync(url, Headers(apiKey), ct);
            return JObject.Parse(text);
        }

        /// <summary>
        /// Discovers the Minecraft Bedrock gameId and its class ids
        /// (Addons / Texture Packs / ...) through the API itself, so no
        /// guessed constants are baked in. Cached in settings.
        /// </summary>
        public static async Task EnsureIdsAsync(PackBrowserSettings settings, CancellationToken ct = default)
        {
            string key = settings.CurseForgeApiKey?.Trim();
            if (string.IsNullOrEmpty(key))
                throw new InvalidOperationException(PackBrowserL10n.T(
                    "CurseForge のAPIキーが未設定です。console.curseforge.com でキーを取得して入力してね。",
                    "No CurseForge API key set. Get one at console.curseforge.com and enter it."));
            if (settings.CurseForgeGameId != null && settings.CurseForgeClassIds.Count > 0) return;

            var games = await GetJsonAsync(Base + "/games?pageSize=50", key, ct);
            var bedrock = (games["data"] as JArray)?.OfType<JObject>().FirstOrDefault(g =>
                string.Equals(g["slug"]?.Value<string>(), "minecraft-bedrock",
                    StringComparison.OrdinalIgnoreCase) ||
                (g["name"]?.Value<string>() ?? "").IndexOf("Bedrock", StringComparison.OrdinalIgnoreCase) >= 0);
            if (bedrock == null)
                throw new InvalidOperationException(PackBrowserL10n.T(
                    "CurseForge API のゲーム一覧に Minecraft Bedrock が見つかりませんでした。",
                    "Minecraft Bedrock was not found in the CurseForge games list."));
            settings.CurseForgeGameId = bedrock["id"].Value<int>();

            var categories = await GetJsonAsync(
                $"{Base}/categories?gameId={settings.CurseForgeGameId}&classesOnly=true", key, ct);
            settings.CurseForgeClassIds.Clear();
            foreach (var c in (categories["data"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                string name = c["name"]?.Value<string>();
                if (!string.IsNullOrEmpty(name))
                    settings.CurseForgeClassIds[name] = c["id"].Value<int>();
            }
            PackSourceStore.SaveSettings(settings);
        }

        public static async Task<List<PackListing>> SearchAsync(PackBrowserSettings settings,
            string query, string gameVersion, bool matchVersion, CancellationToken ct = default)
        {
            await EnsureIdsAsync(settings, ct);
            string key = settings.CurseForgeApiKey.Trim();
            // Addons (behavior+resource bundles) and Texture Packs are the
            // pack classes; fall back to every class if names differ.
            var classes = settings.CurseForgeClassIds
                .Where(kv => kv.Key.IndexOf("Addon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             kv.Key.IndexOf("Texture", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (classes.Count == 0) classes = settings.CurseForgeClassIds.ToList();

            var results = new List<PackListing>();
            foreach (var cls in classes)
            {
                string url = $"{Base}/mods/search?gameId={settings.CurseForgeGameId}" +
                    $"&classId={cls.Value}&pageSize=30&sortField=2&sortOrder=desc" +
                    (string.IsNullOrWhiteSpace(query) ? "" : "&searchFilter=" + Uri.EscapeDataString(query)) +
                    (matchVersion && !string.IsNullOrEmpty(gameVersion)
                        ? "&gameVersion=" + Uri.EscapeDataString(gameVersion) : "");
                var json = await GetJsonAsync(url, key, ct);
                foreach (var mod in (json["data"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    results.Add(ParseMod(mod, cls.Key));
            }
            return results
                .GroupBy(r => r.Id).Select(g => g.First())
                .OrderByDescending(r => r.Downloads).ToList();
        }

        private static PackListing ParseMod(JObject mod, string category)
        {
            var listing = new PackListing
            {
                Source = "curseforge",
                Id = mod["id"]?.Value<long>().ToString(CultureInfo.InvariantCulture),
                Name = mod["name"]?.Value<string>(),
                Summary = mod["summary"]?.Value<string>(),
                Downloads = mod["downloadCount"]?.Value<long>() ?? 0,
                Category = category,
                PageUrl = mod["links"]?["websiteUrl"]?.Value<string>(),
                ThumbnailUrl = mod["logo"]?["thumbnailUrl"]?.Value<string>()
                               ?? mod["logo"]?["url"]?.Value<string>(),
                Author = string.Join(", ", (mod["authors"] as JArray)?.OfType<JObject>()
                    .Select(a => a["name"]?.Value<string>()).Where(n => !string.IsNullOrEmpty(n))
                    ?? Enumerable.Empty<string>()),
            };
            if (DateTime.TryParse(mod["dateModified"]?.Value<string>(), out var modified))
                listing.Updated = modified;
            foreach (var f in (mod["latestFilesIndexes"] as JArray)?.OfType<JObject>()
                     ?? Enumerable.Empty<JObject>())
            {
                string gv = f["gameVersion"]?.Value<string>();
                if (!string.IsNullOrEmpty(gv) && !listing.GameVersions.Contains(gv))
                    listing.GameVersions.Add(gv);
            }
            return listing;
        }

        /// <summary>Newest file for a mod, preferring the installation's game version and Release type.</summary>
        public static async Task<PackFileChoice> GetLatestFileAsync(PackBrowserSettings settings,
            string modId, string gameVersion, CancellationToken ct = default)
        {
            await EnsureIdsAsync(settings, ct);
            string key = settings.CurseForgeApiKey.Trim();
            string url = $"{Base}/mods/{modId}/files?pageSize=50";
            var json = await GetJsonAsync(url, key, ct);
            var files = (json["data"] as JArray)?.OfType<JObject>().ToList()
                        ?? new List<JObject>();
            if (files.Count == 0)
                throw new InvalidOperationException(PackBrowserL10n.T(
                    "このプロジェクトにはファイルがありません。", "This project has no files."));

            JObject Pick(IEnumerable<JObject> pool) => pool
                .OrderByDescending(f => f["releaseType"]?.Value<int>() == 1)
                .ThenByDescending(f => f["fileDate"]?.Value<string>())
                .FirstOrDefault();

            JObject chosen = null;
            if (!string.IsNullOrEmpty(gameVersion))
                chosen = Pick(files.Where(f => (f["gameVersions"] as JArray)?
                    .Values<string>().Any(v => PackVersionUtil.Compatibility(gameVersion,
                        new[] { v }) == "ok") == true));
            chosen ??= Pick(files);

            var choice = new PackFileChoice
            {
                FileId = chosen["id"]?.Value<long>().ToString(CultureInfo.InvariantCulture),
                FileName = chosen["fileName"]?.Value<string>(),
                DownloadUrl = chosen["downloadUrl"]?.Value<string>(),
                Size = chosen["fileLength"]?.Value<long>() ?? 0,
                GameVersions = (chosen["gameVersions"] as JArray)?.Values<string>().ToList()
                               ?? new List<string>(),
            };
            if (DateTime.TryParse(chosen["fileDate"]?.Value<string>(), out var date))
                choice.FileDate = date;
            foreach (var hash in (chosen["hashes"] as JArray)?.OfType<JObject>()
                     ?? Enumerable.Empty<JObject>())
            {
                if (hash["algo"]?.Value<int>() == 1) // 1 = SHA-1
                    choice.Sha1 = hash["value"]?.Value<string>();
            }
            if (string.IsNullOrEmpty(choice.DownloadUrl))
                choice.NoDirectLinkReason = PackBrowserL10n.T(
                    "作者がサードパーティ配布を許可していないため、直接ダウンロードできません。プロジェクトページを開きます。",
                    "The author disabled third-party distribution, so there is no direct download. Opening the project page instead.");
            return choice;
        }
    }

    // ---------------- MCPEDL ----------------

    internal static class McpedlClient
    {
        private const string Base = "https://mcpedl.com";
        private static readonly HashSet<string> ReservedSlugs = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "category", "tag", "author", "page", "wp-admin", "wp-content", "wp-includes",
            "feed", "about", "contact", "privacy-policy", "terms", "login", "register",
            "search", "minecraft-version", "downloads",
        };

        // The site is a Nuxt app now: search results are loaded client-side
        // from its own public JSON API (the same endpoint the search page
        // itself calls), so scraping the search HTML finds nothing.
        // type_id: 1 = Add-On, 3 = Texture Pack.
        private const string ApiBase = "https://api.mcpedl.com/api";

        public static async Task<List<PackListing>> SearchAsync(string query, string kind,
            CancellationToken ct = default)
        {
            var perType = new List<List<PackListing>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Packs only: add-ons and texture packs, not maps/skins/seeds.
            // Both types are always queried (also for an empty browse
            // query): the screen promises add-ons AND texture packs, so
            // browsing must not silently show add-ons only. Results are
            // interleaved below so one type cannot crowd out the other.
            int[] typeIds = kind == "texture" ? new[] { 3, 1 } : new[] { 1, 3 };
            foreach (int typeId in typeIds)
            {
                var results = new List<PackListing>();
                perType.Add(results);
                string url = ApiBase + "/search/advanced?page=1&type_id=" + typeId +
                    (string.IsNullOrWhiteSpace(query)
                        ? "" : "&q=" + Uri.EscapeDataString(query.Trim()));
                string text = await PackHttp.GetStringAsync(url, null, ct);
                JObject json;
                try { json = JObject.Parse(text); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(PackBrowserL10n.T(
                        "MCPEDL の検索応答を読み取れませんでした: ",
                        "Could not read the MCPEDL search response: ") + ex.Message, ex);
                }
                foreach (var item in (json["results"] as JArray)?.OfType<JObject>()
                         ?? Enumerable.Empty<JObject>())
                {
                    string slug = item["slug"]?.Value<string>();
                    string title = item["title"]?.Value<string>();
                    if (string.IsNullOrEmpty(slug) || string.IsNullOrEmpty(title) ||
                        ReservedSlugs.Contains(slug) || !seen.Add(slug)) continue;
                    var listing = new PackListing
                    {
                        Source = "mcpedl",
                        Id = slug,
                        Name = Decode(title),
                        Author = item["display_name"]?.Value<string>(),
                        Summary = item["summary"]?.Value<string>(),
                        ThumbnailUrl = item["image"]?.Value<string>(),
                        PageUrl = Base + "/" + slug + "/",
                        Downloads = item["downloadCount"]?.Value<long>() ?? 0,
                        Category = (item["cf_tags"] as JArray)?.OfType<JObject>()
                            .FirstOrDefault()?["name"]?.Value<string>(),
                    };
                    if (DateTime.TryParse(item["updated_at"]?.Value<string>(),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal, out var updated))
                        listing.Updated = updated;
                    results.Add(listing);
                }
            }
            // Round-robin between add-ons and texture packs.
            var merged = new List<PackListing>();
            for (int i = 0; merged.Count < 40; i++)
            {
                bool added = false;
                foreach (var list in perType)
                {
                    if (i < list.Count && merged.Count < 40)
                    {
                        merged.Add(list[i]);
                        added = true;
                    }
                }
                if (!added) break;
            }
            return merged;
        }

        internal static List<PackListing> ParseListingPage(string html)
        {
            var results = new List<PackListing>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Detail links look like https://mcpedl.com/<slug>/ with a title
            // attribute or an <img> inside/nearby.
            foreach (Match m in Regex.Matches(html,
                @"<a[^>]+href=""https://mcpedl\.com/([a-z0-9][a-z0-9\-]*)/""([^>]*)>(.*?)</a>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                string slug = m.Groups[1].Value;
                if (ReservedSlugs.Contains(slug) || !seen.Add(slug)) continue;
                string attrs = m.Groups[2].Value;
                string inner = m.Groups[3].Value;
                string title = Regex.Match(attrs, @"title=""([^""]+)""").Groups[1].Value;
                string img = Regex.Match(inner, @"<img[^>]+src=""([^""]+)""").Groups[1].Value;
                if (string.IsNullOrEmpty(img))
                    img = Regex.Match(inner, @"<img[^>]+data-src=""([^""]+)""").Groups[1].Value;
                string text = StripTags(inner);
                string name = !string.IsNullOrWhiteSpace(title) ? Decode(title)
                    : text.Length > 0 && text.Length <= 120 ? text : null;
                if (name == null) { seen.Remove(slug); continue; }
                results.Add(new PackListing
                {
                    Source = "mcpedl",
                    Id = slug,
                    Name = name,
                    PageUrl = Base + "/" + slug + "/",
                    ThumbnailUrl = string.IsNullOrEmpty(img) ? null : Decode(img),
                });
                if (results.Count >= 40) break;
            }
            return results;
        }

        /// <summary>
        /// Reads a detail page: supported versions and the Latest Files
        /// download links. Direct links only when the page really contains
        /// one; ad-gated links are never circumvented.
        /// </summary>
        public static async Task<(List<string> Versions, List<PackFileChoice> Files, string Author)>
            GetDetailAsync(string pageUrl, CancellationToken ct = default)
        {
            string html = await PackHttp.GetStringAsync(pageUrl, null, ct);
            var versions = new List<string>();
            var versionSection = Regex.Match(html,
                @"Supported Minecraft Versions(.*?)(?:</ul>|Related|Installation Guides)",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (versionSection.Success)
            {
                foreach (Match v in Regex.Matches(versionSection.Groups[1].Value,
                    @">\s*(\d+(?:\.\d+){1,3})\s*<"))
                    if (!versions.Contains(v.Groups[1].Value)) versions.Add(v.Groups[1].Value);
            }

            string author = null;
            var authorMatch = Regex.Match(html, @"By\s+<a[^>]*>([^<]+)</a>",
                RegexOptions.IgnoreCase);
            if (authorMatch.Success) author = Decode(authorMatch.Groups[1].Value.Trim());

            var files = new List<PackFileChoice>();
            foreach (Match m in Regex.Matches(html,
                @"href=""(https://[^""]+\.(?:mcpack|mcaddon|mcworld|zip)(?:\?[^""]*)?)""",
                RegexOptions.IgnoreCase))
            {
                string href = Decode(m.Groups[1].Value);
                string fileName = Uri.UnescapeDataString(
                    href.Split('?')[0].Split('/').Last());
                if (files.Any(f => f.DownloadUrl == href)) continue;
                files.Add(new PackFileChoice
                {
                    FileName = fileName,
                    FileId = fileName,
                    DownloadUrl = href,
                    GameVersions = new List<string>(versions),
                });
            }
            return (versions, files, author);
        }

        private static string StripTags(string html) =>
            Decode(Regex.Replace(html, "<[^>]+>", " ")).Trim();

        private static string Decode(string text) =>
            WebUtility.HtmlDecode(text ?? "").Replace("\u00a0", " ").Trim();
    }
}
