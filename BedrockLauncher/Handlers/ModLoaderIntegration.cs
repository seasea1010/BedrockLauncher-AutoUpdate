using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using BedrockLauncher.Classes;
using BedrockLauncher.Enums;
using BedrockLauncher.UpdateProcessor.Enums;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Per-installation DLL mod toggles:
    ///  - ModLoader (Gotemba912/ModLoader): a winhttp.dll proxy placed next to
    ///    Minecraft.Windows.exe; loads every .dll in the mods/ folder.
    ///  - ForceCloseOreUI (QYCottage/ForceCloseOreUI): a mods/ DLL that closes
    ///    OreUI so the old UI comes back. Needs ModLoader.
    ///
    /// GDK packages only. The game folder is shared by every installation that
    /// uses the same version, so the files are re-synced to the launching
    /// installation's toggles right before each launch (PrepareBootstrap).
    ///
    /// Safety rules:
    ///  - Only files this launcher placed (recorded by SHA-256 in
    ///    data/mod-toggles.json) are ever removed.
    ///  - A foreign winhttp.dll / ForceCloseOreUI.dll is moved aside to a
    ///    recorded backup name before ours is placed, and restored when the
    ///    toggle goes off. A pre-existing file that happens to be identical
    ///    to the cached one is treated as the user's and never deleted.
    ///  - Downloads come only from the two GitHub repositories below, over
    ///    https, with a size cap, PE header check and sha256 verification
    ///    when the release page exposes a digest.
    /// </summary>
    public static partial class ModLoaderIntegration
    {
        private const string StoreFileName = "mod-toggles.json";
        private const string CacheFolderName = "mod-cache";
        private const long MaxDllBytes = 20L * 1024 * 1024;
        private const string BackupSuffix = ".bedrocklauncher-backup";

        private sealed class ModSource
        {
            public string Key;          // store key
            public string Owner;
            public string Repo;
            public string AssetName;    // expected release asset file name
            public string CacheFileName;
            public string DisplayName;
            public string FixedTag;     // non-null: always this tag
        }

        private static readonly ModSource ModLoaderSource = new ModSource
        {
            Key = "modLoader",
            Owner = "Gotemba912",
            Repo = "ModLoader",
            AssetName = "WINHTTP.dll",
            CacheFileName = "winhttp.dll",
            DisplayName = "ModLoader",
            FixedTag = "NoCommand"
        };

        private static readonly ModSource OreUiSource = new ModSource
        {
            Key = "forceCloseOreUi",
            Owner = "QYCottage",
            Repo = "ForceCloseOreUI",
            AssetName = "ForceCloseOreUI.dll",
            CacheFileName = "ForceCloseOreUI.dll",
            DisplayName = "ForceCloseOreUI",
            FixedTag = null
        };

        private static readonly object Gate = new object();
        private static bool _corruptWarned;

        // Toggles of the installation that is about to launch, keyed by its
        // packageData path (what GdkLaunchRequest carries). Set in
        // BeforePlayAsync, consumed in SyncForLaunch.
        private static string _pendingDataPath;
        private static bool _pendingModLoader;
        private static bool _pendingOreUi;
        private static bool _pendingLeviLamina;
        private static bool _pendingValid;
        private static bool _pendingSkip;

        // ------------------------------------------------------------ i18n

        private static bool Ja =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        private static string L(string key, string ja, string en)
        {
            try
            {
                var value = BedrockLauncher.Localization.Language.LanguageManager
                    .GetResource(key) as string;
                if (!string.IsNullOrEmpty(value) && value != key) return value;
            }
            catch { /* fall through to the built-in text */ }
            return Ja ? ja : en;
        }

        private static string Title => L("Mod_Title", "DLL mod", "DLL mods");

        private static void ShowInfo(string text) => Show(text, MessageBoxButton.OK, MessageBoxImage.Information);
        private static void ShowWarning(string text) => Show(text, MessageBoxButton.OK, MessageBoxImage.Warning);

        private static bool AskYesNo(string text) =>
            Show(text, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        private static MessageBoxResult Show(string text, MessageBoxButton buttons, MessageBoxImage icon)
        {
            var app = Application.Current;
            if (app?.Dispatcher == null || app.Dispatcher.CheckAccess())
                return MessageBox.Show(text, Title, buttons, icon);
            return app.Dispatcher.Invoke(() => MessageBox.Show(text, Title, buttons, icon));
        }

        // ------------------------------------------------------------ store

        private static string DataDir
        {
            get
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "data");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string CacheDir
        {
            get
            {
                string dir = Path.Combine(DataDir, CacheFolderName);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>Loads the store; a corrupt file is set aside (never silently
        /// overwritten) and the caller is told via <paramref name="corrupt"/>.</summary>
        private static JObject LoadStore(out bool corrupt)
        {
            corrupt = false;
            string path = Path.Combine(DataDir, StoreFileName);
            try
            {
                if (!File.Exists(path)) return new JObject();
                return JObject.Parse(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"ModLoaderIntegration: {StoreFileName} unreadable: {ex.Message}");
                if (ex is JsonException)
                {
                    corrupt = true;
                    try
                    {
                        File.Move(path, path + ".corrupt-" +
                            DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
                    }
                    catch (Exception moveEx)
                    {
                        Trace.WriteLine($"ModLoaderIntegration: could not set corrupt store aside: {moveEx.Message}");
                    }
                }
                return new JObject();
            }
        }

        private static void SaveStore(JObject store)
        {
            string path = Path.Combine(DataDir, StoreFileName);
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, store.ToString(Formatting.Indented));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static JObject Section(JObject store, string name)
        {
            if (store[name] is JObject section) return section;
            section = new JObject();
            store[name] = section;
            return section;
        }

        // ------------------------------------------------------------ toggles

        public static (bool modLoader, bool forceCloseOreUi) GetToggles(string installationUuid)
        {
            if (string.IsNullOrEmpty(installationUuid)) return (false, false);
            lock (Gate)
            {
                var store = LoadStore(out bool corrupt);
                WarnStoreCorruptOnce(corrupt);
                var entry = (store["installations"] as JObject)?[installationUuid] as JObject;
                if (entry == null) return (false, false);
                bool ore = entry.Value<bool?>("forceCloseOreUi") ?? false;
                bool loader = (entry.Value<bool?>("modLoader") ?? false) || ore;
                return (loader, ore);
            }
        }

        public static void SetToggles(string installationUuid, bool modLoader, bool forceCloseOreUi)
        {
            if (string.IsNullOrEmpty(installationUuid))
                throw new ArgumentException("Installation UUID is empty.", nameof(installationUuid));
            if (forceCloseOreUi) modLoader = true;
            lock (Gate)
            {
                var store = LoadStore(out bool corrupt);
                var installations = Section(store, "installations");
                installations[installationUuid] = new JObject
                {
                    ["modLoader"] = modLoader,
                    ["forceCloseOreUi"] = forceCloseOreUi
                };
                SaveStore(store);
                WarnStoreCorruptOnce(corrupt);
            }
        }

        private static void WarnStoreCorruptOnce(bool corrupt)
        {
            if (!corrupt || _corruptWarned) return;
            _corruptWarned = true;
            ShowWarning(L("Mod_StoreCorrupt",
                "mod設定ファイルが壊れていたため、退避して作り直しました。以前のトグル設定は初期化されています。",
                "The mod settings file was corrupt, so it was set aside and recreated. Previous toggle settings were reset."));
        }

        // ------------------------------------------------------------ play hooks

        /// <summary>
        /// Called at the top of PackageHandler.Play. Downloads the DLLs into
        /// the cache when needed and remembers the toggles for the file sync
        /// in SyncForLaunch. Returns false when the user chose to abort the
        /// launch (download failed and they did not want to play without mods).
        /// </summary>
        public static async Task<bool> BeforePlayAsync(BLProfile profile, MCVersion version, string dirPath)
        {
            try
            {
                lock (Gate) { _pendingValid = false; _pendingDataPath = null; }

                var installation = ResolveInstallation(dirPath);
                var (modLoader, oreUi) = installation == null
                    ? (false, false)
                    : GetToggles(installation.InstallationUUID);
                bool leviLamina = installation != null &&
                    GetLeviLaminaToggle(installation.InstallationUUID);

                // Remember the toggles even when both are off: SyncForLaunch
                // must remove previously deployed files for this launch.
                // When the installation cannot be resolved, leave pending
                // invalid so the sync is skipped instead of guessing "off".
                if (installation != null)
                {
                    lock (Gate)
                    {
                        _pendingDataPath = NormalizePath(dirPath);
                        _pendingModLoader = modLoader;
                        _pendingOreUi = oreUi;
                        _pendingLeviLamina = leviLamina;
                        _pendingValid = true;
                        _pendingSkip = false;
                    }
                }

                if (!modLoader && !oreUi && !leviLamina) return true;

                if (version == null || version.PackageType != PackageType.GDK)
                {
                    // Do not let SyncForLaunch act on stale toggles.
                    lock (Gate) { _pendingValid = false; _pendingDataPath = null; }
                    ShowWarning(L("Mod_GdkOnly",
                        "ModLoader / ForceCloseOreUI / LeviLamina はGDK版Minecraftのみ対応です。この起動構成はUWP版のため、mod無しで起動します。",
                        "ModLoader / ForceCloseOreUI / LeviLamina only support the GDK version of Minecraft. This installation is UWP, so it will launch without mods."));
                    return true;
                }

                if (IsGameRunning())
                {
                    // Already warned here; SyncForLaunch must not warn or sync again.
                    lock (Gate) { _pendingSkip = true; }
                    ShowWarning(L("Mod_GameRunning",
                        "Minecraftが起動中のため、modの配置は変更しません。今のゲームを終了してから起動し直すと反映されます。",
                        "Minecraft is already running, so mod files will not be changed. Restart the game to apply the toggle."));
                    return true;
                }

                var errors = await EnsureCacheAsync(modLoader, oreUi, forceRefresh: false);
                if (leviLamina)
                {
                    string leviError = await EnsureLeviCacheAsync(version, forceRefresh: false);
                    if (leviError != null) errors.Add(leviError);
                }
                if (errors.Count > 0)
                {
                    string detail = string.Join("\n", errors);
                    bool proceed = AskYesNo(string.Format(
                        L("Mod_DownloadFailed",
                            "modのダウンロードに失敗しました:\n{0}\n\nmod無しで起動しますか？",
                            "Downloading the mod failed:\n{0}\n\nLaunch without mods?"),
                        detail));
                    if (!proceed) return false;
                    // Play without mods: also make sure a previous sync does
                    // not leave them in place for this launch.
                    lock (Gate)
                    {
                        _pendingDataPath = NormalizePath(dirPath);
                        _pendingModLoader = false;
                        _pendingOreUi = false;
                        _pendingLeviLamina = false;
                        _pendingValid = true;
                        _pendingSkip = false;
                    }
                    return true;
                }

                Trace.WriteLine(
                    $"ModLoaderIntegration: '{installation?.DisplayName_Full}' toggles " +
                    $"modLoader={modLoader} forceCloseOreUi={oreUi} leviLamina={leviLamina}; the shared game folder " +
                    "will be synced to these right before launch.");
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ModLoaderIntegration.BeforePlayAsync failed: " + ex);
                bool proceed = AskYesNo(string.Format(
                    L("Mod_PrepareFailed",
                        "modの準備に失敗しました:\n{0}\n\nmod無しで起動しますか？",
                        "Preparing the mods failed:\n{0}\n\nLaunch without mods?"),
                    ex.Message));
                return proceed;
            }
        }

        /// <summary>
        /// Called from the GDK pipeline's PrepareBootstrap: the exact package
        /// is installed, activation has not happened yet. Syncs winhttp.dll
        /// and mods/ForceCloseOreUI.dll in the game folder to the launching
        /// installation's toggles. Throws InvalidOperationException when the
        /// user aborts after a sync failure.
        /// </summary>
        public static void SyncForLaunch(string installationDataPath, string packageInstallLocation)
        {
            bool modLoader, oreUi, leviLamina;
            lock (Gate)
            {
                if (_pendingValid && NormalizePath(installationDataPath) == _pendingDataPath)
                {
                    if (_pendingSkip)
                    {
                        _pendingValid = false;
                        _pendingSkip = false;
                        _pendingDataPath = null;
                        return;
                    }
                    modLoader = _pendingModLoader;
                    oreUi = _pendingOreUi;
                    leviLamina = _pendingLeviLamina;
                }
                else
                {
                    // Repair / install-only path, or Play was not the entry
                    // point: fall back to the installation's stored toggles.
                    var installation = ResolveInstallation(installationDataPath);
                    if (installation == null)
                    {
                        // Unknown installation (e.g. a plain version repair):
                        // do not guess "off" and strip the mods.
                        _pendingValid = false;
                        _pendingDataPath = null;
                        Trace.WriteLine(
                            "ModLoaderIntegration: installation unknown; mod sync skipped.");
                        return;
                    }
                    (modLoader, oreUi) = GetToggles(installation.InstallationUUID);
                    leviLamina = GetLeviLaminaToggle(installation.InstallationUUID);
                }
                _pendingValid = false;
                _pendingDataPath = null;
            }

            string exeDir = FindGameExeDirectory(packageInstallLocation);
            if (exeDir == null)
            {
                if (modLoader || oreUi || leviLamina)
                    ShowWarning(L("Mod_ExeNotFound",
                        "Minecraft.Windows.exe の場所が見つからなかったため、modを配置できませんでした。",
                        "Could not find Minecraft.Windows.exe, so the mods were not placed."));
                return;
            }

            if (IsGameRunning())
            {
                if (modLoader || oreUi || leviLamina)
                    ShowWarning(L("Mod_GameRunning",
                        "Minecraftが起動中のため、modの配置は変更しません。今のゲームを終了してから起動し直すと反映されます。",
                        "Minecraft is already running, so mod files will not be changed. Restart the game to apply the toggle."));
                return;
            }

            try
            {
                SyncFolder(exeDir, modLoader, oreUi, leviLamina);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ModLoaderIntegration.SyncForLaunch failed: " + ex);
                bool proceed = AskYesNo(string.Format(
                    L("Mod_SyncFailed",
                        "modの配置に失敗しました:\n{0}\n\nこのまま起動しますか？（modの状態は保証されません）",
                        "Placing the mod files failed:\n{0}\n\nLaunch anyway? (the mod state is not guaranteed)"),
                    ex.Message));
                if (!proceed)
                    throw new InvalidOperationException(
                        "Launch aborted by the user after a mod sync failure: " + ex.Message, ex);
            }
        }

        // ------------------------------------------------------------ folder sync

        private static void SyncFolder(string exeDir, bool modLoader, bool oreUi, bool leviLamina)
        {
            lock (Gate)
            {
                var store = LoadStore(out bool corrupt);
                WarnStoreCorruptOnce(corrupt);

                var folders = Section(store, "folders");
                string key = NormalizePath(exeDir);
                var record = folders[key] as JObject ?? new JObject();
                folders[key] = record;
                record["exeDir"] = exeDir;

                string winhttpPath = Path.Combine(exeDir, "winhttp.dll");
                string modsDir = Path.Combine(exeDir, "mods");
                string oreUiPath = Path.Combine(modsDir, "ForceCloseOreUI.dll");

                // Persist after every step: a crash or a locked file midway
                // must not lose the record of what was already placed/moved.
                void Persist() => SaveStore(store);

                if (modLoader)
                {
                    DeployFile(record, "winhttp", CachePath(ModLoaderSource), winhttpPath, Persist);
                    if (oreUi)
                    {
                        bool created = !Directory.Exists(modsDir);
                        Directory.CreateDirectory(modsDir);
                        if (created) record["modsFolderCreatedByUs"] = true;
                        Persist();
                        DeployFile(record, "oreUi", CachePath(OreUiSource), oreUiPath, Persist);
                    }
                    else
                    {
                        RemoveDeployed(record, "oreUi", oreUiPath, Persist);
                    }
                }
                else
                {
                    RemoveDeployed(record, "oreUi", oreUiPath, Persist);
                    RemoveDeployed(record, "winhttp", winhttpPath, Persist);
                    // Remove the mods folder only when we created it and it
                    // is now empty (user mods/config keep it alive).
                    if (!leviLamina &&
                        (record.Value<bool?>("modsFolderCreatedByUs") ?? false) &&
                        Directory.Exists(modsDir) &&
                        !Directory.EnumerateFileSystemEntries(modsDir).Any())
                    {
                        Directory.Delete(modsDir);
                        record["modsFolderCreatedByUs"] = false;
                    }
                }

                SyncLeviLamina(store, record, exeDir, leviLamina);

                SaveStore(store);
                Trace.WriteLine(
                    $"ModLoaderIntegration: synced '{exeDir}' modLoader={modLoader} forceCloseOreUi={oreUi} leviLamina={leviLamina}.");
            }
        }

        /// <summary>
        /// Places the cached DLL at <paramref name="targetPath"/>. A foreign
        /// file already there is moved to a recorded backup first; a file
        /// identical to the cache that we did not place is left alone and
        /// marked as the user's.
        /// </summary>
        private static void DeployFile(JObject record, string slot, string cachePath, string targetPath, Action persist)
        {
            if (!File.Exists(cachePath))
                throw new FileNotFoundException(
                    $"Cached mod DLL is missing: {cachePath}. Download it again from the toolbox.",
                    cachePath);

            string cacheHash = Sha256Of(cachePath);
            string placedHash = record.Value<string>(slot + "Hash");
            bool preExisting = record.Value<bool?>(slot + "PreExisting") ?? false;

            if (File.Exists(targetPath))
            {
                string currentHash = Sha256Of(targetPath);
                if (currentHash == cacheHash)
                {
                    if (placedHash == null && !preExisting)
                    {
                        // Identical file we never placed: it is the user's.
                        record[slot + "PreExisting"] = true;
                        persist();
                    }
                    else if (placedHash != null && placedHash != cacheHash)
                    {
                        record[slot + "Hash"] = cacheHash;
                        persist();
                    }
                    return;
                }

                if (placedHash != null && currentHash == placedHash)
                {
                    // Our older version: replace it in place.
                    CopyAtomically(cachePath, targetPath);
                    record[slot + "Hash"] = cacheHash;
                    record[slot + "PreExisting"] = false;
                    persist();
                    return;
                }

                // Foreign file: move it aside, never overwrite it. Record
                // the backup before placing ours, so a crash in between
                // still knows where the user's file went.
                string backupName = UniqueBackupName(targetPath);
                File.Move(targetPath, backupName);
                BackupList(record, slot).Add(Path.GetFileName(backupName));
                record[slot + "PreExisting"] = false;
                persist();
                Trace.WriteLine(
                    $"ModLoaderIntegration: moved foreign '{targetPath}' aside to '{backupName}'.");
            }

            CopyAtomically(cachePath, targetPath);
            record[slot + "Hash"] = cacheHash;
            record[slot + "PreExisting"] = false;
            persist();
        }

        private static JArray BackupList(JObject record, string slot)
        {
            if (record[slot + "Backups"] is JArray list) return list;
            list = new JArray();
            string single = record.Value<string>(slot + "Backup");
            if (!string.IsNullOrEmpty(single)) list.Add(single);
            record[slot + "Backups"] = list;
            record[slot + "Backup"] = null;
            return list;
        }

        /// <summary>
        /// Removes a file only when it is exactly the one we placed, then
        /// restores a recorded foreign backup if there is one.
        /// </summary>
        private static void RemoveDeployed(JObject record, string slot, string targetPath, Action persist)
        {
            string placedHash = record.Value<string>(slot + "Hash");
            bool preExisting = record.Value<bool?>(slot + "PreExisting") ?? false;

            if (File.Exists(targetPath) && placedHash != null && !preExisting)
            {
                string currentHash = Sha256Of(targetPath);
                if (currentHash == placedHash)
                {
                    File.Delete(targetPath);
                }
                else
                {
                    Trace.WriteLine(
                        $"ModLoaderIntegration: '{targetPath}' no longer matches the file we placed; leaving it alone.");
                    // The user replaced it; it is theirs now. Do not restore
                    // a backup over it either.
                    record[slot + "Hash"] = null;
                    persist();
                    return;
                }
            }

            record[slot + "Hash"] = null;
            record[slot + "PreExisting"] = false;
            persist();

            // Restore the most recent foreign backup; older ones stay
            // recorded (and on disk) rather than being forgotten.
            var backups = BackupList(record, slot);
            while (backups.Count > 0)
            {
                string backupName = backups[backups.Count - 1].Value<string>();
                string backupPath = Path.Combine(Path.GetDirectoryName(targetPath), backupName);
                if (!File.Exists(backupPath))
                {
                    Trace.WriteLine(
                        $"ModLoaderIntegration: recorded backup '{backupPath}' is gone; dropping the record.");
                    backups.RemoveAt(backups.Count - 1);
                    persist();
                    continue;
                }
                if (File.Exists(targetPath))
                {
                    // The user placed a new file; keep the backup recorded
                    // so a later OFF can still restore it.
                    break;
                }
                File.Move(backupPath, targetPath);
                backups.RemoveAt(backups.Count - 1);
                persist();
                Trace.WriteLine(
                    $"ModLoaderIntegration: restored '{backupPath}' to '{targetPath}'.");
                break;
            }
        }

        private static string UniqueBackupName(string targetPath)
        {
            string candidate = targetPath + BackupSuffix;
            if (!File.Exists(candidate)) return candidate;
            candidate = targetPath + BackupSuffix + "-" +
                        DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            if (!File.Exists(candidate)) return candidate;
            return targetPath + BackupSuffix + "-" + Guid.NewGuid().ToString("N");
        }

        private static void CopyAtomically(string source, string target)
        {
            string tmp = target + ".bedrocklauncher.tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(source, tmp);
                if (File.Exists(target)) File.Replace(tmp, target, null);
                else File.Move(tmp, target);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static string FindGameExeDirectory(string packageInstallLocation)
        {
            if (string.IsNullOrWhiteSpace(packageInstallLocation) ||
                !Directory.Exists(packageInstallLocation))
                return null;
            if (File.Exists(Path.Combine(packageInstallLocation, "Minecraft.Windows.exe")))
                return packageInstallLocation;
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(
                             packageInstallLocation, "*", SearchOption.AllDirectories))
                {
                    // Keep the search shallow: the exe sits at the package
                    // root in practice; a couple of levels is plenty.
                    string relative = dir.Substring(packageInstallLocation.Length)
                        .Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (relative.Split(Path.DirectorySeparatorChar).Length > 3) continue;
                    if (File.Exists(Path.Combine(dir, "Minecraft.Windows.exe")))
                        return dir;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Trace.WriteLine("ModLoaderIntegration: exe search failed: " + ex.Message);
            }
            return null;
        }

        private static bool IsGameRunning()
        {
            try
            {
                var processes = Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME);
                bool running = processes.Length > 0;
                foreach (var p in processes) p.Dispose();
                return running;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ModLoaderIntegration: process check failed: " + ex.Message);
                return false;
            }
        }

        private static BLInstallation ResolveInstallation(string dirPath)
        {
            try
            {
                string wanted = NormalizePath(dirPath);
                if (wanted.Length == 0) return null;
                var config = MainDataModel.Default.Config;
                if (config?.profiles == null) return null;
                foreach (var profile in config.profiles.Values)
                {
                    foreach (var inst in profile.Installations ?? Enumerable.Empty<BLInstallation>())
                    {
                        string candidate = MainDataModel.Default.FilePaths
                            .GetInstallationPackageDataPath(profile.UUID, inst.DirectoryName_Full);
                        if (NormalizePath(candidate) == wanted)
                            return inst;
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ModLoaderIntegration: installation resolve failed: " + ex.Message);
            }
            return null;
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try { path = Path.GetFullPath(path); } catch { }
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       .ToLowerInvariant();
        }

        // ------------------------------------------------------------ download / cache

        private static string CachePath(ModSource source) =>
            Path.Combine(CacheDir, source.CacheFileName);

        /// <summary>Ensures the needed DLLs are in the cache. Returns error
        /// messages (empty on success). Never throws.</summary>
        public static async Task<List<string>> EnsureCacheAsync(
            bool needModLoader, bool needOreUi, bool forceRefresh)
        {
            var errors = new List<string>();
            if (needModLoader)
            {
                string error = await EnsureOneAsync(ModLoaderSource, forceRefresh);
                if (error != null) errors.Add(error);
            }
            if (needOreUi)
            {
                string error = await EnsureOneAsync(OreUiSource, forceRefresh);
                if (error != null) errors.Add(error);
            }
            return errors;
        }

        private static async Task<string> EnsureOneAsync(ModSource source, bool forceRefresh)
        {
            try
            {
                string cachePath = CachePath(source);
                if (!forceRefresh && File.Exists(cachePath) && IsPeFile(cachePath))
                    return null;

                SetProgress(string.Format(
                    L("Mod_Downloading", "{0} をダウンロード中…", "Downloading {0}…"),
                    source.DisplayName));

                var release = await FetchReleaseAsync(source);
                byte[] bytes = await DownloadAssetAsync(source, release);

                if (release.Sha256 != null)
                {
                    string actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    if (actual != release.Sha256)
                        return $"{source.DisplayName}: SHA-256 mismatch " +
                               $"(expected {release.Sha256}, got {actual}). The file was discarded.";
                }
                if (!IsPeBytes(bytes))
                    return $"{source.DisplayName}: the downloaded file is not a Windows DLL (PE header missing). It was discarded.";

                string tmp = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(cachePath)) File.Replace(tmp, cachePath, null);
                    else File.Move(tmp, cachePath);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }

                lock (Gate)
                {
                    var store = LoadStore(out _);
                    var cache = Section(store, "cache");
                    cache[source.Key] = new JObject
                    {
                        ["tag"] = release.Tag,
                        ["asset"] = release.AssetName,
                        ["sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                        ["downloadedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
                    };
                    SaveStore(store);
                }

                Trace.WriteLine(
                    $"ModLoaderIntegration: cached {source.DisplayName} {release.Tag} ({bytes.Length} bytes).");
                return null;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"ModLoaderIntegration: {source.DisplayName} download failed: {ex}");
                return $"{source.DisplayName}: {ex.Message}";
            }
            finally
            {
                SetProgress(null);
            }
        }

        private sealed class ReleaseAsset
        {
            public string Tag;
            public string AssetName;
            public string DownloadUrl;
            public string Sha256;
        }

        /// <summary>
        /// Finds the release asset through releases.atom + expanded_assets
        /// (the GitHub API rate-limits easily; this matches UpdateHandler's
        /// fallback). ModLoader is pinned to its only tag; ForceCloseOreUI
        /// uses the highest version tag.
        /// </summary>
        private static async Task<ReleaseAsset> FetchReleaseAsync(ModSource source)
        {
            using var client = CreateClient();
            string tag = source.FixedTag;
            if (tag == null)
            {
                string atom = await GetStringCheckedAsync(client,
                    $"https://github.com/{source.Owner}/{source.Repo}/releases.atom");
                var tags = Regex.Matches(atom,
                        $@"/{Regex.Escape(source.Owner)}/{Regex.Escape(source.Repo)}/releases/tag/([^""<\s]+)")
                    .Cast<Match>()
                    .Select(m => Uri.UnescapeDataString(m.Groups[1].Value))
                    .Distinct()
                    .ToList();
                tag = tags
                    .OrderByDescending(t => ParseTagVersion(t), Comparer<Version>.Default)
                    .FirstOrDefault();
                if (tag == null)
                    throw new InvalidOperationException(
                        $"No releases found for {source.Owner}/{source.Repo}.");
            }

            string html = await GetStringCheckedAsync(client,
                $"https://github.com/{source.Owner}/{source.Repo}/releases/expanded_assets/" +
                Uri.EscapeDataString(tag));

            var matches = Regex.Matches(html,
                @"href=""(/" + Regex.Escape(source.Owner) + "/" + Regex.Escape(source.Repo) +
                @"/releases/download/" + Regex.Escape(Uri.EscapeDataString(tag)) +
                @"/([^""]+\.dll))""",
                RegexOptions.IgnoreCase);
            Match match = matches.Cast<Match>().FirstOrDefault(m =>
                string.Equals(Uri.UnescapeDataString(m.Groups[2].Value),
                    source.AssetName, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                string found = matches.Count == 0
                    ? "none"
                    : string.Join(", ", matches.Cast<Match>()
                        .Select(m => Uri.UnescapeDataString(m.Groups[2].Value)));
                throw new InvalidOperationException(
                    $"{source.DisplayName} {tag} has no '{source.AssetName}' asset (found: {found}).");
            }

            // The sha256 digest is printed near the asset link; search the
            // following chunk separately (a lazy optional group in the main
            // regex would happily match without it).
            string tail = html.Substring(match.Index,
                Math.Min(4000, html.Length - match.Index));
            var digestMatch = Regex.Match(tail, @"sha256:([a-f0-9]{64})", RegexOptions.IgnoreCase);
            string digest = digestMatch.Success
                ? digestMatch.Groups[1].Value.ToLowerInvariant()
                : null;

            return new ReleaseAsset
            {
                Tag = tag,
                AssetName = Uri.UnescapeDataString(match.Groups[2].Value),
                DownloadUrl = "https://github.com" + match.Groups[1].Value,
                Sha256 = digest
            };
        }

        private static Version ParseTagVersion(string tag)
        {
            string digits = tag.TrimStart('v', 'V');
            return Version.TryParse(digits, out var v) ? v : new Version(0, 0);
        }

        private static async Task<byte[]> DownloadAssetAsync(ModSource source, ReleaseAsset release)
        {
            string expectedPrefix =
                $"https://github.com/{source.Owner}/{source.Repo}/releases/download/";
            if (!release.DownloadUrl.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Refusing to download from an unexpected URL: {release.DownloadUrl}");

            using var client = CreateClient();
            string url = release.DownloadUrl;
            for (int hop = 0; hop <= 5; hop++)
            {
                using var response = await client.GetAsync(
                    url, HttpCompletionOption.ResponseHeadersRead);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    throw new InvalidOperationException(
                        "GitHub rate-limited the download (HTTP 429). Try again later.");
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 &&
                    response.Headers.Location != null)
                {
                    var next = new Uri(new Uri(url), response.Headers.Location);
                    if (next.Scheme != Uri.UriSchemeHttps ||
                        !(next.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                          next.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                          next.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new InvalidOperationException(
                            $"Refusing to follow a redirect to {next.Host}.");
                    }
                    url = next.ToString();
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException(
                        $"GitHub returned HTTP {(int)response.StatusCode} for {source.DisplayName}.");

                if (response.Content.Headers.ContentLength is long length && length > MaxDllBytes)
                    throw new InvalidOperationException(
                        $"{source.DisplayName} is unexpectedly large ({length} bytes); refusing to download.");

                using var stream = await response.Content.ReadAsStreamAsync();
                using var memory = new MemoryStream();
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    memory.Write(buffer, 0, read);
                    if (memory.Length > MaxDllBytes)
                        throw new InvalidOperationException(
                            $"{source.DisplayName} exceeded the {MaxDllBytes} byte limit while downloading.");
                }
                return memory.ToArray();
            }
            throw new InvalidOperationException("Too many redirects while downloading " + source.DisplayName + ".");
        }

        private static async Task<string> GetStringCheckedAsync(HttpClient client, string url)
        {
            using var response = await client.GetAsync(url);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new InvalidOperationException(
                    "GitHub rate-limited the request (HTTP 429). Try again later.");
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"GitHub returned HTTP {(int)response.StatusCode} for {url}.");
            return await response.Content.ReadAsStringAsync();
        }

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            client.DefaultRequestHeaders.UserAgent.TryParseAdd("BedrockLauncher-ModLoader");
            return client;
        }

        private static void SetProgress(string text)
        {
            try
            {
                var app = Application.Current;
                if (app?.Dispatcher == null) return;
                app.Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        MainDataModel.Default.ProgressBarState.SetProgressBarText(text);
                        MainDataModel.Default.ProgressBarState.SetProgressBarState(
                            text == null ? LauncherState.None : LauncherState.isDownloading);
                    }
                    catch { }
                });
            }
            catch { }
        }

        // ------------------------------------------------------------ PE / hash helpers

        private static bool IsPeFile(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                byte[] head = new byte[65536];
                int read = stream.Read(head, 0, head.Length);
                if (read < head.Length) Array.Resize(ref head, read);
                return IsPeBytes(head, stream.Length);
            }
            catch { return false; }
        }

        private static bool IsPeBytes(byte[] bytes) => IsPeBytes(bytes, bytes.Length);

        private static bool IsPeBytes(byte[] head, long totalLength)
        {
            if (totalLength < 512 || head.Length < 64) return false;
            if (head[0] != (byte)'M' || head[1] != (byte)'Z') return false;
            int peOffset = BitConverter.ToInt32(head, 0x3C);
            if (peOffset <= 0 || peOffset + 4 > head.Length) return false;
            return head[peOffset] == (byte)'P' && head[peOffset + 1] == (byte)'E' &&
                   head[peOffset + 2] == 0 && head[peOffset + 3] == 0;
        }

        private static string Sha256Of(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        // ------------------------------------------------------------ toolbox entry

        [ModuleInitializer]
        internal static void RegisterToolboxEntry()
        {
            try
            {
                BedrockLauncher.Pages.Toolbox.ToolboxRegistry.Register(
                    "Mod", "Mods",
                    "ModLoader / ForceCloseOreUI を更新",
                    "Update ModLoader / ForceCloseOreUI",
                    "DLL modを最新版に再ダウンロードして、キャッシュの状態を表示します",
                    "Re-download the DLL mods and show the cache status",
                    () => _ = UpdateModsFromToolboxAsync());
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ModLoaderIntegration: toolbox registration failed: " + ex.Message);
            }
        }

        private static async Task UpdateModsFromToolboxAsync()
        {
            try
            {
                string before = CacheStatusText();
                var errors = await EnsureCacheAsync(
                    needModLoader: true, needOreUi: true, forceRefresh: true);
                string after = CacheStatusText();
                if (errors.Count > 0)
                {
                    ShowWarning(string.Format(
                        L("Mod_UpdateFailed",
                            "modの更新に失敗しました:\n{0}\n\n現在のキャッシュ:\n{1}",
                            "Updating the mods failed:\n{0}\n\nCurrent cache:\n{1}"),
                        string.Join("\n", errors), after));
                }
                else
                {
                    ShowInfo(string.Format(
                        L("Mod_Updated",
                            "modを最新版に更新しました。次回プレイ時に反映されます。\n\n更新前:\n{0}\n\n更新後:\n{1}",
                            "The mods were updated. They apply on the next launch.\n\nBefore:\n{0}\n\nAfter:\n{1}"),
                        before, after));
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ModLoaderIntegration: toolbox update failed: " + ex);
                ShowWarning(ex.Message);
            }
        }

        private static string CacheStatusText()
        {
            lock (Gate)
            {
                var store = LoadStore(out _);
                var cache = store["cache"] as JObject;
                string Line(ModSource source)
                {
                    var entry = cache?[source.Key] as JObject;
                    string path = CachePath(source);
                    if (entry == null || !File.Exists(path))
                        return $"{source.DisplayName}: " +
                               L("Mod_NotDownloaded", "未ダウンロード", "not downloaded");
                    return $"{source.DisplayName}: {entry.Value<string>("tag")} " +
                           $"({new FileInfo(path).Length} bytes, sha256 {entry.Value<string>("sha256")?.Substring(0, 12)}…)";
                }
                return Line(ModLoaderSource) + "\n" + Line(OreUiSource);
            }
        }
    }
}
