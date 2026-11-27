using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace OnAirDeck.UnityManager
{
    /// <summary>How the import queue settles a head a script reload cut off (<see cref="UnityPackageArchive.SettleAfterReload"/>).</summary>
    internal enum ImportSettle
    {
        Imported,
        Failed
    }

    /// <summary>One asset of a .unitypackage: its project path (forward slashes), whether it is a folder, and its GUID (the archive folder name, which the import writes into the .meta).</summary>
    internal sealed class PackageAsset
    {
        public string Path = "";
        public bool IsFolder;
        public string Guid = "";
    }

    /// <summary>
    /// Reads a .unitypackage without Unity: a tar.gz where &lt;guid&gt;/pathname holds the asset path and &lt;guid&gt;/asset the
    /// content. No UnityEngine, headless-checked.
    /// </summary>
    internal static class UnityPackageArchive
    {
        private const int MaxPathNameBytes = 4096;
        private const int MaxMetaBytes = 64 * 1024;
        private static readonly System.Text.RegularExpressions.Regex FolderMeta =
            new System.Text.RegularExpressions.Regex(@"^folderAsset:\s*yes\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);

        /// <summary>
        /// Walks the regular-file entries in archive order. <paramref name="want"/> gets the guid, the part after it ("pathname",
        /// "asset", "asset.meta", ...) and the size; it must bound the size of what it accepts. Accepted entries are read whole and
        /// passed to <paramref name="read"/>, the rest are skipped. False for a bad size field or a short entry.
        /// </summary>
        public static bool Walk(string unityPackagePath, Func<string, string, long, bool> want, Action<string, string, byte[]> read)
        {
            using (var file = File.OpenRead(unityPackagePath))
            using (var gz = new GZipStream(file, CompressionMode.Decompress))
            {
                var header = new byte[512];
                while (ReadFully(gz, header, 512) == 512)
                {
                    var allZero = true;
                    for (var i = 0; i < 512; i++) if (header[i] != 0) { allZero = false; break; }
                    if (allZero) break;
                    var name = Encoding.UTF8.GetString(header, 0, 100).TrimEnd('\0').Replace('\\', '/');
                    if (name.StartsWith("./", StringComparison.Ordinal)) name = name.Substring(2);
                    long size = 0;
                    foreach (var ch in Encoding.ASCII.GetString(header, 124, 12).Trim('\0', ' '))
                    {
                        if (ch < '0' || ch > '7') { size = -1; break; }
                        size = size * 8 + (ch - '0');
                    }
                    if (size < 0) return false;
                    var typeFlag = (char)header[156];
                    var padded = (size + 511) / 512 * 512;
                    var slash = name.IndexOf('/');
                    var guid = slash < 0 ? "" : name.Substring(0, slash);
                    var leaf = slash < 0 ? "" : name.Substring(slash + 1);
                    if ((typeFlag == '0' || typeFlag == '\0') && want(guid, leaf, size))
                    {
                        var data = new byte[padded];
                        if (ReadFully(gz, data, (int)padded) != padded) return false;
                        var content = new byte[size];
                        Array.Copy(data, content, (int)size);
                        read(guid, leaf, content);
                    }
                    else
                    {
                        Skip(gz, padded);
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Every asset of the package in archive order, with whether it is a folder (its asset.meta says <c>folderAsset: yes</c>).
        /// Null for a malformed archive.
        /// </summary>
        public static List<PackageAsset> Assets(string unityPackagePath)
        {
            var order = new List<string>();
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            var folders = new HashSet<string>(StringComparer.Ordinal);
            var ok = Walk(unityPackagePath,
                (guid, leaf, size) => (leaf == "pathname" && size <= MaxPathNameBytes) || (leaf == "asset.meta" && size <= MaxMetaBytes),
                (guid, leaf, content) =>
                {
                    if (leaf == "pathname")
                    {
                        if (!paths.ContainsKey(guid)) order.Add(guid);
                        paths[guid] = PathNameOf(content);
                    }
                    else if (FolderMeta.IsMatch(Encoding.UTF8.GetString(content))) folders.Add(guid);
                });
            if (!ok) return null;
            var assets = new List<PackageAsset>();
            foreach (var guid in order) assets.Add(new PackageAsset { Path = paths[guid], IsFolder = folders.Contains(guid), Guid = guid });
            return assets;
        }

        /// <summary>
        /// GUID to the SHA-256 (lowercase hex) of its &lt;guid&gt;/asset entry: what the import writes at the asset's path, read as a
        /// stream (assets can be large). Null for a malformed archive.
        /// </summary>
        public static Dictionary<string, string> AssetSha256(string unityPackagePath)
        {
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var file = File.OpenRead(unityPackagePath))
            using (var gz = new GZipStream(file, CompressionMode.Decompress))
            {
                var header = new byte[512];
                var buffer = new byte[65536];
                while (ReadFully(gz, header, 512) == 512)
                {
                    var allZero = true;
                    for (var i = 0; i < 512; i++) if (header[i] != 0) { allZero = false; break; }
                    if (allZero) break;
                    var name = Encoding.UTF8.GetString(header, 0, 100).TrimEnd('\0').Replace('\\', '/');
                    if (name.StartsWith("./", StringComparison.Ordinal)) name = name.Substring(2);
                    long size = 0;
                    foreach (var ch in Encoding.ASCII.GetString(header, 124, 12).Trim('\0', ' '))
                    {
                        if (ch < '0' || ch > '7') { size = -1; break; }
                        size = size * 8 + (ch - '0');
                    }
                    if (size < 0) return null;
                    var typeFlag = (char)header[156];
                    var padded = (size + 511) / 512 * 512;
                    var slash = name.IndexOf('/');
                    if ((typeFlag == '0' || typeFlag == '\0') && slash > 0 && name.Substring(slash + 1) == "asset")
                    {
                        using (var sha = SHA256.Create())
                        {
                            var left = size;
                            while (left > 0)
                            {
                                var read = gz.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                                if (read <= 0) return null;
                                sha.TransformBlock(buffer, 0, read, null, 0);
                                left -= read;
                            }
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            var sb = new StringBuilder(64);
                            foreach (var b in sha.Hash) sb.Append(b.ToString("x2"));
                            hashes[name.Substring(0, slash)] = sb.ToString();
                        }
                        Skip(gz, padded - size);
                    }
                    else Skip(gz, padded);
                }
            }
            return hashes;
        }

        /// <summary>The asset path a &lt;guid&gt;/pathname entry holds: its first line, trimmed, with forward slashes.</summary>
        public static string PathNameOf(byte[] content)
        {
            return Encoding.UTF8.GetString(content).Split('\n')[0].Trim().Replace('\\', '/');
        }

        /// <summary>
        /// True when every file asset of the package is in the project with a .meta that carries the package's GUID for it (folders are
        /// not checked). Used after a script reload cut an import off before its completion callback (G4 retest D2): anything less,
        /// an unreadable package or an empty list, is not proof of an import.
        /// </summary>
        public static bool ImportedOnDisk(string projectRoot, IList<PackageAsset> assets)
        {
            return ImportedOnDisk(projectRoot, assets, null);
        }

        /// <param name="sha256ByGuid">The package's content hashes (<see cref="AssetSha256"/>): when given, each file must also hold that
        /// content, so the previous version's files at the same paths with the same GUIDs are not taken for the update (review R2).</param>
        public static bool ImportedOnDisk(string projectRoot, IList<PackageAsset> assets, IDictionary<string, string> sha256ByGuid)
        {
            if (assets == null) return false;
            var files = 0;
            foreach (var asset in assets)
            {
                if (asset == null || asset.IsFolder) continue;
                var path = PathSafety.SafeRelativePath(asset.Path);
                if (path == null || string.IsNullOrEmpty(asset.Guid)) return false;
                var full = Path.Combine(projectRoot, path);
                if (!File.Exists(full) || !File.Exists(full + ".meta")) return false;
                if (!string.Equals(MetaGuid(full + ".meta"), asset.Guid, StringComparison.OrdinalIgnoreCase)) return false;
                string expected;
                if (sha256ByGuid != null && sha256ByGuid.TryGetValue(asset.Guid, out expected) && !string.Equals(FileSha256(full), expected, StringComparison.OrdinalIgnoreCase))
                    return false;
                files++;
            }
            return files > 0;
        }

        /// <summary>
        /// What the import queue does with a head a script reload cut off: imported when the package is on disk, else failed, so the
        /// person can retry. Only a safety net since the queue holds reloads during an import (<see cref="ImportReloadHold"/>): the
        /// editor restarted or Unity forced a reload. It never waits for an import window (review r2 R6: a window that is gone would
        /// stop every later import of the session); <paramref name="interactive"/> no longer changes the answer.
        /// </summary>
        public static ImportSettle SettleAfterReload(bool onDisk, bool interactive)
        {
            return onDisk ? ImportSettle.Imported : ImportSettle.Failed;
        }

        private static string FileSha256(string path)
        {
            try
            {
                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(path))
                    return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>The "guid:" value of a .meta file, or "".</summary>
        private static string MetaGuid(string metaPath)
        {
            try
            {
                foreach (var line in File.ReadAllLines(metaPath))
                {
                    var t = line.Trim();
                    if (t.StartsWith("guid:", StringComparison.Ordinal)) return t.Substring(5).Trim();
                }
            }
            catch (Exception)
            {
            }
            return "";
        }

        /// <summary>
        /// Asset path to last write time (UTC) of the given package paths that already exist as files under
        /// <paramref name="projectRoot"/>. Only clean relative Assets/ and Packages/ paths count.
        /// </summary>
        public static Dictionary<string, DateTime> ExistingFileTimes(string projectRoot, IEnumerable<string> assetPaths)
        {
            var times = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in assetPaths)
            {
                var path = PathSafety.SafeRelativePath(raw);
                if (path == null || !(path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal))) continue;
                var full = Path.Combine(projectRoot, path);
                if (File.Exists(full)) times[path] = File.GetLastWriteTimeUtc(full);
            }
            return times;
        }

        /// <summary>The paths of <paramref name="before"/> that still exist with the recorded write time.</summary>
        public static List<string> UnchangedSince(string projectRoot, IDictionary<string, DateTime> before)
        {
            var same = new List<string>();
            foreach (var pair in before)
            {
                var full = Path.Combine(projectRoot, pair.Key);
                if (File.Exists(full) && File.GetLastWriteTimeUtc(full) == pair.Value) same.Add(pair.Key);
            }
            return same;
        }

        /// <summary>The largest asset <see cref="WriteMismatchedContent"/> writes itself (read whole into memory).</summary>
        public const long MaxRepairBytes = 256L * 1024 * 1024;

        /// <summary>
        /// Writes the package's own content over files that an import left alone. Unity keeps a package's file times and treats an
        /// overwritten file with an unchanged time as unchanged: two builds packed with the same fixed time but different bytes (a
        /// DLL rebuilt on the same day, a hotfix repack) then leave the previous build on disk and loaded. Of
        /// <paramref name="candidatePaths"/> (the package's files that exist with the time they had before the import) every file
        /// whose SHA-256 differs from the package's is rewritten from the archive and gets the current write time, so the import
        /// that follows sees a changed file. Returns the project paths written; empty for a malformed archive.
        /// </summary>
        public static List<string> WriteMismatchedContent(string unityPackagePath, string projectRoot, IEnumerable<string> candidatePaths)
        {
            var written = new List<string>();
            List<PackageAsset> assets;
            Dictionary<string, string> hashes;
            try
            {
                assets = Assets(unityPackagePath);
                hashes = AssetSha256(unityPackagePath);
            }
            catch (Exception e)
            {
                if (e is InvalidDataException || e is IOException || e is EndOfStreamException) return written;
                throw;
            }
            if (assets == null || hashes == null) return written;
            var candidates = new HashSet<string>(candidatePaths, StringComparer.OrdinalIgnoreCase);
            var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var asset in assets)
            {
                if (asset == null || asset.IsFolder || string.IsNullOrEmpty(asset.Guid)) continue;
                var path = PathSafety.SafeRelativePath(asset.Path);
                string expected;
                if (path == null || !candidates.Contains(path) || !hashes.TryGetValue(asset.Guid, out expected)) continue;
                var full = Path.Combine(projectRoot, path);
                if (!File.Exists(full) || string.Equals(FileSha256(full), expected, StringComparison.OrdinalIgnoreCase)) continue;
                wanted[asset.Guid] = path;
            }
            if (wanted.Count == 0) return written;
            Walk(unityPackagePath,
                (guid, leaf, size) => leaf == "asset" && wanted.ContainsKey(guid) && size <= MaxRepairBytes,
                (guid, leaf, content) =>
                {
                    var full = Path.Combine(projectRoot, wanted[guid]);
                    File.WriteAllBytes(full, content);
                    File.SetLastWriteTimeUtc(full, DateTime.UtcNow);
                    written.Add(wanted[guid]);
                });
            return written;
        }

        private static int ReadFully(Stream stream, byte[] buffer, int count)
        {
            var total = 0;
            while (total < count)
            {
                var read = stream.Read(buffer, total, count - total);
                if (read <= 0) break;
                total += read;
            }
            return total;
        }

        private static void Skip(Stream stream, long count)
        {
            var buffer = new byte[16384];
            while (count > 0)
            {
                var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
                if (read <= 0) throw new EndOfStreamException();
                count -= read;
            }
        }
    }
}
