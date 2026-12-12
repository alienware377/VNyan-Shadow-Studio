using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace ShadowStudio
{
    /// <summary>
    /// Settings. The defaults copy the soft shaded Blender preview: one key light that casts
    /// shadows, a faint fill, two rim lights behind the sides and a grey ambient, all turning with the camera.
    /// Angles use Blender's numbers (rotation X and Y of a sun parented to the camera).
    /// </summary>
    public class Config
    {
        public bool enabled = false;
        public bool followCamera = true;

        public bool keyOn = true;
        public float keyStrength = 0.86f;     // Blender sun 2.7 / pi
        public float keyHeight = -48f;
        public float keySide = -32f;

        public bool fillOn = true;
        public float fillStrength = 0.13f;    // 0.42 / pi
        public float fillHeight = 16f;
        public float fillSide = 42f;

        public bool rimOn = true;
        public float rimStrength = 1.0f;      // each of the two rim spot lights
        public float rimOut = 1.1f;           // metres out to each side of the chest
        public float rimBack = 0.9f;          // metres behind the chest (away from the camera)
        public float rimHigh = 0.4f;          // metres above the chest
        public bool rimOverlay = false;       // also draw a painted glow on the outline edges (works with or without the rim lights)
        public float glowStrength = 0.3f;     // brightness of that edge glow
        public float rimWidth = 0.35f;

        public float vnyanLights = 0f;        // how much of VNyan's own lights stays on

        public bool ambientOn = true;
        public float ambientLevel = 0.62f;

        public float shadowDarkness = 1f;
        public bool softEdges = true;
        public float shadowReach = 2f;        // metres past the avatar (from the camera) that still get shadows
        public float shadowOffset = 0.02f;
        public float edgeOffset = 0.12f;
        public bool avatarCasts = true;
        public float showOnMaterials = 1f;    // Poiyomi "Receive Casted Shadows" and friends
        public bool screenShadows = true;     // draw the key light's shadows over the picture, for shaders that ignore them
        public float screenShadowAmount = 1f;
        public bool stableShadows = true;     // fixed shadow map size and placement, less flicker
        public float shadowSoftness = 0f;     // metres of blur on cast shadow edges

        public bool paintOn = true;           // painted shadows show
        public float paintDarkness = 1f;
        public float paintSoftness = 0.02f;   // metres of blur on painted shadows, separate from the cast ones
        public float brushSize = 4f;          // centimetres
        public float brushStrength = 1f;

        public List<PartConfig> parts = new List<PartConfig>();   // per-part shadow settings (only parts that differ)
        public List<PartGroup> groups = new List<PartGroup>();

        // older settings files: turned into part settings on load
        public List<string> noCast = new List<string>();
        public List<string> noReceive = new List<string>();

        /// <summary>True when a part's renderer name is on the list. "Body" also covers helper copies
        /// other plugins make of it, like "Body_SquishProxy" or "Body (WeightStudio)".</summary>
        public static bool Listed(List<string> list, string name)
        {
            if (list == null || string.IsNullOrEmpty(name)) return false;
            foreach (string n in list)
            {
                if (string.IsNullOrEmpty(n)) continue;
                if (name == n) return true;
                if (name.Length > n.Length && name.StartsWith(n, StringComparison.Ordinal) && (name[n.Length] == '_' || name[n.Length] == ' ')) return true;
            }
            return false;
        }

        static string PathName { get { return Path.Combine(Application.persistentDataPath, "ShadowStudio.json"); } }

        public static Config Load()
        {
            try
            {
                if (File.Exists(PathName))
                {
                    Config c = JsonConvert.DeserializeObject<Config>(File.ReadAllText(PathName));
                    if (c != null) { c.Tidy(); return c; }
                }
            }
            catch (Exception e) { Debug.Log("[ShadowStudio] settings not read: " + e.Message); }
            return new Config();
        }

        public void Save()
        {
            try
            {
                string tmp = PathName + ".tmp";
                File.WriteAllText(tmp, ToJson());
                if (File.Exists(PathName)) File.Delete(PathName);
                File.Move(tmp, PathName);
            }
            catch (Exception e) { Debug.Log("[ShadowStudio] settings not saved: " + e.Message); }
        }

        public string ToJson() { return JsonConvert.SerializeObject(this); }
        public static Config FromJson(string s) { Config c = JsonConvert.DeserializeObject<Config>(s); if (c != null) c.Tidy(); return c; }

        /// <summary>Fills missing lists and moves the old throw/show lists into part settings.</summary>
        public void Tidy()
        {
            if (parts == null) parts = new List<PartConfig>();
            if (groups == null) groups = new List<PartGroup>();
            parts.RemoveAll(p => p == null || string.IsNullOrEmpty(p.name));
            groups.RemoveAll(g => g == null);
            foreach (PartGroup g in groups) if (g.members == null) g.members = new List<string>();
            if (noCast != null) foreach (string n in noCast) Part(n, true).cast = false;
            if (noReceive != null) foreach (string n in noReceive) Part(n, true).amount = 0f;
            noCast = new List<string>();
            noReceive = new List<string>();
        }

        /// <summary>The settings saved under exactly this part name, made on request.</summary>
        public PartConfig Part(string name, bool make)
        {
            foreach (PartConfig p in parts) if (string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase)) return p;
            if (!make) return null;
            PartConfig n = new PartConfig { name = name };
            parts.Add(n);
            return n;
        }

        /// <summary>
        /// The settings that apply to a renderer: its own, or those of the part it is a helper copy
        /// of ("Body" covers "Body_SquishProxy" and "Body (WeightStudio)").
        /// </summary>
        public PartConfig PartFor(string rendererName)
        {
            PartConfig best = null;
            foreach (PartConfig p in parts)
            {
                string n = p.name;
                if (string.Equals(rendererName, n, StringComparison.OrdinalIgnoreCase)) return p;
                if (IsCopyName(rendererName, n) && (best == null || n.Length > best.name.Length)) best = p;
            }
            return best;
        }

        /// <summary>
        /// True when a renderer name is a helper copy of another part: "Body_SquishProxy" or
        /// "Body (WeightStudio)". A plain space is not enough, "Hair Back" is its own part.
        /// </summary>
        public static bool IsCopyName(string name, string baseName)
        {
            if (name.Length <= baseName.Length || !name.StartsWith(baseName, StringComparison.OrdinalIgnoreCase)) return false;
            char c = name[baseName.Length];
            if (c == '_') return true;
            return c == ' ' && name.Length > baseName.Length + 1 && name[baseName.Length + 1] == '(';
        }
    }

    /// <summary>Shadow settings for one avatar part (mesh). Only parts that differ are stored.</summary>
    public class PartConfig
    {
        public string name = "";
        public bool cast = true;          // throws shadows
        public float amount = 1f;         // how much shadow shows on it (0 = none)
        public bool ownSoftness = false;  // use its own softness instead of the main one
        public float softness = 0.01f;    // metres

        public bool IsDefault() { return cast && amount >= 0.999f && !ownSoftness; }

        public void CopyFrom(PartConfig o)
        {
            cast = o.cast; amount = o.amount; ownSoftness = o.ownSoftness; softness = o.softness;
        }
    }

    /// <summary>Hand-picked parts that can be edited together, like the Jiggle Physics groups.</summary>
    public class PartGroup
    {
        public string name = "group";
        public List<string> members = new List<string>();   // part names, not indices
        public bool linked = true;                          // an edit to one member goes to all
    }
}
