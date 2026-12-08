using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using OnAirDeck.UnityManager.WarudoProtect;
using UnityEngine;

namespace OnAirDeck.UnityManager.EditModeTests
{
    /// <summary>
    /// Owner decision 2026-12-08: protection is opt-in. A build by someone who never asked for it writes no .srlock, registers
    /// nothing and logs nothing. Once switched on (per mod or "protect the new mods I build") it locks as before.
    /// </summary>
    public class WarudoProtectOptInTests
    {
        private string root;
        private string outDir;
        private readonly List<string> logs = new List<string>();

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "wpo-" + System.Guid.NewGuid().ToString("N"));
            outDir = Path.Combine(root, "out", "stage1");
            Directory.CreateDirectory(outDir);
            WarudoProtectSettings.FilePathOverride = Path.Combine(root, "AtelierWarudoProtect.json");
            WarudoProtectRunner.ResetSession();
            logs.Clear();
            Application.logMessageReceived += OnLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            WarudoProtectSettings.FilePathOverride = null;
            WarudoProtectRunner.ResetSession();
            try { Directory.Delete(root, true); } catch { }
        }

        private void OnLog(string condition, string stack, LogType type) { logs.Add(type + ": " + condition); }

        // A .warudo is a zip behind a 12-byte header; shared holds the asset list the kind is read from.
        private string Build(string name, string shared)
        {
            string path = Path.Combine(outDir, name + ".warudo");
            using (var mem = new MemoryStream())
            {
                using (var zip = new ZipArchive(mem, ZipArchiveMode.Create, true))
                using (var s = zip.CreateEntry("sharedassets.meta").Open())
                {
                    byte[] b = Encoding.UTF8.GetBytes(shared);
                    s.Write(b, 0, b.Length);
                }
                using (var file = File.Create(path))
                {
                    byte[] head = { (byte)'U', (byte)'M', (byte)'O', (byte)'D', 1, 2, 3, 4, 5, 6, 7, 8 };
                    file.Write(head, 0, head.Length);
                    mem.WriteTo(file);
                }
            }
            return path;
        }

        private static string Srlock(string built) { return Path.ChangeExtension(built, SrLockWriter.Extension); }

        [Test]
        public void DefaultProjectBuildWritesNothingAndLogsNothing()
        {
            string f = Build("m1", "Assets/m1/Character.prefab");
            WarudoProtectRunner.OnModBuilt(f);
            Assert.IsFalse(File.Exists(Srlock(f)));
            Assert.IsEmpty(WarudoProtectSettings.Load().entries, "no entry is registered by a plain build");
            Assert.IsEmpty(logs);
        }

        [Test]
        public void ProjectSwitchOnLocksANewModAndRegistersItAsChosen()
        {
            WarudoProtectSettings.Save(new WarudoProtectSettingsData { protect_new_builds = true });
            string f = Build("m2", "Assets/m2/Character.prefab");
            WarudoProtectRunner.OnModBuilt(f);
            Assert.IsTrue(File.Exists(Srlock(f)));
            var e = WarudoProtectSettings.Find(WarudoProtectSettings.Load(), "m2");
            Assert.IsTrue(e.enabled && e.user_set);
        }

        [Test]
        public void ModTurnedOnByHandLocksWithoutTheProjectSwitch()
        {
            var data = new WarudoProtectSettingsData();
            data.entries.Add(new WarudoProtectEntry { mod_name = "m3", enabled = true, kind = "auto", title = "m3", user_set = true });
            WarudoProtectSettings.Save(data);
            string f = Build("m3", "Assets/m3/Character.prefab");
            WarudoProtectRunner.OnModBuilt(f);
            Assert.IsTrue(File.Exists(Srlock(f)));
        }

        [Test]
        public void LegacyAutoRegisteredEntryIsQuiet()
        {
            // What the hook wrote before opt-in: enabled, kind auto, title = mod name, no user_set.
            var data = new WarudoProtectSettingsData();
            data.entries.Add(new WarudoProtectEntry { mod_name = "m4", enabled = true, kind = "auto", title = "m4" });
            WarudoProtectSettings.Save(data);
            string f = Build("m4", "Assets/m4/Character.prefab");
            WarudoProtectRunner.OnModBuilt(f);
            Assert.IsFalse(File.Exists(Srlock(f)));
            Assert.IsEmpty(logs);
        }

        [Test]
        public void LegacyEntrySetByHandKeepsWorking()
        {
            var data = new WarudoProtectSettingsData();
            data.entries.Add(new WarudoProtectEntry { mod_name = "m5", enabled = true, kind = "character", title = "m5" });
            data.entries.Add(new WarudoProtectEntry { mod_name = "m6", enabled = true, kind = "auto", title = "Shop name" });
            WarudoProtectSettings.Save(data);
            string f5 = Build("m5", "Assets/m5/Body.asset");
            string f6 = Build("m6", "Assets/m6/Character.prefab");
            WarudoProtectRunner.OnModBuilt(f5);
            WarudoProtectRunner.OnModBuilt(f6);
            Assert.IsTrue(File.Exists(Srlock(f5)), "explicit kind");
            Assert.IsTrue(File.Exists(Srlock(f6)), "own display name");
        }

        [Test]
        public void SwitchedOffEntryStaysOffEvenWhenChosen()
        {
            var data = new WarudoProtectSettingsData { protect_new_builds = true };
            data.entries.Add(new WarudoProtectEntry { mod_name = "m7", enabled = false, kind = "character", title = "m7", user_set = true });
            WarudoProtectSettings.Save(data);
            string f = Build("m7", "Assets/m7/Character.prefab");
            WarudoProtectRunner.OnModBuilt(f);
            Assert.IsFalse(File.Exists(Srlock(f)));
        }

        [Test]
        public void ChosenModWithUnknownKindWarnsOncePerSessionNeverErrors()
        {
            var data = new WarudoProtectSettingsData();
            data.entries.Add(new WarudoProtectEntry { mod_name = "m8", enabled = true, kind = "auto", title = "m8", user_set = true });
            WarudoProtectSettings.Save(data);
            string f = Build("m8", "Assets/m8/Body.asset");
            WarudoProtectRunner.OnModBuilt(f);
            File.SetLastWriteTimeUtc(f, File.GetLastWriteTimeUtc(f).AddSeconds(5)); // a second build of the same mod
            WarudoProtectRunner.OnModBuilt(f);
            Assert.IsFalse(File.Exists(Srlock(f)));
            Assert.AreEqual(1, logs.Count, string.Join("\n", logs.ToArray()));
            StringAssert.StartsWith("Warning:", logs[0]);
        }

        [Test]
        public void PersonLockingAFileByHandStillGetsTheError()
        {
            string f = Build("m9", "Assets/m9/Body.asset");
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("m9"));
            WarudoProtectRunner.Lock(f, new WarudoProtectEntry { mod_name = "m9", enabled = true, kind = "auto", user_set = true }, false);
            Assert.AreEqual(1, logs.Count);
            StringAssert.StartsWith("Error:", logs[0]);
        }
    }
}
