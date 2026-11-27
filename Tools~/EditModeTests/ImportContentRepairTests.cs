using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;

namespace OnAirDeck.UnityManager.EditModeTests
{
    /// <summary>
    /// A .unitypackage update whose file has the same write time as the installed one but other bytes (two builds packed with one fixed
    /// time): Unity leaves the old file alone, so the queue writes the package's content itself. Runs on a throwaway project folder and a
    /// package made on the spot.
    /// </summary>
    public class ImportContentRepairTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "odm-icr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "Assets", "T"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        private static void Header(Stream tar, string name, int size)
        {
            var header = new byte[512];
            Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
            Encoding.ASCII.GetBytes(Convert.ToString(size, 8).PadLeft(11, '0') + "\0").CopyTo(header, 124);
            header[156] = (byte)'0';
            tar.Write(header, 0, 512);
        }

        private string Package(params string[] guidPathContent)
        {
            var path = Path.Combine(_root, "p-" + Guid.NewGuid().ToString("N") + ".unitypackage");
            using (var file = File.Create(path))
            using (var gz = new GZipStream(file, CompressionMode.Compress))
            {
                foreach (var entry in guidPathContent)
                {
                    var parts = entry.Split('|');
                    foreach (var pair in new[] { new[] { "pathname", parts[1] }, new[] { "asset", parts[2] } })
                    {
                        var data = Encoding.UTF8.GetBytes(pair[1]);
                        Header(gz, parts[0] + "/" + pair[0], data.Length);
                        gz.Write(data, 0, data.Length);
                        var pad = (512 - data.Length % 512) % 512;
                        gz.Write(new byte[pad], 0, pad);
                    }
                }
                gz.Write(new byte[1024], 0, 1024);
            }
            return path;
        }

        private string Put(string rel, string content, DateTime time)
        {
            var full = Path.Combine(_root, rel);
            File.WriteAllText(full, content);
            File.SetLastWriteTimeUtc(full, time);
            return full;
        }

        [Test]
        public void ADifferentFileWithAnUnchangedTime_GetsThePackagesContent_AndANewTime()
        {
            var t0 = new DateTime(2026, 11, 13, 6, 0, 0, DateTimeKind.Utc);
            var stale = Put("Assets/T/Tool.dll", "old build", t0);
            var package = Package("aaaa|Assets/T/Tool.dll|new build");

            var written = UnityPackageArchive.WriteMismatchedContent(package, _root, new[] { "Assets/T/Tool.dll" });

            CollectionAssert.AreEqual(new[] { "Assets/T/Tool.dll" }, written);
            Assert.AreEqual("new build", File.ReadAllText(stale));
            Assert.Greater(File.GetLastWriteTimeUtc(stale), t0, "the import that follows must see a changed file");
        }

        [Test]
        public void AFileAlreadyHoldingThePackagesContent_IsNotTouched()
        {
            var t0 = new DateTime(2026, 11, 13, 6, 0, 0, DateTimeKind.Utc);
            var same = Put("Assets/T/Same.dll", "same bytes", t0);
            var package = Package("aaaa|Assets/T/Same.dll|same bytes");

            var written = UnityPackageArchive.WriteMismatchedContent(package, _root, new[] { "Assets/T/Same.dll" });

            Assert.IsEmpty(written);
            Assert.AreEqual(t0, File.GetLastWriteTimeUtc(same));
        }

        [Test]
        public void OnlyTheCandidatePaths_AndOnlyFilesThatExist_AreWritten()
        {
            var t0 = new DateTime(2026, 11, 13, 6, 0, 0, DateTimeKind.Utc);
            var kept = Put("Assets/T/NotCandidate.dll", "user copy", t0);
            var package = Package("aaaa|Assets/T/NotCandidate.dll|packaged", "bbbb|Assets/T/Missing.dll|packaged", "cccc|../Assets/T/Escape.dll|packaged");

            var written = UnityPackageArchive.WriteMismatchedContent(package, _root, new[] { "Assets/T/Missing.dll", "../Assets/T/Escape.dll" });

            Assert.IsEmpty(written);
            Assert.AreEqual("user copy", File.ReadAllText(kept));
            Assert.IsFalse(File.Exists(Path.Combine(_root, "Assets/T/Missing.dll")), "a file Unity did not create is not this repair's job");
        }

        [Test]
        public void AMalformedPackage_WritesNothing()
        {
            var bad = Path.Combine(_root, "bad.unitypackage");
            File.WriteAllText(bad, "not a gzip");
            Put("Assets/T/Tool.dll", "old build", DateTime.UtcNow);
            Assert.IsEmpty(UnityPackageArchive.WriteMismatchedContent(bad, _root, new[] { "Assets/T/Tool.dll" }));
        }
    }
}
