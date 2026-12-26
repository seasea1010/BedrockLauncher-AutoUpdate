using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;
using BedrockLauncher.Classes;
using BedrockLauncher.ViewModels;
using BedrockLauncher.UpdateProcessor.Enums;
using System.Diagnostics;

namespace BedrockLauncher.Handlers
{
    public class PathHandler
    {
        #region Strings

        public string UserDataFileName { get => "user_profile.json"; }
        public string SettingsFileName { get => "settings.json"; }
        public string WinStoreVersionsDBFileName { get => "winstore_versions.json"; }
        public string CommunityVersionsDBFileName { get => "community_versions.json"; }
        public string GdkLinksVersionsDBFileName { get => "gdk_links_versions.json"; }
        public string GdkVersionsDBFileName { get => "gdk_versions.json"; }
        public string AppDataFolderName { get => ".minecraft_bedrock"; }
        public string InstallationsFolderName { get => "installations"; }
        public string InstallersFolder => Path.Combine(CurrentLocation, InstallationsFolderName) + Path.DirectorySeparatorChar;
        public string PackageDataFolderName { get => "packageData"; }
        public string IconCacheFolderName { get => "icon_cache"; }

        #endregion

        #region Common Paths

        public string CurrentLocation { get => (Properties.LauncherSettings.Default.PortableMode ? ExecutableDataDirectory : GetFixedPath()); }
        public string ExecutableDataDirectory
        {
            get
            {
                string path = Path.Combine(AppContext.BaseDirectory, "data");
                try { Directory.CreateDirectory(path); } catch { /* read-only install folder */ }
                return path;
            }
        }
        public string DefaultLocation { get => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppDataFolderName); }
        public string VersionsFolder => Path.Combine(CurrentLocation, "versions") + Path.DirectorySeparatorChar;
        public string ThemesFolder => Path.Combine(CurrentLocation, "themes") + Path.DirectorySeparatorChar;

        #endregion

        #region Dynamic Paths

        private string GetFixedPath()
        {
            string fixedDirectory = Properties.LauncherSettings.Default.FixedDirectory;
            if (string.IsNullOrWhiteSpace(fixedDirectory))
                fixedDirectory = DefaultLocation;

            try
            {
                Directory.CreateDirectory(fixedDirectory);
                return fixedDirectory;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Unable to create fixed directory, reverting to fallback: " + ex.Message);
                try { Directory.CreateDirectory(DefaultLocation); } catch { }
                return DefaultLocation;
            }
        }

        /// <summary>
        /// Combines a single folder-name segment under a root, refusing
        /// anything that would escape the root ("..", absolute paths, ...).
        /// Falls back to a safe folder name inside the root.
        /// </summary>
        internal static string SafeCombine(string root, string segment, string fallbackSegment)
        {
            if (string.IsNullOrEmpty(root)) return string.Empty;
            string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.IsNullOrWhiteSpace(segment))
            {
                string candidate = Path.GetFullPath(Path.Combine(rootFull, segment));
                if (candidate.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            return Path.Combine(rootFull, BLProfileList.ValidatePathName(fallbackSegment));
        }

        public string GetSettingsFilePath() => Path.Combine(ExecutableDataDirectory, SettingsFileName);
        public string GetCommunityVersionsDBFile() => Path.Combine(CurrentLocation, CommunityVersionsDBFileName);
        public string GetGdkLinksVersionsDBFile() => Path.Combine(CurrentLocation, GdkLinksVersionsDBFileName);
        public string GetGdkVersionsDBFile() => Path.Combine(CurrentLocation, GdkVersionsDBFileName);
        public string GetWinStoreVersionsDBFile() => Path.Combine(CurrentLocation, WinStoreVersionsDBFileName);
        public string GetProfilesFilePath() => Path.Combine(CurrentLocation, UserDataFileName);
        public string GetCacheFolderPath()
        {
            string cache_dir = Path.Combine(CurrentLocation, IconCacheFolderName);
            if (!Directory.Exists(cache_dir)) Directory.CreateDirectory(cache_dir);
            return cache_dir;
        }
        public string GetProfilePath(string profileUUID)
        {
            if (string.IsNullOrEmpty(profileUUID)) return string.Empty;
            var profiles = MainDataModel.Default.Config?.profiles;
            if (profiles == null || !profiles.TryGetValue(profileUUID, out var profile) || profile == null)
                return string.Empty;
            return SafeCombine(
                Path.Combine(CurrentLocation, InstallationsFolderName),
                profile.ProfilePath,
                profileUUID);
        }
        public string GetInstallationPath(string profileUUID, string installationDirectory)
        {
            string profilePath = GetProfilePath(profileUUID);
            if (string.IsNullOrEmpty(profilePath)) return string.Empty;
            return SafeCombine(profilePath, installationDirectory, "_installation");
        }
        public string GetInstallationPackageDataPath(string profileUUID, string installationDirectory)
        {
            string installationPath = GetInstallationPath(profileUUID, installationDirectory);
            if (string.IsNullOrEmpty(installationPath)) return string.Empty;
            return Path.Combine(installationPath, PackageDataFolderName);
        }



        #endregion

        #region Image Cache


        public string GenerateIconCacheFileName(string extension)
        {
            string cache_dir = GetCacheFolderPath();
            string destFileName = string.Empty;

            while (destFileName == string.Empty || File.Exists(destFileName))
            {
                string cache_filename = Path.GetFileNameWithoutExtension(Path.GetRandomFileName()) + extension;
                destFileName = Path.Combine(cache_dir, cache_filename);
            }

            return destFileName;
        }

        public bool RemoveImageFromIconCache(string filePath)
        {
            try
            {
                File.Delete(filePath);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                return false;
            }
        }

        public string AddImageToIconCache(string sourceFilePath)
        {
            string destFileName = GenerateIconCacheFileName(Path.GetExtension(sourceFilePath));

            try
            {
                File.Copy(sourceFilePath, destFileName);
                return destFileName;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                return string.Empty;
            }
        }

        #endregion
    }
}
