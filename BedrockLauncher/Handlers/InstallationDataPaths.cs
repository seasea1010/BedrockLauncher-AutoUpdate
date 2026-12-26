using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BedrockLauncher.UpdateProcessor.Enums;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Resolves where an installation's game data actually lives inside its
    /// packageData folder. There is no single "com.mojang root":
    ///
    /// - UWP: LocalState\games\com.mojang is linked to packageData itself, so
    ///   packageData IS the com.mojang folder (minecraftWorlds, resource_packs,
    ///   Screenshots, ... directly under it).
    /// - GDK: %APPDATA%\Minecraft Bedrock[ Preview] is linked to packageData,
    ///   and the game splits its data under Users\:
    ///     Users\&lt;account id&gt;\games\com.mojang  worlds, world templates,
    ///       custom skins, screenshots and settings, per signed-in account
    ///       (one folder per account, so several can exist);
    ///     Users\Shared\games\com.mojang          resource/behavior/skin
    ///       packs and development packs, shared by all accounts (also the
    ///       data of a signed-out player).
    /// - Legacy/imported layouts nest it as games\com.mojang or
    ///   LocalState\games\com.mojang under packageData.
    ///
    /// Reading therefore aggregates every root that exists, while writing
    /// routes each subfolder to the root the game reads it from. Picking one
    /// root for everything (the old behaviour, which only knew
    /// Users\Shared) made signed-in worlds and screenshots invisible.
    /// </summary>
    internal static class InstallationDataPaths
    {
        public const string WorldsFolderName = "minecraftWorlds";
        public const string ScreenshotsFolderName = "Screenshots";
        public const string ResourcePacksFolderName = "resource_packs";
        public const string BehaviorPacksFolderName = "behavior_packs";
        public const string SkinPacksFolderName = "skin_packs";
        public const string CustomSkinsFolderName = "custom_skins";
        public const string WorldTemplatesFolderName = "world_templates";

        /// <summary>Subfolders the GDK game keeps per signed-in account.</summary>
        private static readonly HashSet<string> PerAccountSubfolders =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                WorldsFolderName,
                WorldTemplatesFolderName,
                CustomSkinsFolderName,
                ScreenshotsFolderName,
                "minecraftpe",
            };

        private static readonly string[] RootMarkers =
        {
            WorldsFolderName, ResourcePacksFolderName, BehaviorPacksFolderName,
            SkinPacksFolderName, CustomSkinsFolderName, WorldTemplatesFolderName,
            ScreenshotsFolderName, "minecraftpe",
            "development_resource_packs", "development_behavior_packs",
            "development_skin_packs",
        };

        public static bool IsPerAccountSubfolder(string subfolder) =>
            subfolder != null && PerAccountSubfolders.Contains(subfolder);

        /// <summary>One com.mojang root inside an installation.</summary>
        internal sealed class Root
        {
            public string Path;
            /// <summary>Users\&lt;id&gt; folder name for GDK account roots, else null.</summary>
            public string AccountId;
            public bool IsShared;
            public bool IsAccount => AccountId != null;
        }

        /// <summary>
        /// Every com.mojang root that exists under packageData, account roots
        /// first (most recently used first), then Shared, then the UWP-direct
        /// and legacy nested layouts. Empty when nothing has been created yet.
        /// </summary>
        public static List<Root> FindRoots(string packageData)
        {
            var roots = new List<Root>();
            if (string.IsNullOrEmpty(packageData) || !Directory.Exists(packageData))
                return roots;

            string users = Path.Combine(packageData, "Users");
            if (Directory.Exists(users))
            {
                var accounts = new List<Root>();
                Root shared = null;
                foreach (string userDir in SafeEnumerateDirectories(users))
                {
                    if (IsReparsePoint(userDir)) continue;
                    string comMojang = Path.Combine(userDir, "games", "com.mojang");
                    if (!Directory.Exists(comMojang)) continue;
                    string name = Path.GetFileName(userDir);
                    if (string.Equals(name, "Shared", StringComparison.OrdinalIgnoreCase))
                        shared = new Root { Path = comMojang, IsShared = true };
                    else
                        accounts.Add(new Root { Path = comMojang, AccountId = name });
                }
                accounts.Sort((a, b) =>
                    LastUsedUtc(b.Path).CompareTo(LastUsedUtc(a.Path)));
                roots.AddRange(accounts);
                if (shared != null) roots.Add(shared);
            }

            // UWP layout: packageData itself is com.mojang. Only claim it
            // when it really holds game data, so an empty/GDK packageData
            // does not shadow the real roots above.
            if (RootMarkers.Any(m => Directory.Exists(Path.Combine(packageData, m))))
                AddIfNew(roots, new Root { Path = packageData });

            foreach (string nested in new[]
                     {
                         Path.Combine(packageData, "games", "com.mojang"),
                         Path.Combine(packageData, "LocalState", "games", "com.mojang"),
                     })
            {
                if (Directory.Exists(nested))
                    AddIfNew(roots, new Root { Path = nested });
            }

            return roots;
        }

        /// <summary>Paths of <see cref="FindRoots"/>, for existing callers.</summary>
        public static List<string> FindComMojangFolders(string packageData) =>
            FindRoots(packageData).Select(r => r.Path).ToList();

        /// <summary>
        /// Every existing &lt;root&gt;\subfolder across all roots, in root
        /// order. This is what list/read features must scan: worlds and
        /// screenshots live under each account root, packs under Shared
        /// (and possibly an account/UWP root), so no single folder has all.
        /// </summary>
        public static List<string> ExistingSubfolders(string packageData, string subfolder)
        {
            var result = new List<string>();
            foreach (Root root in FindRoots(packageData))
            {
                string path = Path.Combine(root.Path, subfolder);
                if (Directory.Exists(path) &&
                    !result.Contains(path, StringComparer.OrdinalIgnoreCase))
                    result.Add(path);
            }
            return result;
        }

        /// <summary>
        /// The folder a subfolder must be written to (import/open-folder):
        /// per-account data goes to the active account root, shared packs to
        /// Users\Shared, and a UWP/legacy installation keeps its single root.
        /// The returned path may not exist yet; callers create it.
        /// </summary>
        public static string SubfolderForWrite(string packageData, string subfolder,
            PackageType? packageType = null)
        {
            if (string.IsNullOrEmpty(packageData)) return null;
            List<Root> roots = FindRoots(packageData);
            Root target = RootForWrite(packageData, roots, subfolder, packageType);
            return Path.Combine(target.Path, subfolder);
        }

        /// <summary>
        /// The root <see cref="SubfolderForWrite"/> routes to. When no root
        /// exists yet (game never ran for this installation) the GDK shape is
        /// assumed only if a Users folder is present; otherwise packageData
        /// itself, matching the UWP link target.
        /// </summary>
        public static Root RootForWrite(string packageData, string subfolder,
            PackageType? packageType = null) =>
            RootForWrite(packageData, FindRoots(packageData), subfolder, packageType);

        private static Root RootForWrite(
            string packageData, List<Root> roots, string subfolder,
            PackageType? packageType)
        {
            // An installation can hold leftovers of the other layout (its
            // version was switched between UWP and GDK). When the caller
            // knows the version's package type, writes follow that layout;
            // reads still aggregate every root so nothing stays invisible.
            bool gdkLayout = packageType.HasValue
                ? packageType.Value == PackageType.GDK
                : roots.Any(r => r.IsAccount || r.IsShared) ||
                  Directory.Exists(Path.Combine(packageData, "Users"));
            if (gdkLayout)
            {
                if (IsPerAccountSubfolder(subfolder))
                {
                    Root account = roots.FirstOrDefault(r => r.IsAccount);
                    if (account != null) return account;
                    // Signed out / never signed in: Shared is that player's
                    // own data folder.
                }
                Root shared = roots.FirstOrDefault(r => r.IsShared);
                if (shared != null) return shared;
                return new Root
                {
                    Path = Path.Combine(packageData, "Users", "Shared",
                        "games", "com.mojang"),
                    IsShared = true,
                };
            }

            return roots.FirstOrDefault(r => !r.IsAccount && !r.IsShared)
                   ?? new Root { Path = packageData };
        }

        /// <summary>
        /// How recently the game used this root: its settings file is written
        /// on every run, so the newest minecraftpe\options.txt marks the
        /// account currently signed in. Falls back to the worlds folder.
        /// </summary>
        private static DateTime LastUsedUtc(string comMojang)
        {
            try
            {
                string options = Path.Combine(comMojang, "minecraftpe", "options.txt");
                if (File.Exists(options))
                    return File.GetLastWriteTimeUtc(options);
                string worlds = Path.Combine(comMojang, WorldsFolderName);
                if (Directory.Exists(worlds))
                    return Directory.GetLastWriteTimeUtc(worlds);
                return Directory.GetLastWriteTimeUtc(comMojang);
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static void AddIfNew(List<Root> roots, Root candidate)
        {
            string full = Normalize(candidate.Path);
            if (!roots.Any(r => Normalize(r.Path) == full))
                roots.Add(candidate);
        }

        private static string Normalize(string path)
        {
            try { path = Path.GetFullPath(path); } catch { /* keep as-is */ }
            return path.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar).ToLowerInvariant();
        }

        private static IEnumerable<string> SafeEnumerateDirectories(string path)
        {
            try { return Directory.EnumerateDirectories(path).ToList(); }
            catch { return Enumerable.Empty<string>(); }
        }

        private static bool IsReparsePoint(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch { return true; }
        }
    }
}
