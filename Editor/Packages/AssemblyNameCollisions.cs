using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace OnAirDeck.UnityManager
{
    /// <summary>
    /// A copy of a package under Assets/ that has the same assembly name as the package being installed into Packages/ stops the editor
    /// ("Assembly with name ... already exists"), even when its files carry other GUIDs than the incoming ones. The install is refused
    /// before any file moves.
    /// </summary>
    internal static class AssemblyNameCollisions
    {
        private static readonly Regex AsmdefName = new Regex("\"name\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.CultureInvariant);

        /// <summary>Assembly names an incoming zip brings: every .asmdef "name" and every .dll file name without the extension.</summary>
        public static HashSet<string> ReadZipAssemblyNames(string zipPath)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            using (var stream = File.OpenRead(zipPath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase))
                    {
                        using (var reader = new StreamReader(entry.Open(), new UTF8Encoding(false), true))
                        {
                            var match = AsmdefName.Match(reader.ReadToEnd());
                            if (match.Success) names.Add(match.Groups[1].Value);
                        }
                    }
                    else if (entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        names.Add(Path.GetFileNameWithoutExtension(entry.FullName));
                }
            }
            return names;
        }

        /// <summary>Project-relative path ('/' separators) of the first .asmdef or .dll under Assets/ that has one of the names, or "".</summary>
        public static string FindUnderAssets(string projectRoot, ISet<string> names)
        {
            if (names == null || names.Count == 0) return "";
            var root = Path.GetFullPath(projectRoot);
            var assets = Path.Combine(root, "Assets");
            if (!Directory.Exists(assets)) return "";
            return Walk(root, assets, names);
        }

        private static string Walk(string root, string folder, ISet<string> names)
        {
            foreach (var file in Directory.GetFiles(folder))
            {
                var ext = Path.GetExtension(file);
                if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    if (names.Contains(Path.GetFileNameWithoutExtension(file))) return Relative(root, file);
                }
                else if (ext.Equals(".asmdef", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var match = AsmdefName.Match(File.ReadAllText(file));
                        if (match.Success && names.Contains(match.Groups[1].Value)) return Relative(root, file);
                    }
                    catch (IOException) { }
                }
            }
            foreach (var sub in Directory.GetDirectories(folder))
            {
                var name = Path.GetFileName(sub);
                if (name.EndsWith("~", StringComparison.Ordinal) || name.StartsWith(".", StringComparison.Ordinal)) continue;
                var hit = Walk(root, sub, names);
                if (hit.Length > 0) return hit;
            }
            return "";
        }

        private static string Relative(string root, string file)
        {
            return file.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/');
        }

        /// <summary>Throws the refusal when an item's assembly name is already used under Assets/.</summary>
        public static void ThrowIfAny(string projectRoot, IList<InstallItem> items)
        {
            foreach (var item in items)
            {
                var found = FindUnderAssets(projectRoot, ReadZipAssemblyNames(item.ZipPath));
                if (found.Length > 0) throw new PackageInstallException(Refusal(LegacyInstallText.Language(), item.Name, found));
            }
        }

        /// <summary>The refusal text, in the user's language (0 Korean, 1 English, 2 Japanese). No file was moved.</summary>
        public static string Refusal(int language, string packageName, string foundPath)
        {
            switch (language)
            {
                case 0: return packageName + "을(를) 설치하지 않았어요. Assets 폴더에 같은 이름의 어셈블리가 이미 있어요: " + foundPath + "\n그대로 설치하면 Unity가 오류로 멈춰요. 그 폴더를 백업한 뒤 지우고 다시 설치해 주세요. 어떤 파일도 옮기지 않았어요.";
                case 2: return packageName + "をインストールしませんでした。Assetsフォルダに同じ名前のアセンブリが既にあります: " + foundPath + "\nこのままだとUnityがエラーで止まります。そのフォルダをバックアップして削除してから、再度インストールしてください。ファイルは何も移動していません。";
                default: return packageName + " was not installed. The Assets folder already has an assembly with the same name: " + foundPath + "\nInstalling anyway would stop Unity with an error. Back that folder up, delete it, then install again. No files were moved.";
            }
        }
    }
}
