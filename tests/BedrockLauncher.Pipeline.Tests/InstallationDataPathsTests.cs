using BedrockLauncher.Handlers;
using BedrockLauncher.UpdateProcessor.Enums;
using Xunit;

namespace BedrockLauncher.Pipeline.Tests
{
    public class InstallationDataPathsTests : IDisposable
    {
        private readonly string packageData = Path.Combine(
            Path.GetTempPath(), "bl-datapaths-" + Guid.NewGuid().ToString("N"),
            "installations", "sea", "Latest Release", "packageData");

        public void Dispose()
        {
            string root = Path.GetDirectoryName(
                Path.GetDirectoryName(Path.GetDirectoryName(
                    Path.GetDirectoryName(packageData))));
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        private string Mkdir(params string[] parts)
        {
            string path = parts.Aggregate(packageData, Path.Combine);
            Directory.CreateDirectory(path);
            return path;
        }

        private string GdkAccountRoot(string id) =>
            Path.Combine(packageData, "Users", id, "games", "com.mojang");

        private string GdkSharedRoot() =>
            Path.Combine(packageData, "Users", "Shared", "games", "com.mojang");

        [Fact]
        public void GdkWorldsUnderAccountIdAreFound()
        {
            // The real layout that showed "no worlds yet": worlds under
            // Users\<id>, packs under Users\Shared.
            string worlds = Mkdir("Users", "920400749827948807", "games",
                "com.mojang", "minecraftWorlds", "world1");
            Mkdir("Users", "920400749827948807", "games", "com.mojang",
                "Screenshots");
            Mkdir("Users", "Shared", "games", "com.mojang", "resource_packs");
            Mkdir("Users", "Shared", "games", "com.mojang", "minecraftWorlds");

            var worldFolders = InstallationDataPaths.ExistingSubfolders(
                packageData, InstallationDataPaths.WorldsFolderName);
            Assert.Contains(Path.GetDirectoryName(worlds), worldFolders);
            Assert.Equal(2, worldFolders.Count); // account + Shared

            Assert.Equal(
                Path.Combine(GdkAccountRoot("920400749827948807"), "minecraftWorlds"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.WorldsFolderName, PackageType.GDK));
            Assert.Equal(
                Path.Combine(GdkAccountRoot("920400749827948807"), "Screenshots"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.ScreenshotsFolderName, PackageType.GDK));
            Assert.Equal(
                Path.Combine(GdkAccountRoot("920400749827948807"), "world_templates"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.WorldTemplatesFolderName, PackageType.GDK));
            Assert.Equal(
                Path.Combine(GdkAccountRoot("920400749827948807"), "custom_skins"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.CustomSkinsFolderName, PackageType.GDK));
            Assert.Equal(
                Path.Combine(GdkSharedRoot(), "resource_packs"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.ResourcePacksFolderName, PackageType.GDK));
            Assert.Equal(
                Path.Combine(GdkSharedRoot(), "skin_packs"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.SkinPacksFolderName, PackageType.GDK));
        }

        [Fact]
        public void EveryAccountIdIsPickedUpAndTheActiveOneWinsWrites()
        {
            foreach (string id in new[] { "111", "222" })
            {
                Mkdir("Users", id, "games", "com.mojang", "minecraftWorlds");
                string options = Mkdir("Users", id, "games", "com.mojang",
                    "minecraftpe");
                File.WriteAllText(Path.Combine(options, "options.txt"), "");
            }
            File.SetLastWriteTimeUtc(
                Path.Combine(GdkAccountRoot("111"), "minecraftpe", "options.txt"),
                DateTime.UtcNow.AddDays(-1));
            File.SetLastWriteTimeUtc(
                Path.Combine(GdkAccountRoot("222"), "minecraftpe", "options.txt"),
                DateTime.UtcNow);

            var roots = InstallationDataPaths.FindRoots(packageData);
            Assert.Equal(new[] { "222", "111" },
                roots.Where(r => r.IsAccount).Select(r => r.AccountId).ToArray());
            Assert.Equal(2, InstallationDataPaths.ExistingSubfolders(
                packageData, InstallationDataPaths.WorldsFolderName).Count);
            Assert.Equal(
                Path.Combine(GdkAccountRoot("222"), "minecraftWorlds"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.WorldsFolderName, PackageType.GDK));
        }

        [Fact]
        public void UwpPackageDataItselfIsTheRoot()
        {
            Mkdir("minecraftWorlds", "world1");
            Mkdir("resource_packs");

            Assert.Equal(new[] { packageData },
                InstallationDataPaths.FindComMojangFolders(packageData).ToArray());
            Assert.Equal(Path.Combine(packageData, "minecraftWorlds"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.WorldsFolderName, PackageType.UWP));
            Assert.Equal(Path.Combine(packageData, "resource_packs"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.ResourcePacksFolderName, PackageType.UWP));
        }

        [Fact]
        public void StaleDirectFoldersDoNotShadowTheGdkLayout()
        {
            // Leftover UWP-era folders directly under packageData plus the
            // real GDK tree: reads see both, writes follow the version type.
            Mkdir("minecraftWorlds");
            Mkdir("Users", "920400749827948807", "games", "com.mojang",
                "minecraftWorlds", "world1");

            Assert.Equal(2, InstallationDataPaths.ExistingSubfolders(
                packageData, InstallationDataPaths.WorldsFolderName).Count);
            Assert.Equal(
                Path.Combine(GdkAccountRoot("920400749827948807"), "minecraftWorlds"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.WorldsFolderName, PackageType.GDK));
            Assert.Equal(Path.Combine(packageData, "minecraftWorlds"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.WorldsFolderName, PackageType.UWP));
        }

        [Fact]
        public void LegacyNestedLayoutIsFound()
        {
            string nested = Mkdir("games", "com.mojang", "minecraftWorlds");
            Assert.Contains(Path.GetDirectoryName(nested),
                InstallationDataPaths.FindComMojangFolders(packageData));
        }

        [Fact]
        public void EmptyInstallationFallsBackByPackageType()
        {
            Directory.CreateDirectory(packageData);
            Assert.Empty(InstallationDataPaths.FindRoots(packageData));
            Assert.Equal(Path.Combine(packageData, "minecraftWorlds"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.WorldsFolderName, PackageType.UWP));
            Assert.Equal(Path.Combine(GdkSharedRoot(), "resource_packs"),
                InstallationDataPaths.SubfolderForWrite(packageData,
                    InstallationDataPaths.ResourcePacksFolderName, PackageType.GDK));
        }
    }
}
