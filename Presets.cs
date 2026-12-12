using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ShadowStudio
{
    // Named copies of every setting (lights, shadows, parts and groups), saved as files next to
    // the settings so they can be swapped back and forth. Painted shadows belong to the avatar,
    // not to a preset, and stay as they are.
    public partial class ShadowStudioPlugin
    {
        static string PresetDir { get { return Path.Combine(Application.persistentDataPath, "ShadowStudio_presets"); } }

        static string PresetPath(string name)
        {
            string s = name;
            foreach (char ch in Path.GetInvalidFileNameChars()) s = s.Replace(ch, '_');
            return Path.Combine(PresetDir, s.Trim() + ".json");
        }

        public List<string> PresetNames()
        {
            List<string> list = new List<string>();
            try
            {
                if (!Directory.Exists(PresetDir)) return list;
                foreach (string f in Directory.GetFiles(PresetDir, "*.json")) list.Add(Path.GetFileNameWithoutExtension(f));
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) { Debug.Log(TAG + "presets not listed: " + e.Message); }
            return list;
        }

        public string SavePreset(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "Type a name for the preset first.";
            try
            {
                Directory.CreateDirectory(PresetDir);
                string p = PresetPath(name);
                bool had = File.Exists(p);
                if (had) File.Copy(p, p + ".bak", true);
                File.WriteAllText(p, cfg.ToJson());
                return (had ? "Updated preset '" : "Saved preset '") + name + "'.";
            }
            catch (Exception e) { return "Could not save the preset: " + e.Message; }
        }

        public string LoadPreset(string name)
        {
            try
            {
                Config c = Config.FromJson(File.ReadAllText(PresetPath(name)));
                if (c == null) return "That preset is empty.";
                c.enabled = cfg.enabled;   // loading a look never switches the plugin on or off
                cfg = c;
                treeDirty = true;
                return "Loaded preset '" + name + "'.";
            }
            catch (Exception e) { return "Could not load the preset: " + e.Message; }
        }

        public string DeletePreset(string name)
        {
            try
            {
                string p = PresetPath(name);
                if (!File.Exists(p)) return "That preset is already gone.";
                // kept as a .deleted file in the same folder, in case it was a slip
                string bin = p + ".deleted";
                if (File.Exists(bin)) File.Delete(bin);
                File.Move(p, bin);
                return "Deleted preset '" + name + "' (a copy stays in the presets folder as .deleted).";
            }
            catch (Exception e) { return "Could not delete the preset: " + e.Message; }
        }
    }
}
