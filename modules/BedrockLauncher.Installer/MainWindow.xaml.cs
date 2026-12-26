using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BedrockLauncher.Installer
{
    public partial class MainWindow : Window
    {
        private enum Page { Welcome, Maintenance, Location, Options, Installing, Finish }

        private readonly CommandLineOptions _args;
        private readonly ExistingInstall _existing;
        private Page _page = Page.Welcome;
        private bool _busy;
        private bool _failed;
        private bool _uninstalling;
        private string _installedDirectory;
        private CancellationTokenSource _cts;
        private string _payloadError;
        private string _confirmedUnrelatedPath;

        /// <summary>
        /// Folder the maintenance page acts on: an explicit /D wins over
        /// the detected install, so /D + /Uninstall never uninstalls a
        /// different copy than the one named.
        /// </summary>
        private string MaintenanceDirectory =>
            !string.IsNullOrWhiteSpace(_args.InstallDirectory)
                ? _args.InstallDirectory
                : _existing?.Directory ?? InstallPathBox.Text.Trim();

        public MainWindow() : this(new CommandLineOptions()) { }

        internal MainWindow(CommandLineOptions args)
        {
            _args = args ?? new CommandLineOptions();
            // Before InitializeComponent so StaticResource lookups in the
            // XAML pick up the window-level system-colour overrides.
            ApplyHighContrastIfNeeded();
            InitializeComponent();
            Title = Strings.Get("WindowTitle");
            // Verify the payload before reading anything out of it. A bad
            // payload blocks install/upgrade/repair but not uninstall.
            try { InstallerEngine.VerifyPayloadHash(); }
            catch (PayloadException ex) { _payloadError = ex.Message; }
            ApplyStrings();

            _existing = InstallerEngine.DetectExistingInstall();
            InstallPathBox.Text = !string.IsNullOrWhiteSpace(_args.InstallDirectory)
                ? _args.InstallDirectory
                : _existing?.Directory ?? InstallerEngine.DefaultInstallDirectory;
            DesktopShortcutCheck.IsChecked = _args.DesktopShortcut;
            // GUI default is "launch when finished" (as the XAML
            // declares); /Launch is the silent-mode opt-in and there is
            // no /NoLaunch, so the arg must not force the box off here.
            LaunchAfterCheck.IsChecked = true;
            if (!string.IsNullOrWhiteSpace(_args.MigrateDataFrom))
            {
                MigrateDataCheck.IsChecked = true;
                MigrateDataBox.Text = _args.MigrateDataFrom;
            }
            UpdateLocationInfo();
            ShowPage(Page.Welcome);

            if (!InstallerEngine.IsDotNet10DesktopRuntimePresent())
            {
                RuntimeWarning.Visibility = Visibility.Visible;
                if (InstallerEngine.FindWinget() != null)
                    RuntimeWingetButton.Visibility = Visibility.Visible;
            }
            if (_payloadError != null)
            {
                HashWarningText.Text = _payloadError;
                HashWarningText.Visibility = Visibility.Visible;
            }
            else if (string.IsNullOrWhiteSpace(PayloadInfo.PayloadSha256))
            {
                HashWarningText.Text = Strings.Get("PayloadHashUnverified");
                HashWarningText.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// In Windows high-contrast mode the launcher artwork palette can
        /// become unreadable; swap the key brushes for system colours.
        /// </summary>
        private void ApplyHighContrastIfNeeded()
        {
            if (!SystemParameters.HighContrast) return;
            try
            {
                Resources["Background.Secondary"] = SystemColors.WindowBrush;
                Resources["Background.Primary"] = SystemColors.WindowBrush;
                Resources["Background.Tertiary"] = SystemColors.WindowBrush;
                Resources["Background.Dialog"] = SystemColors.WindowBrush;
                Resources["PrimaryText.Foreground"] = SystemColors.WindowTextBrush;
                Resources["SecondaryText.Foreground"] = SystemColors.WindowTextBrush;
                Resources["TertiaryText.Foreground"] = SystemColors.WindowTextBrush;
                Foreground = SystemColors.WindowTextBrush;
                InstallLog.Write("High contrast mode: system colours applied.");
            }
            catch (Exception ex)
            {
                InstallLog.Write("High contrast adaptation failed: " + ex.Message);
            }
        }

        private void ApplyStrings()
        {
            DisclaimerText.Text = Strings.Get("Disclaimer");
            WelcomeTitle.Text = Strings.Get("WelcomeTitle");
            VersionText.Text = Strings.Format("VersionLabel",
                InstallerEngine.PayloadVersion());
            WelcomeBody.Text = Strings.Get("WelcomeBody");
            RuntimeWarningTitle.Text = Strings.Get("RuntimeMissingTitle");
            RuntimeWarningBody.Text = Strings.Get("RuntimeMissingBody");
            RuntimeDownloadButton.Content = Strings.Get("RuntimeDownload");
            RuntimeWingetButton.Content = Strings.Get("RuntimeWinget");

            MaintenanceTitle.Text = Strings.Get("MaintenanceTitle");
            UninstallKeepDataCheck.Content = Strings.Get("UninstallKeepData");

            LocationTitle.Text = Strings.Get("LocationTitle");
            LocationBody.Text = Strings.Get("LocationBody");
            BrowseButton.Content = Strings.Get("Browse");
            MigrateBrowseButton.Content = Strings.Get("Browse");

            OptionsTitle.Text = Strings.Get("OptionsTitle");
            DesktopShortcutCheck.Content = Strings.Get("DesktopShortcut");
            LaunchAfterCheck.Content = Strings.Get("LaunchAfter");
            MigrateDataCheck.Content = Strings.Get("MigrateData");
            MigrateDataHintText.Text = Strings.Get("MigrateDataHint");
            StartMenuNoteText.Text = Strings.Get("StartMenuNote");
            AutoUpdateNoteText.Text = Strings.Get("AutoUpdateNote");

            InstallingTitle.Text = Strings.Get("InstallingTitle");
            InstallingBody.Text = Strings.Get("InstallingBody");
            OpenLogButton.Content = Strings.Get("OpenLog");
            FinishOpenLogButton.Content = Strings.Get("OpenLog");

            FinishTitle.Text = Strings.Get("FinishTitle");
            FinishBody.Text = Strings.Get("FinishBody");

            BackButton.Content = Strings.Get("Back");
            CancelButton.Content = Strings.Get("Cancel");
        }

        private void ShowPage(Page page)
        {
            _page = page;
            PageWelcome.Visibility = page == Page.Welcome ? Visibility.Visible : Visibility.Collapsed;
            PageMaintenance.Visibility = page == Page.Maintenance ? Visibility.Visible : Visibility.Collapsed;
            PageLocation.Visibility = page == Page.Location ? Visibility.Visible : Visibility.Collapsed;
            PageOptions.Visibility = page == Page.Options ? Visibility.Visible : Visibility.Collapsed;
            PageInstalling.Visibility = page == Page.Installing ? Visibility.Visible : Visibility.Collapsed;
            PageFinish.Visibility = page == Page.Finish ? Visibility.Visible : Visibility.Collapsed;

            BackButton.Visibility =
                page == Page.Maintenance || page == Page.Location || page == Page.Options ||
                (page == Page.Installing && _failed && !_busy)
                    ? Visibility.Visible : Visibility.Collapsed;
            CancelButton.Visibility =
                page == Page.Finish ? Visibility.Collapsed : Visibility.Visible;
            // During install, Cancel requests cancellation + rollback
            // instead of being disabled. Uninstall is not cancellable
            // once it starts, so Cancel is disabled there.
            CancelButton.IsEnabled = !_busy || !_uninstalling;
            BackButton.IsEnabled = !_busy;
            NextButton.IsEnabled = !_busy;

            NextButtonText.Text = page switch
            {
                Page.Welcome => Strings.Get("Next"),
                Page.Maintenance => Strings.Get("Next"),
                Page.Location => Strings.Get("Next"),
                Page.Options => Strings.Get("Install"),
                Page.Installing => _failed ? Strings.Get("Retry") : Strings.Get("InstallingTitle"),
                Page.Finish => !_uninstalling && LaunchAfterCheck.IsChecked == true
                    ? Strings.Get("Launch") : Strings.Get("Close"),
                _ => Strings.Get("Next")
            };
        }

        private void UpdateLocationInfo()
        {
            string path = InstallPathBox.Text?.Trim();
            long required = InstallerEngine.PayloadUncompressedSize();
            long free = string.IsNullOrEmpty(path) ? -1 : InstallerEngine.FreeSpaceBytes(path);
            // Unknown sizes are shown as unknown, not as a negative or
            // zero byte count.
            SpaceText.Text =
                Strings.Format("RequiredSpace",
                    required < 0 ? "?" : InstallerEngine.FormatBytes(required)) +
                "   /   " +
                Strings.Format("FreeSpace",
                    free < 0 ? "?" : InstallerEngine.FormatBytes(free));
            UpgradeText.Text = Strings.Get("UpgradeNote");
            UpgradeText.Visibility = InstallerEngine.IsUpgrade(path)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void InstallPathBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            LocationErrorText.Visibility = Visibility.Collapsed;
            if (IsLoaded) UpdateLocationInfo();
        }

        private string PickFolder(string initial)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = Strings.Get("LocationBody"),
                SelectedPath = Directory.Exists(initial)
                    ? initial : InstallerEngine.DefaultInstallDirectory,
                ShowNewFolderButton = true
            };
            return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                ? dialog.SelectedPath : null;
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            string picked = PickFolder(InstallPathBox.Text);
            if (picked == null) return;
            if (!string.Equals(Path.GetFileName(picked.TrimEnd('\\')),
                               "BedrockLauncher", StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(Path.Combine(picked, PayloadInfo.LauncherExeName)))
            {
                picked = Path.Combine(picked, "BedrockLauncher");
            }
            InstallPathBox.Text = picked;
        }

        private void MigrateBrowseButton_Click(object sender, RoutedEventArgs e)
        {
            string picked = PickFolder(MigrateDataBox.Text);
            if (picked != null) MigrateDataBox.Text = picked;
        }

        private void MigrateDataCheck_Changed(object sender, RoutedEventArgs e)
        {
            bool on = MigrateDataCheck.IsChecked == true;
            MigrateDataRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            MigrateDataHintText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }

        private void MaintenanceRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (UninstallKeepDataCheck == null) return;
            UninstallKeepDataCheck.Visibility =
                MaintenanceUninstallRadio.IsChecked == true
                    ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RuntimeDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(PayloadInfo.RuntimeDownloadUrl)
                { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.Get("ErrorTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void RuntimeWingetButton_Click(object sender, RoutedEventArgs e)
        {
            string winget = InstallerEngine.FindWinget();
            if (winget == null)
            {
                MessageBox.Show(Strings.Get("RuntimeWingetMissing"),
                                Strings.Get("ErrorTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var answer = MessageBox.Show(
                Strings.Get("RuntimeWingetConfirm") + "\n\n" +
                winget + " install --id " + PayloadInfo.WingetRuntimeId + " -e",
                Strings.Get("RuntimeMissingTitle"),
                MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
            try
            {
                InstallerEngine.StartWingetRuntimeInstall(winget);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.Get("ErrorTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenLogButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string path = InstallLog.LogPath;
                if (!File.Exists(path))
                    File.WriteAllText(path, "(empty)");
                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"")
                { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message + "\n" + InstallLog.LogPath,
                                Strings.Get("ErrorTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _failed = false;
            ShowPage(_page switch
            {
                Page.Maintenance => Page.Welcome,
                Page.Location => _args.Uninstall ||
                                 InstallerEngine.IsUpgrade(MaintenanceDirectory)
                                     ? Page.Maintenance : Page.Welcome,
                Page.Options => Page.Location,
                Page.Installing => Page.Options,
                _ => Page.Welcome
            });
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                // Request cancellation; the engine rolls back and the
                // install task reports the outcome.
                CurrentFileText.Text = Strings.Get("Cancelling");
                CancelButton.IsEnabled = false;
                _cts?.Cancel();
                return;
            }
            Close();
        }

        private async void NextButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                switch (_page)
                {
                    case Page.Welcome:
                        if (_args.Uninstall ||
                            InstallerEngine.IsUpgrade(MaintenanceDirectory))
                        {
                            PrepareMaintenancePage();
                            ShowPage(Page.Maintenance);
                        }
                        else
                        {
                            ShowPage(Page.Location);
                        }
                        break;
                    case Page.Maintenance:
                        await HandleMaintenanceChoiceAsync();
                        break;
                    case Page.Location:
                        if (ValidateLocation()) ShowPage(Page.Options);
                        break;
                    case Page.Options:
                        // Coming back from a failed attempt on the same
                        // folder keeps its mode (repair stays repair).
                        await RunInstallAsync(
                            string.Equals(InstallPathBox.Text.Trim(), _retryDirectory,
                                          StringComparison.OrdinalIgnoreCase)
                                ? _retryMode : InstallMode.Install);
                        break;
                    case Page.Installing:
                        if (_failed && !_busy)
                        {
                            if (_uninstalling) await RunUninstallAsync();
                            else await RunInstallAsync(_retryMode);
                        }
                        break;
                    case Page.Finish:
                        if (!_uninstalling && LaunchAfterCheck.IsChecked == true)
                            LaunchLauncher();
                        Close();
                        break;
                }
            }
            catch (Exception ex)
            {
                InstallLog.Write("UI error: " + ex);
                MessageBox.Show(ex.ToString(), Strings.Get("ErrorTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PrepareMaintenancePage()
        {
            string dir = MaintenanceDirectory;
            string version = InstallerEngine.ReadExeVersion(dir) ??
                             (_existing != null &&
                              string.Equals(_existing.Directory, dir,
                                            StringComparison.OrdinalIgnoreCase)
                                 ? _existing.Version : null) ?? "?";
            MaintenanceBody.Text = Strings.Format("MaintenanceBody", version, dir);
            MaintenanceUpgradeRadio.Content = Strings.Format("MaintenanceUpgrade",
                InstallerEngine.PayloadVersion());
            MaintenanceRepairRadio.Content = Strings.Get("MaintenanceRepair");
            MaintenanceUninstallRadio.Content = Strings.Get("MaintenanceUninstall");
            if (_args.Uninstall)
            {
                MaintenanceUninstallRadio.IsChecked = true;
                UninstallKeepDataCheck.IsChecked = _args.KeepData;
            }
            MaintenanceRadio_Checked(null, null);
        }

        private async Task HandleMaintenanceChoiceAsync()
        {
            string dir = MaintenanceDirectory;
            InstallPathBox.Text = dir;
            if (MaintenanceUninstallRadio.IsChecked == true)
            {
                bool keepData = UninstallKeepDataCheck.IsChecked == true;
                var answer = MessageBox.Show(
                    Strings.Get(keepData ? "UninstallConfirm"
                                         : "UninstallConfirmRemoveData"),
                    Strings.Get("MaintenanceUninstall"),
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.OK) return;
                await RunUninstallAsync();
            }
            else if (_payloadError != null)
            {
                MessageBox.Show(_payloadError, Strings.Get("ErrorTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else if (MaintenanceRepairRadio.IsChecked == true)
            {
                ShowPage(Page.Options);
                _pendingMode = InstallMode.Repair;
                _pendingModeDirectory = dir;
            }
            else
            {
                ShowPage(Page.Options);
                _pendingMode = InstallMode.Upgrade;
                _pendingModeDirectory = dir;
            }
        }

        private InstallMode _pendingMode = InstallMode.Install;
        // The folder the maintenance choice was made for. If the user
        // backs out and picks a different folder, the repair/upgrade
        // choice must not silently apply to the new folder.
        private string _pendingModeDirectory;
        // Mode of the last install attempt, reused by Retry so a failed
        // repair does not turn into an upgrade (or vice versa).
        private InstallMode _retryMode = InstallMode.Install;
        private string _retryDirectory;

        private bool ValidateLocation()
        {
            string path = InstallPathBox.Text?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                ShowLocationError(Strings.Get("PathEmpty"));
                return false;
            }

            var preflight = InstallerEngine.Preflight(path);
            if (!preflight.Ok)
            {
                ShowLocationError(string.Join("\n", preflight.Errors));
                return false;
            }
            string normalized = null;
            try { normalized = InstallerEngine.NormalizePath(path); }
            catch { /* preflight already reported it */ }
            bool forceConfirmed = _args.Force ||
                (normalized != null &&
                 string.Equals(_confirmedUnrelatedPath, normalized,
                               StringComparison.OrdinalIgnoreCase));
            if (preflight.UnrelatedFolder && !forceConfirmed)
            {
                var answer = MessageBox.Show(
                    string.Join("\n", preflight.Warnings),
                    Strings.Get("UnrelatedFolderTitle"),
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.OK) return false;
                // Confirmation covers this folder only, not whichever
                // folder the user picks next.
                _confirmedUnrelatedPath = normalized;
            }

            LocationErrorText.Visibility = Visibility.Collapsed;
            return true;
        }

        private void ShowLocationError(string message)
        {
            LocationErrorText.Text = message;
            LocationErrorText.Visibility = Visibility.Visible;
        }

        private Progress<InstallProgress> CreateProgress() =>
            new Progress<InstallProgress>(p =>
            {
                InstallProgressBar.Value = Math.Max(0, Math.Min(1, p.Fraction));
                ProgressPercentText.Text = (int)Math.Round(p.Fraction * 100) + "%";
                CurrentFileText.Text = p.CurrentFile == null
                    ? Strings.Get("Finishing")
                    : Strings.Format(p.RollingBack ? "RollingBack"
                                     : p.Copying ? "Copying" : "Extracting",
                                     p.CurrentFile);
                // Fraction 1 means the install is committing; cancelling
                // no longer rolls anything back.
                if (p.Fraction >= 1 && !p.RollingBack)
                    CancelButton.IsEnabled = false;
            });

        private void BeginBusy(string title)
        {
            _busy = true;
            _failed = false;
            _cts = new CancellationTokenSource();
            InstallingTitle.Text = title;
            InstallErrorText.Visibility = Visibility.Collapsed;
            OpenLogButton.Visibility = Visibility.Collapsed;
            InstallProgressBar.Value = 0;
            ProgressPercentText.Text = "0%";
            CurrentFileText.Text = string.Empty;
            ShowPage(Page.Installing);
        }

        private void EndBusy(bool failed, string error)
        {
            _busy = false;
            _failed = failed;
            _cts?.Dispose();
            _cts = null;
            ShowPage(Page.Installing);
            if (failed)
            {
                InstallErrorText.Text = error;
                InstallErrorText.Visibility = Visibility.Visible;
                CurrentFileText.Text = string.Empty;
                OpenLogButton.Visibility = Visibility.Visible;
            }
        }

        private enum RunningChoice { CloseAndContinue, Retry, Cancel }

        /// <summary>
        /// While the launcher (or its auto-updater) is running from the
        /// install folder, offer to close it for the user: "Close and
        /// continue" sends a normal close signal (WM_CLOSE, never a
        /// force-kill) and waits; if it still has not closed after the
        /// wait (game running, confirmation dialog, windowless updater)
        /// the dialog comes back explaining that. "Retry" re-checks
        /// after the user closes it manually, "Cancel" gives up.
        /// Returns true once nothing is running from the folder.
        /// </summary>
        private async Task<bool> WaitUntilLauncherClosedAsync(string installDir)
        {
            bool closeAttempted = false;
            while (InstallerEngine.IsLauncherRunningFrom(installDir))
            {
                var choice = ShowRunningDialog(closeAttempted);
                if (choice == RunningChoice.Cancel)
                    return false;
                if (choice == RunningChoice.Retry)
                    continue;

                closeAttempted = true;
                // Show the busy page while waiting so the window does
                // not look frozen; cancelling the close wait itself is
                // not offered (it times out back into the dialog), so
                // the cancel button is disabled for the duration.
                _busy = true;
                InstallingTitle.Text = Strings.Get("RunningTitle");
                InstallErrorText.Visibility = Visibility.Collapsed;
                OpenLogButton.Visibility = Visibility.Collapsed;
                InstallProgressBar.Value = 0;
                ProgressPercentText.Text = string.Empty;
                CurrentFileText.Text = Strings.Get("ClosingBody");
                ShowPage(Page.Installing);
                // After ShowPage, which recomputes button states: during
                // the close wait Cancel cannot cancel anything (there is
                // no install token yet), so it must not look clickable.
                CancelButton.IsEnabled = false;
                NextButton.IsEnabled = false;
                try
                {
                    await InstallerEngine.RequestCloseAndWaitAsync(
                        installDir, TimeSpan.FromSeconds(15));
                }
                finally
                {
                    _busy = false;
                    CancelButton.IsEnabled = true;
                }
            }
            return true;
        }

        /// <summary>
        /// Modal dialog matching the installer's own styles, with the
        /// three choices named exactly as the body text names them.
        /// </summary>
        private RunningChoice ShowRunningDialog(bool closeAttempted)
        {
            var choice = RunningChoice.Cancel;
            var dialog = new Window
            {
                Title = Strings.Get("RunningTitle"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                MaxWidth = 560,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("Background.Dialog"),
            };

            var body = new TextBlock
            {
                Text = Strings.Get(closeAttempted
                    ? "RunningBodyCloseFailed" : "RunningBody"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(20, 18, 20, 6),
            };
            body.SetResourceReference(FrameworkElement.StyleProperty, "PageBody");
            // Pick up the main window's high-contrast overrides, which
            // the dialog would not otherwise inherit.
            body.Foreground = (Brush)FindResource("PrimaryText.Foreground");

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(12, 6, 12, 12),
            };

            Button MakeButton(string textKey, string styleKey,
                              RunningChoice result, bool isDefault = false,
                              bool isCancel = false)
            {
                var button = new Button
                {
                    Content = Strings.Get(textKey),
                    MinWidth = 110,
                    Height = 36,
                    IsDefault = isDefault,
                    IsCancel = isCancel,
                };
                button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
                button.Click += (_, _) =>
                {
                    choice = result;
                    dialog.Close();
                };
                return button;
            }

            buttons.Children.Add(MakeButton(
                "CloseAndContinue", "DialogButton_Green",
                RunningChoice.CloseAndContinue, isDefault: true));
            buttons.Children.Add(MakeButton(
                "Retry", "DialogButton", RunningChoice.Retry));
            buttons.Children.Add(MakeButton(
                "Cancel", "DialogButton", RunningChoice.Cancel,
                isCancel: true));

            var panel = new StackPanel();
            panel.Children.Add(body);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            dialog.ShowDialog();
            return choice;
        }

        private async Task RunInstallAsync(InstallMode requestedMode)
        {
            string installDir = InstallPathBox.Text.Trim();
            _uninstalling = false;
            bool pendingApplies = _pendingMode != InstallMode.Install &&
                _pendingModeDirectory != null &&
                string.Equals(_pendingModeDirectory, installDir,
                              StringComparison.OrdinalIgnoreCase);
            var mode = pendingApplies
                ? _pendingMode
                : requestedMode == InstallMode.Repair
                    ? InstallMode.Repair
                    : InstallerEngine.IsUpgrade(installDir)
                        ? InstallMode.Upgrade : requestedMode;
            _pendingMode = InstallMode.Install;
            _pendingModeDirectory = null;
            _retryMode = mode;
            _retryDirectory = installDir;

            if (_payloadError != null)
            {
                BeginBusy(Strings.Get("InstallingTitle"));
                EndBusy(failed: true, _payloadError);
                return;
            }
            if (!InstallerEngine.PayloadPresent)
            {
                BeginBusy(Strings.Get("InstallingTitle"));
                EndBusy(failed: true, Strings.Get("PayloadMissing"));
                return;
            }

            if (!await WaitUntilLauncherClosedAsync(installDir))
            {
                ShowPage(Page.Options);
                return;
            }

            BeginBusy(Strings.Get("InstallingTitle"));
            try
            {
                var result = await InstallerEngine.InstallAsync(new InstallOptions
                {
                    InstallDirectory = installDir,
                    CreateDesktopShortcut = DesktopShortcutCheck.IsChecked == true,
                    Mode = mode,
                    MigrateDataFrom = MigrateDataCheck.IsChecked == true
                        ? MigrateDataBox.Text?.Trim() : null,
                    Force = _args.Force ||
                        string.Equals(_confirmedUnrelatedPath,
                                      InstallerEngine.NormalizePath(installDir),
                                      StringComparison.OrdinalIgnoreCase)
                }, CreateProgress(), _cts.Token);

                _installedDirectory = result.InstalledDirectory;
                FinishTitle.Text = Strings.Get("FinishTitle");
                FinishBody.Text = Strings.Get("FinishBody");
                FinishPathText.Text = result.InstalledDirectory;
                ShowWarnings(result.Warnings);
                _busy = false;
                _cts?.Dispose();
                _cts = null;
                ShowPage(Page.Finish);
            }
            catch (OperationCanceledException)
            {
                EndBusy(failed: true, Strings.Get("InstallCancelled"));
            }
            catch (Exception ex)
            {
                InstallLog.Write("Install failed: " + ex);
                EndBusy(failed: true, ex.Message);
            }
        }

        private async Task RunUninstallAsync()
        {
            string installDir = MaintenanceDirectory;
            _uninstalling = true;
            bool keepData = UninstallKeepDataCheck.IsChecked == true;

            if (!await WaitUntilLauncherClosedAsync(installDir))
            {
                ShowPage(Page.Maintenance);
                return;
            }

            BeginBusy(Strings.Get("UninstallingTitle"));
            try
            {
                var warnings = await InstallerEngine.UninstallAsync(
                    installDir, keepData, CreateProgress(), _cts.Token);

                _installedDirectory = installDir;
                FinishTitle.Text = Strings.Get("UninstallDoneTitle");
                FinishBody.Text = Strings.Get("UninstallDoneBody");
                FinishPathText.Text = keepData
                    ? Strings.Format("UninstallKeptData",
                        Path.Combine(installDir, PayloadInfo.DataFolderName))
                    : installDir;
                ShowWarnings(warnings);
                _busy = false;
                _cts?.Dispose();
                _cts = null;
                ShowPage(Page.Finish);
            }
            catch (OperationCanceledException)
            {
                EndBusy(failed: true, Strings.Get("InstallCancelled"));
            }
            catch (Exception ex)
            {
                InstallLog.Write("Uninstall failed: " + ex);
                EndBusy(failed: true, ex.Message);
            }
        }

        private void ShowWarnings(List<string> warnings)
        {
            if (warnings == null || warnings.Count == 0)
            {
                FinishWarningsText.Visibility = Visibility.Collapsed;
                return;
            }
            FinishWarningsText.Text = Strings.Get("FinishWarnings") + "\n• " +
                                      string.Join("\n• ", warnings);
            FinishWarningsText.Visibility = Visibility.Visible;
        }

        private void LaunchLauncher()
        {
            try
            {
                string exe = Path.Combine(_installedDirectory ?? InstallPathBox.Text.Trim(),
                                          PayloadInfo.LauncherExeName);
                Process.Start(new ProcessStartInfo(exe)
                {
                    WorkingDirectory = Path.GetDirectoryName(exe),
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(Strings.Format("LaunchFailed", ex.Message),
                                Strings.Get("ErrorTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_busy)
            {
                // Closing mid-install = cancel + rollback, not a hard stop.
                // Uninstall is not cancellable once started, so do not
                // claim it is cancelling; just keep the window open.
                e.Cancel = true;
                if (!_uninstalling)
                {
                    CurrentFileText.Text = Strings.Get("Cancelling");
                    _cts?.Cancel();
                }
            }
            base.OnClosing(e);
        }
    }
}
