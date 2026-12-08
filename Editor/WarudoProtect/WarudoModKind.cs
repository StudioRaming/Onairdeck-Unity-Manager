using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace OnAirDeck.UnityManager.WarudoProtect
{
    /// <summary>
    /// Tells what a built .warudo is (prop, environment or character) from the file itself, so a mod built by any tool into
    /// any folder (MingToon's build tool stages it in Library/out/&lt;id&gt; before moving it) is protected without a choice.
    /// WARUDO's mod tool names the root asset by kind: Character.prefab, Prop.prefab, or a scene Environment.unity (scene
    /// mods also carry sceneassets.meta). The names sit as plain text in the archive's sharedassets.meta / sceneassets.meta.
    /// A .warudo is a zip behind a short "UMOD" header, so offsets inside it are shifted by that header's length.
    /// Returns null when the file says nothing or says two things: the caller then asks the user as before.
    /// </summary>
    internal static class WarudoModKind
    {
        public static string Infer(string builtFile)
        {
            try
            {
                if (string.IsNullOrEmpty(builtFile) || !File.Exists(builtFile)) return null;
                using (var file = new FileStream(builtFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long prefix = ZipPrefixLength(file);
                    if (prefix < 0) return null;
                    using (var shifted = new ShiftedStream(file, prefix))
                    using (var zip = new ZipArchive(shifted, ZipArchiveMode.Read))
                    {
                        return FromMeta(Read(zip, "sharedassets.meta"), Read(zip, "sceneassets.meta"));
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The kind from the two meta files' bytes (either may be null).</summary>
        public static string FromMeta(byte[] sharedMeta, byte[] sceneMeta)
        {
            // A scene mod is an environment, whatever prefabs it carries.
            if (sceneMeta != null && Contains(sceneMeta, "/Environment.unity")) return "environment";
            bool character = Contains(sharedMeta, "/Character.prefab");
            bool prop = Contains(sharedMeta, "/Prop.prefab");
            if (character == prop) return null;
            return character ? "character" : "prop";
        }

        /// <summary>Bytes in front of the zip data (0 for a plain zip), from the end-of-central-directory record; -1 if there is none.</summary>
        internal static long ZipPrefixLength(Stream s)
        {
            const int EocdSize = 22;
            if (s.Length < EocdSize) return -1;
            var buf = new byte[EocdSize];
            s.Seek(-EocdSize, SeekOrigin.End);
            if (ReadFully(s, buf, EocdSize) != EocdSize) return -1;
            // No archive comment is written by the mod tool; a comment would move the record, so only the plain case counts.
            if (buf[0] != 0x50 || buf[1] != 0x4B || buf[2] != 0x05 || buf[3] != 0x06) return -1;
            long cdSize = BitConverter.ToUInt32(buf, 12);
            long cdOffset = BitConverter.ToUInt32(buf, 16);
            long prefix = s.Length - EocdSize - cdSize - cdOffset;
            s.Seek(0, SeekOrigin.Begin);
            return prefix >= 0 ? prefix : -1;
        }

        private static int ReadFully(Stream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) break;
                got += n;
            }
            return got;
        }

        private static byte[] Read(ZipArchive zip, string name)
        {
            ZipArchiveEntry entry = zip.GetEntry(name);
            if (entry == null) return null;
            using (var s = entry.Open())
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        private static bool Contains(byte[] data, string text)
        {
            if (data == null) return false;
            byte[] needle = Encoding.UTF8.GetBytes(text);
            for (int i = 0; i + needle.Length <= data.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && data[i + j] == needle[j]) j++;
                if (j == needle.Length) return true;
            }
            return false;
        }

        /// <summary>Read-only view of a stream without its first <c>offset</c> bytes.</summary>
        private sealed class ShiftedStream : Stream
        {
            private readonly Stream inner;
            private readonly long offset;

            public ShiftedStream(Stream inner, long offset)
            {
                this.inner = inner;
                this.offset = offset;
                inner.Seek(offset, SeekOrigin.Begin);
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return true; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return inner.Length - offset; } }
            public override long Position
            {
                get { return inner.Position - offset; }
                set { inner.Position = value + offset; }
            }
            public override void Flush() { }
            public override int Read(byte[] buffer, int start, int count) { return inner.Read(buffer, start, count); }
            public override long Seek(long target, SeekOrigin origin)
            {
                switch (origin)
                {
                    case SeekOrigin.Begin: return inner.Seek(target + offset, SeekOrigin.Begin) - offset;
                    case SeekOrigin.Current: return inner.Seek(target, SeekOrigin.Current) - offset;
                    default: return inner.Seek(target, SeekOrigin.End) - offset;
                }
            }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int start, int count) { throw new NotSupportedException(); }
            protected override void Dispose(bool disposing) { /* the caller owns the inner stream */ }
        }
    }
}
