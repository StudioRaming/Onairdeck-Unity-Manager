using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using NUnit.Framework;

namespace OnAirDeck.UnityManager.EditModeTests
{
    /// <summary>
    /// Decisions behind the same-assembly-name guard. They run on a throwaway project folder
    /// and zips made on the spot, so nothing here touches the open project.
    /// </summary>
    public class PluginUpdateRestartTests
    {
        private const string Pkg = "com.example.sample";
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "odm-pur-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "Packages"));
            Directory.CreateDirectory(Path.Combine(_root, "Assets"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        private string Zip(string name, params string[] entries)
        {
            var path = Path.Combine(_root, name + ".zip");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var entry in entries)
                {
                    var parts = entry.Split(new[] { '=' }, 2);
                    var e = archive.CreateEntry(parts[0]);
                    using (var w = new StreamWriter(e.Open())) w.Write(parts.Length > 1 ? parts[1] : "x");
                }
            }
            return path;
        }

        private static List<InstallItem> Item(string version, string zip)
        {
            return new List<InstallItem> { new InstallItem { Name = Pkg, Version = version, ZipPath = zip } };
        }

        [Test]
        public void Guard_Refuses_WhenAssetsHoldsAnAsmdefWithTheSameAssemblyName()
        {
            var old = Path.Combine(_root, "Assets", "StudioRaming", "Sample");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "Sample.Editor.asmdef"), "{ \"name\": \"Sample.Editor\" }");
            var items = Item("1.0.1", Zip("a", "Editor/Sample.Editor.asmdef={ \"name\": \"Sample.Editor\" }"));
            var ex = Assert.Throws<PackageInstallException>(() => AssemblyNameCollisions.ThrowIfAny(_root, items));
            StringAssert.Contains("Assets/StudioRaming/Sample/Sample.Editor.asmdef", ex.Message);
        }

        [Test]
        public void Guard_Refuses_WhenAssetsHoldsADllWithTheSameName()
        {
            var old = Path.Combine(_root, "Assets", "Plugins");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "Sample.Editor.dll"), "x");
            var items = Item("1.0.1", Zip("a", "Editor/Plugins/Sample.Editor.dll"));
            Assert.Throws<PackageInstallException>(() => AssemblyNameCollisions.ThrowIfAny(_root, items));
        }

        [Test]
        public void Guard_Passes_WhenAssetsHasOnlyOtherAssemblyNames()
        {
            var old = Path.Combine(_root, "Assets", "Game");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "Game.asmdef"), "{ \"name\": \"Game\" }");
            var items = Item("1.0.1", Zip("a", "Editor/Sample.Editor.asmdef={ \"name\": \"Sample.Editor\" }"));
            Assert.DoesNotThrow(() => AssemblyNameCollisions.ThrowIfAny(_root, items));
        }

        [Test]
        public void Guard_IgnoresFoldersUnityIgnores()
        {
            var hidden = Path.Combine(_root, "Assets", "Old~");
            Directory.CreateDirectory(hidden);
            File.WriteAllText(Path.Combine(hidden, "Sample.Editor.asmdef"), "{ \"name\": \"Sample.Editor\" }");
            var items = Item("1.0.1", Zip("a", "Editor/Sample.Editor.asmdef={ \"name\": \"Sample.Editor\" }"));
            Assert.DoesNotThrow(() => AssemblyNameCollisions.ThrowIfAny(_root, items));
        }

        [Test]
        public void Refusal_ExistsInAllThreeLanguages_AndNamesTheFolder()
        {
            for (var language = 0; language <= 2; language++)
            {
                var text = AssemblyNameCollisions.Refusal(language, Pkg, "Assets/X/Y.asmdef");
                StringAssert.Contains("Assets/X/Y.asmdef", text);
                StringAssert.Contains(Pkg, text);
            }
            Assert.AreNotEqual(AssemblyNameCollisions.Refusal(0, Pkg, "p"), AssemblyNameCollisions.Refusal(1, Pkg, "p"));
            Assert.AreNotEqual(AssemblyNameCollisions.Refusal(2, Pkg, "p"), AssemblyNameCollisions.Refusal(1, Pkg, "p"));
        }
    }
}
