namespace BedrockLauncher.Installer
{
    /// <summary>
    /// The one place the main build updates when assembling the installer.
    ///
    /// PayloadSha256: SHA-256 (hex) of payload.zip. The installer verifies
    /// the embedded payload against it before extracting anything and
    /// refuses to install on mismatch. If left empty the GUI still runs but
    /// shows a visible "payload not verified" warning and logs it; silent
    /// installs refuse to run unverified (exit code 3) because nobody is
    /// there to see the warning. Fill it in for real deliveries.
    ///
    /// PayloadVersion is only a fallback: the real version is read from
    /// BedrockLauncher.exe inside the payload (FileVersion), so a stale
    /// constant cannot mislabel the install.
    /// </summary>
    internal static class PayloadInfo
    {
        public const string PayloadVersion = "2026.12.26.50";
        public const string PayloadSha256 = "fedbd34a0d0c0e867068725437d547e7116b0e64c4e8584e6c9748538f762937";
        public const string ProductName = "BedrockLauncher";
        public const string Publisher = "CarJem Generations";
        public const string LauncherExeName = "BedrockLauncher.exe";
        public const string DataFolderName = "data";
        public const string UninstallBatName = "uninstall.bat";
        public const string InstallLogName = "install.log";
        /// <summary>
        /// Lists the payload files this installer placed (one relative path
        /// per line). Upgrades only sweep files listed here and uninstall
        /// only deletes files listed here (plus known installer files), so
        /// files the user put in the folder themselves are never removed.
        /// </summary>
        public const string ManifestName = "install-manifest.txt";
        public const string AutoUpdateTaskName = "BedrockLauncher AutoUpdate";
        public const string UninstallRegistryKey =
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BedrockLauncher";
        public const string RuntimeDownloadUrl =
            "https://dotnet.microsoft.com/download/dotnet/10.0";
        public const string WingetRuntimeId = "Microsoft.DotNet.DesktopRuntime.10";
    }
}
