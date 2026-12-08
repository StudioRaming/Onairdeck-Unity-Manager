using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace OnAirDeck.UnityManager.WarudoProtect
{
    /// <summary>One WARUDO mod (export profile) of this project and how its build is protected.</summary>
    [Serializable]
    internal sealed class WarudoProtectEntry
    {
        /// <summary>The export profile's mod name = the built file's name without ".warudo".</summary>
        public string mod_name;
        public bool enabled;
        /// <summary>Unused since v3 (no license id at build; kept so older settings files still load).</summary>
        public string license_id;
        /// <summary>"auto" (from the output folder: Props / Environments / Characters) or prop, environment, character.</summary>
        public string kind = "auto";
        /// <summary>The name buyers see in WARUDO's list; empty = the mod name.</summary>
        public string title;
        /// <summary>True once a person chose this entry (window toggle, kind, name, "lock an already built .warudo"). Entries the
        /// build hook registered by itself before protection became opt-in lack it and stay quiet (see IsProtected).</summary>
        public bool user_set;
    }

    [Serializable]
    internal sealed class WarudoProtectSettingsData
    {
        public int v = 1;
        /// <summary>"Protect what I build": a first-time mod is registered and locked on its build. Off by default: a build
        /// by someone who never asked for protection writes nothing and logs nothing.</summary>
        public bool protect_new_builds;
        public List<WarudoProtectEntry> entries = new List<WarudoProtectEntry>();
    }

    /// <summary>
    /// Per-project settings in ProjectSettings/AtelierWarudoProtect.json (outside Assets/, so never exported in a mod).
    /// Holds no secret: a license id only says which license unlocks the file.
    /// </summary>
    internal static class WarudoProtectSettings
    {
        public const string FileName = "AtelierWarudoProtect.json";

        /// <summary>Tests point the settings at a temp file.</summary>
        internal static string FilePathOverride;

        public static string FilePath
        {
            get { if (FilePathOverride != null) return FilePathOverride; return Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "ProjectSettings", FileName); }
        }

        /// <summary>
        /// Whether a build of this mod gets a .srlock. Needs the entry on AND a person's choice behind it. Settings files written
        /// while the hook still auto-registered every first build hold entries with enabled=true, kind "auto", title = mod name
        /// and no user_set: they cannot be told from an untouched click, so they stay quiet. An entry with a real kind or a
        /// different title was set by hand and keeps working.
        /// </summary>
        public static bool IsProtected(WarudoProtectEntry entry)
        {
            if (entry == null || !entry.enabled) return false;
            if (entry.user_set) return true;
            if (SrLockWriter.IsKind(entry.kind)) return true;
            return !string.IsNullOrEmpty(entry.title) && !string.Equals(entry.title, entry.mod_name, StringComparison.Ordinal);
        }

        public static WarudoProtectSettingsData Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var data = JsonUtility.FromJson<WarudoProtectSettingsData>(File.ReadAllText(FilePath));
                    if (data != null)
                    {
                        if (data.entries == null) data.entries = new List<WarudoProtectEntry>();
                        return data;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Atelier] " + FileName + ": " + e.Message);
            }
            return new WarudoProtectSettingsData();
        }

        public static void Save(WarudoProtectSettingsData data)
        {
            string path = FilePath;
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonUtility.ToJson(data, true));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static WarudoProtectEntry Find(WarudoProtectSettingsData data, string modName)
        {
            foreach (var e in data.entries)
            {
                if (string.Equals(e.mod_name, modName, StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }

        /// <summary>The kind to write: the entry's own, or from the folder the build went to.</summary>
        public static string ResolveKind(WarudoProtectEntry entry, string builtFile)
        {
            if (entry != null && SrLockWriter.IsKind(entry.kind)) return entry.kind;
            string folder = Path.GetFileName(Path.GetDirectoryName(builtFile) ?? "") ?? "";
            if (string.Equals(folder, "Props", StringComparison.OrdinalIgnoreCase)) return "prop";
            if (string.Equals(folder, "Environments", StringComparison.OrdinalIgnoreCase)) return "environment";
            if (string.Equals(folder, "Characters", StringComparison.OrdinalIgnoreCase)) return "character";
            // Any other folder (a build tool's staging folder, a custom output folder): ask the file itself.
            return WarudoModKind.Infer(builtFile);
        }
    }
}
