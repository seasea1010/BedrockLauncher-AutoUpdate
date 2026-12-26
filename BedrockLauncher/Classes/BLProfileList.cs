using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BedrockLauncher.Classes;
using JemExtensions;
using Newtonsoft.Json;
using BedrockLauncher.Enums;
using PostSharp.Patterns.Model;
using System.ComponentModel;
using BedrockLauncher.ViewModels;
using BedrockLauncher.Handlers;
using Windows.Networking.NetworkOperators;
using System.Diagnostics;

namespace BedrockLauncher.Classes
{

    [NotifyPropertyChanged(ExcludeExplicitProperties = Constants.Debugging.ExcludeExplicitProperties)]    //224 Lines
    public class BLProfileList : JemExtensions.WPF.NotifyPropertyChangedBase
    {
        public int Version = 2;



        public Dictionary<string, BLProfile> profiles { get; set; } = new Dictionary<string, BLProfile>();

        #region Runtime Values
        [JsonIgnore]
        public string FilePath { get; private set; } = string.Empty;

        [JsonIgnore]
        public string CurrentInstallationUUID
        {
            get
            {
                Depends.On(Properties.LauncherSettings.Default.CurrentInstallationUUID);
                return Properties.LauncherSettings.Default.CurrentInstallationUUID;
            }
            set
            {
                Properties.LauncherSettings.Default.CurrentInstallationUUID = value;
                Properties.LauncherSettings.Default.Save();
            }
        }
        [JsonIgnore] 
        public BLProfile CurrentProfile
        {
            get
            {
                Depends.On(Properties.LauncherSettings.Default.CurrentProfileUUID);
                string uuid = Properties.LauncherSettings.Default.CurrentProfileUUID;
                if (!string.IsNullOrEmpty(uuid) && profiles != null && profiles.TryGetValue(uuid, out var profile)) return profile;
                else return null;
            }
            set
            {
                string uuid = Properties.LauncherSettings.Default.CurrentProfileUUID;
                if (!string.IsNullOrEmpty(uuid) && profiles != null && profiles.ContainsKey(uuid)) profiles[uuid] = value;
            }
        }

        [JsonIgnore]
        public string CurrentProfileImagePath
        {
            get
            {
                Depends.On(Properties.LauncherSettings.Default.CurrentProfileUUID);
                return CurrentProfile?.ImagePath ?? string.Empty;
            }
        }
        [JsonIgnore] 
        public BLInstallation CurrentInstallation
        {
            get
            {
                Depends.On(CurrentInstallationUUID, CurrentInstallations);
                if (CurrentProfile == null) return null;
                else if (CurrentInstallations == null) return null;
                else if (CurrentInstallations.Any(x => x.InstallationUUID == CurrentInstallationUUID))
                    return CurrentInstallations.First(x => x.InstallationUUID == CurrentInstallationUUID);
                else return null;
            }
            set
            {
                if (CurrentProfile == null) return;
                else if (CurrentInstallations == null) return;
                else if (CurrentInstallations.Any(x => x.InstallationUUID == CurrentInstallationUUID))
                {
                    int index = CurrentInstallations.FindIndex(x => x.InstallationUUID == CurrentInstallationUUID);
                    CurrentInstallations[index] = value;
                }
                else return;
            }
        }
        [JsonIgnore] 
        public ObservableCollection<BLInstallation> CurrentInstallations
        {
            get
            {
                Depends.On(CurrentProfile);
                if (CurrentProfile == null) return null;
                else if (CurrentProfile.Installations == null) return null;
                else return CurrentProfile.Installations;
            }
            set
            {
                if (CurrentProfile == null) return;
                else if (CurrentProfile.Installations == null) return;
                else CurrentProfile.Installations = value;
            }
        }

        #endregion

        #region IO Methods

        public static BLProfileList Load(string filePath, string lastProfile = null, string lastInstallation = null)
        {
            BLProfileList fileData = new BLProfileList();
            if (File.Exists(filePath))
            {
                try
                {
                    string json = File.ReadAllText(filePath);
                    fileData = JsonConvert.DeserializeObject<BLProfileList>(json, new JsonSerializerSettings()
                    {
                        NullValueHandling = NullValueHandling.Include,
                        MissingMemberHandling = MissingMemberHandling.Ignore
                    }) ?? new BLProfileList();
                }
                catch (Exception ex)
                {
                    // Never overwrite a corrupt profile file with an empty one:
                    // keep a timestamped copy so it can be recovered by hand.
                    Trace.WriteLine("Could not load profiles; starting empty. " + ex.Message);
                    try
                    {
                        string backup = filePath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                        File.Copy(filePath, backup, false);
                    }
                    catch (Exception backupEx)
                    {
                        Trace.WriteLine("Could not back up corrupt profile file: " + backupEx.Message);
                    }
                    fileData = new BLProfileList();
                }
            }
            fileData.Normalize();
            fileData.FilePath = filePath;
            fileData.Init(lastProfile, lastInstallation);
            fileData.Validate();
            return fileData;
        }

        /// <summary>Repairs nulls that hand-edited or partially written JSON can contain.</summary>
        private void Normalize()
        {
            if (profiles == null) profiles = new Dictionary<string, BLProfile>();
            foreach (var key in profiles.Where(x => x.Value == null).Select(x => x.Key).ToList())
                profiles.Remove(key);
            foreach (var profile in profiles.Values)
            {
                profile.Name = profile.Name ?? string.Empty;
                profile.ProfilePath = profile.ProfilePath ?? string.Empty;
                if (profile.Installations == null)
                    profile.Installations = new ObservableCollection<BLInstallation>();
                foreach (var installation in profile.Installations.Where(x => x == null).ToList())
                    profile.Installations.Remove(installation);
                foreach (var installation in profile.Installations)
                {
                    if (string.IsNullOrEmpty(installation.InstallationUUID))
                        installation.InstallationUUID = Guid.NewGuid().ToString();
                }
            }
        }
        public void Init(string lastProfile = null, string lastInstallation = null)
        {
            if (profiles == null) profiles = new Dictionary<string, BLProfile>();
            foreach (var profile in profiles) profile.Value.UUID = profile.Key;

            string savedProfile = Properties.LauncherSettings.Default.CurrentProfileUUID;
            if (!string.IsNullOrEmpty(lastProfile) && profiles.ContainsKey(lastProfile))
                Properties.LauncherSettings.Default.CurrentProfileUUID = lastProfile;
            else if (string.IsNullOrEmpty(savedProfile) || !profiles.ContainsKey(savedProfile))
                Properties.LauncherSettings.Default.CurrentProfileUUID =
                    profiles.Count != 0 ? profiles.First().Key : string.Empty;
            Properties.LauncherSettings.Default.Save();

            if (CurrentProfile != null && CurrentInstallations != null)
            {
                if (!string.IsNullOrEmpty(lastInstallation) &&
                    CurrentInstallations.Any(x => x.InstallationUUID == lastInstallation))
                    CurrentInstallationUUID = lastInstallation;
                else if (!CurrentInstallations.Any(x => x.InstallationUUID == CurrentInstallationUUID) &&
                         CurrentInstallations.Count != 0)
                    CurrentInstallationUUID = CurrentInstallations.First().InstallationUUID;
            }
        }
        private static bool _saveErrorShown;

        public bool Save(string filePath)
        {
            try
            {
                string json = JsonConvert.SerializeObject(this, Formatting.Indented);
                string directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                // Atomic write: a crash mid-save must not corrupt the file.
                string tempPath = filePath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tempPath, json);
                if (File.Exists(filePath)) File.Replace(tempPath, filePath, null);
                else File.Move(tempPath, filePath);
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Failed to save profiles: " + ex);
                if (!_saveErrorShown)
                {
                    _saveErrorShown = true;
                    try
                    {
                        System.Windows.MessageBox.Show(
                            BedrockLauncher.Localization.Language.LanguageManager.GetResource("Error_SaveProfilesFailed_Text") as string
                                ?? "Could not save profiles. Check that the launcher folder is writable.",
                            BedrockLauncher.Localization.Language.LanguageManager.GetResource("Error_SaveProfilesFailed_Title") as string
                                ?? "Save failed",
                            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                    }
                    catch { }
                }
                return false;
            }
        }
        public bool Save()
        {
            return string.IsNullOrEmpty(FilePath) || Save(FilePath);
        }
        public void Validate()
        {
            bool changed = false;
            foreach (var profile in profiles.Values)
            {
                if (profile.Installations == null)
                {
                    profile.Installations = new ObservableCollection<BLInstallation>();
                    changed = true;
                }

                // Each profile gets its own Latest Release / Preview entries
                // (previously they were added to the current profile only).
                if (!profile.Installations.Any(x => x.InstallationUUID == Constants.LATEST_RELEASE_UUID && x.ReadOnly))
                {
                    profile.Installations.Add(new BLInstallation()
                    {
                        DisplayName = "Latest Release",
                        DirectoryName = "Latest Release",
                        VersionUUID = Constants.LATEST_RELEASE_UUID,
                        VersioningMode = VersioningMode.LatestRelease,
                        IconPath = Constants.INSTALLATIONS_LATEST_RELEASE_ICONPATH,
                        IsCustomIcon = false,
                        ReadOnly = true,
                        InstallationUUID = Constants.LATEST_RELEASE_UUID
                    });
                    changed = true;
                }
                if (!profile.Installations.Any(x => x.InstallationUUID == Constants.LATEST_PREVIEW_UUID && x.ReadOnly))
                {
                    profile.Installations.Add(new BLInstallation()
                    {
                        DisplayName = "Latest Preview",
                        DirectoryName = "Latest Preview",
                        VersionUUID = Constants.LATEST_PREVIEW_UUID,
                        VersioningMode = VersioningMode.LatestPreview,
                        IconPath = Constants.INSTALLATIONS_LATEST_PREVIEW_ICONPATH,
                        IsCustomIcon = false,
                        ReadOnly = true,
                        InstallationUUID = Constants.LATEST_PREVIEW_UUID
                    });
                    changed = true;
                }

                foreach (var installation in profile.Installations.Where(x => x.VersionUUID == Constants.LATEST_RELEASE_UUID))
                    if (installation.VersioningMode != VersioningMode.LatestRelease)
                    { installation.VersioningMode = VersioningMode.LatestRelease; changed = true; }

                foreach (var installation in profile.Installations.Where(x => x.VersionUUID == Constants.LATEST_PREVIEW_UUID))
                    if (installation.VersioningMode != VersioningMode.LatestPreview)
                    { installation.VersioningMode = VersioningMode.LatestPreview; changed = true; }
            }

            // Reading must not require writing (read-only folders still start).
            if (changed) Save();
        }

        private void GenerateProfileImage(string img, string uuid)
        {
            string path = MainDataModel.Default.FilePaths.GetProfilePath(uuid);
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            string new_img = Path.Combine(path, Constants.PROFILE_CUSTOM_IMG_NAME);
            if (string.IsNullOrEmpty(img) || !File.Exists(img)) return;
            if (string.Equals(Path.GetFullPath(img), Path.GetFullPath(new_img), StringComparison.OrdinalIgnoreCase)) return;
            else
            {
                try
                {
                    File.Copy(img, new_img, true);
                }
                catch
                {
                    //TODO: Add Error Message
                }
            }

        }

        #endregion

        #region Management Methods
        internal static string ValidatePathName(string pathName)
        {
            if (string.IsNullOrWhiteSpace(pathName)) return "_";
            char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
            string result = new string(pathName.Select(ch => invalidFileNameChars.Contains(ch) ? '_' : ch).ToArray())
                .TrimEnd('.', ' ');
            // "." / ".." would point at the parent folder; deleting such an
            // installation could wipe every profile's data.
            if (result.Length == 0 || result == "." || result == "..") result = "_";
            string baseName = result.Split('.')[0].ToUpperInvariant();
            if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(baseName))
                result += "_";
            return result;
        }

        /// <summary>Makes a folder name unique among existing ones (case-insensitive).</summary>
        private static string UniqueDirectoryName(string desired, IEnumerable<string> existing)
        {
            var taken = new HashSet<string>(
                (existing ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrEmpty(x)),
                StringComparer.OrdinalIgnoreCase);
            if (!taken.Contains(desired)) return desired;
            for (int i = 2; ; i++)
            {
                string candidate = desired + " (" + i + ")";
                if (!taken.Contains(candidate)) return candidate;
            }
        }
        public bool Profile_Add(string name, string uuid, string directory, string img)
        {
            if (profiles.ContainsKey(uuid)) return false;
            if (profiles.Values.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))) return false;

            var real_directory = UniqueDirectoryName(
                ValidatePathName(directory),
                profiles.Values.Select(x => x.ProfilePath));
            BLProfile profileSettings = new BLProfile(name, real_directory, uuid);
            {
                profiles.Add(uuid, profileSettings);
                GenerateProfileImage(img, uuid);

                Profile_Switch(uuid);
                Validate();
                Save();
                return true;
            }

        }
        public bool Profile_Edit(string name, string uuid, string directory, string img)
        {
            if (!profiles.ContainsKey(uuid)) return false;
            if (profiles.Any(x => x.Key != uuid &&
                    string.Equals(x.Value.Name, name, StringComparison.OrdinalIgnoreCase))) return false;
            else
            {
                profiles[uuid].Name = name;
                // The data folder is fixed at creation time. Renaming the
                // profile must not repoint it at a different (empty) folder.
                if (string.IsNullOrWhiteSpace(profiles[uuid].ProfilePath))
                    profiles[uuid].ProfilePath = UniqueDirectoryName(
                        ValidatePathName(directory),
                        profiles.Where(x => x.Key != uuid).Select(x => x.Value.ProfilePath));
                GenerateProfileImage(img, uuid);

                Profile_Switch(uuid);
                Validate();
                Save();
                return true;
            }

        }
        public void Profile_Remove(string profileUUID)
        {
            if (profiles.ContainsKey(profileUUID) && profiles.Count > 1)
            {
                bool wasCurrent = Properties.LauncherSettings.Default.CurrentProfileUUID == profileUUID;
                profiles.Remove(profileUUID);
                Save();
                // Only move the selection when the current profile went away.
                if (wasCurrent) Profile_Switch(profiles.FirstOrDefault().Key);
            }

        }
        public void Profile_Switch(string profileUUID)
        {
            if (!string.IsNullOrEmpty(profileUUID) && profiles.ContainsKey(profileUUID))
            {
                Properties.LauncherSettings.Default.CurrentProfileUUID = profileUUID;
                Properties.LauncherSettings.Default.Save();

                // Keep the selected installation valid for the new profile.
                if (CurrentInstallations != null &&
                    !CurrentInstallations.Any(x => x.InstallationUUID == CurrentInstallationUUID) &&
                    CurrentInstallations.Count != 0)
                    CurrentInstallationUUID = CurrentInstallations.First().InstallationUUID;

                OnPropertyChanged(nameof(CurrentProfile));
                OnPropertyChanged(nameof(CurrentInstallations));
                OnPropertyChanged(nameof(CurrentInstallation));
                OnPropertyChanged(nameof(CurrentProfileImagePath));
            }
        }

        public void Installation_Add(BLInstallation installation)
        {
            if (CurrentProfile == null || CurrentInstallations == null) return;
            if (!CurrentInstallations.Any(x => x.InstallationUUID == installation.InstallationUUID))
            {
                CurrentInstallations.Add(installation);
                Save();
            }
        }

        public void Installation_Move(BLInstallation installation, bool moveUp)
        {
            if (CurrentProfile == null || CurrentInstallations == null) return;
            if (CurrentInstallations.Any(x => x.InstallationUUID == installation.InstallationUUID))
            {
                int oldIndex = CurrentInstallations.FindIndex(x => x.InstallationUUID == installation.InstallationUUID);
                int count = CurrentInstallations.Count() - 1;
                int newIndex = oldIndex + (moveUp ? -1 : 1);
                if (newIndex >= 0 && newIndex <= count) CurrentInstallations.Move(oldIndex, newIndex);
                Save();
            }
        }

        public void Installation_MoveDown(BLInstallation installation) => Installation_Move(installation, false);

        public void Installation_MoveUp(BLInstallation installation) => Installation_Move(installation, true);

        public void Installation_Clone(BLInstallation installation)
        {
            if (CurrentProfile == null || CurrentInstallations == null) return;
            if (CurrentInstallations.Any(x => x.InstallationUUID == installation.InstallationUUID))
            {
                string newName = installation.DisplayName;
                int i = 1;

                while (CurrentInstallations.Any(x => x.DisplayName == newName))
                {
                    newName = $"{installation.DisplayName} ({i})";
                    i++;
                }
                var Clone = installation.Clone(newName);
                Clone.DirectoryName = UniqueDirectoryName(
                    ValidatePathName(newName),
                    CurrentInstallations.Select(x => x.DirectoryName_Full));
                Clone.ReadOnly = false;
                Installation_Add(Clone);
            }
        }
        public void Installation_Create(string name, MCVersion version, string directory, string iconPath = null, bool isCustom = false)
        {
            if (CurrentProfile == null || CurrentInstallations == null) return;
            if (string.IsNullOrEmpty(name) || name == BedrockLauncher.Localization.Language.LanguageManager.GetResource("VersionEntries_UnnamedInstallation").ToString()) name = Guid.NewGuid().ToString();
            GetVersionParams(version, out VersioningMode versioningMode, out string version_uuid);

            string DirName = UniqueDirectoryName(
                ValidatePathName(name),
                CurrentInstallations.Select(x => x.DirectoryName_Full));
            string profilePath = MainDataModel.Default.FilePaths.GetProfilePath(Properties.LauncherSettings.Default.CurrentProfileUUID);
            if (!Directory.Exists(Path.Combine(profilePath, DirName))) Directory.CreateDirectory(Path.Combine(profilePath, DirName));

            BLInstallation new_installation = new BLInstallation()
            {
                DisplayName = name,
                IconPath = iconPath ?? Constants.INSTALLATIONS_FALLBACK_ICONPATH,
                IsCustomIcon = isCustom,
                DirectoryName = DirName,
                VersioningMode = versioningMode,
                VersionUUID = version_uuid
            };

            Installation_Add(new_installation);
        }
        public bool Installation_Edit(string uuid, string name, MCVersion version, string directory, string iconPath = null, bool isCustom = false)
        {
            try
            {
                if (CurrentProfile == null || CurrentInstallations == null) return false;
                int index = CurrentInstallations.FindIndex(x => x.InstallationUUID == uuid);
                if (index < 0) return false;

                BLInstallation old_installation = CurrentInstallations[index];
                GetVersionParams(version, out VersioningMode versioningMode, out string version_uuid);
                string newDirectoryName = UniqueDirectoryName(
                    ValidatePathName(name),
                    CurrentInstallations.Where(x => x.InstallationUUID != uuid)
                        .Select(x => x.DirectoryName_Full));
                BLInstallation new_installation = new BLInstallation()
                {
                    DisplayName = name,
                    IconPath = iconPath ?? Constants.INSTALLATIONS_FALLBACK_ICONPATH,
                    IsCustomIcon = isCustom,
                    DirectoryName = newDirectoryName,
                    VersioningMode = versioningMode,
                    VersionUUID = version_uuid,
                    // Editing keeps the same installation: selection and last-played date stay valid.
                    InstallationUUID = old_installation.InstallationUUID,
                    LastPlayed = old_installation.LastPlayed
                };

                // Move the data first; only save the new name once the folder
                // actually moved, so a failure cannot strand the data.
                if (!MoveInstallationDirectory(old_installation.DirectoryName_Full, new_installation.DirectoryName_Full))
                    return false;

                CurrentInstallations[index] = new_installation;
                return Save();
            }
            catch (Exception ex)
            {
                Trace.WriteLine(ex);
                try { _ = MainDataModel.BackwardsCommunicationHost?.exceptionmsg(ex); } catch { }
                return false;
            }
        }

        /// <summary>
        /// Renames an installation's folder (validated directory names, not display names). An installation that was
        /// never played may have no folder yet, and the target may already exist; neither case throws.
        /// </summary>
        private static bool MoveInstallationDirectory(string oldDirectoryName, string newDirectoryName)
        {
            if (string.Equals(oldDirectoryName, newDirectoryName, StringComparison.OrdinalIgnoreCase))
                return true;

            string profilePath = MainDataModel.Default.FilePaths.GetProfilePath(Properties.LauncherSettings.Default.CurrentProfileUUID);
            if (string.IsNullOrEmpty(profilePath))
                return false;

            string oldDirectory = Path.Combine(profilePath, oldDirectoryName);
            string newDirectory = Path.Combine(profilePath, newDirectoryName);

            if (Directory.Exists(newDirectory))
            {
                Trace.WriteLine($"Installation folder {newDirectory} already exists; {oldDirectory} was left in place.");
                return false;
            }

            if (Directory.Exists(oldDirectory))
                Directory.Move(oldDirectory, newDirectory);
            else
                Directory.CreateDirectory(newDirectory);
            return true;
        }

        public void Installation_Delete(BLInstallation installation, bool deleteData = true)
        {
            if (CurrentProfile == null || CurrentInstallations == null || installation == null) return;
            if (deleteData)
            {
                try { installation.DeleteUserData(); }
                catch (Exception ex)
                {
                    // Keep the entry so the user can retry instead of leaving
                    // orphaned data behind a vanished list item.
                    _ = MainDataModel.BackwardsCommunicationHost?.exceptionmsg(ex);
                    return;
                }
            }
            CurrentInstallations.Remove(installation);
            Save();
        }
        public void Installation_UpdateLP(BLInstallation installation)
        {
            if (installation == null) return;
            installation.LastPlayed = DateTime.Now;
            Save();
        }

        #endregion

        #region Extensions

        public static void GetVersionParams(MCVersion version, out VersioningMode versioningMode, out string version_id)
        {
            version_id = Constants.LATEST_RELEASE_UUID;
            versioningMode = VersioningMode.LatestRelease;

            if (version != null)
            {
                //if (version.UUID == Constants.LATEST_BETA_UUID) versioningMode = VersioningMode.LatestBeta;
                if (version.UUID == Constants.LATEST_RELEASE_UUID) versioningMode = VersioningMode.LatestRelease;
                else if (version.UUID == Constants.LATEST_PREVIEW_UUID) versioningMode = VersioningMode.LatestPreview;
                else versioningMode = VersioningMode.None;

                version_id = version.UUID;
            }
        }


        #endregion
    }

}
