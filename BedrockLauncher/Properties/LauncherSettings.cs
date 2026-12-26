using BedrockLauncher.Classes;
using BedrockLauncher.Enums;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using PostSharp.Patterns.Model;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BedrockLauncher.Properties
{

    [NotifyPropertyChanged(ExcludeExplicitProperties = Constants.Debugging.ExcludeExplicitProperties)]    //99 Lines
    public class LauncherSettings
    {
        public static LauncherSettings Default { get; private set; } = new LauncherSettings();
        private static JsonSerializerSettings JsonSerializerSettings
        {
            get
            {
                var settings = new JsonSerializerSettings();
                settings.NullValueHandling = NullValueHandling.Ignore;
                settings.MissingMemberHandling = MissingMemberHandling.Ignore;
                return settings;
            }
        }

        static LauncherSettings()
        {
            Load();
        }

        public static void Load()
        {
            try
            {
                string json;

                if (LicenseManager.UsageMode == LicenseUsageMode.Designtime)
                {
                    Default = new LauncherSettings();
                }
                else
                {
                    string settingsPath = MainDataModel.Default.FilePaths.GetSettingsFilePath();
                    if (File.Exists(settingsPath))
                    {
                        json = File.ReadAllText(settingsPath);
                        try
                        {
                            Default = JsonConvert.DeserializeObject<LauncherSettings>(json, JsonSerializerSettings)
                                      ?? new LauncherSettings();
                        }
                        catch (Exception ex)
                        {
                            // Keep the corrupt file for manual recovery instead
                            // of silently overwriting it with defaults.
                            System.Diagnostics.Trace.WriteLine("Settings file is corrupt; using defaults. " + ex.Message);
                            try
                            {
                                File.Copy(settingsPath,
                                    settingsPath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), false);
                            }
                            catch { }
                            Default = new LauncherSettings();
                        }
                    }
                    else Default = new LauncherSettings();
                }

                Default.Normalize();
                Default.Init();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("LauncherSettings.Load failed; using defaults.");
                System.Diagnostics.Trace.WriteLine(ex);
                Default = new LauncherSettings();
            }
        }

        public void Init() =>
            // Host is registered by MainViewModel; during early splash startup it may still be null.
            MainDataModel.BackwardsCommunicationHost?.UpdateAnimatePageTransitions(_AnimatePageTransitions);

        private static bool _saveErrorShown;

        /// <summary>Repairs nulls that hand-edited JSON can contain.</summary>
        private void Normalize()
        {
            CurrentTheme = string.IsNullOrWhiteSpace(CurrentTheme) ? "LatestUpdate" : CurrentTheme;
            FixedDirectory = FixedDirectory ?? string.Empty;
            CurrentInstallationUUID = CurrentInstallationUUID ?? string.Empty;
            CurrentProfileUUID = CurrentProfileUUID ?? string.Empty;
        }

        public void Save()
        {
            try
            {
                string path = MainDataModel.Default.FilePaths.GetSettingsFilePath();
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string json = JsonConvert.SerializeObject(this, Formatting.Indented);
                // Atomic write so a crash cannot corrupt settings.json.
                string tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tempPath, json);
                if (File.Exists(path)) File.Replace(tempPath, path, null);
                else File.Move(tempPath, path);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("Failed to save launcher settings:");
                System.Diagnostics.Trace.WriteLine(ex);
                if (!_saveErrorShown)
                {
                    _saveErrorShown = true;
                    try
                    {
                        System.Windows.MessageBox.Show(
                            BedrockLauncher.Localization.Language.LanguageManager.GetResource("Error_SaveSettingsFailed_Text") as string
                                ?? "Could not save settings. Check that the launcher folder is writable; changes will not be kept.",
                            BedrockLauncher.Localization.Language.LanguageManager.GetResource("Error_SaveSettingsFailed_Title") as string
                                ?? "Save failed",
                            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                    }
                    catch { }
                }
            }
        }

        public bool GetIsFirstLaunch(int LoadedConfigCount) => CurrentProfileUUID == "" || IsFirstLaunch || LoadedConfigCount == 0;

        private bool _AnimatePageTransitions = false;
        private bool _ShowBetas = true;
        private bool _ShowReleases = true;
        private bool _ShowPreviews = true;
        private bool _ShowUWP = true;
        private bool _ShowGDK = true;
        private InstallationSort _InstallationsSortMode = InstallationSort.LatestPlayed;

        public InstallationSort InstallationsSortMode
        {
            get
            {
                return _InstallationsSortMode;
            }
            set
            {
                _InstallationsSortMode = value;
                Save();
            }
        }
        public bool FetchVersionsFromMicrosoftStore { get; set; } = true;
        public bool AnimatePageTransitions
        {
            get
            {
                return _AnimatePageTransitions;
            }
            set
            {
                _AnimatePageTransitions = value;
                MainDataModel.BackwardsCommunicationHost?.UpdateAnimatePageTransitions(value);
            }
        }
        public string CurrentTheme { get; set; } = "LatestUpdate";
        /// <summary>Keep the launcher open while the game is running (on by
        /// default; a saved value in settings.json still wins).</summary>
        public bool KeepLauncherOpen { get; set; } = true;
        public bool KeepAppx { get; set; } = true;
        public bool PortableMode { get; set; } = false;
        public string FixedDirectory { get; set; } = "";
        public bool IsFirstLaunch { get; set; } = true;
        public string CurrentInstallationUUID { get; set; } = string.Empty;
        public string CurrentProfileUUID { get; set; } = "";
        public bool ShowReleases
        {
            get { return _ShowReleases; }
            set { _ShowReleases = value; }
        }
        public bool ShowBetas
        {
            get { return _ShowBetas; }
            set { _ShowBetas = value; }
        }
        public bool ShowPreviews
        {
            get { return _ShowPreviews; }
            set { _ShowPreviews = value; }
        }
        public bool ShowUWP
        {
            get { return _ShowUWP; }
            set { _ShowUWP = value; }
        }
        public bool ShowGDK
        {
            get { return _ShowGDK; }
            set { _ShowGDK = value; }
        }
        public int CurrentInsiderAccountIndex { get; set; } = 0;
        /// <summary>Download and install launcher updates automatically on startup.</summary>
        public bool AutoUpdate { get; set; } = true;
        /// <summary>Zip-backup the installation's save data before playing (keeps the newest 3).</summary>
        public bool AutoBackupBeforePlay { get; set; } = false;

        // ---- Toolbox features (ToolboxFeatures3) ----
        /// <summary>Select the most recently played installation on startup.</summary>
        public bool RestoreLastInstallation { get; set; } = true;
        /// <summary>Play automatically after launch (countdown, cancellable).</summary>
        public bool AutoPlayOnStartup { get; set; } = false;
        public bool MinimizeOnGameStart { get; set; } = false;
        public bool RestoreOnGameExit { get; set; } = false;
        public bool TrayResident { get; set; } = false;
        public bool StartMinimized { get; set; } = false;
        public bool DisableAnimations { get; set; } = false;
        /// <summary>0 = small, 1 = standard, 2 = large.</summary>
        public int FontSizeMode { get; set; } = 1;
        public bool CompactDisplay { get; set; } = false;
        public string CustomBackgroundPath { get; set; } = string.Empty;
        public bool StartupSoundEnabled { get; set; } = false;
        /// <summary>0 = beep, 1 = system asterisk, 2 = system exclamation, 3 = melody.</summary>
        public int StartupSoundKind { get; set; } = 0;
        /// <summary>Generations kept by the pre-play auto backup (1-10).</summary>
        public int AutoBackupGenerations { get; set; } = 3;
        /// <summary>Soft cap for the auto-backup folder, in MB (0 = no cap).</summary>
        public int AutoBackupMaxSizeMB { get; set; } = 0;
        public bool AutoClearOldCache { get; set; } = false;

        // ---- Toolbox features (ToolboxFeatures6) ----
        /// <summary>Offer to download a newly detected Minecraft release (off by default).</summary>
        public bool AutoDownloadNewVersion { get; set; } = false;
        /// <summary>Download bandwidth cap in KB/s (0 = unlimited).</summary>
        public int DownloadBandwidthLimitKBps { get; set; } = 0;
        public bool ProxyEnabled { get; set; } = false;
        public string ProxyHost { get; set; } = string.Empty;
        public int ProxyPort { get; set; } = 8080;
        /// <summary>Skip network checks (update auto-install, etc.) where possible.</summary>
        public bool OfflineMode { get; set; } = false;
        /// <summary>Whole-UI text scale in percent (80-150, 100 = standard).</summary>
        public int TextScalePercent { get; set; } = 100;
        public bool HighContrastMode { get; set; } = false;

        // ---- Crash report (CrashReport) ----
        /// <summary>Show a Java-launcher-style report when the game crashes.</summary>
        public bool CrashReportEnabled { get; set; } = true;
        /// <summary>Sessions shorter than this many seconds count as a crash
        /// even with exit code 0 (0 disables the short-session rule).</summary>
        public int CrashReportShortSessionSeconds { get; set; } = 20;

    }
}
