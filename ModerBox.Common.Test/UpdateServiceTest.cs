using System;
using ModerBox.Common;

namespace ModerBox.Common.Test {
    [TestClass]
    public class UpdateServiceTest {
        [TestMethod]
        public void ParseManifest_ShouldReadAllFields() {
            var json = "{\"Version\":\"2026.12.197\",\"FileName\":\"ModerBox-2026.12.197-nightly-win-x64-Setup.exe\",\"Sha256\":\"ABC123\",\"Size\":29205728}";

            var manifest = UpdateService.ParseManifest(json);

            Assert.IsNotNull(manifest);
            Assert.AreEqual("2026.12.197", manifest.Version);
            Assert.AreEqual("ModerBox-2026.12.197-nightly-win-x64-Setup.exe", manifest.FileName);
            Assert.AreEqual("ABC123", manifest.Sha256);
            Assert.AreEqual(29205728L, manifest.Size);
        }

        [TestMethod]
        public void ParseManifest_ShouldReturnNull_WhenJsonInvalidOrMissingFields() {
            Assert.IsNull(UpdateService.ParseManifest(null));
            Assert.IsNull(UpdateService.ParseManifest(""));
            Assert.IsNull(UpdateService.ParseManifest("not json"));
            Assert.IsNull(UpdateService.ParseManifest("{\"Version\":\"2026.12.197\"}"));
        }

        [TestMethod]
        public void IsNewerVersion_ShouldCompareThreeAndFourPartVersions() {
            Assert.IsTrue(UpdateService.IsNewerVersion("2026.12.197", new Version(2026, 12, 196, 0)));
            Assert.IsTrue(UpdateService.IsNewerVersion("v2026.12.197", new Version(2026, 12, 196, 0)));
            Assert.IsFalse(UpdateService.IsNewerVersion("2026.12.196", new Version(2026, 12, 196, 0)));
            Assert.IsFalse(UpdateService.IsNewerVersion("2026.12.195", new Version(2026, 12, 196, 0)));
            Assert.IsFalse(UpdateService.IsNewerVersion("invalid", new Version(2026, 12, 196, 0)));
        }

        [TestMethod]
        public void NormalizeChannel_ShouldNormalizeAndValidateChannel() {
            Assert.AreEqual("nightly", UpdateService.NormalizeChannel("Nightly"));
            Assert.AreEqual("nativeaot", UpdateService.NormalizeChannel("nativeaot"));
            Assert.AreEqual("releases.nightly-win-x64.json", UpdateService.GetManifestFileName("nightly"));
            Assert.AreEqual("releases.nativeaot-win-x64.json", UpdateService.GetManifestFileName("nativeaot"));
            Assert.ThrowsException<ArgumentException>(() => UpdateService.NormalizeChannel("unknown"));
        }

        [TestMethod]
        public void IsSafeFileName_ShouldOnlyAllowPlainExeNames() {
            Assert.IsTrue(UpdateService.IsSafeFileName("ModerBox-2026.12.197-nightly-win-x64-Setup.exe"));
            Assert.IsFalse(UpdateService.IsSafeFileName(null));
            Assert.IsFalse(UpdateService.IsSafeFileName("..\\evil.exe"));
            Assert.IsFalse(UpdateService.IsSafeFileName("folder/setup.exe"));
            Assert.IsFalse(UpdateService.IsSafeFileName("setup.zip"));
        }

        [TestMethod]
        public void ReplaceFileNameInUrl_ShouldKeepDirectoryAndEscapeName() {
            var result = UpdateService.ReplaceFileNameInUrl(
                "https://github.com/ModerRAS/ModerBox/releases/download/v2026.12.197-nightly/releases.nightly-win-x64.json",
                "ModerBox-2026.12.197-nightly-win-x64-Setup.exe");

            Assert.AreEqual(
                "https://github.com/ModerRAS/ModerBox/releases/download/v2026.12.197-nightly/ModerBox-2026.12.197-nightly-win-x64-Setup.exe",
                result);
        }

        [TestMethod]
        public void BuildApplyUpdateScript_ShouldUseSilentInstallerAndRestartApp() {
            var script = UpdateService.BuildApplyUpdateScript(
                @"C:\Temp\ModerBoxUpdate\2026.12.197.0\ModerBox-2026.12.197-nightly-win-x64-Setup.exe",
                @"C:\Users\user\AppData\Local\Programs\ModerBox",
                @"C:\Users\user\AppData\Local\Programs\ModerBox\ModerBox.exe");

            StringAssert.Contains(script, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS");
            StringAssert.Contains(script, "/DIR=\"C:\\Users\\user\\AppData\\Local\\Programs\\ModerBox\"");
            StringAssert.Contains(script, "start \"\" \"C:\\Users\\user\\AppData\\Local\\Programs\\ModerBox\\ModerBox.exe\"");
            StringAssert.Contains(script, "ping -n 2");
        }
    }
}
