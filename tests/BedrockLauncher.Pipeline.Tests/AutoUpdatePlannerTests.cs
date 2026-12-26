using BedrockLauncher.Core;
using Xunit;

namespace BedrockLauncher.Pipeline.Tests
{
    public class AutoUpdatePlannerTests
    {
        private static GithubReleaseInfo Release(string tag, bool prerelease = false, bool beta = false, params GithubAsset[] assets)
        {
            return new GithubReleaseInfo
            {
                tag_name = tag,
                prerelease = prerelease,
                isBeta = beta,
                assets = assets
            };
        }

        private static GithubAsset ZipAsset(string tag, string digest = null)
        {
            return new GithubAsset
            {
                name = $"BedrockLauncher-{tag}.zip",
                size = 12345,
                browser_download_url = $"https://github.com/BedrockLauncher/BedrockLauncher/releases/download/{tag}/BedrockLauncher-{tag}.zip",
                digest = digest
            };
        }

        [Fact]
        public void SelectLatestStableRelease_PicksHighestVersionNotFirstInList()
        {
            var releases = new[]
            {
                Release("2026.10.19.270"),
                Release("2026.12.9.41"),
                Release("2026.12.9.36")
            };

            Assert.Equal("2026.12.9.41", AutoUpdatePlanner.SelectLatestStableRelease(releases).tag_name);
        }

        [Fact]
        public void SelectLatestStableRelease_IgnoresPrereleasesAndBetaRepository()
        {
            var releases = new[]
            {
                Release("2027.1.1.1", prerelease: true),
                Release("2027.2.2.2", beta: true),
                Release("2026.12.9.41")
            };

            Assert.Equal("2026.12.9.41", AutoUpdatePlanner.SelectLatestStableRelease(releases).tag_name);
        }

        [Fact]
        public void SelectZipAsset_PrefersExactNameAndRejectsForeignUrls()
        {
            var release = Release("2026.12.9.41", assets: new[]
            {
                new GithubAsset
                {
                    name = "BedrockLauncher-2026.12.9.41.zip",
                    size = 999999,
                    browser_download_url = "https://example.com/BedrockLauncher-2026.12.9.41.zip"
                },
                ZipAsset("2026.12.9.41")
            });

            GithubAsset selected = AutoUpdatePlanner.SelectZipAsset(release);
            Assert.NotNull(selected);
            Assert.StartsWith("https://github.com/", selected.browser_download_url);
        }

        [Fact]
        public void ShouldAutoInstall_SkipsPreviouslyFailedVersion()
        {
            var release = Release("2026.12.9.41", assets: new[] { ZipAsset("2026.12.9.41") });

            Assert.True(AutoUpdatePlanner.ShouldAutoInstall("2026.12.9.36", release, null));
            Assert.False(AutoUpdatePlanner.ShouldAutoInstall("2026.12.9.36", release, "2026.12.9.41"));
            Assert.False(AutoUpdatePlanner.ShouldAutoInstall("2026.12.9.41", release, null));
        }

        [Fact]
        public void GetExpectedSha256_ValidatesDigestFormat()
        {
            string hex = new string('a', 64);
            Assert.Equal(hex, AutoUpdatePlanner.GetExpectedSha256(ZipAsset("1.0", "sha256:" + hex.ToUpperInvariant())));
            Assert.Null(AutoUpdatePlanner.GetExpectedSha256(ZipAsset("1.0", "sha256:not-hex")));
            Assert.Null(AutoUpdatePlanner.GetExpectedSha256(ZipAsset("1.0")));
        }

        [Theory]
        [InlineData("../evil.dll", false)]
        [InlineData("sub/../../evil.dll", false)]
        [InlineData("/absolute.dll", false)]
        [InlineData("C:/evil.dll", false)]
        [InlineData("BedrockLauncher.exe", true)]
        [InlineData("native/launchercore/helper.dll", true)]
        public void TryGetSafeExtractionPath_RejectsZipSlip(string entry, bool expected)
        {
            bool result = AutoUpdatePlanner.TryGetSafeExtractionPath(
                Path.Combine(Path.GetTempPath(), "payload"), entry, out string target);

            Assert.Equal(expected, result);
            if (expected) Assert.NotNull(target);
        }

        [Fact]
        public void IsNewer_HandlesVersionTags()
        {
            Assert.True(AutoUpdatePlanner.IsNewer("2026.12.9.36", "2026.12.9.41"));
            Assert.False(AutoUpdatePlanner.IsNewer("2026.12.17.2", "2026.12.9.41"));
            Assert.False(AutoUpdatePlanner.IsNewer("2026.12.9.41", "2026.12.9.41"));
            Assert.False(AutoUpdatePlanner.IsNewer("2026.12.9.41", "not-a-version"));
        }
    }
}
