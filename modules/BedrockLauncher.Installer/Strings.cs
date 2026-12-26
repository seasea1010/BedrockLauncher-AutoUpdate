using System.Collections.Generic;
using System.Globalization;

namespace BedrockLauncher.Installer
{
    /// <summary>Japanese UI by default, English when the UI culture is not Japanese.</summary>
    internal static class Strings
    {
        private static readonly bool Japanese =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        private static readonly Dictionary<string, (string Ja, string En)> Table =
            new Dictionary<string, (string, string)>
        {
            ["WindowTitle"] = ("BedrockLauncher セットアップ", "BedrockLauncher Setup"),
            ["Disclaimer"] = ("MOJANGとは関係がなく、承認も受けていません",
                              "NOT ASSOCIATED OR APPROVED BY MOJANG"),
            ["WelcomeTitle"] = ("BedrockLauncher へようこそ！", "Welcome to BedrockLauncher!"),
            ["WelcomeBody"] = (
                "Minecraft Bedrock Launcher をこのPCにインストールします。\n\n" +
                "管理者権限は不要で、あなたのユーザーアカウントだけにインストールされます。" +
                "すでにインストール済みの場合はアップグレードになり、ワールドや設定（dataフォルダー）はそのまま残ります。",
                "This installs Minecraft Bedrock Launcher on this PC.\n\n" +
                "No administrator rights are needed; it installs for your user account only. " +
                "If it is already installed, this upgrades it and keeps your worlds and settings (the data folder)."),
            ["VersionLabel"] = ("バージョン {0}", "Version {0}"),
            ["LocationTitle"] = ("インストール先", "Install location"),
            ["LocationBody"] = ("インストール先フォルダーを選んでください。",
                                "Choose the folder to install into."),
            ["Browse"] = ("参照…", "Browse…"),
            ["FreeSpace"] = ("空き容量: {0}", "Free space: {0}"),
            ["RequiredSpace"] = ("必要な容量: 約 {0}", "Required: about {0}"),
            ["UpgradeNote"] = ("既存のインストールが見つかりました。アップグレードします（dataフォルダーは保持されます）。",
                               "An existing installation was found. It will be upgraded (the data folder is kept)."),
            ["OptionsTitle"] = ("オプション", "Options"),
            ["DesktopShortcut"] = ("デスクトップにショートカットを作成する",
                                   "Create a desktop shortcut"),
            ["LaunchAfter"] = ("完了後に BedrockLauncher を起動する",
                               "Launch BedrockLauncher when finished"),
            ["StartMenuNote"] = ("スタートメニューにショートカットを作成します。",
                                 "A Start menu shortcut will be created."),
            ["AutoUpdateNote"] = ("自動更新タスクは、ランチャーの初回起動時に自動で登録されます（設定でオフにできます）。",
                                  "The auto-update task is registered automatically on first launch (you can turn it off in settings)."),
            ["InstallingTitle"] = ("インストール中…", "Installing…"),
            ["InstallingBody"] = ("ファイルを展開しています。そのままお待ちください。",
                                  "Extracting files. Please wait."),
            ["FinishTitle"] = ("インストール完了！", "Installation complete!"),
            ["FinishBody"] = ("BedrockLauncher のインストールが完了しました。",
                              "BedrockLauncher has been installed."),
            ["Back"] = ("戻る", "Back"),
            ["Next"] = ("次へ", "Next"),
            ["Install"] = ("インストール", "Install"),
            ["Cancel"] = ("キャンセル", "Cancel"),
            ["Close"] = ("閉じる", "Close"),
            ["Launch"] = ("起動する", "Launch"),
            ["Retry"] = ("再試行", "Retry"),
            ["RuntimeMissingTitle"] = (".NET 10 デスクトップランタイムが見つかりません",
                                       ".NET 10 Desktop Runtime not found"),
            ["RuntimeMissingBody"] = (
                "BedrockLauncher の実行には .NET 10 Desktop Runtime が必要です。" +
                "インストール自体は続けられますが、起動前にランタイムを入れてください。",
                "BedrockLauncher needs the .NET 10 Desktop Runtime to run. " +
                "You can continue installing, but please install the runtime before launching."),
            ["RuntimeDownload"] = ("ランタイムをダウンロード", "Download the runtime"),
            ["RunningTitle"] = ("BedrockLauncher が起動中です", "BedrockLauncher is running"),
            ["RunningBody"] = (
                "インストール先の BedrockLauncher（または自動更新）が起動しています。\n\n" +
                "「閉じて続行」を押すと、通常の終了信号を送って閉じます（強制終了はしません。" +
                "ゲーム実行中などで閉じられない場合はそのまま残ります）。\n" +
                "自分で閉じた場合は「再試行」を押してください。",
                "BedrockLauncher (or its auto-updater) is running from the install folder.\n\n" +
                "Press \"Close and continue\" to send it a normal close signal " +
                "(it will not be force-closed; if it cannot close, e.g. while a game is " +
                "running, it stays open).\n" +
                "If you close it yourself, press Retry."),
            ["RunningBodyCloseFailed"] = (
                "まだ閉じていません。ゲームが実行中だったり、確認ダイアログが開いていると" +
                "閉じられないことがあります。\n\n" +
                "手動で閉じてから「再試行」を押すか、もう一度「閉じて続行」を押してください" +
                "（強制終了はしません）。",
                "It is still running. It may not be able to close while a game is running " +
                "or a confirmation dialog is open.\n\n" +
                "Close it manually and press Retry, or press \"Close and continue\" again " +
                "(it will not be force-closed)."),
            ["CloseAndContinue"] = ("閉じて続行", "Close and continue"),
            ["ClosingBody"] = ("BedrockLauncher を閉じています…",
                               "Closing BedrockLauncher…"),
            ["ErrorTitle"] = ("インストールに失敗しました", "Installation failed"),
            ["PayloadMissing"] = (
                "インストーラーにペイロード（payload.zip）が含まれていません。" +
                "ビルド手順を確認してください。",
                "This installer does not contain the payload (payload.zip). " +
                "Please check the build steps."),
            ["PathEmpty"] = ("インストール先を入力してください。",
                             "Please enter an install location."),
            ["PathNotWritable"] = (
                "このフォルダーには書き込めません: {0}\n\n" +
                "Program Files など管理者権限が必要な場所にはインストールできません。" +
                "ユーザーフォルダー内の場所を選んでください。",
                "Cannot write to this folder: {0}\n\n" +
                "Locations that need administrator rights (such as Program Files) cannot be used. " +
                "Please choose a folder inside your user profile."),
            ["NotEnoughSpace"] = ("空き容量が足りません（必要: 約 {0}、空き: {1}）。",
                                  "Not enough free space (required: about {0}, free: {1})."),
            ["Extracting"] = ("展開中: {0}", "Extracting: {0}"),
            ["Copying"] = ("コピー中: {0}", "Copying: {0}"),
            ["Finishing"] = ("仕上げ中…", "Finishing up…"),
            ["LaunchFailed"] = ("起動に失敗しました: {0}", "Could not launch: {0}"),
            ["PayloadHashMismatch"] = (
                "ペイロードの検証に失敗しました。インストーラーが壊れている可能性があります。\n\n期待値: {0}\n実際: {1}",
                "Payload verification failed. The installer may be corrupted.\n\nExpected: {0}\nActual: {1}"),
            ["PayloadHashUnverified"] = (
                "注意: このインストーラーはペイロードのハッシュ検証が設定されていないため、完全性は未検証です。",
                "Note: this installer has no payload hash configured, so integrity is unverified."),
            ["VerifyFailed"] = ("インストール後の確認に失敗しました。元の状態に戻します。",
                                "Post-install verification failed. Rolling back."),
            ["InstallCancelled"] = ("インストールをキャンセルしました。元の状態に戻しました。",
                                    "Installation cancelled. The previous state was restored."),
            ["Cancelling"] = ("キャンセル中…元の状態に戻しています。",
                              "Cancelling… restoring the previous state."),
            ["RollingBack"] = ("元に戻しています: {0}", "Rolling back: {0}"),
            ["RollbackIncomplete"] = (
                "元に戻す処理が完全には終わりませんでした。退避フォルダーを残してあります: {0}\n\n{1}",
                "Rollback did not fully complete. The backup folder was kept: {0}\n\n{1}"),
            ["NotEnoughTempSpace"] = (
                "一時フォルダーの空き容量が足りません（必要: 約 {0}、空き: {1}）。",
                "Not enough free space in the temp folder (required: about {0}, free: {1})."),
            ["UnrelatedFolder"] = (
                "このフォルダーには BedrockLauncher と関係のないファイルやフォルダーが {1} 件（{2}）あります: {0}\n\n" +
                "インストーラーはそれらを消しませんが、BedrockLauncher のファイルが混ざって置かれます。" +
                "専用の空フォルダーを選ぶことをおすすめします。本当にここに入れますか？",
                "This folder contains {1} unrelated files/folders ({2}): {0}\n\n" +
                "The installer will not delete them, but BedrockLauncher files will be mixed in with them. " +
                "A dedicated empty folder is recommended. Install here anyway?"),
            ["UnrelatedFolderTitle"] = ("確認", "Please confirm"),
            ["MaintenanceTitle"] = ("既にインストールされています", "Already installed"),
            ["MaintenanceBody"] = (
                "BedrockLauncher {0} が {1} にインストールされています。どうしますか？",
                "BedrockLauncher {0} is installed in {1}. What would you like to do?"),
            ["MaintenanceUpgrade"] = ("アップグレード（{0} へ更新、dataは保持）",
                                      "Upgrade (to {0}, keeps data)"),
            ["MaintenanceRepair"] = ("修復（同じバージョンを入れ直す、dataは保持）",
                                     "Repair (reinstall the same version, keeps data)"),
            ["MaintenanceUninstall"] = ("アンインストール", "Uninstall"),
            ["UninstallKeepData"] = ("dataフォルダー（ワールドと設定）を残す",
                                     "Keep the data folder (worlds and settings)"),
            ["UninstallConfirm"] = (
                "BedrockLauncher をアンインストールします。よろしいですか？",
                "Uninstall BedrockLauncher. Are you sure?"),
            ["UninstallingTitle"] = ("アンインストール中…", "Uninstalling…"),
            ["UninstallDoneTitle"] = ("アンインストール完了", "Uninstall complete"),
            ["UninstallDoneBody"] = ("BedrockLauncher を削除しました。",
                                     "BedrockLauncher has been removed."),
            ["UninstallKeptData"] = ("ワールドと設定はここに残っています:\n{0}",
                                     "Your worlds and settings remain in:\n{0}"),
            ["UninstallRemains"] = (
                "フォルダーを完全には削除できませんでした（ファイルが使用中の可能性があります）: {0}",
                "The folder could not be fully deleted (files may be in use): {0}"),
            ["TaskDeleteFailed"] = (
                "自動更新タスクを削除できませんでした（存在しない可能性もあります）。残っている場合はタスクスケジューラで「BedrockLauncher AutoUpdate」を削除してください。",
                "The auto-update task could not be deleted (it may not exist). If it remains, delete \"BedrockLauncher AutoUpdate\" in Task Scheduler."),
            ["TaskDeleteError"] = ("自動更新タスクの削除でエラー: {0}",
                                   "Error deleting the auto-update task: {0}"),
            ["ShortcutDeleteFailed"] = ("ショートカットを削除できませんでした: {0}（{1}）",
                                        "Could not delete shortcut: {0} ({1})"),
            ["ShortcutFallback"] = (
                "ショートカットを作成できませんでした: {0}（{1}）。代わりに {2} を作成しました。",
                "Could not create shortcut: {0} ({1}). Created {2} instead."),
            ["ShortcutFailed"] = ("ショートカットを作成できませんでした: {0}（{1}）",
                                  "Could not create shortcut: {0} ({1})"),
            ["RegistryFailed"] = ("アンインストール登録に失敗しました: {0}",
                                  "Could not write the uninstall registry entry: {0}"),
            ["UninstallBatFailed"] = ("アンインストーラーの生成に失敗しました: {0}",
                                      "Could not write the uninstaller: {0}"),
            ["LogCopyFailed"] = ("インストールログのコピーに失敗しました: {0}",
                                 "Could not copy the install log: {0}"),
            ["OpenLog"] = ("ログを開く", "Open log"),
            ["MigrateData"] = ("既存のdataフォルダーを引き継ぐ（zip版などから）",
                               "Migrate an existing data folder (e.g. from the zip version)"),
            ["MigrateDataHint"] = (
                "旧フォルダー（またはその中の data）を指定してください。コピーするので元の場所はそのまま残ります。",
                "Point to the old folder (or its data folder). It is copied, so the original stays intact."),
            ["MigrateSourceMissing"] = ("引き継ぎ元のdataフォルダーが見つかりませんでした: {0}",
                                        "Migration source data folder not found: {0}"),
            ["MigrateSkippedExisting"] = (
                "インストール先に既にdataフォルダーがあるため、引き継ぎは行いませんでした: {0}",
                "Migration skipped because a data folder already exists: {0}"),
            ["RuntimeWinget"] = ("wingetでインストール", "Install with winget"),
            ["RuntimeWingetConfirm"] = (
                "winget を使って .NET 10 Desktop Runtime をインストールします。コンソールウィンドウが開きます。よろしいですか？",
                "Install the .NET 10 Desktop Runtime with winget? A console window will open."),
            ["RuntimeWingetMissing"] = ("winget が見つかりませんでした。ダウンロードページから入れてください。",
                                        "winget was not found. Please use the download page."),
            ["WarningsTitle"] = ("注意", "Warnings"),
            ["FinishWarnings"] = ("完了しましたが、以下の注意があります:",
                                  "Finished with the following warnings:"),
            ["DangerousPath"] = (
                "この場所にはインストールできません: {0}\n\n" +
                "ドライブの直下やユーザーフォルダーそのものではなく、専用のフォルダーを選んでください。",
                "Cannot install into this location: {0}\n\n" +
                "Please choose a dedicated folder, not a drive root or your user folder itself."),
            ["PathIsFile"] = (
                "インストール先に同名のファイルがあります: {0}",
                "A file already exists at the install location: {0}"),
            ["DataPathIsFile"] = (
                "インストール先の data がフォルダーではなくファイルになっています: {0}\n" +
                "そのファイルを移動してから、もう一度「次へ」を押してください（インストーラーは消しません）。",
                "The data entry in the install folder is a file, not a folder: {0}\n" +
                "Please move that file away, then press Next again (the installer will not delete it)."),
            ["PathTooLong"] = (
                "インストール先のパスが長すぎます（{1} 文字）: {0}\n" +
                "ショートカットやアンインストーラーが扱えないため、短いパスを選んでください。",
                "The install path is too long ({1} characters): {0}\n" +
                "Shortcuts and the uninstaller cannot handle it; please choose a shorter path."),
            ["BackupCleanupFailed"] = (
                "旧ファイルの退避フォルダーを削除できませんでした。手動で削除してください: {0}（{1}）",
                "Could not delete the backup folder of replaced files. Please delete it manually: {0} ({1})"),
            ["ManifestWriteFailed"] = (
                "インストール記録（install-manifest.txt）を書き込めませんでした: {0}\n" +
                "次回アップグレード時に旧ファイルの掃除が一部行われない場合があります。",
                "Could not write the install manifest (install-manifest.txt): {0}\n" +
                "The next upgrade may not clean up some old files."),
            ["MigrateOverlap"] = (
                "引き継ぎ元がインストール先と重なっているため、dataの引き継ぎを行いませんでした: {0}",
                "Data migration was skipped because the source overlaps the install folder: {0}"),
            ["MigrateReparseSkipped"] = (
                "引き継ぎ元のリンク（{0} 件）はコピーしませんでした。必要な場合は手動でコピーしてください。",
                "{0} link(s) in the migration source were not copied. Copy them manually if needed."),
            ["UninstallNotInstall"] = (
                "このフォルダーは BedrockLauncher のインストール先ではないため、アンインストールを中止しました: {0}",
                "Uninstall aborted because this folder is not a BedrockLauncher install: {0}"),
            ["UninstallKnownOnly"] = (
                "BedrockLauncher 本体が見つからないため、インストーラーが作ったファイルだけを削除し、他のファイルは残しました: {0}",
                "BedrockLauncher itself was not found, so only installer-created files were removed and everything else was kept: {0}"),
            ["ShortcutKeptOther"] = (
                "別の場所を指すショートカットは残しました: {0}",
                "Kept a shortcut that points to a different install: {0}"),
            ["RegistryKeptOther"] = (
                "アンインストール登録は別のインストール先を指しているため残しました。",
                "Kept the uninstall registry entry because it points to a different install."),
            ["TaskKeptOther"] = (
                "自動更新タスクは別のインストール先を指しているため残しました。",
                "Kept the auto-update task because it points to a different install."),
            ["UninstallConfirmRemoveData"] = (
                "BedrockLauncher をアンインストールし、dataフォルダー（ワールドと設定）も完全に削除します。元に戻せません。よろしいですか？",
                "Uninstall BedrockLauncher and permanently delete the data folder (worlds and settings)? This cannot be undone."),
            ["LogWriteFailed"] = (
                "インストールログの一部を書き込めませんでした: {0}",
                "Part of the install log could not be written: {0}"),
        };

        public static string Get(string key)
        {
            if (Table.TryGetValue(key, out var pair))
                return Japanese ? pair.Ja : pair.En;
            return key;
        }

        public static string Format(string key, params object[] args)
        {
            try { return string.Format(Get(key), args); }
            catch { return Get(key); }
        }
    }
}
