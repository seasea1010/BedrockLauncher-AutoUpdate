using System;
using System.Linq;
using System.Threading.Tasks;
using BedrockLauncher.Classes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Collections.ObjectModel;
using PostSharp.Patterns.Model;
using BedrockLauncher.Handlers;
using BedrockLauncher.Exceptions;
using System.Windows.Threading;
using BedrockLauncher.Backend.Backporting;

namespace BedrockLauncher.ViewModels
{

    [NotifyPropertyChanged(ExcludeExplicitProperties = Constants.Debugging.ExcludeExplicitProperties)]    //119 Lines
    public class MainDataModel
    {
        public static MainDataModel Default { get; set; } = new MainDataModel();

        public static IBackwardsCommunication BackwardsCommunicationHost { get; private set; }
        public static void SetBackwardsCommunicationHost(IBackwardsCommunication host) => BackwardsCommunicationHost = host;

        #region Properties

        public static UpdateHandler Updater { get; set; } = new UpdateHandler();
        public ProgressBarModel ProgressBarState { get; set; } = new ProgressBarModel();
        public PathHandler FilePaths { get; private set; } = new PathHandler();
        public PackageHandler PackageManager { get; set; } = new PackageHandler();
        public BLProfileList Config { get; private set; } = new BLProfileList();
        public ObservableCollection<MCVersion> Versions { get; private set; } = new ObservableCollection<MCVersion>();


        public bool AllowedToCloseWithGameOpen { get; set; } = false;
        public bool IsVersionsUpdating { get; private set; }


        #endregion

        #region Methods

        public async Task LoadVersions(bool onLoad = false) => await Application.Current.Dispatcher.Invoke(async () =>
        {
            if (IsVersionsUpdating) return;
            IsVersionsUpdating = true;
            try
            {
                await PackageManager.VersionDownloader.UpdateVersionList(Versions, onLoad);

                foreach (BLProfile profile in Config.profiles.Values)
                    foreach (BLInstallation installation in profile.Installations ?? Enumerable.Empty<BLInstallation>())
                        installation.RefreshVersion();
            }
            finally
            {
                // A failed refresh must not block every later refresh.
                IsVersionsUpdating = false;
            }
        });
        public void LoadConfig() => Application.Current.Dispatcher.Invoke(() =>
        {
            Config = BLProfileList.Load(FilePaths.GetProfilesFilePath(), Properties.LauncherSettings.Default.CurrentProfileUUID, Properties.LauncherSettings.Default.CurrentInstallationUUID);
        });

        public async void KillGame() =>
            await Pages.UiFeedback.RunGuarded(() => PackageManager.ClosePackage(),
                "ゲームの終了", "Closing the game");
        public async void RepairVersion(MCVersion v)
        {
            if (v == null)
            {
                Pages.UiFeedback.Warn("修復するバージョンが選ばれてないよ。",
                    "No version is selected to repair.");
                return;
            }
            await Pages.UiFeedback.RunGuarded(async () =>
            {
                if (v.PackageType == BedrockLauncher.UpdateProcessor.Enums.PackageType.GDK)
                    await PackageManager.InstallGdkPackage(v);
                else
                    await PackageManager.DownloadPackage(v);
            }, "バージョンの修復", "Repairing the version");
        }
        public async void RemoveVersion(MCVersion v)
        {
            if (v == null) return;
            await Pages.UiFeedback.RunGuarded(() => PackageManager.RemovePackage(v),
                "バージョンの削除", "Removing the version");
        }
        public async void Play(BLProfile p, BLInstallation i, bool KeepLauncherOpen, bool LaunchEditor, bool Save = true)
        {
            if (p == null || i == null)
            {
                Pages.UiFeedback.Warn(
                    "起動構成が選ばれてないよ。起動構成を作るか、選んでからプレイしてね。",
                    "No installation is selected. Create or select an installation first.");
                return;
            }
            if (i.Version == null)
            {
                Pages.UiFeedback.Warn(
                    "この起動構成のバージョンが見つからないよ。バージョン一覧を更新するか、起動構成を編集してバージョンを選び直してね。",
                    "This installation's version could not be found. Refresh the version list or edit the installation and pick a version again.");
                return;
            }

            // LastPlayed is recorded by PackageHandler only once the game
            // process actually starts; pressing Play (or a failed/aborted
            // install, repair or launch) must not count as having played.
            if (Save)
            {
                Properties.LauncherSettings.Default.CurrentInstallationUUID = i.InstallationUUID;
                Properties.LauncherSettings.Default.Save();
            }

            var Version = i.Version;
            var Path = MainDataModel.Default.FilePaths.GetInstallationPackageDataPath(p.UUID, i.DirectoryName_Full);

            await Pages.UiFeedback.RunGuarded(
                () => PackageManager.Play(p, Version, Path, KeepLauncherOpen, LaunchEditor, i),
                "ゲームの起動", "Launching the game");
        }

        /// <summary>
        /// Installs / registers (or, for a Latest Release / Latest Preview installation, updates to the newest version)
        /// without launching the game.
        /// </summary>
        public async void Install(BLProfile p, BLInstallation i)
        {
            if (p == null || i == null)
            {
                Pages.UiFeedback.Warn("インストールする起動構成が選ばれてないよ。",
                    "No installation is selected to install.");
                return;
            }

            var Version = i.Version;
            if (Version == null)
            {
                Pages.UiFeedback.Warn(
                    "この起動構成のバージョンが見つからないよ。バージョン一覧を更新するか、起動構成を編集してバージョンを選び直してね。",
                    "This installation's version could not be found. Refresh the version list or edit the installation and pick a version again.");
                return;
            }

            var Path = MainDataModel.Default.FilePaths.GetInstallationPackageDataPath(p.UUID, i.DirectoryName_Full);

            await Pages.UiFeedback.RunGuarded(async () =>
            {
                if (Version.PackageType == BedrockLauncher.UpdateProcessor.Enums.PackageType.GDK)
                    await PackageManager.InstallGdkPackage(Version, Path);
                else
                    await PackageManager.InstallPackage(Version, Path);
            }, "インストール", "Installing");
        }

        #endregion
    }
}
