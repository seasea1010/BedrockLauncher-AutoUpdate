using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BedrockLauncher.Classes;
using BedrockLauncher.UpdateProcessor.Enums;
using BedrockLauncher.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BedrockLauncher.Handlers
{
    /// <summary>Code-side ja/en strings for the extra features (no lang files).</summary>
    public static class ExtraL10n
    {
        // Follow the launcher's own language choice, not just the OS
        // display language (see ToolboxText).
        public static bool Ja => BedrockLauncher.Pages.Toolbox.ToolboxText.IsJapanese;

        public static string T(string ja, string en) => Ja ? ja : en;
    }

    /// <summary>Atomic JSON file in the data folder; corrupt files are kept aside.</summary>
    internal static class ExtraJsonStore
    {
        public static string DataFile(string name)
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, name);
        }

        public static JObject Load(string name)
        {
            string path = DataFile(name);
            try
            {
                if (!File.Exists(path)) return new JObject();
                return JObject.Parse(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"ExtraFeatures: {name} unreadable: {ex.Message}");
                // Only set the file aside when it is really corrupt JSON.
                // A transient IO error (locked file etc.) must not move a
                // healthy file away and lose its contents.
                if (ex is Newtonsoft.Json.JsonException)
                {
                    try
                    {
                        File.Move(path, path + ".corrupt-" +
                            DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
                    }
                    catch { /* best effort; a fresh file will be written on save */ }
                }
                return new JObject();
            }
        }

        public static void Save(string name, JObject obj)
        {
            string path = DataFile(name);
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, obj.ToString(Formatting.Indented));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    /// <summary>
    /// In-app toast (bottom-right inside the main window), shared
    /// InAppToast base. Used for new-version and server-back notices;
    /// deferred while minimized/hidden or another app is in front.
    /// Every toast shown through here is also recorded in the
    /// notification centre (data/notifications.json), so the event is
    /// still there after the toast fades.
    /// </summary>
    internal static class ExtraToast
    {
        public static void Show(string title, string body)
        {
            InAppToast.Show(title, body, seconds: 6, iconGlyph: "◆");
            // Notify never throws; on failure it logs and toasts itself.
            ToolboxFeatures7.Notify(
                string.IsNullOrWhiteSpace(body) ? title : title + ": " + body);
        }
    }

    // ---------------------------------------------------------------- servers

    public sealed class ServerEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Address { get; set; } = "";
        public int Port { get; set; } = 19132;
        public string HostPort
        {
            get
            {
                string address = (Address ?? string.Empty).Trim();
                // Already bracketed IPv6, or host:port pasted whole:
                // appending another :port produced "[host:19132]:19132".
                if (address.StartsWith("[") && address.Contains("]"))
                    return address.Contains("]:") ? address
                        : address + ":" + Port;
                int colons = address.Count(c => c == ':');
                if (colons == 1) return address; // host:port already
                return colons > 1
                    ? "[" + address + "]:" + Port   // bare IPv6
                    : address + ":" + Port;
            }
        }
    }

    public static class ServerListStore
    {
        private const string FileName = "servers.json";
        private static readonly object Gate = new object();

        public static List<ServerEntry> Load()
        {
            lock (Gate)
            {
                var list = new List<ServerEntry>();
                var root = ExtraJsonStore.Load(FileName);
                if (root["servers"] is JArray arr)
                {
                    var seenIds = new HashSet<string>();
                    foreach (var item in arr.OfType<JObject>())
                    {
                        string id = (string)item["id"];
                        // Missing/duplicate ids make pins, watch state and
                        // editing hit the wrong server; regenerate them.
                        if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id))
                            id = Guid.NewGuid().ToString("N");
                        int port = (int?)item["port"] ?? 19132;
                        if (port < 1 || port > 65535) port = 19132;
                        list.Add(new ServerEntry
                        {
                            Id = id,
                            Name = ((string)item["name"] ?? "").Trim(),
                            Address = ((string)item["address"] ?? "").Trim(),
                            Port = port
                        });
                    }
                }
                return list;
            }
        }

        public static void Save(List<ServerEntry> servers)
        {
            lock (Gate)
            {
                var root = new JObject
                {
                    ["servers"] = new JArray(servers.Select(s => new JObject
                    {
                        ["id"] = s.Id,
                        ["name"] = s.Name,
                        ["address"] = s.Address,
                        ["port"] = s.Port
                    }))
                };
                ExtraJsonStore.Save(FileName, root);
            }
        }

        public sealed class PingResult
        {
            public bool Ok;
            public long Ms;
            public string Motd;
            public string Version;
            public string Players;
            public string Error;
            public bool ViaUdp;
        }

        private static readonly byte[] RakNetMagic =
        {
            0x00, 0xFF, 0xFF, 0x00, 0xFE, 0xFE, 0xFE, 0xFE,
            0xFD, 0xFD, 0xFD, 0xFD, 0x12, 0x34, 0x56, 0x78
        };

        /// <summary>
        /// Real Bedrock ping: RakNet unconnected ping over UDP, parsing the
        /// pong's "MCPE;motd;protocol;version;players;max;..." string.
        /// Falls back to a TCP connect attempt when UDP gets no answer.
        /// </summary>
        public static async Task<PingResult> PingAsync(string address, int port)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                // DNS without a timeout could leave the UI on "checking…"
                // for a minute on a dead resolver.
                var dnsTask = System.Net.Dns.GetHostAddressesAsync(address);
                _ = dnsTask.ContinueWith(t => { _ = t.Exception; },
                    TaskContinuationOptions.OnlyOnFaulted);
                if (await Task.WhenAny(dnsTask, Task.Delay(3000)) != dnsTask)
                    return new PingResult { Ok = false, Error =
                        ExtraL10n.T("名前解決がタイムアウトした", "DNS lookup timed out") };
                var addresses = await dnsTask;
                if (addresses.Length == 0)
                    return new PingResult { Ok = false, Error =
                        ExtraL10n.T("名前解決できなかった", "DNS lookup failed") };
                // Try a few resolved addresses: addresses[0] is often IPv6
                // while the server only answers on IPv4 (or vice versa).
                foreach (var addr in addresses.Take(4))
                {
                try
                {
                var endpoint = new System.Net.IPEndPoint(addr, port);
                using (var udp = new UdpClient(addr.AddressFamily))
                {
                    udp.Connect(endpoint);
                    var packet = new List<byte> { 0x01 };
                    long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    packet.AddRange(BitConverter.GetBytes(
                        System.Net.IPAddress.HostToNetworkOrder(timestamp)));
                    packet.AddRange(RakNetMagic);
                    packet.AddRange(BitConverter.GetBytes(
                        System.Net.IPAddress.HostToNetworkOrder(
                            (long)Guid.NewGuid().GetHashCode() << 32 | 0xB10C)));
                    var bytes = packet.ToArray();
                    await udp.SendAsync(bytes, bytes.Length);

                    var receive = udp.ReceiveAsync();
                    // Observe faults of the abandoned receive (socket closed
                    // on timeout) so they do not surface as unobserved.
                    _ = receive.ContinueWith(t => { _ = t.Exception; },
                        TaskContinuationOptions.OnlyOnFaulted);
                    var done = await Task.WhenAny(receive, Task.Delay(1500));
                    if (done == receive)
                    {
                        var data = (await receive).Buffer;
                        var parsed = ParsePong(data);
                        if (parsed != null)
                        {
                            parsed.Ms = sw.ElapsedMilliseconds;
                            parsed.ViaUdp = true;
                            return parsed;
                        }
                    }
                }
                }
                catch (Exception ex)
                {
                    // One bad address (e.g. ICMP unreachable on a
                    // connected UDP socket) must not skip the rest.
                    Trace.WriteLine("RakNet ping via " + addr + " failed: " + ex.Message);
                }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("RakNet ping failed, trying TCP: " + ex.Message);
            }

            var (tcpOk, tcpMs, tcpError) = await TcpPingAsync(address, port);
            return new PingResult
            {
                Ok = tcpOk,
                Ms = tcpMs,
                ViaUdp = false,
                Error = tcpOk ? null : tcpError
            };
        }

        private static PingResult ParsePong(byte[] data)
        {
            // 0x1C | timestamp(8) | server GUID(8) | magic(16) | strlen(2 BE) | string
            if (data == null || data.Length < 35 || data[0] != 0x1C) return null;
            int length = (data[33] << 8) | data[34];
            if (data.Length < 35 + length) length = data.Length - 35;
            string text = System.Text.Encoding.UTF8.GetString(data, 35, length);
            var parts = text.Split(';');
            if (parts.Length < 6 || parts[0] != "MCPE") return null;
            // Format: MCPE;motd;protocol;version;players;max;...
            // A MOTD containing ';' shifts every later field, so locate
            // the numeric protocol field instead of trusting fixed
            // indexes (which showed the wrong version/player count).
            int proto = -1;
            for (int i = 2; i + 3 < parts.Length; i++)
            {
                if (int.TryParse(parts[i], out _) &&
                    int.TryParse(parts[i + 2], out _) &&
                    int.TryParse(parts[i + 3], out _))
                { proto = i; break; }
            }
            if (proto < 0) proto = 2;
            return new PingResult
            {
                Ok = true,
                Motd = StripFormatting(string.Join(";",
                    parts.Skip(1).Take(proto - 1))),
                Version = parts[proto + 1],
                Players = parts[proto + 2] + "/" + parts[proto + 3]
            };
        }

        private static string StripFormatting(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '§' && i + 1 < text.Length) { i++; continue; }
                sb.Append(text[i]);
            }
            return sb.ToString().Trim();
        }

        /// <summary>
        /// TCP connect attempt, used only as a fallback when the UDP ping
        /// gets no answer.
        /// </summary>
        public static async Task<(bool ok, long ms, string error)> TcpPingAsync(
            string address, int port, int timeoutMs = 3000)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var client = new TcpClient())
                {
                    var connect = client.ConnectAsync(address, port);
                    _ = connect.ContinueWith(t => { _ = t.Exception; },
                        TaskContinuationOptions.OnlyOnFaulted);
                    var done = await Task.WhenAny(connect, Task.Delay(timeoutMs));
                    if (done != connect)
                        return (false, sw.ElapsedMilliseconds,
                            ExtraL10n.T("タイムアウト", "Timed out"));
                    await connect; // surface connect errors
                    return (true, sw.ElapsedMilliseconds, null);
                }
            }
            catch (Exception ex)
            {
                return (false, sw.ElapsedMilliseconds, ex.Message);
            }
        }
    }

    // ------------------------------------------------------------- play time

    public sealed class PlayTimeEntry
    {
        public string Key { get; set; }
        public string DisplayName { get; set; }
        public long TotalSeconds { get; set; }
        public long Sessions { get; set; }
        public DateTime? LastPlayed { get; set; }
    }

    /// <summary>
    /// Records how long the game process runs, per installation.
    /// Hooks: NotePlayTarget from PackageHandler.Play, OnGameAttached /
    /// OnGameExited from AttachGameProcess. Never blocks play.
    /// </summary>
    public static class PlayTimeTracker
    {
        private const string FileName = "playtime.json";
        private static readonly object Gate = new object();
        private static string _pendingKey;
        private static string _pendingName;
        private static string _activeKey;
        private static string _activeName;
        private static DateTime _activeSinceUtc;
        private static Timer _flushTimer;
        // Seconds whose save failed; kept in memory so the display does
        // not lose them and the next successful flush persists them.
        private static readonly Dictionary<string, long> _orphanedSeconds =
            new Dictionary<string, long>();

        public static void NotePlayTarget(BLProfile profile, string dirPath)
        {
            try
            {
                lock (Gate)
                {
                    (_pendingKey, _pendingName) = ResolveInstallation(profile, dirPath);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("PlayTimeTracker.NotePlayTarget failed: " + ex.Message);
            }
        }

        public static void OnGameAttached(Process process)
        {
            try
            {
                lock (Gate)
                {
                    // A second attach without an exit (relaunch) must not
                    // lose the previous session's elapsed time.
                    if (_activeKey != null) FlushActiveLocked(final: true);
                    _activeKey = _pendingKey ?? "unknown";
                    _activeName = _pendingName ??
                        ExtraL10n.T("不明な起動構成", "Unknown installation");
                    // Consume the pending target: a later attach without
                    // NotePlayTarget must not credit this installation
                    // again.
                    _pendingKey = null;
                    _pendingName = null;
                    _activeSinceUtc = DateTime.UtcNow;
                    try
                    {
                        var entries = LoadLocked();
                        var entry = entries.FirstOrDefault(e => e.Key == _activeKey);
                        if (entry == null)
                        {
                            entry = new PlayTimeEntry { Key = _activeKey };
                            entries.Add(entry);
                        }
                        entry.DisplayName = _activeName;
                        entry.Sessions += 1;
                        entry.LastPlayed = DateTime.Now;
                        SaveLocked(entries);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("PlayTimeTracker session count failed: " + ex.Message);
                    }
                    _flushTimer?.Dispose();
                    // Flush every minute so a launcher crash loses little.
                    _flushTimer = new Timer(_ => FlushActive(final: false),
                        null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("PlayTimeTracker.OnGameAttached failed: " + ex.Message);
            }
        }

        public static void OnGameExited()
        {
            try
            {
                lock (Gate)
                {
                    _flushTimer?.Dispose();
                    _flushTimer = null;
                    FlushActiveLocked(final: true);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("PlayTimeTracker.OnGameExited failed: " + ex.Message);
            }
        }

        private static void FlushActive(bool final)
        {
            try { lock (Gate) FlushActiveLocked(final); }
            catch (Exception ex)
            {
                Trace.WriteLine("PlayTimeTracker flush failed: " + ex.Message);
            }
        }

        private static void FlushActiveLocked(bool final)
        {
            if (_activeKey == null) return;
            var now = DateTime.UtcNow;
            long seconds = (long)(now - _activeSinceUtc).TotalSeconds;
            _orphanedSeconds.TryGetValue(_activeKey, out long orphaned);
            if (seconds > 0 || orphaned > 0)
            {
                try
                {
                    var entries = LoadLocked();
                    var entry = entries.FirstOrDefault(e => e.Key == _activeKey);
                    if (entry == null)
                    {
                        entry = new PlayTimeEntry
                        {
                            Key = _activeKey,
                            Sessions = 1,
                        };
                        entries.Add(entry);
                    }
                    entry.DisplayName = _activeName;
                    entry.TotalSeconds += seconds + orphaned;
                    entry.LastPlayed = DateTime.Now;
                    SaveLocked(entries);
                    _orphanedSeconds.Remove(_activeKey);
                    _activeSinceUtc = now;
                }
                catch (Exception ex)
                {
                    // Keep the elapsed time instead of dropping it (and
                    // instead of leaving _activeKey set so the gap until
                    // the next launch gets counted as play time).
                    Trace.WriteLine("PlayTimeTracker flush save failed: " + ex.Message);
                    if (final)
                        _orphanedSeconds[_activeKey] = orphaned + Math.Max(0, seconds);
                }
            }
            if (final)
            {
                _activeKey = null;
                _activeName = null;
            }
        }

        public static List<PlayTimeEntry> LoadAll()
        {
            lock (Gate)
            {
                var entries = LoadLocked();
                // Include the currently running session's unflushed time
                // (flushed only once a minute) and any unsaved seconds,
                // so the display is not up to a minute stale while
                // playing.
                if (_activeKey != null)
                {
                    long live = Math.Max(0,
                        (long)(DateTime.UtcNow - _activeSinceUtc).TotalSeconds);
                    var entry = entries.FirstOrDefault(e => e.Key == _activeKey);
                    if (entry == null)
                    {
                        entry = new PlayTimeEntry
                        {
                            Key = _activeKey,
                            DisplayName = _activeName,
                            Sessions = 1,
                            LastPlayed = DateTime.Now,
                        };
                        entries.Add(entry);
                    }
                    entry.TotalSeconds += live;
                }
                foreach (var pair in _orphanedSeconds)
                {
                    var entry = entries.FirstOrDefault(e => e.Key == pair.Key);
                    if (entry != null) entry.TotalSeconds += pair.Value;
                }
                foreach (var entry in entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.DisplayName))
                        entry.DisplayName = ExtraL10n.T(
                            "不明な起動構成", "Unknown installation");
                    if (entry.TotalSeconds < 0) entry.TotalSeconds = 0;
                    if (entry.Sessions < 0) entry.Sessions = 0;
                }
                return entries.OrderByDescending(e => e.TotalSeconds).ToList();
            }
        }

        private static List<PlayTimeEntry> LoadLocked()
        {
            var list = new List<PlayTimeEntry>();
            var root = ExtraJsonStore.Load(FileName);
            if (root["entries"] is JArray arr)
            {
                foreach (var item in arr.OfType<JObject>())
                {
                    list.Add(new PlayTimeEntry
                    {
                        Key = (string)item["key"] ?? "",
                        DisplayName = (string)item["name"] ?? "",
                        TotalSeconds = (long?)item["totalSeconds"] ?? 0,
                        Sessions = (long?)item["sessions"] ?? 0,
                        LastPlayed = (DateTime?)item["lastPlayed"]
                    });
                }
            }
            return list;
        }

        private static void SaveLocked(List<PlayTimeEntry> entries)
        {
            var root = new JObject
            {
                ["entries"] = new JArray(entries.Select(e => new JObject
                {
                    ["key"] = e.Key,
                    ["name"] = e.DisplayName,
                    ["totalSeconds"] = e.TotalSeconds,
                    ["sessions"] = e.Sessions,
                    ["lastPlayed"] = e.LastPlayed?.ToString("o", CultureInfo.InvariantCulture)
                }))
            };
            ExtraJsonStore.Save(FileName, root);
        }

        private static (string key, string name) ResolveInstallation(
            BLProfile profile, string dirPath)
        {
            try
            {
                string wanted = NormalizePath(dirPath);
                foreach (var p in MainDataModel.Default.Config.profiles.Values)
                {
                    foreach (var inst in p.Installations ?? Enumerable.Empty<BLInstallation>())
                    {
                        string candidate = MainDataModel.Default.FilePaths
                            .GetInstallationPackageDataPath(p.UUID, inst.DirectoryName_Full);
                        if (NormalizePath(candidate) == wanted)
                            return (string.IsNullOrWhiteSpace(inst.InstallationUUID)
                                        ? "path:" + (dirPath ?? "")
                                        : inst.InstallationUUID,
                                    string.IsNullOrWhiteSpace(inst.DisplayName_Full)
                                        ? inst.DisplayName : inst.DisplayName_Full);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("PlayTimeTracker resolve failed: " + ex.Message);
            }
            string fallbackName = (profile?.Name ?? "Minecraft") + " / " +
                (string.IsNullOrEmpty(dirPath) ? "?" : Path.GetFileName(
                    dirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            return ("path:" + (dirPath ?? ""), fallbackName);
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try { path = Path.GetFullPath(path); } catch { }
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       .ToLowerInvariant();
        }

        public static string FormatDuration(long totalSeconds)
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
            if (ExtraL10n.Ja)
            {
                if (ts.TotalHours >= 1)
                    return $"{(int)ts.TotalHours}時間{ts.Minutes}分";
                if (ts.TotalMinutes >= 1)
                    return $"{ts.Minutes}分{ts.Seconds}秒";
                return $"{ts.Seconds}秒";
            }
            if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}h {ts.Minutes}m";
            if (ts.TotalMinutes >= 1) return $"{ts.Minutes}m {ts.Seconds}s";
            return $"{ts.Seconds}s";
        }
    }

    // --------------------------------------------------------- version watch

    /// <summary>
    /// Watches the version list; when a newer Release version than the one
    /// last seen appears, shows a toast. First run only records the state.
    /// State (including the on/off toggle) lives in data/version-watch.json.
    /// </summary>
    public static class VersionWatch
    {
        private const string FileName = "version-watch.json";
        private static readonly object Gate = new object();
        private static Timer _debounce;
        private static bool _initialized;

        public static bool Enabled
        {
            get
            {
                lock (Gate)
                {
                    var root = ExtraJsonStore.Load(FileName);
                    return (bool?)root["enabled"] ?? true;
                }
            }
            set
            {
                lock (Gate)
                {
                    var root = ExtraJsonStore.Load(FileName);
                    root["enabled"] = value;
                    ExtraJsonStore.Save(FileName, root);
                }
            }
        }

        public static void Initialize()
        {
            try
            {
                lock (Gate)
                {
                    if (_initialized) return;
                    _initialized = true;
                }
                var versions = MainDataModel.Default.Versions;
                versions.CollectionChanged += OnVersionsChanged;
                ScheduleCheck();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("VersionWatch.Initialize failed: " + ex.Message);
            }
        }

        private static void OnVersionsChanged(object sender, NotifyCollectionChangedEventArgs e)
            => ScheduleCheck();

        private static void ScheduleCheck()
        {
            lock (Gate)
            {
                _debounce?.Dispose();
                // The list is rebuilt in bursts; check once it settles.
                _debounce = new Timer(_ => Check(), null,
                    TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
            }
        }

        private static void Check()
        {
            try
            {
                string latestName = null;
                Version latest = null;
                // Versions is an ObservableCollection mutated on the UI
                // thread; snapshot it there instead of racing the timer.
                var snapshot = new List<(string Name, VersionType Type)>();
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    dispatcher.Invoke(() =>
                    {
                        foreach (var v in MainDataModel.Default.Versions)
                            if (v != null) snapshot.Add((v.Name, v.Type));
                    });
                }
                else
                {
                    foreach (var v in MainDataModel.Default.Versions)
                        if (v != null) snapshot.Add((v.Name, v.Type));
                }
                foreach (var v in snapshot)
                {
                    if (v.Type != VersionType.Release) continue;
                    var parsed = ParseVersion(v.Name);
                    if (parsed == null) continue;
                    if (latest == null || parsed > latest)
                    {
                        latest = parsed;
                        latestName = v.Name;
                    }
                }
                if (latest == null) return;

                string notifyName = null;
                lock (Gate)
                {
                    var root = ExtraJsonStore.Load(FileName);
                    string seenText = (string)root["lastSeenRelease"];
                    var seen = ParseVersion(seenText);
                    bool enabled = (bool?)root["enabled"] ?? true;
                    if (seen == null)
                    {
                        // First run: record only, never notify.
                        root["lastSeenRelease"] = latestName;
                        ExtraJsonStore.Save(FileName, root);
                        return;
                    }
                    if (latest > seen)
                    {
                        root["lastSeenRelease"] = latestName;
                        ExtraJsonStore.Save(FileName, root);
                        if (enabled) notifyName = latestName;
                    }
                }

                if (notifyName != null)
                {
                    ExtraToast.Show(
                        ExtraL10n.T("新しいマイクラが出たよ！", "New Minecraft version!"),
                        ExtraL10n.T(
                            $"正式版 {notifyName} が使えるようになったよ。バージョン一覧から選んでね。",
                            $"Release {notifyName} is now available in the version list."));
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("VersionWatch.Check failed: " + ex.Message);
            }
        }

        internal static Version ParseVersion(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            // Take the first dotted-number part ("1.21.130.3" etc.), even
            // when the name has a prefix like "Release 1.21.130".
            int start = 0;
            while (start < name.Length && !char.IsDigit(name[start])) start++;
            int end = start;
            while (end < name.Length &&
                   (char.IsDigit(name[end]) || name[end] == '.')) end++;
            string core = name.Substring(start, end - start).Trim('.');
            if (core.Length == 0 || !core.Contains(".")) return null;
            var parts = core.Split('.')
                .Select(p => int.TryParse(p, out int n) ? n : -1).ToArray();
            if (parts.Any(p => p < 0)) return null;
            while (parts.Length < 4) parts = parts.Concat(new[] { 0 }).ToArray();
            return new Version(parts[0], parts[1], parts[2], parts[3]);
        }
    }
}
