using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BedrockLauncher.Pages.Toolbox;
using BedrockLauncher.ViewModels;
using Microsoft.Win32;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Toolbox features, batch 4: world / save-data tools.
    ///  1. Per-world backup generations (create / list / restore / delete)
    ///  2. World info viewer/editor (Bedrock level.dat NBT, parsed in-house)
    ///  3. Player-data listing (db folder contents + player keys found in it)
    ///  4. .mcworld export / import
    ///  5. World corruption check
    /// Self-registers into the toolbox via a module initializer; no existing
    /// file is modified. World scanning reuses ToolboxUi.AllWorlds.
    /// </summary>
    internal static class ToolboxFeatures4
    {
        [ModuleInitializer]
        internal static void RegisterAll()
        {
            try
            {
                ToolboxRegistry.Register("ワールド", "Worlds",
                    "ワールドごとのバックアップ", "Per-world backups",
                    "ワールド単位でバックアップ作成・一覧・復元・削除（世代管理付き）",
                    "Create, list, restore and delete backups per world (with generations)",
                    WorldBackups);
                ToolboxRegistry.Register("ワールド", "Worlds",
                    "ワールド情報の表示・変更", "World info viewer/editor",
                    "level.dat を読んでゲームモード・難易度・チート・シード等を表示・変更",
                    "Read level.dat to view/edit game mode, difficulty, cheats, seed, etc.",
                    WorldInfo);
                ToolboxRegistry.Register("ワールド", "Worlds",
                    "プレイヤーデータ一覧", "Player data list",
                    "ワールドの db フォルダーからプレイヤーデータの痕跡を一覧表示",
                    "List player-data traces found in a world's db folder",
                    PlayerData);
                ToolboxRegistry.Register("ワールド", "Worlds",
                    ".mcworld 書き出し／取り込み", ".mcworld export/import",
                    "ワールドを .mcworld で書き出し、.mcworld を取り込む",
                    "Export a world as .mcworld and import .mcworld files",
                    McWorld);
                ToolboxRegistry.Register("ワールド", "Worlds",
                    "ワールド破損チェック", "World corruption check",
                    "level.dat・levelname.txt・db フォルダー等を点検して結果を表示",
                    "Check level.dat, levelname.txt, the db folder, etc. and report",
                    WorldHealthCheck);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ToolboxFeatures4 registration failed: " + ex);
            }
        }

        // ---------- shared helpers ----------

        private static bool Ja => ExtraL10n.Ja;
        private static string L(string ja, string en) => Ja ? ja : en;

        private static void Guard(Action body)
        {
            try { body(); }
            catch (Exception ex)
            {
                ToolboxUi.Error(L("処理に失敗しました。", "The operation failed."), ex);
            }
        }

        private static bool IsGameRunning()
        {
            try { return Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME).Length > 0; }
            catch { return false; }
        }

        /// <summary>Blocks destructive world edits while Minecraft is running.</summary>
        private static bool EnsureGameNotRunning(string actionJa, string actionEn)
        {
            if (!IsGameRunning()) return true;
            ToolboxUi.Error(L(
                "Minecraft が起動中です。" + actionJa + "前にゲームを終了してください（起動中の書き換えはワールド破損の原因になります）。",
                "Minecraft is running. Close the game before " + actionEn +
                " (editing a world while it is open can corrupt it)."));
            return false;
        }

        /// <summary>Runs heavy work off the UI thread behind a small progress window.</summary>
        private static async Task RunWithProgressAsync(string title, string status, Func<Task> work)
        {
            var window = ToolboxUi.MakeWindow(title, 460, 180);
            window.ResizeMode = ResizeMode.NoResize;
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(ToolboxUi.Label(status));
            root.Children.Add(ToolboxUi.Label(
                L("この窓を閉じても処理は続きます。", "Closing this window does not stop the work."),
                12, brush: ToolboxUi.MutedBrush));
            ToolboxUi.SuppressEscClose(window);
            root.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 18 });
            window.Content = root;
            window.Show();
            try { await work(); }
            finally { window.Close(); }
        }

        /// <summary>World picker list; the chosen world is handed to <paramref name="onPick"/>.</summary>
        private static void PickWorld(string title, string header, Action<ToolboxUi.WorldRef> onPick)
        {
            ToolboxUi.ShowList(title, header, () =>
                ToolboxUi.AllWorlds(measureSize: false)
                    .OrderByDescending(w => w.LastWrite)
                    .Select(w => new ToolboxUi.Row
                    {
                        Title = w.Name,
                        Subtitle = w.Owner.Display + "  •  " +
                                   w.LastWrite.ToString("yyyy-MM-dd HH:mm") + "\n" + w.Folder,
                        ButtonText = L("選択", "Select"),
                        CloseOnButton = true,
                        OnButton = () => Guard(() => onPick(w)),
                    }).ToList(),
                "ワールドが見つかりません。先にマイクラでワールドを作るか、起動構成のデータを確認してください。",
                "No worlds found. Create a world in Minecraft first, or check the installation data.");
        }

        private static string WorldsBackupFolder =>
            Path.Combine(MainDataModel.Default.FilePaths.CurrentLocation, "backups", "worlds");

        private const string BackupInfoEntry = "__bedrocklauncher_backup_info.txt";

        private static string OneLine(string value) =>
            (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");

        // =====================================================================
        // 1. Per-world backup generations
        // =====================================================================

        private sealed class WorldBackupInfo
        {
            public string ZipPath;
            public string WorldName;
            public string WorldFolder;   // original location (may no longer exist)
            public string OwnerDisplay;
            public DateTime Created;
            public long Size;
        }

        private static void WorldBackups()
        {
            var window = ToolboxUi.MakeWindow(L("ワールドごとのバックアップ", "Per-world backups"), 760, 600);
            var root = new DockPanel { Margin = new Thickness(16) };
            var header = ToolboxUi.Label(
                L("ワールド単位のバックアップ（保存先: ", "Per-world backups (folder: ") + WorldsBackupFolder + "）",
                15, bold: true);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var topButtons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(topButtons, Dock.Top);
            root.Children.Add(topButtons);

            var panel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel,
            });
            window.Content = root;

            void Refresh()
            {
                panel.Children.Clear();
                List<WorldBackupInfo> backups;
                try { backups = ListWorldBackups(); }
                catch (Exception ex)
                {
                    panel.Children.Add(ToolboxUi.Label(
                        L("バックアップ一覧の取得に失敗しました: ", "Failed to list backups: ") + ex.Message));
                    return;
                }
                if (backups.Count == 0)
                {
                    panel.Children.Add(ToolboxUi.Label(
                        L("まだバックアップがありません。「バックアップを作成」から作れます。",
                          "No backups yet. Use \"Create backup\" to make one."),
                        brush: ToolboxUi.MutedBrush));
                    return;
                }
                // Group by the actual world folder: same-named worlds in
                // different installations are different worlds, and
                // merging them made generation counts (and pruning) lie.
                foreach (var group in backups
                             .GroupBy(b => (b.WorldFolder ?? "") + "|" + b.WorldName)
                             .OrderBy(g => g.First().WorldName))
                {
                    panel.Children.Add(ToolboxUi.Label(
                        group.First().WorldName +
                        L($"（{group.Count()} 世代）", $" ({group.Count()} generations)") +
                        (string.IsNullOrEmpty(group.First().OwnerDisplay)
                            ? "" : "  ·  " + group.First().OwnerDisplay),
                        14, bold: true));
                    foreach (var backup in group.OrderByDescending(b => b.Created))
                    {
                        var captured = backup;
                        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                        texts.Children.Add(ToolboxUi.Label(
                            captured.Created.ToString("yyyy-MM-dd HH:mm:ss") + "  •  " +
                            ToolboxUi.FormatSize(captured.Size), 14, bold: true));
                        texts.Children.Add(ToolboxUi.Label(
                            (string.IsNullOrEmpty(captured.OwnerDisplay) ? "" : captured.OwnerDisplay + "\n") +
                            Path.GetFileName(captured.ZipPath), 12, brush: ToolboxUi.MutedBrush));
                        grid.Children.Add(texts);
                        var restore = ToolboxUi.MakeButton(L("復元", "Restore"), () =>
                            _ = ToolboxUi.GuardAsync("復元に失敗しました。", "Restore failed.",
                                async () => { await RestoreWorldBackupAsync(captured); Refresh(); }), accent: true);
                        restore.VerticalAlignment = VerticalAlignment.Center;
                        restore.Margin = new Thickness(0, 6, 8, 6);
                        Grid.SetColumn(restore, 1);
                        grid.Children.Add(restore);
                        var delete = ToolboxUi.MakeButton(L("削除", "Delete"), () =>
                        {
                            if (!ToolboxUi.Confirm(L(
                                    "このバックアップを完全に削除しますか？（ごみ箱には入りません）\n\n" + captured.ZipPath,
                                    "Permanently delete this backup? (It will not go to the recycle bin.)\n\n" + captured.ZipPath)))
                                return;
                            Guard(() => { File.Delete(captured.ZipPath); Refresh(); });
                        });
                        delete.VerticalAlignment = VerticalAlignment.Center;
                        delete.Margin = new Thickness(0, 6, 10, 6);
                        Grid.SetColumn(delete, 2);
                        grid.Children.Add(delete);
                        panel.Children.Add(new Border
                        {
                            Background = ToolboxUi.RowBrush,
                            CornerRadius = new CornerRadius(4),
                            Child = grid,
                        });
                    }
                }
            }

            topButtons.Children.Add(ToolboxUi.MakeButton(L("バックアップを作成", "Create backup"), () =>
                PickWorld(L("バックアップするワールドを選択", "Pick a world to back up"),
                    L("バックアップを作成するワールドを選んでください", "Choose a world to back up"),
                    world => _ = ToolboxUi.GuardAsync("バックアップ作成に失敗しました。", "Backup failed.",
                        async () => { await CreateWorldBackupAsync(world, notify: true); Refresh(); })),
                accent: true));
            topButtons.Children.Add(ToolboxUi.MakeButton(L("保存フォルダーを開く", "Open backup folder"), () =>
            {
                Directory.CreateDirectory(WorldsBackupFolder);
                ToolboxUi.OpenFolder(WorldsBackupFolder);
            }));
            topButtons.Children.Add(ToolboxUi.MakeButton(L("再読み込み", "Refresh"), Refresh));

            Refresh();
            window.Show();
        }

        private static List<WorldBackupInfo> ListWorldBackups()
        {
            var result = new List<WorldBackupInfo>();
            if (!Directory.Exists(WorldsBackupFolder)) return result;
            foreach (string zip in Directory.EnumerateFiles(WorldsBackupFolder, "*.zip"))
            {
                var info = new WorldBackupInfo
                {
                    ZipPath = zip,
                    Created = File.GetLastWriteTime(zip),
                    Size = new FileInfo(zip).Length,
                    WorldName = Path.GetFileNameWithoutExtension(zip),
                };
                try
                {
                    using (var archive = ZipFile.OpenRead(zip))
                    {
                        var entry = archive.GetEntry(BackupInfoEntry);
                        if (entry != null)
                        {
                            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                            {
                                foreach (string line in reader.ReadToEnd().Split('\n'))
                                {
                                    int eq = line.IndexOf('=');
                                    if (eq <= 0) continue;
                                    string key = line.Substring(0, eq).Trim();
                                    string value = line.Substring(eq + 1).Trim();
                                    if (key == "WorldName") info.WorldName = value;
                                    else if (key == "WorldFolder") info.WorldFolder = value;
                                    else if (key == "Owner") info.OwnerDisplay = value;
                                    else if (key == "Created" &&
                                             DateTime.TryParse(value, CultureInfo.InvariantCulture,
                                                 DateTimeStyles.RoundtripKind, out var created))
                                        info.Created = created;
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // Unreadable zip: still list it so the user can delete it,
                    // but mark it clearly instead of hiding it.
                    info.WorldName += L("（読み取り不可）", " (unreadable)");
                }
                result.Add(info);
            }
            return result;
        }

        private static async Task<string> CreateWorldBackupAsync(ToolboxUi.WorldRef world, bool notify, bool prune = true)
        {
            if (notify && IsGameRunning() && !ToolboxUi.Confirm(L(
                    "Minecraft が起動中です。開いているワールドのバックアップは一部ファイルが欠ける可能性があります。続けますか？",
                    "Minecraft is running. Backing up an open world may miss some files. Continue?")))
                throw new OperationCanceledException(
                    L("バックアップをキャンセルしました。", "Backup cancelled."));
            if (!Directory.Exists(world.Folder))
                throw new DirectoryNotFoundException(
                    L("ワールドフォルダーが見つかりません: ", "World folder not found: ") + world.Folder);
            Directory.CreateDirectory(WorldsBackupFolder);
            string safeName = ToolboxUi.SafeFileName(world.Name);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string zipPath = Path.Combine(WorldsBackupFolder, safeName + "-" + stamp + ".zip");
            for (int i = 2; File.Exists(zipPath); i++)
                zipPath = Path.Combine(WorldsBackupFolder, safeName + "-" + stamp + "-" + i + ".zip");

            int skipped = 0;
            await RunWithProgressAsync(
                L("ワールドバックアップ", "World backup"),
                L("「" + world.Name + "」をバックアップしています…", "Backing up \"" + world.Name + "\"…"),
                () => Task.Run(() =>
                {
                    string tempPath = zipPath + ".tmp-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        using (var archive = ZipFile.Open(tempPath, ZipArchiveMode.Create))
                        {
                            skipped = ToolboxUi.AddDirectoryToZip(archive, world.Folder, "",
                                rel => rel.Equals(BackupInfoEntry,
                                    StringComparison.OrdinalIgnoreCase));
                            var infoEntry = archive.CreateEntry(BackupInfoEntry, CompressionLevel.Optimal);
                            using (var writer = new StreamWriter(infoEntry.Open(), Encoding.UTF8))
                            {
                                writer.WriteLine("WorldName=" + OneLine(world.Name));
                                writer.WriteLine("WorldFolder=" + OneLine(world.Folder));
                                writer.WriteLine("Owner=" + OneLine(world.Owner.Display));
                                writer.WriteLine("Created=" + DateTime.Now.ToString("o", CultureInfo.InvariantCulture));
                            }
                        }
                        File.Move(tempPath, zipPath);
                    }
                    catch
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
                        throw;
                    }
                }));

            int pruned = prune ? PruneWorldBackups(world) : 0;
            if (notify)
            {
                string message = L("バックアップを作成しました:\n", "Backup created:\n") + zipPath +
                                 "\n" + ToolboxUi.FormatSize(new FileInfo(zipPath).Length);
                if (pruned > 0)
                    message += L($"\n世代上限のため古いバックアップを {pruned} 件削除しました。",
                                 $"\nRemoved {pruned} old backup(s) beyond the generation limit.");
                if (skipped > 0)
                    message += L($"\n\n注意: ロック中などで {skipped} 件のファイルを入れられませんでした。ゲームを終了してから作り直すと確実です。",
                                 $"\n\nNote: {skipped} file(s) could not be included (locked, etc.). Close the game and back up again to be safe.");
                ToolboxUi.Info(message);
            }
            return zipPath;
        }

        private static int PruneWorldBackups(ToolboxUi.WorldRef world)
        {
            int deleted = 0;
            try
            {
                int keep = Math.Clamp(Properties.LauncherSettings.Default.AutoBackupGenerations, 1, 10);
                // Only this world's own backups: matching by display name
                // deleted backups of a different same-named world.
                var mine = ListWorldBackups()
                    .Where(b => !string.IsNullOrEmpty(b.WorldFolder) &&
                                string.Equals(
                                    Path.GetFullPath(b.WorldFolder).TrimEnd(
                                        Path.DirectorySeparatorChar),
                                    Path.GetFullPath(world.Folder).TrimEnd(
                                        Path.DirectorySeparatorChar),
                                    StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(b => b.Created)
                    .Skip(keep)
                    .ToList();
                foreach (var old in mine)
                {
                    try { File.Delete(old.ZipPath); deleted++; }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Could not prune world backup " + old.ZipPath + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("World backup pruning failed: " + ex.Message);
            }
            return deleted;
        }

        private static bool IsWorldsChildFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                string full = Path.GetFullPath(folder)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string parent = Path.GetDirectoryName(full);
                return parent != null &&
                       string.Equals(Path.GetFileName(parent), "minecraftWorlds",
                           StringComparison.OrdinalIgnoreCase) &&
                       Path.GetFileName(full).Length > 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// The minecraftWorlds folder new worlds must be written to for this
        /// installation: the active GDK account root (Users\<id>), Shared
        /// when signed out, or packageData itself on UWP. Null when a GDK
        /// installation has never run (no account folder to write to yet;
        /// writing to Shared would hide the world once signed in).
        /// </summary>
        private static string WorldsWriteFolder(ToolboxUi.InstallationRef installation)
        {
            if (string.IsNullOrEmpty(installation?.PackageData)) return null;
            var packageType = installation.Installation?.Version?.PackageType;
            if (packageType == BedrockLauncher.UpdateProcessor.Enums.PackageType.GDK &&
                InstallationDataPaths.FindRoots(installation.PackageData).Count == 0)
                return null;
            return InstallationDataPaths.SubfolderForWrite(
                installation.PackageData, InstallationDataPaths.WorldsFolderName,
                packageType);
        }

        private static async Task RestoreWorldBackupAsync(WorldBackupInfo backup)
        {
            if (!EnsureGameNotRunning("復元する", "restoring")) return;
            if (!File.Exists(backup.ZipPath))
                throw new FileNotFoundException(
                    L("バックアップファイルが見つかりません: ", "Backup file not found: ") + backup.ZipPath);

            // Decide where the world goes back to. The recorded folder comes
            // from inside the zip, so never trust it blindly: only restore
            // into a folder directly under a minecraftWorlds directory.
            string targetFolder = backup.WorldFolder;
            if (!IsWorldsChildFolder(targetFolder))
                targetFolder = null;
            if (string.IsNullOrEmpty(targetFolder) ||
                !Directory.Exists(Path.GetDirectoryName(targetFolder)))
            {
                // Original location is gone: restore into the active
                // account's worlds folder of an installation that has data
                // (the confirmation below shows the exact destination).
                string worldsDir = ToolboxUi.AllInstallations()
                    .Select(WorldsWriteFolder)
                    .FirstOrDefault(d => d != null);
                if (worldsDir == null)
                {
                    ToolboxUi.Error(L(
                        "復元先が見つかりません。元の場所（" + (targetFolder ?? "?") +
                        "）が無く、ワールド置き場のある起動構成も見つかりませんでした。先にマイクラを一度起動してワールドを作ってください。",
                        "No restore destination found. The original location (" + (targetFolder ?? "?") +
                        ") is gone and no installation with a worlds folder was found. Launch Minecraft once and create a world first."));
                    return;
                }
                targetFolder = Path.Combine(worldsDir, ToolboxUi.SafeFileName(backup.WorldName));
                for (int i = 2; Directory.Exists(targetFolder); i++)
                    targetFolder = Path.Combine(worldsDir, ToolboxUi.SafeFileName(backup.WorldName) + " (" + i + ")");
            }

            if (File.Exists(targetFolder))
                throw new IOException(L(
                    "復元先に同名のファイルがあります: ", "A file exists at the destination: ")
                    + targetFolder);
            bool exists = Directory.Exists(targetFolder);
            if (!ToolboxUi.Confirm(L(
                    "「" + backup.WorldName + "」を " + backup.Created.ToString("yyyy-MM-dd HH:mm:ss") +
                    " のバックアップに戻しますか？\n\n復元先: " + targetFolder +
                    (exists
                        ? "\n\n今のワールドは、復元前に自動でバックアップを取ってから置き換えます。"
                        : "\n\n復元先にワールドが無いので、新しく配置します。"),
                    "Restore \"" + backup.WorldName + "\" from the backup of " +
                    backup.Created.ToString("yyyy-MM-dd HH:mm:ss") + "?\n\nDestination: " + targetFolder +
                    (exists
                        ? "\n\nThe current world will be backed up automatically before it is replaced."
                        : "\n\nNo world exists at the destination, so it will be placed there fresh."))))
                return;

            // Mandatory pre-restore backup of the current world.
            if (exists)
            {
                var current = new ToolboxUi.WorldRef
                {
                    Name = backup.WorldName,
                    Folder = targetFolder,
                    Owner = new ToolboxUi.InstallationRef(),
                };
                await CreateWorldBackupAsync(current, notify: false, prune: false);
            }

            string leftoverOld = null;
            await RunWithProgressAsync(
                L("ワールド復元", "World restore"),
                L("「" + backup.WorldName + "」を復元しています…", "Restoring \"" + backup.WorldName + "\"…"),
                () => Task.Run(() =>
                {
                    string parent = Path.GetDirectoryName(targetFolder);
                    Directory.CreateDirectory(parent);
                    string staging = Path.Combine(parent, ".restore-staging-" + Guid.NewGuid().ToString("N"));
                    string oldFolder = Path.Combine(parent, ".restore-old-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        ToolboxUi.ExtractZipSafely(backup.ZipPath, staging,
                            entry => entry == BackupInfoEntry);
                        if (!File.Exists(Path.Combine(staging, "level.dat")))
                            throw new InvalidOperationException(L(
                                "バックアップの中に level.dat がありません。ワールドのバックアップとして壊れています。",
                                "The backup contains no level.dat; it is not a valid world backup."));
                        if (Directory.Exists(targetFolder))
                            Directory.Move(targetFolder, oldFolder);
                        try
                        {
                            Directory.Move(staging, targetFolder);
                        }
                        catch
                        {
                            // Roll back: put the original world back.
                            if (Directory.Exists(oldFolder) && !Directory.Exists(targetFolder))
                                Directory.Move(oldFolder, targetFolder);
                            throw;
                        }
                        if (Directory.Exists(oldFolder))
                        {
                            try { Directory.Delete(oldFolder, recursive: true); }
                            catch (Exception ex)
                            {
                                leftoverOld = oldFolder;
                                Trace.WriteLine("Could not delete pre-restore folder " + oldFolder + ": " + ex.Message);
                            }
                        }
                    }
                    finally
                    {
                        try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
                        catch { /* best effort */ }
                    }
                }));

            ToolboxUi.Info(L("復元しました:\n", "Restored:\n") + targetFolder +
                (leftoverOld == null ? string.Empty : L(
                    "\n\n注意: 復元前のワールドの退避フォルダーを消せませんでした。手動で削除してください:\n" + leftoverOld,
                    "\n\nNote: the pre-restore folder could not be deleted. Remove it manually:\n" + leftoverOld)));
        }

        // =====================================================================
        // 2. World info viewer/editor (Bedrock level.dat NBT)
        // =====================================================================

        /// <summary>
        /// Minimal Bedrock NBT DOM. Bedrock level.dat = 8-byte header
        /// (int32 LE storage version, int32 LE payload length) followed by a
        /// little-endian NBT root compound. Unknown tags are preserved as-is
        /// (type, name, order and value) so a rewrite loses nothing.
        /// </summary>
        private sealed class NbtTag
        {
            public byte Type;                 // 0..12
            public string Name = "";
            public object Value;              // scalar / string / byte[] / int[] / long[] / List<NbtTag> / NbtList
        }

        private sealed class NbtList
        {
            public byte ElementType;
            public List<object> Items = new List<object>();
        }

        private sealed class LevelDat
        {
            public int StorageVersion;
            public NbtTag Root;               // compound
            public byte[] TrailingBytes;      // bytes after the declared payload (preserved)

            public NbtTag Find(string name) =>
                // Last wins, matching how the game reads duplicate tags.
                (Root.Value as List<NbtTag>)?.LastOrDefault(t => t.Name == name);

            public T? Get<T>(string name) where T : struct
            {
                var tag = Find(name);
                if (tag?.Value is T value) return value;
                // Numeric tags are sometimes stored as a different width
                // (byte/short instead of int); convert instead of
                // reporting the value as missing.
                try
                {
                    if (tag?.Value is sbyte or short or int or long or float or double)
                        return (T)Convert.ChangeType(tag.Value, typeof(T),
                            CultureInfo.InvariantCulture);
                }
                catch { }
                return null;
            }

            public string GetString(string name) => Find(name)?.Value as string;

            public void Set(string name, byte type, object value)
            {
                var children = (List<NbtTag>)Root.Value;
                // Update every duplicate so no stale copy survives.
                var tags = children.Where(t => t.Name == name).ToList();
                if (tags.Count == 0)
                {
                    tags.Add(new NbtTag { Name = name });
                    children.Add(tags[0]);
                }
                foreach (var tag in tags)
                {
                    tag.Type = type;
                    tag.Value = value;
                }
            }
        }

        private static LevelDat ParseLevelDat(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 8)
                throw new InvalidDataException(L(
                    $"level.dat が小さすぎます（{bytes.Length} バイト）。8バイトのヘッダーすらありません。",
                    $"level.dat is too small ({bytes.Length} bytes); it does not even have the 8-byte header."));
            int storageVersion = BitConverter.ToInt32(bytes, 0);
            int declaredLength = BitConverter.ToInt32(bytes, 4);
            if (declaredLength < 0 || 8 + declaredLength > bytes.Length)
                throw new InvalidDataException(L(
                    $"level.dat のヘッダーが壊れています（宣言サイズ {declaredLength} バイト、実ファイル {bytes.Length} バイト）。",
                    $"level.dat header is corrupt (declared payload {declaredLength} bytes, file is {bytes.Length} bytes)."));
            using (var stream = new MemoryStream(bytes, 8, declaredLength))
            using (var reader = new BinaryReader(stream, Encoding.UTF8))
            {
                var root = ReadNamedTag(reader);
                if (root.Type != 10)
                    throw new InvalidDataException(L(
                        $"level.dat のルートが compound タグではありません（type={root.Type}）。Bedrock版の level.dat ではない可能性があります。",
                        $"level.dat root is not a compound tag (type={root.Type}); this may not be a Bedrock level.dat."));
                // Bytes after the root compound (inside or beyond the
                // declared payload) are preserved on rewrite instead of
                // being silently dropped.
                long consumed = 8 + stream.Position;
                byte[] trailing = bytes.Length > consumed
                    ? bytes.Skip((int)consumed).ToArray()
                    : Array.Empty<byte>();
                return new LevelDat
                {
                    StorageVersion = storageVersion,
                    Root = root,
                    TrailingBytes = trailing,
                };
            }
        }

        private static string ReadNbtString(BinaryReader reader)
        {
            ushort length = reader.ReadUInt16();
            byte[] data = reader.ReadBytes(length);
            if (data.Length != length)
                throw new EndOfStreamException(L("level.dat が途中で切れています（文字列）。",
                                                  "level.dat is truncated (string)."));
            return Encoding.UTF8.GetString(data);
        }

        private static NbtTag ReadNamedTag(BinaryReader reader, int depth = 0)
        {
            byte type = reader.ReadByte();
            if (type == 0) return new NbtTag { Type = 0 };
            string name = ReadNbtString(reader);
            return new NbtTag { Type = type, Name = name, Value = ReadPayload(reader, type, depth) };
        }

        private static object ReadPayload(BinaryReader reader, byte type, int depth = 0)
        {
            if (depth > 64)
                throw new InvalidDataException(L(
                    "level.dat のNBTが深すぎます（壊れている可能性）。",
                    "level.dat NBT is nested too deeply (possibly corrupt)."));
            switch (type)
            {
                case 1: return reader.ReadSByte();
                case 2: return reader.ReadInt16();
                case 3: return reader.ReadInt32();
                case 4: return reader.ReadInt64();
                case 5: return reader.ReadSingle();
                case 6: return reader.ReadDouble();
                case 7:
                    int byteCount = reader.ReadInt32();
                    if (byteCount < 0) throw new InvalidDataException("Negative byte-array length in level.dat.");
                    byte[] byteData = reader.ReadBytes(byteCount);
                    if (byteData.Length != byteCount)
                        throw new EndOfStreamException(L("level.dat が途中で切れています（バイト配列）。",
                                                          "level.dat is truncated (byte array)."));
                    return byteData;
                case 8: return ReadNbtString(reader);
                case 9:
                    byte elementType = reader.ReadByte();
                    int count = reader.ReadInt32();
                    if (count < 0 || count > reader.BaseStream.Length)
                        throw new InvalidDataException("Implausible list length in level.dat.");
                    var list = new NbtList { ElementType = elementType };
                    for (int i = 0; i < count; i++)
                        list.Items.Add(elementType == 0 ? null : ReadPayload(reader, elementType, depth + 1));
                    return list;
                case 10:
                    var children = new List<NbtTag>();
                    while (true)
                    {
                        var child = ReadNamedTag(reader, depth + 1);
                        if (child.Type == 0) break;
                        children.Add(child);
                    }
                    return children;
                case 11:
                    int intCount = reader.ReadInt32();
                    if (intCount < 0 || intCount > reader.BaseStream.Length / 4)
                        throw new InvalidDataException("Implausible int-array length in level.dat.");
                    var ints = new int[intCount];
                    for (int i = 0; i < intCount; i++) ints[i] = reader.ReadInt32();
                    return ints;
                case 12:
                    int longCount = reader.ReadInt32();
                    if (longCount < 0 || longCount > reader.BaseStream.Length / 8)
                        throw new InvalidDataException("Implausible long-array length in level.dat.");
                    var longs = new long[longCount];
                    for (int i = 0; i < longCount; i++) longs[i] = reader.ReadInt64();
                    return longs;
                default:
                    throw new InvalidDataException(L(
                        $"level.dat に未知のNBTタグ種別 {type} があります。安全のため読み取りを中止しました。",
                        $"level.dat contains an unknown NBT tag type {type}; reading was aborted for safety."));
            }
        }

        private static byte[] SerializeLevelDat(LevelDat level)
        {
            using (var payload = new MemoryStream())
            {
                using (var writer = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true))
                    WriteNamedTag(writer, level.Root);
                byte[] payloadBytes = payload.ToArray();
                using (var output = new MemoryStream())
                {
                    using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
                    {
                        writer.Write(level.StorageVersion);
                        writer.Write(payloadBytes.Length);
                        writer.Write(payloadBytes);
                        if (level.TrailingBytes != null)
                            writer.Write(level.TrailingBytes);
                    }
                    return output.ToArray();
                }
            }
        }

        private static void WriteNbtString(BinaryWriter writer, string value)
        {
            byte[] data = Encoding.UTF8.GetBytes(value ?? "");
            if (data.Length > ushort.MaxValue)
                throw new InvalidOperationException(L("文字列が長すぎて level.dat に書けません。",
                                                      "String is too long to store in level.dat."));
            writer.Write((ushort)data.Length);
            writer.Write(data);
        }

        private static void WriteNamedTag(BinaryWriter writer, NbtTag tag)
        {
            writer.Write(tag.Type);
            if (tag.Type == 0) return;
            WriteNbtString(writer, tag.Name);
            WritePayload(writer, tag.Type, tag.Value);
        }

        private static void WritePayload(BinaryWriter writer, byte type, object value)
        {
            switch (type)
            {
                case 1: writer.Write((sbyte)value); break;
                case 2: writer.Write((short)value); break;
                case 3: writer.Write((int)value); break;
                case 4: writer.Write((long)value); break;
                case 5: writer.Write((float)value); break;
                case 6: writer.Write((double)value); break;
                case 7:
                    var byteData = (byte[])value;
                    writer.Write(byteData.Length);
                    writer.Write(byteData);
                    break;
                case 8: WriteNbtString(writer, (string)value); break;
                case 9:
                    var list = (NbtList)value;
                    writer.Write(list.ElementType);
                    writer.Write(list.Items.Count);
                    foreach (var item in list.Items)
                        if (list.ElementType != 0) WritePayload(writer, list.ElementType, item);
                    break;
                case 10:
                    foreach (var child in (List<NbtTag>)value) WriteNamedTag(writer, child);
                    writer.Write((byte)0);
                    break;
                case 11:
                    var ints = (int[])value;
                    writer.Write(ints.Length);
                    foreach (int i in ints) writer.Write(i);
                    break;
                case 12:
                    var longs = (long[])value;
                    writer.Write(longs.Length);
                    foreach (long l in longs) writer.Write(l);
                    break;
                default:
                    throw new InvalidOperationException("Unknown NBT tag type " + type);
            }
        }

        private static void WorldInfo()
        {
            PickWorld(L("ワールド情報", "World info"),
                L("情報を表示するワールドを選んでください", "Choose a world to inspect"),
                ShowWorldInfo);
        }

        private static void ShowWorldInfo(ToolboxUi.WorldRef world)
        {
            string levelDatPath = Path.Combine(world.Folder, "level.dat");
            if (!File.Exists(levelDatPath))
            {
                ToolboxUi.Error(L("level.dat が見つかりません:\n", "level.dat not found:\n") + levelDatPath);
                return;
            }
            LevelDat level;
            try { level = ParseLevelDat(levelDatPath); }
            catch (Exception ex)
            {
                ToolboxUi.Error(L("level.dat を読み取れませんでした。ワールドが破損している可能性があります。",
                                  "Could not read level.dat; the world may be corrupt."), ex);
                return;
            }

            var window = ToolboxUi.MakeWindow(
                L("ワールド情報: ", "World info: ") + world.Name, 640, 640);
            var root = new StackPanel { Margin = new Thickness(16) };
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = root,
            };
            window.Content = scroll;

            root.Children.Add(ToolboxUi.Label(world.Name, 18, bold: true));
            root.Children.Add(ToolboxUi.Label(world.Owner.Display + "\n" + world.Folder,
                12, brush: ToolboxUi.MutedBrush));

            // --- read-only facts ---
            string Fact(string ja, string en, string value) =>
                L(ja, en) + ": " + (string.IsNullOrEmpty(value) ? L("（不明）", "(unknown)") : value);

            int? gameType = level.Get<int>("GameType");
            int? difficulty = level.Get<int>("Difficulty");
            sbyte? cheats = level.Get<sbyte>("cheatsEnabled");
            long? seed = level.Get<long>("RandomSeed");
            int? spawnX = level.Get<int>("SpawnX");
            int? spawnY = level.Get<int>("SpawnY");
            int? spawnZ = level.Get<int>("SpawnZ");
            long? time = level.Get<long>("Time");
            int? platform = level.Get<int>("Platform");
            string lastPlayed = null;
            long? lastPlayedRaw = level.Get<long>("LastPlayed");
            if (lastPlayedRaw.HasValue && lastPlayedRaw.Value > 0)
            {
                try
                {
                    lastPlayed = DateTimeOffset.FromUnixTimeSeconds(lastPlayedRaw.Value)
                        .ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                }
                catch { lastPlayed = lastPlayedRaw.Value.ToString(CultureInfo.InvariantCulture); }
            }

            root.Children.Add(ToolboxUi.Label(Fact("ワールド名 (LevelName)", "World name (LevelName)",
                level.GetString("LevelName"))));
            root.Children.Add(ToolboxUi.Label(Fact("シード値", "Seed",
                seed?.ToString(CultureInfo.InvariantCulture))));
            root.Children.Add(ToolboxUi.Label(Fact("スポーン座標", "Spawn",
                spawnX.HasValue ? $"{spawnX}, {spawnY}, {spawnZ}" : null)));
            root.Children.Add(ToolboxUi.Label(Fact("経過ティック (Time)", "Ticks (Time)",
                time?.ToString(CultureInfo.InvariantCulture))));
            root.Children.Add(ToolboxUi.Label(Fact("最終プレイ (LastPlayed)", "Last played",
                lastPlayed)));
            root.Children.Add(ToolboxUi.Label(Fact("プラットフォーム (Platform)", "Platform",
                platform?.ToString(CultureInfo.InvariantCulture))));
            root.Children.Add(ToolboxUi.Label(Fact("level.dat 形式バージョン", "level.dat storage version",
                level.StorageVersion.ToString(CultureInfo.InvariantCulture))));
            root.Children.Add(ToolboxUi.Label(
                L("※ 変更はゲームを終了した状態で行ってください。保存前に level.dat.bak へ退避します。",
                  "Note: close the game before editing. The original is kept as level.dat.bak."),
                12, brush: ToolboxUi.MutedBrush));

            // --- editable fields ---
            var gameModeBox = new ComboBox { Style = Application.Current?.TryFindResource("GenericComboBoxStyle") as Style, ItemContainerStyle = Application.Current?.TryFindResource("GenericComboBoxItemStyle") as Style, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8) };
            string[] gameModes =
            {
                L("サバイバル (0)", "Survival (0)"),
                L("クリエイティブ (1)", "Creative (1)"),
                L("アドベンチャー (2)", "Adventure (2)"),
            };
            foreach (string mode in gameModes) gameModeBox.Items.Add(mode);
            if (gameType.HasValue && gameType.Value >= 0 && gameType.Value < gameModes.Length)
                gameModeBox.SelectedIndex = gameType.Value;
            else if (gameType.HasValue)
            {
                gameModeBox.Items.Add(L($"その他 ({gameType.Value})", $"Other ({gameType.Value})"));
                gameModeBox.SelectedIndex = gameModeBox.Items.Count - 1;
            }
            root.Children.Add(ToolboxUi.Label(L("ゲームモード", "Game mode"), bold: true));
            root.Children.Add(gameModeBox);

            var difficultyBox = new ComboBox { Style = Application.Current?.TryFindResource("GenericComboBoxStyle") as Style, ItemContainerStyle = Application.Current?.TryFindResource("GenericComboBoxItemStyle") as Style, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 8) };
            string[] difficulties =
            {
                L("ピースフル (0)", "Peaceful (0)"),
                L("イージー (1)", "Easy (1)"),
                L("ノーマル (2)", "Normal (2)"),
                L("ハード (3)", "Hard (3)"),
            };
            foreach (string d in difficulties) difficultyBox.Items.Add(d);
            if (difficulty.HasValue && difficulty.Value >= 0 && difficulty.Value < difficulties.Length)
                difficultyBox.SelectedIndex = difficulty.Value;
            else if (difficulty.HasValue)
            {
                difficultyBox.Items.Add(L($"その他 ({difficulty.Value})", $"Other ({difficulty.Value})"));
                difficultyBox.SelectedIndex = difficultyBox.Items.Count - 1;
            }
            root.Children.Add(ToolboxUi.Label(L("難易度", "Difficulty"), bold: true));
            root.Children.Add(difficultyBox);

            var cheatsBox = new CheckBox
            {
                Content = L("チートを有効にする（実績が無効になります）",
                            "Enable cheats (disables achievements)"),
                IsChecked = cheats.HasValue && cheats.Value != 0,
                Foreground = ToolboxUi.TextBrush,
                Margin = new Thickness(0, 4, 0, 8),
            };
            root.Children.Add(cheatsBox);

            root.Children.Add(ToolboxUi.Label(L("ワールド名", "World name"), bold: true));
            var nameBox = ToolboxUi.MakeTextBox(level.GetString("LevelName") ?? world.Name);
            root.Children.Add(nameBox);

            root.Children.Add(ToolboxUi.Label(L("シード値（変更すると未生成チャンクが変わります）",
                                                "Seed (changing it alters ungenerated chunks)"), bold: true));
            var seedBox = ToolboxUi.MakeTextBox(seed?.ToString(CultureInfo.InvariantCulture) ?? "");
            root.Children.Add(seedBox);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("変更を保存", "Save changes"), () =>
            {
                if (!EnsureGameNotRunning("変更する", "editing")) return;

                int? newGameType = gameModeBox.SelectedIndex >= 0 && gameModeBox.SelectedIndex < 3
                    ? gameModeBox.SelectedIndex
                    : gameType;
                int? newDifficulty = difficultyBox.SelectedIndex >= 0 && difficultyBox.SelectedIndex < 4
                    ? difficultyBox.SelectedIndex
                    : difficulty;
                bool newCheats = cheatsBox.IsChecked == true;
                string newName = (nameBox.Text ?? "").Trim();
                if (newName.Length == 0)
                {
                    ToolboxUi.Error(L("ワールド名が空です。", "The world name is empty."));
                    return;
                }
                long? newSeed = seed;
                if (string.IsNullOrWhiteSpace(seedBox.Text) && seed.HasValue)
                {
                    ToolboxUi.Error(L("シード値を空にはできません（元の値を入れてください）。",
                                      "The seed cannot be cleared; enter a value."));
                    return;
                }
                if (!string.IsNullOrWhiteSpace(seedBox.Text))
                {
                    if (!long.TryParse(seedBox.Text.Trim(), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out long parsedSeed))
                {
                        ToolboxUi.Error(L("シード値は整数で入力してください: ",
                                          "The seed must be an integer: ") + seedBox.Text);
                        return;
                    }
                    newSeed = parsedSeed;
                }

                var changes = new List<string>();
                if (newGameType != gameType) changes.Add(L("ゲームモード", "Game mode") + $": {gameType} → {newGameType}");
                if (newDifficulty != difficulty) changes.Add(L("難易度", "Difficulty") + $": {difficulty} → {newDifficulty}");
                if (newCheats != (cheats.HasValue && cheats.Value != 0))
                    changes.Add(L("チート", "Cheats") + ": " + (newCheats ? "ON" : "OFF"));
                if (newName != level.GetString("LevelName"))
                    changes.Add(L("ワールド名", "World name") + ": " + level.GetString("LevelName") + " → " + newName);
                if (newSeed != seed) changes.Add(L("シード値", "Seed") + $": {seed} → {newSeed}");
                if (changes.Count == 0)
                {
                    ToolboxUi.Info(L("変更はありません。", "No changes."));
                    return;
                }
                if (!ToolboxUi.Confirm(L("以下の変更を level.dat に書き込みますか？\n\n",
                                         "Write these changes to level.dat?\n\n") +
                                       string.Join("\n", changes) +
                                       L("\n\n元の level.dat は level.dat.bak に退避します。",
                                         "\n\nThe original level.dat will be kept as level.dat.bak.")))
                    return;

                // Re-parse right before writing so we never overwrite newer data.
                var fresh = ParseLevelDat(levelDatPath);
                // Write only fields the user actually changed, so a newer
                // level.dat (game ran meanwhile) is not overwritten with
                // stale values for untouched fields.
                if (newGameType.HasValue && newGameType != gameType)
                    fresh.Set("GameType", 3, newGameType.Value);
                if (newDifficulty.HasValue && newDifficulty != difficulty)
                    fresh.Set("Difficulty", 3, newDifficulty.Value);
                if (newCheats != (cheats.HasValue && cheats.Value != 0) || cheats.HasValue)
                    fresh.Set("cheatsEnabled", 1, (sbyte)(newCheats ? 1 : 0));
                if (newName != level.GetString("LevelName"))
                    fresh.Set("LevelName", 8, newName);
                if (newSeed.HasValue && newSeed != seed)
                    fresh.Set("RandomSeed", 4, newSeed.Value);
                byte[] serialized = SerializeLevelDat(fresh);

                string backupPath = levelDatPath + ".bak";
                if (File.Exists(backupPath))
                    backupPath = levelDatPath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(levelDatPath, backupPath);

                string tempPath = levelDatPath + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(tempPath, serialized);
                    // Verify our own output parses before replacing the original.
                    ParseLevelDat(tempPath);
                    if (File.Exists(levelDatPath))
                        File.Replace(tempPath, levelDatPath, null);
                    else
                        File.Move(tempPath, levelDatPath);
                }
                finally
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
                }

                // Keep levelname.txt in sync with the new name.
                try
                {
                    File.WriteAllText(Path.Combine(world.Folder, "levelname.txt"), newName,
                        new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    ToolboxUi.Error(L("level.dat は更新しましたが、levelname.txt の更新に失敗しました。",
                                      "level.dat was updated, but levelname.txt could not be updated."), ex);
                    return;
                }
                ToolboxUi.Info(L("保存しました。退避先: ", "Saved. Original kept at: ") + backupPath);
                window.Close();
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("フォルダーを開く", "Open folder"),
                () => ToolboxUi.OpenFolder(world.Folder)));
            buttons.Children.Add(ToolboxUi.MakeButton(L("閉じる", "Close"), () => window.Close()));
            root.Children.Add(buttons);

            window.Show();
        }

        // =====================================================================
        // 3. Player-data listing
        // =====================================================================

        private static void PlayerData()
        {
            PickWorld(L("プレイヤーデータ一覧", "Player data list"),
                L("プレイヤーデータを見るワールドを選んでください", "Choose a world"),
                world => _ = ToolboxUi.GuardAsync(
                    "プレイヤーデータの読み取りに失敗しました。",
                    "Failed to read player data.",
                    async () =>
                    {
                        // Scanning LevelDB files can take a while on big
                        // worlds; do it off the UI thread with progress.
                        await RunWithProgressAsync(
                            L("プレイヤーデータ一覧", "Player data list"),
                            L("dbフォルダーを調べています…", "Scanning the db folder…"),
                            () => Task.Run(() =>
                            {
                                var rows = BuildPlayerDataRows(world, out string error);
                                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    if (error != null) ToolboxUi.Error(error);
                                    else ToolboxUi.ShowList(
                                        L("プレイヤーデータ: ", "Player data: ") + world.Name,
                                        world.Name + "  •  " + world.Owner.Display,
                                        () => rows);
                                }));
                            }));
                    }));
        }

        private static List<ToolboxUi.Row> BuildPlayerDataRows(
            ToolboxUi.WorldRef world, out string error)
        {
            error = null;
            string dbFolder = Path.Combine(world.Folder, "db");
            var rows = new List<ToolboxUi.Row>();

            if (!Directory.Exists(dbFolder))
            {
                error = L(
                    "db フォルダーがありません:\n" + dbFolder +
                    "\n\nこのワールドはまだ一度も開かれていないか、データが欠けています。",
                    "No db folder:\n" + dbFolder +
                    "\n\nThis world may never have been opened, or its data is missing.");
                return rows;
            }

            // Scan LevelDB files for player keys. Bedrock stores the local
            // player under "~local_player" and remote players under
            // "player_<xuid>" (older worlds: "player_<uuid>"). The keys are
            // visible as plain bytes in .ldb/.log files; player *names* are
            // not stored in the world, so we honestly report IDs only.
            var playerKeys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var dbFiles = Directory.EnumerateFiles(dbFolder)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.Length)
                .ToList();
            foreach (var file in dbFiles)
            {
                string ext = file.Extension.ToLowerInvariant();
                if (ext != ".ldb" && ext != ".log" && ext != ".sst") continue;
                try { ScanForPlayerKeys(file.FullName, playerKeys); }
                catch (Exception ex)
                {
                    Trace.WriteLine("Player key scan failed for " + file.FullName + ": " + ex.Message);
                }
            }

            if (playerKeys.Count == 0)
            {
                rows.Add(new ToolboxUi.Row
                {
                    Title = L("プレイヤーの痕跡が見つかりませんでした", "No player traces found"),
                    Subtitle = L("db 内に ~local_player / player_* キーが見当たりません。まだ誰も入っていないワールドか、圧縮で見えなくなっている可能性があります。",
                                 "No ~local_player / player_* keys were visible in db. Nobody may have joined yet, or compaction may hide them."),
                });
            }
            else
            {
                foreach (string key in playerKeys)
                {
                    bool isLocal = key.Equals("~local_player", StringComparison.OrdinalIgnoreCase);
                    rows.Add(new ToolboxUi.Row
                    {
                        Title = isLocal
                            ? L("ローカルプレイヤー（この端末のプレイヤー）", "Local player (this device)")
                            : L("プレイヤー: ", "Player: ") + key.Substring("player_".Length),
                        Subtitle = L("キー: ", "Key: ") + key +
                                   L("\n※ プレイヤー名はワールド内に保存されていないため、IDのみ表示しています。",
                                     "\nNote: player names are not stored in the world, so only the ID is shown."),
                        ButtonText = L("IDをコピー", "Copy ID"),
                        OnButton = () => ToolboxUi.CopyToClipboard(
                            key.StartsWith("player_", StringComparison.OrdinalIgnoreCase)
                                ? key.Substring("player_".Length) : key),
                    });
                }
            }

            // Extra player-related folders some worlds carry.
            foreach (string extra in new[] { "players", "playerdata" })
            {
                string extraPath = Path.Combine(world.Folder, extra);
                if (!Directory.Exists(extraPath)) continue;
                string[] extraFiles;
                try { extraFiles = Directory.GetFiles(extraPath); }
                catch { continue; }
                foreach (string file in extraFiles)
                {
                    var info = new FileInfo(file);
                    rows.Add(new ToolboxUi.Row
                    {
                        Title = extra + "/" + info.Name,
                        Subtitle = ToolboxUi.FormatSize(info.Length) + "  •  " +
                                   info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    });
                }
            }

            rows.Add(new ToolboxUi.Row
            {
                Title = L("―― db フォルダーの中身 ――", "— db folder contents —"),
                Subtitle = dbFolder,
                ButtonText = L("フォルダーを開く", "Open folder"),
                OnButton = () => ToolboxUi.OpenFolder(dbFolder),
            });
            foreach (var file in dbFiles)
            {
                rows.Add(new ToolboxUi.Row
                {
                    Title = file.Name,
                    Subtitle = ToolboxUi.FormatSize(file.Length) + "  •  " +
                               L("更新: ", "Modified: ") + file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                });
            }

            return rows;
        }

        private static void ScanForPlayerKeys(string path, SortedSet<string> found)
        {
            // Chunked byte scan with overlap so keys spanning chunks are found.
            byte[] needles = Encoding.ASCII.GetBytes("player_");
            byte[] localNeedle = Encoding.ASCII.GetBytes("~local_player");
            const int chunkSize = 1 << 20;
            byte[] buffer = new byte[chunkSize + 256];
            int carry = 0;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                               FileShare.ReadWrite | FileShare.Delete))
            {
                int read;
                while ((read = stream.Read(buffer, carry, chunkSize)) > 0)
                {
                    int total = carry + read;
                    if (IndexOf(buffer, total, localNeedle, 0) >= 0)
                        found.Add("~local_player");
                    int pos = 0;
                    while (true)
                    {
                        int hit = IndexOf(buffer, total, needles, pos);
                        if (hit < 0) break;
                        int start = hit + needles.Length;
                        int end = start;
                        while (end < total && IsPlayerIdChar(buffer[end]) && end - start < 64) end++;
                        // Only accept a complete ID that ends inside this chunk
                        // (or at EOF); partial tails are re-scanned via carry.
                        bool complete = end < total || stream.Position >= stream.Length;
                        if (complete && end - start >= 4)
                        {
                            string id = Encoding.ASCII.GetString(buffer, start, end - start);
                            // XUIDs are digits; legacy IDs are UUIDs with dashes.
                            if (id.All(c => char.IsDigit(c) || c == '-' ||
                                            (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                                found.Add("player_" + id);
                        }
                        pos = hit + 1;
                    }
                    carry = Math.Min(256, total);
                    Array.Copy(buffer, total - carry, buffer, 0, carry);
                    if (read < chunkSize) break;
                }
            }
        }

        private static bool IsPlayerIdChar(byte b) =>
            (b >= '0' && b <= '9') || (b >= 'a' && b <= 'z') ||
            (b >= 'A' && b <= 'Z') || b == '-' || b == '_';

        private static int IndexOf(byte[] haystack, int length, byte[] needle, int start)
        {
            for (int i = start; i + needle.Length <= length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        // =====================================================================
        // 4. .mcworld export / import
        // =====================================================================

        private static void McWorld()
        {
            var window = ToolboxUi.MakeWindow(L(".mcworld 書き出し／取り込み", ".mcworld export/import"), 560, 320);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(ToolboxUi.Label(
                L(".mcworld はワールドフォルダーを zip 化した形式です。マイクラ公式の共有形式なので、他の端末や公式ランチャーでも開けます。",
                  ".mcworld is a zipped world folder, Minecraft's official sharing format, so it opens on other devices and in the official launcher too.")));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("ワールドを書き出す", "Export a world"), () =>
            {
                window.Close();
                PickWorld(L(".mcworld 書き出し", ".mcworld export"),
                    L("書き出すワールドを選んでください", "Choose a world to export"),
                    world => _ = ToolboxUi.GuardAsync("書き出しに失敗しました。", "Export failed.",
                        () => ExportMcWorldAsync(world)));
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L(".mcworld を取り込む", "Import .mcworld"), () =>
            {
                window.Close();
                Guard(ImportMcWorld);
            }));
            buttons.Children.Add(ToolboxUi.MakeButton(L("閉じる", "Close"), () => window.Close()));
            root.Children.Add(buttons);
            window.Content = root;
            window.Show();
        }

        private static async Task ExportMcWorldAsync(ToolboxUi.WorldRef world)
        {
            if (IsGameRunning() && !ToolboxUi.Confirm(L(
                    "Minecraft が起動中です。開いているワールドの書き出しは一部ファイルが欠ける可能性があります。続けますか？",
                    "Minecraft is running. Exporting an open world may miss some files. Continue?")))
                return;
            if (!File.Exists(Path.Combine(world.Folder, "level.dat")))
            {
                ToolboxUi.Error(L(
                    "このフォルダーに level.dat がありません。ワールドとして書き出せません:\n" + world.Folder,
                    "This folder has no level.dat, so it cannot be exported as a world:\n" + world.Folder));
                return;
            }
            var dialog = new SaveFileDialog
            {
                Title = L(".mcworld を保存", "Save .mcworld"),
                Filter = L("Minecraft ワールド (*.mcworld)|*.mcworld|すべてのファイル (*.*)|*.*",
                           "Minecraft world (*.mcworld)|*.mcworld|All files (*.*)|*.*"),
                FileName = ToolboxUi.SafeFileName(world.Name) + ".mcworld",
            };
            if (dialog.ShowDialog(ToolboxUi.OwnerWindow) != true) return;

            int skipped = 0;
            await RunWithProgressAsync(
                L(".mcworld 書き出し", ".mcworld export"),
                L("「" + world.Name + "」を書き出しています…", "Exporting \"" + world.Name + "\"…"),
                () => Task.Run(() =>
                {
                    string tempPath = dialog.FileName + ".tmp-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        using (var archive = ZipFile.Open(tempPath, ZipArchiveMode.Create))
                            skipped = ToolboxUi.AddDirectoryToZip(archive, world.Folder, "");
                        if (File.Exists(dialog.FileName))
                            File.Replace(tempPath, dialog.FileName, null);
                        else
                            File.Move(tempPath, dialog.FileName);
                    }
                    catch
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
                        throw;
                    }
                }));

            string message = L("書き出しました:\n", "Exported:\n") + dialog.FileName +
                             "\n" + ToolboxUi.FormatSize(new FileInfo(dialog.FileName).Length);
            if (skipped > 0)
                message += L($"\n\n注意: ロック中などで {skipped} 件のファイルを入れられませんでした。ゲームを終了してから書き出し直すと確実です。",
                             $"\n\nNote: {skipped} file(s) could not be included (locked, etc.). Close the game and export again to be safe.");
            ToolboxUi.Info(message);
        }

        private static void ImportMcWorld()
        {
            if (!EnsureGameNotRunning("取り込む", "importing")) return;
            var dialog = new OpenFileDialog
            {
                Title = L(".mcworld を選択", "Choose a .mcworld file"),
                Filter = L("Minecraft ワールド (*.mcworld;*.zip)|*.mcworld;*.zip|すべてのファイル (*.*)|*.*",
                           "Minecraft world (*.mcworld;*.zip)|*.mcworld;*.zip|All files (*.*)|*.*"),
            };
            if (dialog.ShowDialog(ToolboxUi.OwnerWindow) != true) return;
            string mcworldPath = dialog.FileName;

            // Inspect the archive: level.dat at the root, or under one top folder.
            string prefix = null;
            string levelName = null;
            using (var archive = ZipFile.OpenRead(mcworldPath))
            {
                var names = archive.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
                if (names.Any(n => n.Equals("level.dat", StringComparison.OrdinalIgnoreCase)))
                {
                    prefix = "";
                }
                else
                {
                    var nested = names.FirstOrDefault(n =>
                        n.EndsWith("/level.dat", StringComparison.OrdinalIgnoreCase) &&
                        n.Count(c => c == '/') == 1);
                    if (nested != null) prefix = nested.Substring(0, nested.Length - "level.dat".Length);
                }
                if (prefix == null)
                {
                    ToolboxUi.Error(L(
                        "このファイルの中に level.dat が見つかりません。.mcworld 形式ではない可能性があります:\n" + mcworldPath,
                        "No level.dat was found inside this file; it may not be a .mcworld:\n" + mcworldPath));
                    return;
                }
                var levelNameEntry = archive.Entries.FirstOrDefault(e =>
                    e.FullName.Replace('\\', '/').Equals(prefix + "levelname.txt",
                        StringComparison.OrdinalIgnoreCase));
                if (levelNameEntry != null)
                {
                    using (var reader = new StreamReader(levelNameEntry.Open(), Encoding.UTF8))
                        levelName = reader.ReadToEnd().Trim();
                }
            }
            if (string.IsNullOrEmpty(levelName))
                levelName = Path.GetFileNameWithoutExtension(mcworldPath);

            // One destination per installation: its active account's worlds
            // folder (GDK Users\<id>), not every root — importing into
            // Users\Shared would hide the world from a signed-in player.
            var destinations = new List<(string Display, string WorldsDir)>();
            foreach (var installation in ToolboxUi.AllInstallations())
            {
                string worldsDir = WorldsWriteFolder(installation);
                if (worldsDir != null)
                    destinations.Add((installation.Display, worldsDir));
            }
            if (destinations.Count == 0)
            {
                ToolboxUi.Error(L(
                    "取り込み先が見つかりません。ワールド置き場のある起動構成がありません。先にマイクラを一度起動してワールドを作ってください。",
                    "No destination found: no installation has a worlds folder yet. Launch Minecraft once and create a world first."));
                return;
            }

            void DoImport(string worldsDir)
            {
                _ = ToolboxUi.GuardAsync("取り込みに失敗しました。", "Import failed.", async () =>
                {
                    // Same-name check (by levelname) before placing anything.
                    var existingNames = new List<string>();
                    if (Directory.Exists(worldsDir))
                    {
                        foreach (string dir in Directory.EnumerateDirectories(worldsDir))
                        {
                            string nameFile = Path.Combine(dir, "levelname.txt");
                            try
                            {
                                if (File.Exists(nameFile))
                                    existingNames.Add(File.ReadAllText(nameFile).Trim());
                            }
                            catch { /* unreadable name file: ignore */ }
                        }
                    }
                    if (existingNames.Any(n => n.Equals(levelName, StringComparison.OrdinalIgnoreCase)) &&
                        !ToolboxUi.Confirm(L(
                            "同じ名前のワールド「" + levelName + "」が既にあります。別のワールドとして取り込みますか？（既存のワールドは上書きしません）",
                            "A world named \"" + levelName + "\" already exists. Import as a separate world? (The existing world will not be overwritten.)")))
                        return;

                    Directory.CreateDirectory(worldsDir);
                    string folderName = ToolboxUi.SafeFileName(levelName);
                    string target = Path.Combine(worldsDir, folderName);
                    for (int i = 2; Directory.Exists(target); i++)
                        target = Path.Combine(worldsDir, folderName + " (" + i + ")");

                    await RunWithProgressAsync(
                        L(".mcworld 取り込み", ".mcworld import"),
                        L("「" + levelName + "」を取り込んでいます…", "Importing \"" + levelName + "\"…"),
                        () => Task.Run(() =>
                        {
                            string staging = Path.Combine(worldsDir,
                                ".import-staging-" + Guid.NewGuid().ToString("N"));
                            try
                            {
                                ToolboxUi.ExtractZipSafely(mcworldPath, staging, entry =>
                                {
                                    string normalized = entry.Replace('\\', '/');
                                    return prefix.Length > 0 &&
                                           !normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                                });
                                // When entries were nested under one folder, the
                                // staging root contains that folder; flatten it.
                                string source = staging;
                                if (prefix.Length > 0)
                                {
                                    string nestedDir = Path.Combine(staging,
                                        prefix.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
                                    if (Directory.Exists(nestedDir)) source = nestedDir;
                                }
                                if (!File.Exists(Path.Combine(source, "level.dat")))
                                    throw new InvalidOperationException(L(
                                        "展開後に level.dat が見つかりませんでした。取り込みを中止しました。",
                                        "level.dat was missing after extraction; import aborted."));
                                Directory.Move(source, target);
                            }
                            finally
                            {
                                try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
                                catch { /* best effort */ }
                            }
                        }));

                    ToolboxUi.Info(L("取り込みました:\n", "Imported:\n") + target +
                                   L("\n\nマイクラのワールド一覧に「" + levelName + "」が増えているはずです。",
                                     "\n\n\"" + levelName + "\" should now appear in Minecraft's world list."));
                });
            }

            if (destinations.Count == 1)
            {
                if (ToolboxUi.Confirm(L(
                        "「" + levelName + "」を次の起動構成に取り込みますか？\n\n" + destinations[0].Display +
                        "\n" + destinations[0].WorldsDir,
                        "Import \"" + levelName + "\" into this installation?\n\n" + destinations[0].Display +
                        "\n" + destinations[0].WorldsDir)))
                    DoImport(destinations[0].WorldsDir);
                return;
            }

            ToolboxUi.ShowList(
                L("取り込み先を選択", "Choose destination"),
                L("「" + levelName + "」の取り込み先を選んでください",
                  "Choose where to import \"" + levelName + "\""),
                () => destinations.Select(d => new ToolboxUi.Row
                {
                    Title = d.Display,
                    Subtitle = d.WorldsDir,
                    ButtonText = L("ここに取り込む", "Import here"),
                    CloseOnButton = true,
                    OnButton = () => DoImport(d.WorldsDir),
                }).ToList());
        }

        // =====================================================================
        // 5. World corruption check
        // =====================================================================

        private sealed class HealthItem
        {
            public string Level;    // OK / WARN / ERROR
            public string Message;
        }

        private static List<HealthItem> CheckWorld(ToolboxUi.WorldRef world)
        {
            var items = new List<HealthItem>();
            void Ok(string ja, string en) => items.Add(new HealthItem { Level = "OK", Message = L(ja, en) });
            void Warn(string ja, string en) => items.Add(new HealthItem { Level = "WARN", Message = L(ja, en) });
            void Error(string ja, string en) => items.Add(new HealthItem { Level = "ERROR", Message = L(ja, en) });

            if (!Directory.Exists(world.Folder))
            {
                Error("ワールドフォルダーが存在しません: " + world.Folder,
                      "World folder does not exist: " + world.Folder);
                return items;
            }

            // level.dat
            string levelDatPath = Path.Combine(world.Folder, "level.dat");
            LevelDat level = null;
            if (!File.Exists(levelDatPath))
            {
                Error("level.dat がありません。ワールドとして認識されません。",
                      "level.dat is missing; the world will not be recognised.");
            }
            else
            {
                long size = new FileInfo(levelDatPath).Length;
                if (size == 0)
                {
                    Error("level.dat が 0 バイトです（書き込み途中で壊れた可能性）。",
                          "level.dat is 0 bytes (possibly truncated while writing).");
                }
                else
                {
                    try
                    {
                        level = ParseLevelDat(levelDatPath);
                        Ok($"level.dat は読み取れます（{ToolboxUi.FormatSize(size)}、形式バージョン {level.StorageVersion}）。",
                           $"level.dat parses ({ToolboxUi.FormatSize(size)}, storage version {level.StorageVersion}).");
                        foreach (string key in new[] { "LevelName", "GameType", "Difficulty", "RandomSeed" })
                        {
                            if (level.Find(key) == null)
                                Warn($"level.dat に {key} がありません。マイクラが既定値で補う可能性があります。",
                                     $"level.dat has no {key}; Minecraft may fall back to a default.");
                        }
                        if (File.Exists(levelDatPath + ".bak"))
                            Ok("level.dat.bak（変更前の退避）があります。",
                               "level.dat.bak (pre-edit backup) exists.");
                    }
                    catch (Exception ex)
                    {
                        Error("level.dat を読み取れません: " + ex.Message,
                              "level.dat cannot be parsed: " + ex.Message);
                    }
                }
            }

            // levelname.txt
            string levelNamePath = Path.Combine(world.Folder, "levelname.txt");
            if (!File.Exists(levelNamePath))
            {
                Warn("levelname.txt がありません。一覧ではフォルダー名で表示されます。",
                     "levelname.txt is missing; the folder name will be shown in lists.");
            }
            else
            {
                string text = "";
                try { text = File.ReadAllText(levelNamePath).Trim(); }
                catch (Exception ex)
                {
                    Error("levelname.txt を読み取れません: " + ex.Message,
                          "levelname.txt cannot be read: " + ex.Message);
                }
                if (text.Length == 0 && items.All(i => i.Level != "ERROR" ||
                        !i.Message.Contains("levelname.txt")))
                    Warn("levelname.txt が空です。", "levelname.txt is empty.");
                else if (level != null && level.GetString("LevelName") != null &&
                         !text.Equals(level.GetString("LevelName"), StringComparison.Ordinal))
                    Warn($"levelname.txt（{text}）と level.dat の LevelName（{level.GetString("LevelName")}）が食い違っています。",
                         $"levelname.txt ({text}) and level.dat LevelName ({level.GetString("LevelName")}) differ.");
                else
                    Ok("levelname.txt は正常です（" + text + "）。",
                       "levelname.txt is fine (" + text + ").");
            }

            // db folder
            string dbFolder = Path.Combine(world.Folder, "db");
            if (!Directory.Exists(dbFolder))
            {
                Error("db フォルダーがありません。チャンクデータが失われています（未生成の新規ワールドなら正常な場合もあります）。",
                      "The db folder is missing; chunk data is lost (this can be normal for a never-opened new world).");
            }
            else
            {
                var dbFiles = Directory.EnumerateFiles(dbFolder).Select(f => new FileInfo(f)).ToList();
                long dbSize = dbFiles.Sum(f => f.Length);
                int ldbCount = dbFiles.Count(f =>
                    f.Extension.Equals(".ldb", StringComparison.OrdinalIgnoreCase) ||
                    f.Extension.Equals(".sst", StringComparison.OrdinalIgnoreCase));
                bool hasCurrent = dbFiles.Any(f => f.Name.Equals("CURRENT", StringComparison.OrdinalIgnoreCase));
                bool hasManifest = dbFiles.Any(f =>
                    f.Name.StartsWith("MANIFEST", StringComparison.OrdinalIgnoreCase));
                if (dbFiles.Count == 0)
                    Error("db フォルダーが空です。", "The db folder is empty.");
                else
                    Ok($"db フォルダー: {dbFiles.Count} ファイル、{ToolboxUi.FormatSize(dbSize)}（.ldb {ldbCount} 件）。",
                       $"db folder: {dbFiles.Count} files, {ToolboxUi.FormatSize(dbSize)} ({ldbCount} .ldb).");
                if (!hasCurrent)
                    Error("db/CURRENT がありません。LevelDB が開けない可能性があります。",
                          "db/CURRENT is missing; LevelDB may fail to open.");
                if (!hasManifest)
                    Error("db/MANIFEST-* がありません。LevelDB が開けない可能性があります。",
                          "db/MANIFEST-* is missing; LevelDB may fail to open.");
                foreach (var zero in dbFiles.Where(f => f.Length == 0 &&
                             !f.Name.Equals("LOCK", StringComparison.OrdinalIgnoreCase)))
                    Warn($"db/{zero.Name} が 0 バイトです。", $"db/{zero.Name} is 0 bytes.");
            }

            // icon + pack manifests
            if (!File.Exists(Path.Combine(world.Folder, "world_icon.jpeg")))
                Warn("world_icon.jpeg がありません（一覧のサムネイルが既定画像になります）。",
                     "world_icon.jpeg is missing (the list thumbnail will be the default image).");
            else
                Ok("world_icon.jpeg があります。", "world_icon.jpeg exists.");

            foreach (string packFile in new[] { "world_behavior_packs.json", "world_resource_packs.json" })
            {
                string packPath = Path.Combine(world.Folder, packFile);
                if (!File.Exists(packPath)) continue;
                try
                {
                    string json = File.ReadAllText(packPath).Trim();
                    bool isArray = false;
                    try
                    {
                        isArray = Newtonsoft.Json.Linq.JToken.Parse(json)
                            is Newtonsoft.Json.Linq.JArray;
                    }
                    catch { isArray = false; }
                    if (!isArray)
                        Warn(packFile + " の形式が怪しいです（JSON配列ではありません）。",
                             packFile + " looks malformed (not a JSON array).");
                    else
                        Ok(packFile + " は JSON 配列として読めます。",
                           packFile + " reads as a JSON array.");
                }
                catch (Exception ex)
                {
                    Error(packFile + " を読み取れません: " + ex.Message,
                          packFile + " cannot be read: " + ex.Message);
                }
            }

            long totalSize = ToolboxUi.DirectorySize(world.Folder);
            Ok($"ワールド全体: {ToolboxUi.FormatSize(totalSize)}、最終更新 {Directory.GetLastWriteTime(world.Folder):yyyy-MM-dd HH:mm}。",
               $"Whole world: {ToolboxUi.FormatSize(totalSize)}, last modified {Directory.GetLastWriteTime(world.Folder):yyyy-MM-dd HH:mm}.");
            return items;
        }

        private static string HealthSummary(List<HealthItem> items)
        {
            int errors = items.Count(i => i.Level == "ERROR");
            int warnings = items.Count(i => i.Level == "WARN");
            if (errors > 0) return L($"✗ 問題あり（エラー {errors} 件、警告 {warnings} 件）",
                                     $"✗ Problems found ({errors} errors, {warnings} warnings)");
            if (warnings > 0) return L($"△ 警告あり（{warnings} 件）", $"△ Warnings ({warnings})");
            return L("○ 正常", "○ Healthy");
        }

        private static void WorldHealthCheck()
        {
            ToolboxUi.ShowList(
                L("ワールド破損チェック", "World corruption check"),
                L("全ワールドの点検結果（詳細ボタンで項目ごとの結果を表示）",
                  "Check results for all worlds (use Details for item-by-item results)"),
                () => ToolboxUi.AllWorlds(measureSize: false)
                    .OrderByDescending(w => w.LastWrite)
                    .Select(w =>
                    {
                        List<HealthItem> items;
                        try { items = CheckWorld(w); }
                        catch (Exception ex)
                        {
                            items = new List<HealthItem>
                            {
                                new HealthItem
                                {
                                    Level = "ERROR",
                                    Message = L("点検自体に失敗しました: ", "The check itself failed: ") + ex.Message,
                                },
                            };
                        }
                        return new ToolboxUi.Row
                        {
                            Title = w.Name + "  —  " + HealthSummary(items),
                            Subtitle = w.Owner.Display + "\n" + w.Folder,
                            ButtonText = L("詳細", "Details"),
                            // Re-running the whole health check for every
                            // world after opening details froze the UI.
                            NoRefresh = true,
                            OnButton = () => ToolboxUi.ShowList(
                                L("点検結果: ", "Check result: ") + w.Name,
                                w.Name + "  —  " + HealthSummary(items),
                                () => items.Select(i => new ToolboxUi.Row
                                {
                                    Title = (i.Level == "OK" ? "○ " : i.Level == "WARN" ? "△ " : "✗ ") + i.Message,
                                }).ToList()),
                        };
                    }).ToList(),
                "ワールドが見つかりません。先にマイクラでワールドを作るか、起動構成のデータを確認してください。",
                "No worlds found. Create a world in Minecraft first, or check the installation data.");
        }
    }
}
