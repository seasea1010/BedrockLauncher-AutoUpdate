using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BedrockLauncher.Classes;
using BedrockLauncher.Handlers;
using BedrockLauncher.UI.Pages.Common;
using BedrockLauncher.ViewModels;

namespace BedrockLauncher.Pages.Play.Installations
{
    /// <summary>
    /// Overlay browser for MCPEDL / CurseForge packs, opened from the pack
    /// tab of <see cref="InstallationDataScreen"/>. Downloads go through
    /// the existing pack import path and are recorded for update checks.
    /// </summary>
    public partial class PackBrowserScreen : Page
    {
        private readonly BLInstallation _installation;
        private readonly InstallationDataScreen _parent;
        private readonly string _gameVersion;
        private PackBrowserSettings _settings;
        private string _source = "mcpedl";
        private bool _busy;
        // A search requested while busy (tab switch / Enter / API-key save
        // during a download) is queued instead of silently dropped, so
        // the visible tab and the visible results never disagree.
        private bool _pendingSearch;

        private readonly ObservableCollection<ResultEntry> _results = new();

        private static string T(string ja, string en) => PackBrowserL10n.T(ja, en);

        public PackBrowserScreen(BLInstallation installation, InstallationDataScreen parent)
        {
            InitializeComponent();
            _installation = installation;
            _parent = parent;
            _gameVersion = PackVersionUtil.ExtractGameVersion(installation.VersionName);
            try { _settings = PackSourceStore.LoadSettings(); }
            catch (PackBrowserApiKeyDecryptException ex)
            {
                // Stored key was encrypted on another PC / Windows user.
                // Keep the other settings and the undecryptable blob, open
                // on the CurseForge tab, and put the cursor in the key box
                // so re-entering the key is the obvious next step. The
                // blob is only replaced when a new key is saved (or the
                // user explicitly saves an empty box to delete it).
                _settings = ex.Settings;
                _source = "curseforge";
                Loaded += (s, e) => { ShowError(ex.Message); ApiKeyBox.Focus(); };
            }
            catch (Exception ex)
            {
                _settings = new PackBrowserSettings();
                // Deferred: StatusText is not ready to show this yet in a
                // way the user would notice, so use a dialog after load.
                Loaded += (s, e) => ShowError(ex.Message);
            }
            ResultsList.ItemsSource = _results;

            Header.Text = T("パックを探す（MCPEDL / CurseForge）", "Find packs (MCPEDL / CurseForge)");
            McpedlTabButton.Content = "MCPEDL";
            CurseForgeTabButton.Content = "CurseForge";
            SearchButton.Content = T("検索", "Search");
            MatchVersionCheck.Content = _gameVersion != null
                ? T($"この起動構成のバージョン（{_gameVersion}）に合わせる",
                    $"Match this installation's version ({_gameVersion})")
                : T("バージョンに合わせる（不明）", "Match version (unknown)");
            if (_gameVersion == null)
            {
                // Checked-but-ineffective would be a lie: there is no
                // version to match against.
                MatchVersionCheck.IsChecked = false;
                MatchVersionCheck.IsEnabled = false;
            }
            MatchVersionCheck.Click += async (s, e) => await SearchAsync();
            ApiKeyLabel.Text = T("CurseForge APIキー:", "CurseForge API key:");
            ApiKeySaveButton.Content = T("保存", "Save");
            ApiKeyGetButton.Content = T("キーを取得", "Get a key");
            BackButton.Content = T("戻る", "Back");
            if (!string.IsNullOrEmpty(_settings.CurseForgeApiKey))
                ApiKeyBox.Password = _settings.CurseForgeApiKey;
            UpdateSourceUi();
        }

        private bool _loadedOnce;
        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return; // returning from a tab switch re-fires Loaded
            _loadedOnce = true;
            await SearchAsync();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) =>
            MainViewModel.Default.SetOverlayFrame(_parent);

        private async void McpedlTab_Click(object sender, RoutedEventArgs e)
        {
            _source = "mcpedl";
            UpdateSourceUi();
            await SearchAsync();
        }

        private async void CurseForgeTab_Click(object sender, RoutedEventArgs e)
        {
            _source = "curseforge";
            UpdateSourceUi();
            await SearchAsync();
        }

        private void UpdateSourceUi()
        {
            ApiKeyPanel.Visibility = _source == "curseforge"
                ? Visibility.Visible : Visibility.Collapsed;
            // Show which source is active (green = selected tab) and only
            // enable the version-match toggle where it does something:
            // MCPEDL search has no version filter, so a live checkbox
            // there would be a no-response control.
            if (TryFindResource("DialogButton_Green") is Style activeStyle &&
                TryFindResource("DialogButton") is Style inactiveStyle)
            {
                McpedlTabButton.Style = _source == "mcpedl" ? activeStyle : inactiveStyle;
                CurseForgeTabButton.Style = _source == "curseforge" ? activeStyle : inactiveStyle;
            }
            MatchVersionCheck.IsEnabled = _source == "curseforge" && _gameVersion != null;
            MatchVersionCheck.ToolTip = _source == "curseforge"
                ? null
                : T("バージョン合わせはCurseForge検索でのみ使えます。",
                    "Version matching is only available for CurseForge search.");
            HintText.Text = _source == "curseforge"
                ? T("CurseForge はAPIキー必須です。console.curseforge.com で無料キーを取得して入力してね（キーはWindowsのDPAPIで暗号化してこのPCの data フォルダに保存されます。このPC・このWindowsユーザーでのみ復号できるので、data フォルダを別のPCへ移した場合はキーの再入力が必要です）。キー無しでは検索できません。",
                    "CurseForge requires an API key. Get a free key at console.curseforge.com and enter it (the key is encrypted with Windows DPAPI and stored in this PC's data folder; it can only be decrypted on this PC by this Windows user, so moving the data folder to another PC means re-entering the key). Search is unavailable without a key.")
                : T("MCPEDL のサイト検索（アドオン／テクスチャパック）を使っています。ダウンロード直リンクが無いパックは詳細ページを開きます。",
                    "Uses MCPEDL site search (add-ons / texture packs). Packs without a direct download link open their detail page instead.");
        }

        private async void ApiKeySave_Click(object sender, RoutedEventArgs e)
        {
            string entered = ApiKeyBox.Password.Trim();
            // Snapshot so a failed save does not leave the in-memory
            // settings claiming a key that was never persisted.
            string oldKey = _settings.CurseForgeApiKey;
            string oldProtected = _settings.CurseForgeApiKeyProtected;
            bool oldDecryptFailed = _settings.CurseForgeApiKeyDecryptFailed;
            int? oldGameId = _settings.CurseForgeGameId;
            var oldClassIds = new Dictionary<string, int>(
                _settings.CurseForgeClassIds ?? new Dictionary<string, int>());
            try
            {
                // Saving an empty box is the explicit delete action; it
                // also removes a blob that could not be decrypted here.
                if (entered.Length == 0) _settings.ClearCurseForgeApiKey();
                else _settings.CurseForgeApiKey = entered;
                // A new key may see different games/classes; rediscover.
                _settings.CurseForgeGameId = null;
                _settings.CurseForgeClassIds.Clear();
                PackSourceStore.SaveSettings(_settings);
                SetStatus(entered.Length == 0
                    ? T("APIキーを削除しました。", "API key deleted.")
                    : T("APIキーを保存しました（WindowsのDPAPIで暗号化）。",
                        "API key saved (encrypted with Windows DPAPI)."));
                // Search right away: leaving the old "enter a key" empty
                // state on screen after a successful save reads as if
                // the save did nothing. Deleting the key likewise
                // refreshes into the no-key state.
                if (_source == "curseforge") await SearchAsync();
            }
            catch (Exception ex)
            {
                _settings.CurseForgeApiKey = oldKey;
                _settings.CurseForgeApiKeyProtected = oldProtected;
                _settings.CurseForgeApiKeyDecryptFailed = oldDecryptFailed;
                _settings.CurseForgeGameId = oldGameId;
                _settings.CurseForgeClassIds = oldClassIds;
                ShowError(ex.Message);
            }
        }

        private void ApiKeyGet_Click(object sender, RoutedEventArgs e) =>
            OpenUrl("https://console.curseforge.com/");

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Search_Click(sender, e);
        }

        private async void Search_Click(object sender, RoutedEventArgs e) =>
            await SearchAsync();

        private void SetStatus(string message) => StatusText.Text = message ?? string.Empty;

        private void SetBusy(bool busy, double? progress = null)
        {
            _busy = busy;
            BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            BusyBar.IsIndeterminate = busy && progress == null;
            if (progress != null) BusyBar.Value = progress.Value;
            // Grey out controls that would otherwise swallow clicks
            // silently while busy. Tab/search stay live: they queue a
            // fresh search for when the current work finishes.
            ResultsList.IsEnabled = !busy;
            ApiKeySaveButton.IsEnabled = !busy;
        }

        private async Task DrainPendingSearchAsync()
        {
            if (!_pendingSearch || _busy) return;
            _pendingSearch = false;
            await SearchAsync();
        }

        private void ShowError(string message)
        {
            SetStatus(message);
            MessageBox.Show(message, T("パックブラウザ", "Pack browser"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private sealed class ResultEntry : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler PropertyChanged;
            public PackListing Listing;
            public string Name => Listing.Name;
            private BitmapImage _thumbnail;
            public BitmapImage Thumbnail
            {
                get => _thumbnail;
                set
                {
                    _thumbnail = value;
                    PropertyChanged?.Invoke(this,
                        new PropertyChangedEventArgs(nameof(Thumbnail)));
                }
            }
            public string MetaText { get; set; }
            public string CompatText { get; set; }
            public Brush CompatBrush { get; set; }
            public string OpenPageText => T("ページを開く", "Open page");
            public string DownloadText => T("ダウンロード", "Download");
        }

        private async Task SearchAsync()
        {
            if (_busy) { _pendingSearch = true; return; }
            SetBusy(true);
            try
            {
                SetStatus(T("検索中…", "Searching…"));
                string query = SearchBox.Text?.Trim();
                bool match = MatchVersionCheck.IsChecked == true;
                List<PackListing> listings;
                if (_source == "curseforge")
                {
                    if (string.IsNullOrWhiteSpace(_settings.CurseForgeApiKey))
                    {
                        _results.Clear();
                        EmptyText.Text = _settings.CurseForgeApiKeyDecryptFailed
                            ? T("保存済みのCurseForge APIキーをこのPC・このWindowsユーザーでは復号できないので検索できません。上の欄にキーを再入力して保存してね。",
                                "The stored CurseForge API key cannot be decrypted on this PC / Windows user, so search is unavailable. Re-enter and save the key above.")
                            : T("CurseForge のAPIキーが未設定なので検索できません。上の欄にキーを入力して保存してね。",
                                "No CurseForge API key set, so search is unavailable. Enter and save a key above.");
                        EmptyText.Visibility = Visibility.Visible;
                        SetStatus(string.Empty);
                        return;
                    }
                    listings = await CurseForgeClient.SearchAsync(
                        _settings, query, _gameVersion, match);
                    if (listings.Count == 0 && match && !string.IsNullOrEmpty(_gameVersion))
                    {
                        listings = await CurseForgeClient.SearchAsync(
                            _settings, query, _gameVersion, false);
                        if (listings.Count > 0)
                            SetStatus(T(
                                $"{_gameVersion} 対応が見つからなかったので、全バージョンを表示しています。",
                                $"Nothing matched {_gameVersion}; showing all versions."));
                    }
                }
                else
                {
                    listings = await McpedlClient.SearchAsync(query, "addons");
                }

                _results.Clear();
                foreach (var listing in listings)
                    _results.Add(ToEntry(listing));
                EmptyText.Text = T("見つかりませんでした。", "No results.");
                EmptyText.Visibility = _results.Count == 0
                    ? Visibility.Visible : Visibility.Collapsed;
                // Always replace "検索中…" once the search ends, including
                // the zero-result case (it used to stay forever then).
                if (string.IsNullOrEmpty(StatusText.Text) ||
                    StatusText.Text == T("検索中…", "Searching…"))
                    SetStatus(_results.Count > 0
                        ? T($"{_results.Count} 件", $"{_results.Count} result(s)")
                        : T("0 件", "0 result(s)"));
            }
            catch (Exception ex)
            {
                // Do not leave a stale "no results" line under the error.
                if (_results.Count == 0) EmptyText.Visibility = Visibility.Collapsed;
                ShowError(T("検索に失敗しました: ", "Search failed: ") + ex.Message);
            }
            finally { SetBusy(false); }
            await DrainPendingSearchAsync();
        }

        private ResultEntry ToEntry(PackListing listing)
        {
            string compat = PackVersionUtil.Compatibility(_gameVersion, listing.GameVersions);
            var meta = new List<string>();
            if (!string.IsNullOrEmpty(listing.Author)) meta.Add(listing.Author);
            if (!string.IsNullOrEmpty(listing.Category)) meta.Add(listing.Category);
            if (listing.Downloads > 0)
                meta.Add(T($"ダウンロード {listing.Downloads:N0}", $"{listing.Downloads:N0} downloads"));
            if (listing.GameVersions.Count > 0)
                meta.Add(T("対応: ", "Versions: ") + string.Join(", ", listing.GameVersions.Take(6)));
            if (listing.Updated.HasValue)
                meta.Add(T("更新: ", "Updated: ") +
                         listing.Updated.Value.ToLocalTime().ToString("yyyy/MM/dd"));
            if (!string.IsNullOrEmpty(listing.Summary))
                meta.Add(listing.Summary.Length > 160
                    ? listing.Summary.Substring(0, 160) + "…"
                    : listing.Summary);

            var entry = new ResultEntry
            {
                Listing = listing,
                Thumbnail = null,
                MetaText = string.Join(" · ", meta),
                CompatText = compat switch
                {
                    "ok" => T($"✓ {_gameVersion} 対応", $"✓ Works with {_gameVersion}"),
                    "ng" => T($"⚠ {_gameVersion} 非対応の可能性", $"⚠ May not work with {_gameVersion}"),
                    _ => T("対応バージョン不明", "Supported version unknown"),
                },
                CompatBrush = compat switch
                {
                    "ok" => Brushes.LightGreen,
                    "ng" => Brushes.Orange,
                    _ => Brushes.Gray,
                },
            };
            _ = LoadThumbnailAsync(entry);
            return entry;
        }

        // Thumbnails load off the UI thread (a synchronous UriSource load
        // freezes the window) with a size cap; failures just leave no image.
        private async Task LoadThumbnailAsync(ResultEntry entry)
        {
            string url = entry.Listing.ThumbnailUrl;
            if (string.IsNullOrEmpty(url) ||
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                using var response = await PackHttp.SendFollowingRedirectsAsync(url);
                if (response.Content.Headers.ContentLength > 5L * 1024 * 1024) return;
                using var stream = await response.Content.ReadAsStreamAsync();
                using var memory = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    if (memory.Length + read > 5L * 1024 * 1024) return;
                    memory.Write(buffer, 0, read);
                }
                memory.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 192;
                image.StreamSource = memory;
                image.EndInit();
                image.Freeze();
                entry.Thumbnail = image;
            }
            catch { /* thumbnail is decorative */ }
        }

        private void OpenPage_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is ResultEntry entry)
                OpenUrl(entry.Listing.PageUrl);
        }

        private void OpenUrl(string url)
        {
            try
            {
                if (string.IsNullOrEmpty(url) ||
                    !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    ShowError(T("開けるURLがありません。", "No URL to open."));
                    return;
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowError(T("ページを開けませんでした: ", "Could not open the page: ") + ex.Message);
            }
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || (sender as Button)?.Tag is not ResultEntry entry) return;
            var listing = entry.Listing;
            SetBusy(true);
            try
            {
                PackFileChoice file;
                if (listing.Source == "curseforge")
                {
                    SetStatus(T("ファイル情報を取得中…", "Fetching file info…"));
                    file = await CurseForgeClient.GetLatestFileAsync(
                        _settings, listing.Id, _gameVersion);
                }
                else
                {
                    SetStatus(T("詳細ページを確認中…", "Checking the detail page…"));
                    var (versions, files, author) =
                        await McpedlClient.GetDetailAsync(listing.PageUrl);
                    if (versions.Count > 0) listing.GameVersions = versions;
                    if (!string.IsNullOrEmpty(author)) listing.Author = author;
                    // Prefer an actual pack file over a world/zip link
                    // that merely happens to appear first on the page.
                    file = files.FirstOrDefault(f =>
                               f.FileName.EndsWith(".mcaddon", StringComparison.OrdinalIgnoreCase) ||
                               f.FileName.EndsWith(".mcpack", StringComparison.OrdinalIgnoreCase))
                           ?? files.FirstOrDefault();
                    if (file == null)
                    {
                        ShowError(T(
                            "このページには直接ダウンロードできるリンクがありませんでした（広告経由等）。詳細ページを開くので、そちらから落としてパックタブへドロップしてね。",
                            "No direct download link on this page (ad-gated etc.). Opening the detail page; download there and drop the file onto the pack tab."));
                        OpenUrl(listing.PageUrl);
                        SetStatus(string.Empty);
                        return;
                    }
                }

                string compat = PackVersionUtil.Compatibility(
                    _gameVersion, file.GameVersions.Count > 0
                        ? file.GameVersions : listing.GameVersions);
                if (compat == "ng")
                {
                    var answer = await DialogPrompt.ShowDialog_YesNo(
                        T("バージョン非対応の可能性", "Possible version mismatch"),
                        T($"このパックは {_gameVersion} 対応と明記されていません。それでもダウンロードしますか？",
                          $"This pack does not list {_gameVersion} as supported. Download anyway?"));
                    if (answer != System.Windows.Forms.DialogResult.Yes)
                    { SetStatus(string.Empty); return; }
                }

                if (string.IsNullOrEmpty(file.DownloadUrl))
                {
                    ShowError(file.NoDirectLinkReason ??
                        T("ダウンロードURLがありません。", "No download URL."));
                    OpenUrl(listing.PageUrl);
                    SetStatus(string.Empty);
                    return;
                }

                string displayName = string.IsNullOrWhiteSpace(file.FileName)
                    ? listing.Name : file.FileName;
                SetStatus(T($"ダウンロード中: {displayName}", $"Downloading: {displayName}"));
                var progress = new Progress<double>(p =>
                {
                    SetBusy(true, p);
                    SetStatus(T($"ダウンロード中: {displayName} ({p:P0})",
                        $"Downloading: {displayName} ({p:P0})"));
                });
                string tempFile = await PackHttp.DownloadToTempAsync(
                    file.DownloadUrl, file.FileName, file.Size, file.Sha1, progress);

                SetStatus(T("導入中…", "Installing…"));
                try { await _parent.ImportDownloadedPackAsync(tempFile, listing, file); }
                finally
                {
                    try { Directory.Delete(Path.GetDirectoryName(tempFile), true); }
                    catch { }
                }
                SetStatus(T($"導入しました: {listing.Name}",
                    $"Installed: {listing.Name}"));
            }
            catch (Exception ex)
            {
                ShowError(T("ダウンロードに失敗しました: ", "Download failed: ") + ex.Message);
            }
            finally { SetBusy(false); }
            await DrainPendingSearchAsync();
        }
    }
}
