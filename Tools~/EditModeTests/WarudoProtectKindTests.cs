using System.IO;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using OnAirDeck.UnityManager.WarudoProtect;

namespace OnAirDeck.UnityManager.EditModeTests
{
    /// <summary>
    /// Owner report 2026-12-07: a character built by MingToon's build tool (staged in Library/out/&lt;id&gt;, not in a Characters
    /// folder) got "Unknown kind" and no .srlock. The kind now also comes from the built file's own asset list; a choice made
    /// in the protection window still wins, and a file that says nothing still stays unknown.
    /// </summary>
    public class WarudoProtectKindTests
    {
        private string dir;

        [SetUp]
        public void SetUp()
        {
            dir = Path.Combine(Path.GetTempPath(), "wpk-" + System.Guid.NewGuid().ToString("N"), "out", "abc123");
            Directory.CreateDirectory(dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(dir)), true); } catch { }
        }

        // A real .warudo is a zip behind a 12-byte "UMOD" header; header = false writes a plain zip.
        private string Build(string name, string shared, string scene, bool header = true)
        {
            string path = Path.Combine(dir, name + ".warudo");
            using (var mem = new MemoryStream())
            {
                using (var zip = new ZipArchive(mem, ZipArchiveMode.Create, true))
                {
                    Add(zip, "modinfo.dat", "2.9.0");
                    if (shared != null) Add(zip, "sharedassets.meta", shared);
                    if (scene != null) Add(zip, "sceneassets.meta", scene);
                }
                using (var file = File.Create(path))
                {
                    if (header)
                    {
                        byte[] head = { (byte)'U', (byte)'M', (byte)'O', (byte)'D', 1, 2, 3, 4, 5, 6, 7, 8 };
                        file.Write(head, 0, head.Length);
                    }
                    mem.WriteTo(file);
                }
            }
            return path;
        }

        private static void Add(ZipArchive zip, string name, string text)
        {
            using (var s = zip.CreateEntry(name).Open())
            {
                byte[] b = Encoding.UTF8.GetBytes(text);
                s.Write(b, 0, b.Length);
            }
        }

        [Test]
        public void StagedCharacterBuildResolvesToCharacter()
        {
            string f = Build("x_MingToon_12-07", "Assets/_MingToon_WarudoBuild_aaac799e#Assets/_MingToon_WarudoBuild_aaac799e/Character.prefab&Assets/x/Body.asset", null);
            var entry = new WarudoProtectEntry { mod_name = "x_MingToon_12-07", kind = "auto" };
            Assert.AreEqual("character", WarudoProtectSettings.ResolveKind(entry, f));
        }

        [Test]
        public void PlainZipWithoutHeaderIsReadToo()
        {
            Assert.AreEqual("character", WarudoProtectSettings.ResolveKind(null, Build("h", "Assets/h/Character.prefab", null, false)));
        }

        [Test]
        public void PropAndEnvironmentAreTold()
        {
            Assert.AreEqual("prop", WarudoProtectSettings.ResolveKind(null, Build("p", "Assets/p/Prop.prefab", null)));
            Assert.AreEqual("environment", WarudoProtectSettings.ResolveKind(null, Build("e", "Assets/e/Prefabs/Character.prefab", "Assets/e/Scenes/Environment.unity")));
        }

        [Test]
        public void FolderAndExplicitKindStayAhead()
        {
            string f = Build("c", "Assets/c/Character.prefab", null);
            Assert.AreEqual("prop", WarudoProtectSettings.ResolveKind(new WarudoProtectEntry { kind = "prop" }, f));
            string props = Path.Combine(Path.GetDirectoryName(dir), "Props");
            Directory.CreateDirectory(props);
            string inProps = Path.Combine(props, "c.warudo");
            File.Copy(f, inProps);
            Assert.AreEqual("prop", WarudoProtectSettings.ResolveKind(new WarudoProtectEntry { kind = "auto" }, inProps));
        }

        [Test]
        public void FileThatSaysNothingOrTwoThingsStaysUnknown()
        {
            Assert.IsNull(WarudoProtectSettings.ResolveKind(null, Build("n", "Assets/n/Body.asset", null)));
            Assert.IsNull(WarudoProtectSettings.ResolveKind(null, Build("b", "Assets/b/Character.prefab Assets/b/Prop.prefab", null)));
            string notZip = Path.Combine(dir, "z.warudo");
            File.WriteAllText(notZip, "not a zip");
            Assert.IsNull(WarudoProtectSettings.ResolveKind(null, notZip));
            Assert.IsNull(WarudoProtectSettings.ResolveKind(null, Path.Combine(dir, "missing.warudo")));
        }
    }
}
