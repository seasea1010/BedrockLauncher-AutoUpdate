using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BedrockLauncher.Pages.Toolbox;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Toolbox small features, batch 5: skin packs / world templates import,
    /// per-world pack activation editing, skin front preview rendering, pack
    /// dependency check, server pins + ordering, server revive watch, and a
    /// Realms link hub. Self-registers via a module initializer; no existing
    /// file is modified. Strings are a code-side ja/en dictionary.
    /// </summary>
    internal static class ToolboxFeatures5
    {
        [ModuleInitializer]
        internal static void RegisterAll()
        {
            try
            {
                var pack = ("パック・スキン", "Packs & skins");
                var server = ("サーバー", "Servers");

                ToolboxRegistry.Register(pack.Item1, pack.Item2,
                    "スキンパック／ワールドテンプレート取り込み", "Import skin pack / world template",
                    ".mcpack・.mctemplate を判定して skin_packs / world_templates へ配置",
                    "Detect .mcpack/.mctemplate and install into skin_packs / world_templates",
                    ImportSkinOrTemplate);
                ToolboxRegistry.Register(pack.Item1, pack.Item2,
                    "ワールドごとのパック有効化編集", "Edit packs enabled per world",
                    "world_resource_packs.json / world_behavior_packs.json を編集",
                    "Edit world_resource_packs.json / world_behavior_packs.json",
                    EditWorldPacks);
                ToolboxRegistry.Register(pack.Item1, pack.Item2,
                    "スキンプレビュー", "Skin preview",
                    "スキン画像から正面プレビューを生成して表示・保存",
                    "Render a front preview from a skin image and save it",
                    SkinPreview);
                ToolboxRegistry.Register(pack.Item1, pack.Item2,
                    "パック依存関係チェック", "Pack dependency check",
                    "ビヘイビアパックが要求するリソースパックが入っているか点検",
                    "Check that resource packs required by behavior packs are installed",
                    DependencyCheck);

                ToolboxRegistry.Register(server.Item1, server.Item2,
                    "サーバーのピン留めと並び替え", "Pin & reorder servers",
                    "ピン留めと表示順を保存（servers.json は壊さない）",
                    "Save pins and display order without touching servers.json",
                    ServerPins);
                ToolboxRegistry.Register(server.Item1, server.Item2,
                    "サーバー死活チェック＋復活通知", "Server watch & revive alerts",
                    "定期pingして、落ちていたサーバーが復活したら通知",
                    "Ping servers periodically and notify when one comes back",
                    ServerWatchWindow);
                ToolboxRegistry.Register(server.Item1, server.Item2,
                    "Realms案内リンク集", "Realms links",
                    "公式ページへのリンク一覧（APIは無い）",
                    "Official Realms links (there is no API)",
                    RealmsLinks);

                ServerWatch.StartIfEnabled();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("ToolboxFeatures5 registration failed: " + ex);
            }
        }

        // ---------- shared helpers ----------

        private static bool Ja => ExtraL10n.Ja;
        private static string L(string ja, string en) => Ja ? ja : en;

        private static void Guard(Action body) =>
            ToolboxUi.Guard("処理に失敗しました。", "The operation failed.", body);

        private static bool IsGameRunning()
        {
            try { return Process.GetProcessesByName(Constants.MINECRAFT_PROCESS_NAME).Length > 0; }
            catch { return false; }
        }

        private static bool ConfirmIfGameRunning(string actionJa, string actionEn)
        {
            if (!IsGameRunning()) return true;
            return ToolboxUi.Confirm(L(
                "Minecraft が起動中です。" + actionJa + "と、ゲーム側に反映されなかったり競合したりする可能性があります。続けますか？",
                "Minecraft is running. " + actionEn + " may not be picked up by the game or may conflict. Continue?"));
        }

        /// <summary>
        /// All com.mojang roots of an installation (GDK: one per signed-in
        /// account under Users\<id> plus Users\Shared; UWP: packageData
        /// itself). Reads aggregate them; writes route per subfolder via
        /// InstallationDataPaths.SubfolderForWrite.
        /// </summary>
        private static string WriteFolder(ToolboxUi.InstallationRef inst, string subFolder) =>
            InstallationDataPaths.SubfolderForWrite(inst.PackageData, subFolder,
                inst.Installation?.Version?.PackageType);

        private static void OpenOrCreateFolder(string folder)
        {
            // "Open" on a not-yet-created pack folder used to just error.
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            ToolboxUi.OpenFolder(folder);
        }

        private static void PickInstallation(string titleJa, string titleEn,
                                             Action<ToolboxUi.InstallationRef, string> onPick)
        {
            var installations = ToolboxUi.AllInstallations();
            if (installations.Count == 0)
            {
                ToolboxUi.Error(L("起動構成がありません。先にプレイ画面で起動構成を作ってください。",
                                  "No installations yet. Create one on the Play screen first."));
                return;
            }
            ToolboxUi.ShowList(L(titleJa, titleEn),
                L("対象の起動構成を選んでください", "Choose the target installation"),
                () => installations.Select(inst => new ToolboxUi.Row
                {
                    Title = inst.Display,
                    Subtitle = string.IsNullOrEmpty(inst.PackageData)
                        ? L("データフォルダーが見つかりません", "Data folder not found")
                        : inst.PackageData,
                    ButtonText = L("選ぶ", "Select"),
                    CloseOnButton = true,
                    OnButton = () =>
                    {
                        if (string.IsNullOrEmpty(inst.PackageData))
                        {
                            ToolboxUi.Error(L("この起動構成のデータフォルダーが見つかりません: ",
                                              "Data folder not found for this installation: ") + inst.Display);
                            return;
                        }
                        onPick(inst, inst.PackageData);
                    },
                }).ToList());
        }

        private static string SanitizeFolderName(string name)
        {
            string cleaned = ToolboxUi.SafeFileName(name ?? string.Empty)
                .Trim().TrimEnd('.', ' ');
            if (cleaned.Length == 0) cleaned = "pack";
            string[] reserved =
            {
                "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5",
                "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4",
                "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
            };
            if (reserved.Contains(cleaned.ToUpperInvariant())) cleaned += "_";
            return cleaned;
        }

        private static void WriteFileAtomically(string path, string content)
        {
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, content);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            }
        }

        // ---------- pack manifest model ----------

        private sealed class PackInfo
        {
            public string Folder;
            public string FolderName;
            public string Name;                 // manifest header.name (may be a lang key)
            public string Uuid;
            public int[] Version;               // header.version
            public List<string> ModuleTypes = new List<string>();
            public List<(string Uuid, int[] Version)> Dependencies =
                new List<(string, int[])>();
            public string Error;                // manifest unreadable / missing

            public string VersionText => Version == null ? "?" : string.Join(".", Version);
            public string DisplayName =>
                string.IsNullOrWhiteSpace(Name) ? FolderName : Name;
        }

        private static int[] ParseVersionArray(JToken token)
        {
            if (token is JArray array)
            {
                var parts = new List<int>();
                foreach (var item in array)
                {
                    if (item.Type == JTokenType.Integer) parts.Add((int)item);
                    else if (int.TryParse(item.ToString(), out int n)) parts.Add(n);
                    else return null;
                }
                return parts.Count > 0 ? parts.ToArray() : null;
            }
            if (token != null && token.Type == JTokenType.String)
            {
                var parts = token.Value<string>().Split('.')
                    .Select(p => int.TryParse(p, out int n) ? n : -1).ToArray();
                return parts.Length > 0 && parts.All(p => p >= 0) ? parts : null;
            }
            return null;
        }

        private static PackInfo ReadPack(string folder)
        {
            var info = new PackInfo
            {
                Folder = folder,
                FolderName = Path.GetFileName(folder.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            };
            string manifestPath = Path.Combine(folder, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                info.Error = L("manifest.json がありません", "manifest.json is missing");
                return info;
            }
            try
            {
                var json = JObject.Parse(File.ReadAllText(manifestPath));
                var header = json["header"] as JObject;
                info.Name = header?["name"]?.Value<string>();
                info.Uuid = header?["uuid"]?.Value<string>();
                info.Version = ParseVersionArray(header?["version"]);
                if (json["modules"] is JArray modules)
                    info.ModuleTypes = modules.OfType<JObject>()
                        .Select(m => m["type"]?.Value<string>())
                        .Where(t => !string.IsNullOrWhiteSpace(t))
                        .ToList();
                if (json["dependencies"] is JArray deps)
                {
                    foreach (var dep in deps.OfType<JObject>())
                    {
                        string uuid = dep["uuid"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(uuid))
                            info.Dependencies.Add((uuid, ParseVersionArray(dep["version"])));
                    }
                }
                if (string.IsNullOrWhiteSpace(info.Name) ||
                    string.IsNullOrWhiteSpace(info.Uuid))
                    info.Error = L("manifest.json に header.name / header.uuid がありません",
                                   "manifest.json is missing header.name / header.uuid");
            }
            catch (Exception ex)
            {
                info.Error = L("manifest.json を読めません: ", "manifest.json could not be read: ") + ex.Message;
            }
            return info;
        }

        /// <summary>Scans a pack subfolder across every com.mojang root of
        /// the installation (packs live under Users\Shared on GDK, but an
        /// account/UWP root can hold some too).</summary>
        private static List<PackInfo> ScanPacks(string packageData, string subFolder)
        {
            var list = new List<PackInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in InstallationDataPaths
                         .ExistingSubfolders(packageData, subFolder))
            {
                foreach (string packDir in Directory.EnumerateDirectories(dir))
                {
                    if (!seen.Add(packDir)) continue;
                    if ((File.GetAttributes(packDir) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    list.Add(ReadPack(packDir));
                }
            }
            return list.OrderBy(p => p.DisplayName,
                StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static int CompareVersions(int[] a, int[] b)
        {
            if (a == null || b == null) return 0;
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int x = i < a.Length ? a[i] : 0;
                int y = i < b.Length ? b[i] : 0;
                if (x != y) return x.CompareTo(y);
            }
            return 0;
        }

        // ---------- 1. skin pack / world template import ----------

        private static void ImportSkinOrTemplate() => Guard(() =>
        {
            var dialog = new OpenFileDialog
            {
                Title = L("スキンパック／ワールドテンプレートを選ぶ",
                          "Choose skin pack / world template files"),
                Filter = L("パックファイル (*.mcpack;*.mctemplate;*.mcaddon;*.zip)|*.mcpack;*.mctemplate;*.mcaddon;*.zip|すべてのファイル (*.*)|*.*",
                           "Pack files (*.mcpack;*.mctemplate;*.mcaddon;*.zip)|*.mcpack;*.mctemplate;*.mcaddon;*.zip|All files (*.*)|*.*"),
                Multiselect = true,
            };
            if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0) return;
            string[] files = dialog.FileNames;

            PickInstallation("取り込み先の起動構成", "Import target installation",
                (inst, packageData) =>
                {
                    if (!ConfirmIfGameRunning("取り込む", "Importing packs")) return;
                    var results = new List<string>();
                    foreach (string file in files)
                    {
                        try { results.AddRange(ImportOneFile(file, inst)); }
                        catch (Exception ex)
                        {
                            results.Add("✕ " + Path.GetFileName(file) + ": " + ex.Message);
                        }
                    }
                    ToolboxUi.Info(string.Join("\n", results),
                        L("取り込み結果", "Import results"));
                });
        });

        /// <summary>
        /// Imports one archive: stages it (zip-slip safe), finds every pack
        /// root, classifies by manifest module type and installs into
        /// skin_packs / world_templates (resources/data go to their usual
        /// folders too). Returns one result line per pack found.
        /// </summary>
        private static List<string> ImportOneFile(string file, ToolboxUi.InstallationRef inst)
        {
            var lines = new List<string>();
            string staging = Path.Combine(Path.GetTempPath(),
                "BedrockLauncher-skinpack-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(staging);
                ToolboxUi.ExtractZipSafely(file, staging);
                // Nested pack archives inside an .mcaddon.
                foreach (string nested in Directory
                    .EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                    .Where(f => new[] { ".mcpack", ".mctemplate" }.Contains(
                        Path.GetExtension(f).ToLowerInvariant()))
                    .ToList())
                {
                    string nestedDir = Path.Combine(staging,
                        "__nested_" + SanitizeFolderName(Path.GetFileNameWithoutExtension(nested)) +
                        "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(nestedDir);
                    ToolboxUi.ExtractZipSafely(nested, nestedDir);
                    File.Delete(nested);
                }

                var roots = FindPackRoots(staging);
                if (roots.Count == 0)
                {
                    // A world template/world without a manifest: level.dat at
                    // the archive root (or one folder deep) still identifies it.
                    string worldRoot = FindWorldRoot(staging);
                    if (worldRoot == null)
                        throw new InvalidOperationException(L(
                            "manifest.json も level.dat も見つかりません。スキンパック／ワールドテンプレートではないようです。",
                            "No manifest.json and no level.dat found; this does not look like a skin pack or world template."));
                    string destName = SanitizeFolderName(Path.GetFileNameWithoutExtension(file));
                    lines.Add(InstallPackFolder(worldRoot,
                        WriteFolder(inst, "world_templates"), destName,
                        destName, L("ワールドテンプレート（manifestなし）",
                                    "world template (no manifest)")));
                    return lines;
                }

                foreach (string root in roots)
                {
                    var pack = ReadPack(root);
                    if (pack.Error != null)
                    {
                        lines.Add("✕ " + Path.GetFileName(file) + ": " + pack.Error);
                        continue;
                    }
                    string type = pack.ModuleTypes.FirstOrDefault();
                    string subFolder;
                    string typeLabel;
                    switch (type)
                    {
                        case "skin_pack":
                            subFolder = "skin_packs";
                            typeLabel = L("スキンパック", "skin pack");
                            if (!File.Exists(Path.Combine(root, "skins.json")))
                            {
                                lines.Add("✕ " + pack.DisplayName + ": " + L(
                                    "skins.json が無いためスキンパックとして取り込めません。",
                                    "skins.json is missing, so this cannot be imported as a skin pack."));
                                continue;
                            }
                            break;
                        case "world_template":
                            subFolder = "world_templates";
                            typeLabel = L("ワールドテンプレート", "world template");
                            if (!File.Exists(Path.Combine(root, "level.dat")))
                            {
                                lines.Add("✕ " + pack.DisplayName + ": " + L(
                                    "level.dat が無いためワールドテンプレートとして取り込めません。",
                                    "level.dat is missing, so this cannot be imported as a world template."));
                                continue;
                            }
                            break;
                        case "resources":
                            subFolder = "resource_packs";
                            typeLabel = L("リソースパック", "resource pack");
                            break;
                        case "data":
                            subFolder = "behavior_packs";
                            typeLabel = L("ビヘイビアパック", "behavior pack");
                            break;
                        default:
                            lines.Add("✕ " + pack.DisplayName + ": " + L(
                                "対応していないパック種別です: ",
                                "Unsupported pack type: ") + (type ?? "?"));
                            continue;
                    }
                    string destName = SanitizeFolderName(
                        Path.GetFileNameWithoutExtension(file) +
                        (roots.Count > 1 ? " - " + pack.DisplayName : string.Empty));
                    lines.Add(InstallPackFolder(root,
                        WriteFolder(inst, subFolder), destName,
                        pack.DisplayName, typeLabel));
                }
                return lines;
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                catch { /* temp cleanup is best effort */ }
            }
        }

        private static List<string> FindPackRoots(string staging)
        {
            var roots = new List<string>();
            foreach (string manifest in Directory
                .EnumerateFiles(staging, "manifest.json", SearchOption.AllDirectories))
            {
                string root = Path.GetDirectoryName(manifest);
                if (roots.Any(r => root.StartsWith(r + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)))
                    continue;
                roots.RemoveAll(r => r.StartsWith(root + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase));
                roots.Add(root);
            }
            return roots;
        }

        private static string FindWorldRoot(string staging)
        {
            if (File.Exists(Path.Combine(staging, "level.dat"))) return staging;
            foreach (string dir in Directory.EnumerateDirectories(staging))
                if (File.Exists(Path.Combine(dir, "level.dat"))) return dir;
            return null;
        }

        /// <summary>Copies a pack folder into place, with overwrite confirmation and rollback.</summary>
        private static string InstallPackFolder(string source, string targetFolder,
                                                string destName, string displayName,
                                                string typeLabel)
        {
            string dest = Path.Combine(targetFolder, destName);
            // Same UUID already installed under another folder name:
            // the game then sees duplicate packs and may ignore one.
            try
            {
                var incoming = ReadPack(source);
                if (!string.IsNullOrEmpty(incoming.Uuid) &&
                    Directory.Exists(targetFolder))
                {
                    foreach (string existingDir in Directory.GetDirectories(targetFolder))
                    {
                        if (string.Equals(Path.GetFullPath(existingDir),
                                Path.GetFullPath(dest),
                                StringComparison.OrdinalIgnoreCase))
                            continue;
                        var existing = ReadPack(existingDir);
                        if (string.Equals(existing.Uuid, incoming.Uuid,
                                StringComparison.OrdinalIgnoreCase) &&
                            !ToolboxUi.Confirm(L(
                                $"同じUUIDのパックが既にあります（{Path.GetFileName(existingDir)}）。重複したまま取り込みますか？",
                                $"A pack with the same UUID already exists ({Path.GetFileName(existingDir)}). Import anyway, creating a duplicate?")))
                            return "－ " + displayName + L("（スキップ）", " (skipped)");
                    }
                }
            }
            catch { /* duplicate check is best effort */ }
            if (Directory.Exists(dest) && !ToolboxUi.Confirm(L(
                    $"「{destName}」は既にあります。取り込むパックで置き換えますか？",
                    $"\"{destName}\" already exists. Replace it with the imported pack?")))
                return "－ " + displayName + L("（スキップ）", " (skipped)");

            Directory.CreateDirectory(targetFolder);
            string backup = null;
            try
            {
                if (Directory.Exists(dest))
                {
                    backup = dest + ".bak-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    Directory.Move(dest, backup);
                }
                ToolboxUi.CopyDirectory(source, dest);
                if (backup != null)
                {
                    try { Directory.Delete(backup, true); backup = null; }
                    catch { /* reported in the result line below */ }
                }
            }
            catch
            {
                try { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
                catch { /* best effort rollback */ }
                if (backup != null && Directory.Exists(backup) && !Directory.Exists(dest))
                    Directory.Move(backup, dest);
                throw;
            }
            return "✓ " + displayName + "（" + typeLabel + "）→ " +
                   Path.GetFileName(targetFolder) + "/" + destName +
                   (backup == null ? string.Empty : L(
                       "\n　注意: 置き換え前の退避フォルダーを消せませんでした（重複UUIDの原因になるので手動削除を）: " + backup,
                       "\n  Note: the pre-replace backup folder could not be deleted (may cause duplicate UUIDs; remove manually): " + backup));
        }

        // ---------- 2. per-world pack activation editing ----------

        private sealed class WorldPackRow
        {
            public PackInfo Installed;      // null when the json entry has no installed pack
            public JObject JsonEntry;       // existing entry (extra fields preserved)
            public string PackId;
            public int[] JsonVersion;
            public CheckBox Box;
        }

        private static void EditWorldPacks() => Guard(() =>
        {
            var worlds = ToolboxUi.AllWorlds(measureSize: false)
                .OrderByDescending(w => w.LastWrite).ToList();
            if (worlds.Count == 0)
            {
                ToolboxUi.Error(L("ワールドが見つかりません。先にゲームでワールドを作ってください。",
                                  "No worlds found. Create a world in the game first."));
                return;
            }
            ToolboxUi.ShowList(
                L("ワールドごとのパック有効化編集", "Edit packs enabled per world"),
                L("対象のワールドを選んでください", "Choose a world"),
                () => worlds.Select(world => new ToolboxUi.Row
                {
                    Title = world.Name,
                    Subtitle = world.Owner.Display + " · " +
                               world.LastWrite.ToString("yyyy-MM-dd HH:mm"),
                    ButtonText = L("編集", "Edit"),
                    CloseOnButton = true,
                    OnButton = () => Guard(() => OpenWorldPackEditor(world)),
                }).ToList());
        });

        private static List<WorldPackRow> LoadWorldPackRows(
            string worldFolder, string jsonName, List<PackInfo> installed)
        {
            string path = Path.Combine(worldFolder, jsonName);
            var entries = new List<JObject>();
            if (File.Exists(path))
            {
                JToken parsed;
                try { parsed = JToken.Parse(File.ReadAllText(path)); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        jsonName + L(" を読めません（壊れている可能性）。上書きせずに中止します: ",
                                     " could not be read (it may be corrupt). Aborting without overwriting: ")
                        + ex.Message, ex);
                }
                if (parsed is JArray array)
                {
                    if (array.Any(t => !(t is JObject)))
                        throw new InvalidOperationException(
                            jsonName + L(" にオブジェクトでない項目が含まれています。上書きせずに中止します。",
                                         " contains non-object entries. Aborting without overwriting."));
                    entries = array.OfType<JObject>().ToList();
                }
                else
                    throw new InvalidOperationException(
                        jsonName + L(" の形式が配列ではありません。上書きせずに中止します。",
                                     " is not a JSON array. Aborting without overwriting."));
            }

            var rows = new List<WorldPackRow>();
            var matched = new HashSet<PackInfo>();
            foreach (var entry in entries)
            {
                string packId = entry["pack_id"]?.Value<string>();
                var pack = installed.FirstOrDefault(p =>
                    !string.IsNullOrEmpty(p.Uuid) &&
                    string.Equals(p.Uuid, packId, StringComparison.OrdinalIgnoreCase));
                if (pack != null) matched.Add(pack);
                rows.Add(new WorldPackRow
                {
                    Installed = pack,
                    JsonEntry = entry,
                    PackId = packId,
                    JsonVersion = ParseVersionArray(entry["version"]),
                });
            }
            foreach (var pack in installed.Where(p => !matched.Contains(p)))
            {
                rows.Add(new WorldPackRow
                {
                    Installed = pack,
                    PackId = pack.Uuid,
                    JsonVersion = null,
                });
            }
            return rows;
        }

        private static void OpenWorldPackEditor(ToolboxUi.WorldRef world)
        {
            // The world sits under its account root on GDK while packs live
            // under Users\Shared, so scan the installation's every root.
            string packageData = world.Owner?.PackageData;
            var resourceInstalled = ScanPacks(packageData, "resource_packs");
            var behaviorInstalled = ScanPacks(packageData, "behavior_packs");
            var resourceRows = LoadWorldPackRows(
                world.Folder, "world_resource_packs.json", resourceInstalled);
            var behaviorRows = LoadWorldPackRows(
                world.Folder, "world_behavior_packs.json", behaviorInstalled);

            var window = ToolboxUi.MakeWindow(
                L("パック有効化: ", "Enabled packs: ") + world.Name, 720, 620);
            var root = new DockPanel { Margin = new Thickness(16) };

            var header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            header.Children.Add(ToolboxUi.Label(world.Name, 16, bold: true));
            header.Children.Add(ToolboxUi.Label(
                L("チェックしたパックがこのワールドで有効になります。保存前に今のJSONを退避します。",
                  "Checked packs will be enabled in this world. The current JSON files are backed up before saving."),
                12, brush: ToolboxUi.MutedBrush));
            root.Children.Add(header);

            var footer = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var panel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel,
            });

            void AddSection(string title, List<WorldPackRow> rows)
            {
                panel.Children.Add(ToolboxUi.Label(title, 15, bold: true));
                if (rows.Count == 0)
                {
                    panel.Children.Add(ToolboxUi.Label(
                        L("導入済みパックがありません。", "No packs installed."),
                        12, brush: ToolboxUi.MutedBrush));
                    return;
                }
                foreach (var row in rows)
                {
                    string title2;
                    string subtitle;
                    if (row.Installed != null)
                    {
                        title2 = row.Installed.DisplayName +
                                 "  v" + row.Installed.VersionText;
                        subtitle = row.Installed.FolderName +
                            (row.Installed.Error != null ? " · " + row.Installed.Error : "");
                        if (row.JsonEntry != null && row.JsonVersion != null &&
                            CompareVersions(row.JsonVersion, row.Installed.Version) != 0)
                            subtitle += L(" · 有効化時のバージョン: ",
                                          " · enabled at version: ") +
                                        string.Join(".", row.JsonVersion);
                    }
                    else
                    {
                        title2 = L("（未導入のパック）", "(pack not installed)");
                        subtitle = "pack_id: " + (row.PackId ?? "?") +
                            (row.JsonVersion != null
                                ? " · v" + string.Join(".", row.JsonVersion) : "") +
                            L(" · チェックを外すとこの項目を消します",
                              " · uncheck to remove this entry");
                    }
                    var box = new CheckBox
                    {
                        IsChecked = row.JsonEntry != null,
                        // A pack with no UUID cannot be written to the
                        // world JSON; a checked-but-unsavable box lied.
                        IsEnabled = !string.IsNullOrWhiteSpace(row.PackId),
                        Foreground = ToolboxUi.TextBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0),
                    };
                    if (!box.IsEnabled)
                        subtitle += L(" · UUIDが無いため有効化できません",
                                      " · cannot enable: no UUID");
                    row.Box = box;
                    var texts = new StackPanel();
                    texts.Children.Add(ToolboxUi.Label(title2, 14, bold: true));
                    texts.Children.Add(ToolboxUi.Label(subtitle, 12,
                        brush: ToolboxUi.MutedBrush));
                    var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    grid.ColumnDefinitions.Add(new ColumnDefinition
                        { Width = new GridLength(1, GridUnitType.Star) });
                    grid.Children.Add(box);
                    Grid.SetColumn(texts, 1);
                    grid.Children.Add(texts);
                    panel.Children.Add(new Border
                    {
                        Background = ToolboxUi.RowBrush,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(10, 6, 10, 6),
                        Child = grid,
                    });
                }
            }

            AddSection(L("リソースパック", "Resource packs"), resourceRows);
            AddSection(L("ビヘイビアパック", "Behavior packs"), behaviorRows);

            footer.Children.Add(ToolboxUi.MakeButton(L("保存", "Save"), () => Guard(() =>
            {
                if (!ConfirmIfGameRunning("パック有効化を書き換える",
                                          "Editing enabled packs")) return;
                if (!ToolboxUi.Confirm(L(
                        $"「{world.Name}」のパック有効化を保存しますか？今のJSONは退避コピーを残します。",
                        $"Save enabled packs for \"{world.Name}\"? The current JSON files will be backed up.")))
                    return;
                var backups = new List<string>();
                SaveWorldPackRows(world.Folder, "world_resource_packs.json",
                                  resourceRows, backups);
                try
                {
                    SaveWorldPackRows(world.Folder, "world_behavior_packs.json",
                                      behaviorRows, backups);
                }
                catch (Exception ex)
                {
                    ToolboxUi.Error(L(
                        "リソースパック側は保存しましたが、ビヘイビアパック側の保存に失敗しました。",
                        "Resource packs were saved, but saving behavior packs failed."), ex);
                    return;
                }
                ToolboxUi.Info(L("保存しました。", "Saved.") +
                    (backups.Count > 0
                        ? "\n" + L("退避: ", "Backups: ") + string.Join("\n", backups)
                        : ""));
                window.Close();
            }), accent: true));
            footer.Children.Add(ToolboxUi.MakeButton(
                L("ワールドフォルダーを開く", "Open world folder"),
                () => ToolboxUi.OpenFolder(world.Folder)));
            footer.Children.Add(ToolboxUi.MakeButton(
                L("閉じる", "Close"), () => window.Close()));

            window.Content = root;
            window.Show();
        }

        private static void SaveWorldPackRows(string worldFolder, string jsonName,
                                              List<WorldPackRow> rows,
                                              List<string> backups)
        {
            var array = new JArray();
            foreach (var row in rows.Where(r => r.Box?.IsChecked == true))
            {
                if (string.IsNullOrWhiteSpace(row.PackId)) continue;
                // Keep unknown fields of an existing entry; refresh id/version.
                var entry = row.JsonEntry != null
                    ? (JObject)row.JsonEntry.DeepClone()
                    : new JObject();
                entry["pack_id"] = row.PackId;
                int[] version = row.Installed?.Version ?? row.JsonVersion;
                if (version != null)
                    entry["version"] = new JArray(version.Select(v => (JToken)v));
                array.Add(entry);
            }

            string path = Path.Combine(worldFolder, jsonName);
            if (File.Exists(path))
            {
                string backup = path + ".bak-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                for (int i = 2; File.Exists(backup); i++)
                    backup = path + ".bak-" +
                        DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + i;
                File.Copy(path, backup, overwrite: false);
                backups.Add(Path.GetFileName(backup));
            }
            WriteFileAtomically(path, array.ToString(Formatting.Indented));
        }

        // ---------- 3. skin front preview ----------

        private sealed class SkinCandidate
        {
            public string Path;
            public string Source;   // installation / folder description
        }

        private static void SkinPreview() => Guard(() =>
        {
            var candidates = new List<SkinCandidate>();
            foreach (var inst in ToolboxUi.AllInstallations())
            {
                void Collect(string folder, string label)
                {
                    if (!Directory.Exists(folder)) return;
                    // Skins live at the pack root (skin_packs/<pack>/*.png)
                    // or directly in custom_skins. Scanning every
                    // subfolder listed thousands of pack textures as
                    // "skins" and froze the window.
                    var dirs = new List<string> { folder };
                    try { dirs.AddRange(Directory.GetDirectories(folder)); }
                    catch { /* unreadable: root only */ }
                    foreach (string dir in dirs)
                    {
                        string[] pngs;
                        try { pngs = Directory.GetFiles(dir, "*.png"); }
                        catch { continue; }
                        foreach (string png in pngs)
                        {
                            string name = Path.GetFileName(png);
                            if (name.Equals("pack_icon.png", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("world_icon.png", StringComparison.OrdinalIgnoreCase))
                                continue;
                            candidates.Add(new SkinCandidate
                            {
                                Path = png,
                                Source = inst.Display + " · " + label,
                            });
                        }
                    }
                }
                foreach (string folder in InstallationDataPaths
                             .ExistingSubfolders(inst.PackageData, "custom_skins"))
                    Collect(folder, "custom_skins");
                foreach (string folder in InstallationDataPaths
                             .ExistingSubfolders(inst.PackageData, "skin_packs"))
                    Collect(folder, "skin_packs");
            }

            var window = ToolboxUi.MakeWindow(L("スキンプレビュー", "Skin preview"), 720, 600);
            var root = new DockPanel { Margin = new Thickness(16) };
            var header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            header.Children.Add(ToolboxUi.Label(
                L("スキン画像を選ぶと正面プレビューを生成します（64x64 / 64x32 / 高解像度対応、クラシック体型前提）。",
                  "Pick a skin image to render its front preview (64x64 / 64x32 / HD, classic model assumed)."),
                13, brush: ToolboxUi.MutedBrush));
            var headerButtons = new StackPanel { Orientation = Orientation.Horizontal };
            headerButtons.Children.Add(ToolboxUi.MakeButton(
                L("ファイルを選ぶ…", "Choose a file…"), () =>
                {
                    var dialog = new OpenFileDialog
                    {
                        Title = L("スキン画像を選ぶ", "Choose a skin image"),
                        Filter = L("PNG画像 (*.png)|*.png|すべてのファイル (*.*)|*.*",
                                   "PNG images (*.png)|*.png|All files (*.*)|*.*"),
                    };
                    if (dialog.ShowDialog() == true)
                        ShowSkinPreview(dialog.FileName);
                }, accent: true));
            header.Children.Add(headerButtons);
            root.Children.Add(header);

            var panel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel,
            });
            if (candidates.Count == 0)
            {
                panel.Children.Add(ToolboxUi.Label(
                    L("custom_skins / skin_packs にスキン画像が見つかりませんでした。「ファイルを選ぶ…」から直接指定できます。",
                      "No skin images found in custom_skins / skin_packs. Use \"Choose a file…\" instead."),
                    13, brush: ToolboxUi.MutedBrush));
            }
            if (candidates.Count > 500)
                panel.Children.Add(ToolboxUi.Label(
                    L($"候補が多いため先頭500件だけ表示しています（全{candidates.Count}件）。",
                      $"Showing the first 500 of {candidates.Count} candidates."),
                    12, brush: ToolboxUi.MutedBrush));
            foreach (var candidate in candidates
                .OrderBy(c => Path.GetFileName(c.Path),
                         StringComparer.CurrentCultureIgnoreCase)
                .Take(500))
            {
                var captured = candidate;
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                grid.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                texts.Children.Add(ToolboxUi.Label(Path.GetFileName(captured.Path), 14, bold: true));
                texts.Children.Add(ToolboxUi.Label(captured.Source, 12,
                    brush: ToolboxUi.MutedBrush));
                grid.Children.Add(texts);
                var button = ToolboxUi.MakeButton(L("プレビュー", "Preview"),
                    () => ShowSkinPreview(captured.Path));
                button.VerticalAlignment = VerticalAlignment.Center;
                button.Margin = new Thickness(0, 6, 10, 6);
                Grid.SetColumn(button, 1);
                grid.Children.Add(button);
                panel.Children.Add(new Border
                {
                    Background = ToolboxUi.RowBrush,
                    CornerRadius = new CornerRadius(4),
                    Child = grid,
                });
            }
            window.Content = root;
            window.Show();
        });

        private static void ShowSkinPreview(string skinPath) => Guard(() =>
        {
            // Scale down for HD skins so the preview bitmap stays a
            // sane size instead of 4096x8192.
            int previewScale = 16;
            try
            {
                using (var stream = File.OpenRead(skinPath))
                {
                    var decoder = BitmapDecoder.Create(stream,
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    int s = Math.Max(1, decoder.Frames[0].PixelWidth / 64);
                    previewScale = Math.Max(1, 16 / s);
                }
            }
            catch { /* RenderSkinFront reports the real error */ }
            var preview = RenderSkinFront(skinPath, previewScale, out string info);
            var window = ToolboxUi.MakeWindow(
                L("スキンプレビュー: ", "Skin preview: ") + Path.GetFileName(skinPath),
                420, 640);
            var root = new StackPanel
            {
                Margin = new Thickness(16),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var image = new Image
            {
                Source = preview,
                Width = preview.PixelWidth,
                Height = preview.PixelHeight,
                Stretch = Stretch.None,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            root.Children.Add(new Border
            {
                Background = ToolboxUi.PanelBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(16),
                Child = image,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            root.Children.Add(ToolboxUi.Label(info, 12, brush: ToolboxUi.MutedBrush));
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            buttons.Children.Add(ToolboxUi.MakeButton(L("PNGで保存", "Save as PNG"), () =>
            {
                var dialog = new SaveFileDialog
                {
                    Title = L("プレビューを保存", "Save preview"),
                    Filter = "PNG (*.png)|*.png",
                    FileName = Path.GetFileNameWithoutExtension(skinPath) + "-preview.png",
                };
                if (dialog.ShowDialog() != true) return;
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(preview));
                using (var stream = File.Create(dialog.FileName))
                    encoder.Save(stream);
                ToolboxUi.Info(L("保存しました: ", "Saved: ") + dialog.FileName);
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(
                L("フォルダーを開く", "Open folder"),
                () => ToolboxUi.OpenFolder(Path.GetDirectoryName(skinPath))));
            buttons.Children.Add(ToolboxUi.MakeButton(
                L("閉じる", "Close"), () => window.Close()));
            root.Children.Add(buttons);
            window.Content = root;
            window.Show();
        });

        /// <summary>
        /// Composes the front view (head, torso, arms, legs, plus overlay
        /// layers) from a Bedrock/Java skin texture. Supports 64x64,
        /// legacy 64x32 (left limbs mirrored) and integer HD scales.
        /// </summary>
        private static WriteableBitmap RenderSkinFront(string skinPath, int scale,
                                                       out string info)
        {
            BitmapSource source;
            using (var stream = File.OpenRead(skinPath))
            {
                var decoder = BitmapDecoder.Create(stream,
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                source = decoder.Frames[0];
            }
            int w = source.PixelWidth, h = source.PixelHeight;
            if (w < 64 || w > 1024 || w % 64 != 0 || (h != w && h != w / 2))
                throw new InvalidOperationException(L(
                    $"スキン画像のサイズが想定と違います（{w}x{h}）。64x64、64x32、またはその整数倍が必要です。",
                    $"Unexpected skin size ({w}x{h}). Expected 64x64, 64x32, or an integer multiple."));
            int s = w / 64;
            bool legacy = h == w / 2;

            var converted = new FormatConvertedBitmap(
                source, PixelFormats.Bgra32, null, 0);
            int stride = w * 4;
            var pixels = new byte[stride * h];
            converted.CopyPixels(pixels, stride, 0);

            const int canvasW = 16, canvasH = 32;
            int outW = canvasW * s * scale, outH = canvasH * s * scale;
            var output = new WriteableBitmap(outW, outH, 96, 96,
                PixelFormats.Bgra32, null);
            var outPixels = new byte[outW * outH * 4];

            // Copies a skin region (in 64-wide texture units) onto the canvas,
            // honouring alpha for overlay layers. mirror flips horizontally.
            void Blit(int srcX, int srcY, int width, int height,
                      int dstX, int dstY, bool overlay, bool mirror = false)
            {
                for (int y = 0; y < height * s; y++)
                {
                    for (int x = 0; x < width * s; x++)
                    {
                        int sx = (mirror ? srcX * s + (width * s - 1 - x) : srcX * s + x);
                        int sy = srcY * s + y;
                        int si = sy * stride + sx * 4;
                        byte a = pixels[si + 3];
                        if (overlay && a == 0) continue;
                        for (int oy = 0; oy < scale; oy++)
                        {
                            for (int ox = 0; ox < scale; ox++)
                            {
                                int dx = (dstX * s + x) * scale + ox;
                                int dy = (dstY * s + y) * scale + oy;
                                int di = (dy * outW + dx) * 4;
                                if (overlay && a < 255)
                                {
                                    // Simple alpha-over onto what is already there.
                                    double t = a / 255.0;
                                    for (int c = 0; c < 3; c++)
                                        outPixels[di + c] = (byte)(
                                            pixels[si + c] * t + outPixels[di + c] * (1 - t));
                                    outPixels[di + 3] = (byte)Math.Max(a, outPixels[di + 3]);
                                }
                                else
                                {
                                    outPixels[di] = pixels[si];
                                    outPixels[di + 1] = pixels[si + 1];
                                    outPixels[di + 2] = pixels[si + 2];
                                    outPixels[di + 3] = a;
                                }
                            }
                        }
                    }
                }
            }

            // Base layer. The player's right side appears on the viewer's left.
            Blit(8, 8, 8, 8, 4, 0, overlay: false);          // head
            Blit(20, 20, 8, 12, 4, 8, overlay: false);       // torso
            Blit(44, 20, 4, 12, 0, 8, overlay: false);       // right arm
            Blit(4, 20, 4, 12, 4, 20, overlay: false);       // right leg
            if (legacy)
            {
                Blit(44, 20, 4, 12, 12, 8, overlay: false, mirror: true);  // left arm
                Blit(4, 20, 4, 12, 8, 20, overlay: false, mirror: true);   // left leg
            }
            else
            {
                Blit(36, 52, 4, 12, 12, 8, overlay: false);  // left arm
                Blit(20, 52, 4, 12, 8, 20, overlay: false);  // left leg
            }

            // Overlay layer (hat / jacket / sleeves / pants).
            Blit(40, 8, 8, 8, 4, 0, overlay: true);          // hat
            if (!legacy)
            {
                Blit(20, 36, 8, 12, 4, 8, overlay: true);    // jacket
                Blit(44, 36, 4, 12, 0, 8, overlay: true);    // right sleeve
                Blit(52, 52, 4, 12, 12, 8, overlay: true);   // left sleeve
                Blit(4, 36, 4, 12, 4, 20, overlay: true);    // right pants
                Blit(4, 52, 4, 12, 8, 20, overlay: true);    // left pants
            }

            output.WritePixels(new Int32Rect(0, 0, outW, outH),
                outPixels, outW * 4, 0);
            info = $"{Path.GetFileName(skinPath)} · {w}x{h}" +
                   (legacy ? L("（旧形式）", " (legacy)") : "") +
                   L(" · スリム体型のスキンでは腕が太く見えることがあります",
                     " · Slim-model skins may look wide-armed");
            return output;
        }

        // ---------- 4. pack dependency check ----------

        private static void DependencyCheck() => Guard(() =>
            PickInstallation("依存関係チェックの対象", "Dependency check target",
                (inst, packageData) => Guard(() =>
                {
                    var resource = ScanPacks(packageData, "resource_packs");
                    var behavior = ScanPacks(packageData, "behavior_packs");
                    var all = resource.Concat(behavior).ToList();
                    var lines = new List<(string Title, string Detail, bool Problem)>();

                    // Duplicate UUIDs break pack resolution in-game.
                    foreach (var group in all
                        .Where(p => !string.IsNullOrEmpty(p.Uuid))
                        .GroupBy(p => p.Uuid, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Count() > 1))
                    {
                        lines.Add((L("UUIDが重複しています", "Duplicate UUID"),
                            group.Key + ": " + string.Join(", ",
                                group.Select(p => p.DisplayName + " (" + p.FolderName + ")")),
                            true));
                    }

                    int checkedDeps = 0;
                    foreach (var pack in all)
                    {
                        if (pack.Error != null)
                        {
                            lines.Add((pack.FolderName, pack.Error, true));
                            continue;
                        }
                        foreach (var (depUuid, depVersion) in pack.Dependencies)
                        {
                            checkedDeps++;
                            var found = all.FirstOrDefault(p =>
                                string.Equals(p.Uuid, depUuid,
                                    StringComparison.OrdinalIgnoreCase));
                            if (found == null)
                            {
                                lines.Add((
                                    "✕ " + pack.DisplayName + L(" の依存が不足", " is missing a dependency"),
                                    L("必要なパックUUID: ", "Required pack UUID: ") + depUuid +
                                    (depVersion != null
                                        ? " v" + string.Join(".", depVersion) : "") +
                                    L("（リソース／ビヘイビアパックとして入っていない）",
                                      " (not installed as a resource/behavior pack)"),
                                    true));
                            }
                            else if (depVersion != null && found.Version != null &&
                                     CompareVersions(found.Version, depVersion) < 0)
                            {
                                lines.Add((
                                    "△ " + pack.DisplayName + L(" の依存バージョンが古い",
                                                                " dependency is outdated"),
                                    found.DisplayName + " v" + found.VersionText +
                                    L(" < 必要な ", " < required ") +
                                    "v" + string.Join(".", depVersion),
                                    true));
                            }
                            else
                            {
                                lines.Add((
                                    "✓ " + pack.DisplayName + " → " + found.DisplayName,
                                    "v" + found.VersionText + " · " + found.FolderName,
                                    false));
                            }
                        }
                    }

                    int problems = lines.Count(l => l.Problem);
                    string summary = L(
                        $"リソース {resource.Count} 件 / ビヘイビア {behavior.Count} 件、依存 {checkedDeps} 件を点検。問題 {problems} 件。",
                        $"Checked {resource.Count} resource / {behavior.Count} behavior packs, {checkedDeps} dependencies. {problems} problem(s).");
                    if (lines.Count == 0)
                        lines.Add((L("依存関係を宣言しているパックはありません",
                                     "No packs declare dependencies"),
                                   L("問題は見つかりませんでした。", "No problems found."),
                                   false));

                    var window = ToolboxUi.MakeWindow(
                        L("パック依存関係チェック: ", "Pack dependency check: ") + inst.Display,
                        760, 600);
                    var root = new DockPanel { Margin = new Thickness(16) };
                    var header = new StackPanel();
                    DockPanel.SetDock(header, Dock.Top);
                    header.Children.Add(ToolboxUi.Label(summary, 14, bold: true));
                    var headerButtons = new StackPanel
                        { Orientation = Orientation.Horizontal };
                    headerButtons.Children.Add(ToolboxUi.MakeButton(
                        L("結果をコピー", "Copy report"), () =>
                            ToolboxUi.CopyToClipboard(summary + "\n" + string.Join("\n",
                                lines.Select(l => l.Title + " — " + l.Detail)))));
                    headerButtons.Children.Add(ToolboxUi.MakeButton(
                        L("resource_packs を開く", "Open resource_packs"),
                        () => OpenOrCreateFolder(WriteFolder(inst, "resource_packs"))));
                    headerButtons.Children.Add(ToolboxUi.MakeButton(
                        L("behavior_packs を開く", "Open behavior_packs"),
                        () => OpenOrCreateFolder(WriteFolder(inst, "behavior_packs"))));
                    header.Children.Add(headerButtons);
                    root.Children.Add(header);

                    var panel = new StackPanel();
                    root.Children.Add(new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = panel,
                    });
                    foreach (var line in lines.OrderByDescending(l => l.Problem))
                    {
                        var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                        texts.Children.Add(ToolboxUi.Label(line.Title, 14, bold: true,
                            brush: line.Problem
                                ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x4D))
                                : ToolboxUi.TextBrush));
                        texts.Children.Add(ToolboxUi.Label(line.Detail, 12,
                            brush: ToolboxUi.MutedBrush));
                        panel.Children.Add(new Border
                        {
                            Background = ToolboxUi.RowBrush,
                            CornerRadius = new CornerRadius(4),
                            Margin = new Thickness(0, 0, 0, 6),
                            Child = texts,
                        });
                    }
                    window.Content = root;
                    window.Show();
                })));

        // ---------- 5. server pins & ordering ----------

        private sealed class ServerPinState
        {
            public List<string> Pins = new List<string>();
            public List<string> Order = new List<string>();
        }

        private static ServerPinState LoadPinState()
        {
            var root = ExtraJsonStore.Load("server-pins.json");
            List<string> Read(string key) =>
                root[key] is JArray arr
                    ? arr.Select(t => t.Value<string>())
                         .Where(s => !string.IsNullOrEmpty(s)).ToList()
                    : new List<string>();
            return new ServerPinState { Pins = Read("pins"), Order = Read("order") };
        }

        private static void SavePinState(ServerPinState state)
        {
            ExtraJsonStore.Save("server-pins.json", new JObject
            {
                ["pins"] = new JArray(state.Pins),
                ["order"] = new JArray(state.Order),
            });
        }

        /// <summary>Pinned first, then saved order, then the rest in file order.</summary>
        private static List<ServerEntry> OrderedServers(
            List<ServerEntry> servers, ServerPinState state)
        {
            int Rank(ServerEntry s)
            {
                int order = state.Order.IndexOf(s.Id);
                return order >= 0 ? order : int.MaxValue;
            }
            return servers
                .OrderByDescending(s => state.Pins.Contains(s.Id))
                .ThenBy(Rank)
                .ToList(); // OrderBy is stable: file order is the final tiebreak
        }

        /// <summary>
        /// Display order for the General settings server list
        /// (ServersPage): the same pin/order rules as the toolbox pin
        /// screen, so both lists always agree. Returns a new list holding
        /// the same ServerEntry objects; the caller's list (and
        /// servers.json) keeps its file order, so edit/delete/ping acting
        /// on an entry object or its Id still hit the right server.
        /// Throws if the pin state cannot be read; callers fall back to
        /// file order and tell the user instead of failing silently.
        /// </summary>
        internal static List<ServerEntry> OrderServersForDisplay(
            List<ServerEntry> servers) =>
            OrderedServers(servers, LoadPinState());

        private static void ServerPins() => Guard(() =>
        {
            var window = ToolboxUi.MakeWindow(
                L("サーバーのピン留めと並び替え", "Pin & reorder servers"), 720, 600);
            var root = new DockPanel { Margin = new Thickness(16) };
            var header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            header.Children.Add(ToolboxUi.Label(
                L("ピン留めしたサーバーが上に来ます。並び順は data/server-pins.json に保存し、servers.json 自体は変更しません。",
                  "Pinned servers come first. Order is saved to data/server-pins.json; servers.json itself is untouched."),
                12, brush: ToolboxUi.MutedBrush));
            root.Children.Add(header);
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
                List<ServerEntry> servers;
                ServerPinState state;
                try
                {
                    servers = ServerListStore.Load();
                    state = LoadPinState();
                }
                catch (Exception ex)
                {
                    panel.Children.Add(ToolboxUi.Label(
                        L("サーバー一覧を読めません: ", "Could not load servers: ") + ex.Message));
                    return;
                }
                if (servers.Count == 0)
                {
                    panel.Children.Add(ToolboxUi.Label(
                        L("登録済みサーバーがありません。一般設定のサーバー一覧から追加してください。",
                          "No servers registered. Add some from the server list in General settings."),
                        13, brush: ToolboxUi.MutedBrush));
                    return;
                }
                var ordered = OrderedServers(servers, state);
                for (int i = 0; i < ordered.Count; i++)
                {
                    var server = ordered[i];
                    int index = i;
                    bool pinned = state.Pins.Contains(server.Id);
                    var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition
                        { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                    texts.Children.Add(ToolboxUi.Label(
                        (pinned ? "★ " : "☆ ") +
                        (string.IsNullOrWhiteSpace(server.Name) ? server.HostPort : server.Name),
                        14, bold: true));
                    texts.Children.Add(ToolboxUi.Label(server.HostPort, 12,
                        brush: ToolboxUi.MutedBrush));
                    grid.Children.Add(texts);

                    var buttons = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 6, 10, 6),
                    };
                    void Persist(List<ServerEntry> newOrder, ServerPinState newState) => Guard(() =>
                    {
                        newState.Order = newOrder.Select(s => s.Id).ToList();
                        // Drop pins for servers that no longer exist.
                        newState.Pins = newState.Pins
                            .Where(id => servers.Any(s => s.Id == id)).ToList();
                        SavePinState(newState);
                        Refresh();
                    });
                    buttons.Children.Add(ToolboxUi.MakeButton(
                        pinned ? L("ピン解除", "Unpin") : L("ピン留め", "Pin"), () =>
                        {
                            if (pinned) state.Pins.Remove(server.Id);
                            else state.Pins.Add(server.Id);
                            Persist(ordered, state);
                        }, accent: pinned));
                    var up = ToolboxUi.MakeButton("↑", () =>
                    {
                        if (index == 0) return;
                        var copy = ordered.ToList();
                        (copy[index - 1], copy[index]) = (copy[index], copy[index - 1]);
                        Persist(copy, state);
                    });
                    // Pinned servers always sort first, so moving across
                    // the pin boundary would appear to do nothing (the
                    // row jumps back on refresh). Disable those moves.
                    up.IsEnabled = index > 0 &&
                        state.Pins.Contains(ordered[index - 1].Id) == pinned;
                    buttons.Children.Add(up);
                    var down = ToolboxUi.MakeButton("↓", () =>
                    {
                        if (index >= ordered.Count - 1) return;
                        var copy = ordered.ToList();
                        (copy[index + 1], copy[index]) = (copy[index], copy[index + 1]);
                        Persist(copy, state);
                    });
                    down.IsEnabled = index < ordered.Count - 1 &&
                        state.Pins.Contains(ordered[index + 1].Id) == pinned;
                    buttons.Children.Add(down);
                    buttons.Children.Add(ToolboxUi.MakeButton(
                        L("アドレスをコピー", "Copy address"),
                        () => ToolboxUi.CopyToClipboard(server.HostPort)));
                    Grid.SetColumn(buttons, 1);
                    grid.Children.Add(buttons);
                    panel.Children.Add(new Border
                    {
                        Background = ToolboxUi.RowBrush,
                        CornerRadius = new CornerRadius(4),
                        Child = grid,
                    });
                }
            }

            Refresh();
            window.Show();
        });

        // ---------- 6. server watch & revive alerts ----------

        private sealed class ServerWatchState
        {
            public bool Enabled;                    // default OFF
            public int IntervalMinutes = 5;
            public Dictionary<string, bool> LastUp = new Dictionary<string, bool>();
            public Dictionary<string, string> LastChecked = new Dictionary<string, string>();
            public Dictionary<string, string> LastDetail = new Dictionary<string, string>();
        }

        private static class ServerWatch
        {
            private static readonly object Gate = new object();
            private static Timer _timer;
            private static bool _checking;

            public static ServerWatchState Load()
            {
                var root = ExtraJsonStore.Load("server-watch.json");
                var state = new ServerWatchState
                {
                    Enabled = (bool?)root["enabled"] ?? false,
                    IntervalMinutes = Math.Clamp((int?)root["intervalMinutes"] ?? 5, 1, 120),
                };
                if (root["lastUp"] is JObject up)
                    foreach (var prop in up.Properties())
                    {
                        try { state.LastUp[prop.Name] = prop.Value.Value<bool>(); }
                        catch { /* skip malformed entry */ }
                    }
                if (root["lastChecked"] is JObject checkedAt)
                    foreach (var prop in checkedAt.Properties())
                        state.LastChecked[prop.Name] = prop.Value?.ToString();
                if (root["lastDetail"] is JObject detail)
                    foreach (var prop in detail.Properties())
                        state.LastDetail[prop.Name] = prop.Value?.ToString();
                return state;
            }

            public static void Save(ServerWatchState state)
            {
                ExtraJsonStore.Save("server-watch.json", new JObject
                {
                    ["enabled"] = state.Enabled,
                    ["intervalMinutes"] = state.IntervalMinutes,
                    ["lastUp"] = JObject.FromObject(state.LastUp),
                    ["lastChecked"] = JObject.FromObject(state.LastChecked),
                    ["lastDetail"] = JObject.FromObject(state.LastDetail),
                });
            }

            public static void StartIfEnabled()
            {
                try
                {
                    var state = Load();
                    if (state.Enabled) RestartTimer(state.IntervalMinutes);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("ServerWatch start failed: " + ex.Message);
                }
            }

            public static void ApplySettings(ServerWatchState state)
            {
                Save(state);
                lock (Gate)
                {
                    _timer?.Dispose();
                    _timer = null;
                }
                if (state.Enabled)
                {
                    RestartTimer(state.IntervalMinutes);
                    // Check once right away so the status list is fresh.
                    Task.Run(() => CheckAllAsync());
                }
            }

            private static void RestartTimer(int intervalMinutes)
            {
                lock (Gate)
                {
                    _timer?.Dispose();
                    _timer = new Timer(_ => Task.Run(() => CheckAllAsync()),
                        null,
                        TimeSpan.FromMinutes(intervalMinutes),
                        TimeSpan.FromMinutes(intervalMinutes));
                }
            }

            /// <summary>
            /// Pings every registered server (RakNet UDP via ExtraFeatures),
            /// persists the outcome, and toasts when a server that was known
            /// to be down comes back. Returns a human-readable summary.
            /// </summary>
            public static async Task<string> CheckAllAsync()
            {
                lock (Gate)
                {
                    if (_checking) return L("チェック中です…", "Already checking…");
                    _checking = true;
                }
                try
                {
                    var servers = ServerListStore.Load();
                    var state = Load();
                    var lines = new List<string>();
                    foreach (var server in servers)
                    {
                        ServerListStore.PingResult result;
                        try
                        {
                            result = await ServerListStore.PingAsync(
                                server.Address, server.Port);
                        }
                        catch (Exception ex)
                        {
                            result = new ServerListStore.PingResult
                            {
                                Ok = false,
                                Error = ex.Message,
                            };
                        }
                        bool wasKnown = state.LastUp.TryGetValue(server.Id, out bool wasUp);
                        string name = string.IsNullOrWhiteSpace(server.Name)
                            ? server.HostPort : server.Name;
                        string detail = result.Ok
                            ? $"{result.Ms} ms" +
                              (string.IsNullOrEmpty(result.Motd) ? "" : " · " + result.Motd) +
                              (string.IsNullOrEmpty(result.Players) ? "" : " · " + result.Players) +
                              (result.ViaUdp ? "" : L("（TCP応答）", " (TCP)"))
                            : (result.Error ?? L("応答なし", "No response"));
                        state.LastUp[server.Id] = result.Ok;
                        state.LastChecked[server.Id] =
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",
                                CultureInfo.InvariantCulture);
                        state.LastDetail[server.Id] = detail;
                        lines.Add((result.Ok ? "✓ " : "✕ ") + name + " — " + detail);

                        if (result.Ok && wasKnown && !wasUp)
                        {
                            ExtraToast.Show(
                                L("サーバーが復活したよ！", "Server is back!"),
                                name + " (" + server.HostPort + ")\n" + detail);
                        }
                    }
                    // Forget state for deleted servers.
                    foreach (string id in state.LastUp.Keys
                        .Where(id => servers.All(s => s.Id != id)).ToList())
                    {
                        state.LastUp.Remove(id);
                        state.LastChecked.Remove(id);
                        state.LastDetail.Remove(id);
                    }
                    // Re-read settings so a toggle flipped during the check
                    // is not overwritten by this save.
                    var latest = Load();
                    state.Enabled = latest.Enabled;
                    state.IntervalMinutes = latest.IntervalMinutes;
                    Save(state);
                    return servers.Count == 0
                        ? L("登録済みサーバーがありません。", "No servers registered.")
                        : string.Join("\n", lines);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("ServerWatch check failed: " + ex);
                    return L("チェックに失敗しました: ", "Check failed: ") + ex.Message;
                }
                finally
                {
                    lock (Gate) _checking = false;
                }
            }
        }

        private static void ServerWatchWindow() => Guard(() =>
        {
            var state = ServerWatch.Load();
            var window = ToolboxUi.MakeWindow(
                L("サーバー死活チェック＋復活通知", "Server watch & revive alerts"),
                720, 600);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(ToolboxUi.Label(
                L("登録済みサーバーを定期的にpingし、落ちていたサーバーが復活したら通知します。既定はOFFです。",
                  "Periodically pings registered servers and notifies when a down server comes back. Off by default."),
                12, brush: ToolboxUi.MutedBrush));

            var enabledBox = new CheckBox
            {
                Content = L("定期チェックを有効にする", "Enable periodic checks"),
                IsChecked = state.Enabled,
                Foreground = ToolboxUi.TextBrush,
                Margin = new Thickness(0, 8, 0, 8),
            };
            root.Children.Add(enabledBox);

            var intervalRow = new StackPanel { Orientation = Orientation.Horizontal };
            intervalRow.Children.Add(ToolboxUi.Label(
                L("間隔（分）: ", "Interval (minutes): "), 13));
            var intervalBox = new ComboBox
            {
                Style = Application.Current?.TryFindResource("GenericComboBoxStyle") as Style, ItemContainerStyle = Application.Current?.TryFindResource("GenericComboBoxItemStyle") as Style, Foreground = Brushes.White, 
                Width = 90,
                Margin = new Thickness(8, 0, 0, 8),
            };
            foreach (int minutes in new[] { 1, 3, 5, 10, 15, 30, 60 })
                intervalBox.Items.Add(minutes);
            intervalBox.SelectedItem = new[] { 1, 3, 5, 10, 15, 30, 60 }
                .Contains(state.IntervalMinutes) ? state.IntervalMinutes : 5;
            intervalRow.Children.Add(intervalBox);
            root.Children.Add(intervalRow);

            var status = ToolboxUi.Label("", 13);
            var serverLines = new StackPanel();
            void RefreshServerLines()
            {
                serverLines.Children.Clear();
                ServerWatchState fresh;
                List<ServerEntry> freshServers;
                try
                {
                    fresh = ServerWatch.Load();
                    freshServers = ServerListStore.Load();
                }
                catch (Exception ex)
                {
                    serverLines.Children.Add(ToolboxUi.Label(
                        L("サーバー一覧を読めません: ", "Could not load servers: ") + ex.Message, 13));
                    return;
                }
                if (freshServers.Count == 0)
                {
                    serverLines.Children.Add(ToolboxUi.Label(
                        L("登録済みサーバーがありません。一般設定のサーバー一覧から追加してください。",
                          "No servers registered. Add some from the server list in General settings."),
                        13, brush: ToolboxUi.MutedBrush));
                    return;
                }
                foreach (var server in freshServers)
                {
                    string name = string.IsNullOrWhiteSpace(server.Name)
                        ? server.HostPort : server.Name;
                    string line;
                    if (fresh.LastUp.TryGetValue(server.Id, out bool up))
                    {
                        line = (up ? "✓ " : "✕ ") + name + " (" + server.HostPort + ")" +
                               (fresh.LastDetail.TryGetValue(server.Id, out string detail)
                                   ? " — " + detail : "") +
                               (fresh.LastChecked.TryGetValue(server.Id, out string at)
                                   ? " · " + at : "");
                    }
                    else
                    {
                        line = "? " + name + " (" + server.HostPort + ") — " +
                               L("未チェック", "not checked yet");
                    }
                    serverLines.Children.Add(ToolboxUi.Label(line, 13));
                }
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(ToolboxUi.MakeButton(L("設定を保存", "Save settings"), () =>
            {
                var fresh = ServerWatch.Load();
                fresh.Enabled = enabledBox.IsChecked == true;
                fresh.IntervalMinutes = intervalBox.SelectedItem is int m ? m : 5;
                ServerWatch.ApplySettings(fresh);
                status.Text = fresh.Enabled
                    ? L($"定期チェックON（{fresh.IntervalMinutes}分ごと）。今すぐ1回チェックしています…",
                        $"Periodic checks ON (every {fresh.IntervalMinutes} min). Running a check now…")
                    : L("定期チェックOFF。", "Periodic checks OFF.");
                if (fresh.Enabled)
                {
                    // ApplySettings already kicked off a check; refresh
                    // the lines once it has had time to land.
                    Task.Run(async () =>
                    {
                        await Task.Delay(8000);
                        window.Dispatcher.InvokeAsync(RefreshServerLines);
                    });
                }
            }, accent: true));
            buttons.Children.Add(ToolboxUi.MakeButton(L("今すぐチェック", "Check now"), () =>
            {
                status.Text = L("チェック中…", "Checking…");
                Task.Run(async () =>
                {
                    string summary = await ServerWatch.CheckAllAsync();
                    window.Dispatcher.InvokeAsync(() =>
                    {
                        status.Text = summary;
                        RefreshServerLines();
                    });
                });
            }));
            root.Children.Add(buttons);
            root.Children.Add(status);

            // Last known state per server (refreshed after each check,
            // so the list never shows pre-check status as current).
            root.Children.Add(serverLines);
            RefreshServerLines();

            window.Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = root,
            };
            window.Show();
        });

        // ---------- 7. Realms links ----------

        private static void RealmsLinks() => Guard(() =>
        {
            var links = new (string TitleJa, string TitleEn, string DescJa, string DescEn, string Url)[]
            {
                ("Realms 公式ページ（日本語）", "Realms official page (Japanese)",
                 "Realms の概要・申し込み", "Realms overview and sign-up",
                 "https://www.minecraft.net/ja-jp/realms"),
                ("Realms official page (English)", "Realms official page (English)",
                 "Realms の概要・申し込み（英語）", "Realms overview and sign-up",
                 "https://www.minecraft.net/en-us/realms"),
                ("Realms Plus（日本語）", "Realms Plus (Japanese)",
                 "マーケットプレイス特典付きプラン", "Plan with Marketplace content included",
                 "https://www.minecraft.net/ja-jp/realms/realms-plus"),
                ("Minecraft ヘルプセンター", "Minecraft Help Center",
                 "Realms のトラブル・請求などの公式サポート",
                 "Official support for Realms issues and billing",
                 "https://help.minecraft.net/hc/en-us"),
                ("Microsoft アカウント（プロフィール）", "Microsoft account profile",
                 "サブスクリプション確認に使うアカウントページ",
                 "Account page used to check subscriptions",
                 "https://www.minecraft.net/en-us/msaprofile"),
            };

            var window = ToolboxUi.MakeWindow(L("Realms案内リンク集", "Realms links"), 720, 560);
            var root = new DockPanel { Margin = new Thickness(16) };
            var header = ToolboxUi.Label(
                L("Realms には外部から操作できる公式APIが無いため、ここでは公式ページへの案内だけを行います。参加・管理はゲーム内か公式サイトからどうぞ。",
                  "Realms has no official API for external tools, so this is just a hub of official links. Joining and managing Realms happens in-game or on the official site."),
                12, brush: ToolboxUi.MutedBrush);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var panel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel,
            });
            foreach (var link in links)
            {
                var captured = link;
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                grid.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var texts = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                texts.Children.Add(ToolboxUi.Label(
                    L(captured.TitleJa, captured.TitleEn), 14, bold: true));
                texts.Children.Add(ToolboxUi.Label(
                    L(captured.DescJa, captured.DescEn) + "\n" + captured.Url,
                    12, brush: ToolboxUi.MutedBrush));
                grid.Children.Add(texts);
                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 6, 10, 6),
                };
                buttons.Children.Add(ToolboxUi.MakeButton(L("開く", "Open"), () =>
                {
                    // https-only, hard-coded official links.
                    Process.Start(new ProcessStartInfo(captured.Url)
                        { UseShellExecute = true });
                }, accent: true));
                buttons.Children.Add(ToolboxUi.MakeButton(L("コピー", "Copy"),
                    () => ToolboxUi.CopyToClipboard(captured.Url)));
                Grid.SetColumn(buttons, 1);
                grid.Children.Add(buttons);
                panel.Children.Add(new Border
                {
                    Background = ToolboxUi.RowBrush,
                    CornerRadius = new CornerRadius(4),
                    Child = grid,
                });
            }
            window.Content = root;
            window.Show();
        });
    }
}
