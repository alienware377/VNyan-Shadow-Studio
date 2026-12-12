using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShadowStudio
{
    /// <summary>
    /// Soft shaded look for the avatar: a key light that casts shadows, a fill, two rim lights and a flat
    /// ambient, turning with the camera, plus avatar parts that cast and show shadows.
    /// Everything it changes is put back when it is turned off.
    /// </summary>
    public partial class ShadowStudioPlugin : MonoBehaviour, VNyanInterface.IButtonClickedHandler
    {
        public const string VERSION = "0.6.1";
        const string TAG = "[ShadowStudio] ";

        // shader floats that decide how much of a cast shadow a material shows
        static readonly string[] ShowProps = { "_LightingCastedShadows", "_ShadowReceive", "_ReceiveShadowRate" };

        Config cfg = new Config();
        Light key, fill, rimL, rimR;
        bool applied;

        class LightState { public float orig, written; public LightShadows origSh, writtenSh; }
        readonly Dictionary<Light, LightState> others = new Dictionary<Light, LightState>();

        class RendState { public ShadowCastingMode cast; public bool receive; }
        readonly Dictionary<Renderer, RendState> rends = new Dictionary<Renderer, RendState>();

        class PropState { public Material mat; public Shader shader; public string prop; public float orig, written; }
        readonly List<PropState> props = new List<PropState>();
        class MatState { public Shader shader; public bool live, baked, flat; }
        readonly Dictionary<Material, MatState> seenMats = new Dictionary<Material, MatState>();
        int bakedMats, flatMats, liveMats;

        static ShadowStudioPlugin current;

        /// <summary>
        /// The value a material property had before Shadow Studio started writing it. Returns false
        /// when Shadow Studio is not touching that property, so the live value is the real one.
        /// Other plugins (Material Studio) use this so their saves keep the real value, not ours.
        /// </summary>
        public static bool OriginalValue(Material m, string prop, out float v)
        {
            v = 0f;
            ShadowStudioPlugin p = current;
            if (p == null || !p.applied || m == null || string.IsNullOrEmpty(prop)) return false;
            foreach (PropState s in p.props)
                if (s.mat == m && s.prop == prop) { v = s.orig; return true; }
            return false;
        }

        // scene settings as they were before we touched them
        bool haveScene;
        AmbientMode ambMode;
        Color ambLight, ambWritten;
        float ambIntensity;
        Light oldSun;
        ShadowQuality qShadows;
        float qDistance;
        ShadowResolution qRes;
        int qCascades;
        ShadowProjection qProj;

        GameObject avatar;
        float nextScan, nextErr, nextStatus;
        string state = "off";

        void Awake()
        {
            current = this;
            cfg = Config.Load();
            VNyanInterface.VNyanInterface.VNyanUI.registerPluginButton("Shadow Studio", this);
            try { BuildWindow(); }
            catch (Exception e) { Debug.LogError(TAG + "window: " + e); }
            Debug.Log(TAG + "v" + VERSION + " ready");
        }

        public void pluginButtonClicked() { ToggleWindow(); }

        void OnDisable() { RestoreAll(); }
        void OnApplicationQuit() { RestoreAll(); }

        void Update() { WindowTick(); DiagTick(); }

        void LateUpdate()
        {
            try
            {
                if (!cfg.enabled) { if (applied) RestoreAll(); state = "off"; return; }
                Apply();
            }
            catch (Exception e)
            {
                if (Time.unscaledTime > nextErr) { nextErr = Time.unscaledTime + 10f; Debug.LogError(TAG + e); }
            }
        }

        // ------------------------------------------------------------------ apply

        void Apply()
        {
            if (!applied) { SaveScene(); applied = true; nextScan = 0f; }
            MakeLights();

            Camera cam = ViewCamera();
            GameObject av = CurrentAvatar();
            Quaternion frame;
            if (cfg.followCamera && cam != null) frame = cam.transform.rotation;
            else if (av != null) frame = Quaternion.LookRotation(-av.transform.forward, Vector3.up);
            else frame = cam != null ? cam.transform.rotation : Quaternion.identity;

            SetLight(key, cfg.keyOn, cfg.keyStrength, cfg.keyHeight, cfg.keySide, frame, true);
            SetLight(fill, cfg.fillOn, cfg.fillStrength, cfg.fillHeight, cfg.fillSide, frame, false);
            // two rim lights, one each side and a little behind, shining forwards across the
            // subject's sides, like a photo studio rim setup
            Vector3 offL = frame * RimSpot(-1f), offR = frame * RimSpot(1f);
            rimTowardL = offL.normalized;
            rimTowardR = offR.normalized;
            bool rimLights = cfg.rimOn;
            Vector3 aim = RimAim(av);
            SetRim(rimL, rimLights, offL, frame, aim);
            SetRim(rimR, rimLights, offR, frame, aim);
            if (cfg.keyOn) RenderSettings.sun = key;

            if (Time.unscaledTime > nextScan || av != avatar)
            {
                nextScan = Time.unscaledTime + 2f;
                if (av != avatar) { RestoreAvatar(); avatar = av; }
                ScanLights();
                ScanAvatar();
            }
            DimOthers();
            Ambient();
            Quality();
            AvatarShadows();
            MaterialShadows();
            OverlayTick();

            if (Time.unscaledTime > nextStatus)
            {
                nextStatus = Time.unscaledTime + 1f;
                state = avatar == null ? "on, waiting for an avatar"
                    : "on: " + CastCount() + " parts cast shadows, " + liveMats + " materials show them"
                      + (bakedMats > 0 ? ", " + bakedMats + " locked (shadow amount baked in)" : "")
                      + (flatMats > 0 ? ", " + flatMats + " use Poiyomi Flat lighting" : "");
            }
        }

        static Camera ViewCamera()
        {
            Camera c = Camera.main;
            if (c != null && c.isActiveAndEnabled && c.targetTexture == null) return c;
            Camera best = null;
            foreach (Camera x in Camera.allCameras)
                if (x.targetTexture == null && (best == null || x.depth > best.depth)) best = x;
            return best;
        }

        static GameObject CurrentAvatar()
        {
            try { return VNyanInterface.VNyanInterface.VNyanAvatar.getAvatarObject() as GameObject; }
            catch { return null; }
        }

        // Blender sun parented to the camera with rotation (x, y, 0), turned into a Unity light
        // direction in the same camera frame. Blender cameras look down -Z, Unity ones down +Z.
        static Vector3 SunDirection(float xDeg, float yDeg)
        {
            float x = xDeg * Mathf.Deg2Rad, y = yDeg * Mathf.Deg2Rad;
            return new Vector3(-Mathf.Cos(x) * Mathf.Sin(y), Mathf.Sin(x), Mathf.Cos(x) * Mathf.Cos(y));
        }

        // Where a rim light stands, in metres from the chest, in the camera frame (camera looks
        // down +Z, so +Z is behind the subject). side -1 is screen left, +1 screen right.
        Vector3 RimSpot(float side)
        {
            Vector3 o = new Vector3(side * Mathf.Max(0f, cfg.rimOut), cfg.rimHigh, cfg.rimBack);
            if (o.sqrMagnitude < 0.04f) o = o.sqrMagnitude < 1e-6f ? new Vector3(side * 0.2f, 0f, 0f) : o.normalized * 0.2f;
            return o;
        }

        // The rim lights are spot lights standing beside the avatar and aimed at its chest. Toon
        // shaders built without the extra directional light variants light a model's whole front
        // from any additional directional light, but they do shade spot lights by direction.
        static Vector3 RimAim(GameObject av)
        {
            if (av == null) return Vector3.up;
            Animator an = av.GetComponentInChildren<Animator>();
            if (an != null && an.isHuman)
            {
                Transform t = an.GetBoneTransform(HumanBodyBones.Chest);
                if (t == null) t = an.GetBoneTransform(HumanBodyBones.Spine);
                if (t != null) return t.position;
            }
            return av.transform.position + Vector3.up;
        }

        // Always aimed at the chest, wherever the sliders put the light.
        void SetRim(Light l, bool on, Vector3 offset, Quaternion frame, Vector3 aim)
        {
            bool live = on && cfg.rimStrength > 0f;
            if (l.gameObject.activeSelf != live) l.gameObject.SetActive(live);
            if (!live) return;
            float dist = offset.magnitude;
            if (l.type != LightType.Spot) l.type = LightType.Spot;
            l.renderMode = LightRenderMode.ForcePixel;
            // the light falls off with distance, so keep the brightness at the chest about the
            // same when the light is moved further away
            l.intensity = cfg.rimStrength * Mathf.Clamp(dist / 1.5f, 0.3f, 4f);
            l.shadows = LightShadows.None;
            l.range = Mathf.Max(1.5f, dist * 3f);
            l.spotAngle = 80f;
            l.transform.position = aim + offset;
            Vector3 up = frame * Vector3.up;
            if (Mathf.Abs(Vector3.Dot(offset.normalized, up)) > 0.98f) up = frame * Vector3.forward;
            l.transform.rotation = Quaternion.LookRotation(-offset, up);
        }

        void MakeLights()
        {
            if (key == null) key = NewLight("ShadowStudio Key");
            if (fill == null) fill = NewLight("ShadowStudio Fill");
            if (rimL == null) rimL = NewLight("ShadowStudio Rim Left");
            if (rimR == null) rimR = NewLight("ShadowStudio Rim Right");
        }

        Light NewLight(string name)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(transform, false);
            Light l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.renderMode = LightRenderMode.ForceVertex;
            l.color = Color.white;
            l.shadows = LightShadows.None;
            return l;
        }

        void SetLight(Light l, bool on, float strength, float h, float side, Quaternion frame, bool shadows)
        {
            bool live = on && strength > 0f;
            if (l.gameObject.activeSelf != live) l.gameObject.SetActive(live);
            if (!live) return;
            l.renderMode = LightRenderMode.ForcePixel;
            l.intensity = strength;
            l.transform.rotation = Quaternion.LookRotation(frame * SunDirection(h, side), frame * Vector3.up);
            if (shadows && cfg.shadowDarkness > 0f)
            {
                l.shadows = cfg.softEdges ? LightShadows.Soft : LightShadows.Hard;
                l.shadowStrength = cfg.shadowDarkness;
                l.shadowBias = cfg.shadowOffset;
                l.shadowNormalBias = cfg.edgeOffset;
                l.shadowNearPlane = 0.05f;
                l.shadowResolution = LightShadowResolution.VeryHigh;
                // one big fixed-size map keeps shadow edges from crawling as the avatar moves
                l.shadowCustomResolution = cfg.stableShadows ? 8192 : -1;
            }
            else l.shadows = LightShadows.None;
        }

        bool Ours(Light l) { return l == key || l == fill || l == rimL || l == rimR; }

        // ------------------------------------------------------------------ VNyan's own lights

        void ScanLights()
        {
            foreach (Light l in FindObjectsOfType<Light>())
            {
                if (Ours(l) || others.ContainsKey(l)) continue;
                LightState s = new LightState();
                s.orig = s.written = l.intensity;
                s.origSh = s.writtenSh = l.shadows;
                others[l] = s;
            }
        }

        void DimOthers()
        {
            List<Light> gone = null;
            foreach (KeyValuePair<Light, LightState> kv in others)
            {
                Light l = kv.Key;
                if (l == null) { if (gone == null) gone = new List<Light>(); gone.Add(l); continue; }
                LightState s = kv.Value;
                // VNyan changed it since our last write: that is the new real value
                if (Mathf.Abs(l.intensity - s.written) > 1e-5f) s.orig = l.intensity;
                if (l.shadows != s.writtenSh) s.origSh = l.shadows;
                s.written = s.orig * Mathf.Clamp01(cfg.vnyanLights);
                // a second shadow from another direction would fight the key light's
                s.writtenSh = cfg.keyOn && cfg.vnyanLights < 1f ? LightShadows.None : s.origSh;
                l.intensity = s.written;
                l.shadows = s.writtenSh;
            }
            if (gone != null) foreach (Light l in gone) others.Remove(l);
        }

        // ------------------------------------------------------------------ ambient and quality

        void SaveScene()
        {
            ambMode = RenderSettings.ambientMode;
            ambLight = ambWritten = RenderSettings.ambientLight;
            ambIntensity = RenderSettings.ambientIntensity;
            oldSun = RenderSettings.sun;
            qShadows = QualitySettings.shadows;
            qDistance = QualitySettings.shadowDistance;
            qRes = QualitySettings.shadowResolution;
            qCascades = QualitySettings.shadowCascades;
            qProj = QualitySettings.shadowProjection;
            haveScene = true;
        }

        void Ambient()
        {
            if (RenderSettings.ambientLight != ambWritten) ambLight = RenderSettings.ambientLight;
            if (!cfg.ambientOn)
            {
                if (RenderSettings.ambientLight == ambWritten && ambWritten != ambLight)
                {
                    RenderSettings.ambientMode = ambMode;
                    RenderSettings.ambientLight = ambLight;
                    RenderSettings.ambientIntensity = ambIntensity;
                }
                ambWritten = RenderSettings.ambientLight;
                return;
            }
            Color grey = new Color(0.42f, 0.43f, 0.46f, 1f) * cfg.ambientLevel;
            grey.a = 1f;
            if (RenderSettings.ambientMode != AmbientMode.Flat) RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = grey;
            ambWritten = grey;
        }

        void Quality()
        {
            ShadowQuality q = cfg.softEdges ? ShadowQuality.All : ShadowQuality.HardOnly;
            if (QualitySettings.shadows != q) QualitySettings.shadows = q;
            // shadows only exist this far from the camera, so measure to the avatar and add the reach
            float reach = Mathf.Max(0.5f, cfg.shadowReach);
            Camera cam = ViewCamera();
            if (cam != null && avatar != null)
                reach += Vector3.Distance(cam.transform.position, avatar.transform.position + Vector3.up * 0.9f);
            // a changing shadow distance resizes the shadow map and makes shadows shimmer, so only
            // follow the camera when it has moved well away from the last value
            if (Mathf.Abs(QualitySettings.shadowDistance - reach) > (cfg.stableShadows ? 1f : 0.25f))
                QualitySettings.shadowDistance = Mathf.Ceil(reach * 2f) / 2f;
            if (QualitySettings.shadowResolution != ShadowResolution.VeryHigh) QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            int casc = cfg.stableShadows ? 1 : 2;
            if (QualitySettings.shadowCascades != casc) QualitySettings.shadowCascades = casc;
            ShadowProjection proj = cfg.stableShadows ? ShadowProjection.StableFit : ShadowProjection.CloseFit;
            if (QualitySettings.shadowProjection != proj) QualitySettings.shadowProjection = proj;
        }

        // ------------------------------------------------------------------ avatar

        void ScanAvatar()
        {
            if (avatar == null) return;
            foreach (Renderer r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer)) continue;
                if (!rends.ContainsKey(r))
                {
                    RendState s = new RendState();
                    s.cast = r.shadowCastingMode;
                    s.receive = r.receiveShadows;
                    rends[r] = s;
                }
                foreach (Material m in r.sharedMaterials) AddMaterial(m);
            }
        }

        void AddMaterial(Material m)
        {
            if (m == null || m.shader == null) return;
            Shader sh = m.shader;
            MatState ms;
            // the shader can be swapped on the same material (Poiyomi lock / unlock): look at it again
            Dictionary<string, PropState> before = null;
            if (seenMats.TryGetValue(m, out ms))
            {
                if (ms.shader == sh) return;
                before = ForgetMaterial(m, ms);
            }
            ms = new MatState { shader = sh };
            seenMats[m] = ms;
            bool locked = sh.name.StartsWith("Hidden/Locked/");
            if (sh.name.IndexOf("poiyomi", StringComparison.OrdinalIgnoreCase) >= 0 && m.HasProperty("_LightingMode")
                && Mathf.RoundToInt(m.GetFloat("_LightingMode")) == 5) { flatMats++; ms.flat = true; }
            bool any = false, baked = false;
            int n = sh.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                if (sh.GetPropertyType(i) != ShaderPropertyType.Float && sh.GetPropertyType(i) != ShaderPropertyType.Range) continue;
                string p = sh.GetPropertyName(i);
                string root = null;
                foreach (string b in ShowProps)
                    if (p == b || p.StartsWith(b + "_")) { root = b; break; }
                if (root == null) continue;
                if (locked)
                {
                    // a locked Poiyomi shader has the value written into its code unless it was kept live
                    string tag = m.GetTag(root + "Animated", false, "");
                    if (tag != "1" && tag != "2") { baked = true; continue; }
                }
                if (!m.HasProperty(p)) continue;
                PropState s = new PropState();
                s.mat = m; s.shader = sh; s.prop = p; s.orig = s.written = m.GetFloat(p);
                // still holding what we wrote before the swap: keep the value from before us
                PropState old;
                if (before != null && before.TryGetValue(p, out old) && Mathf.Abs(s.orig - old.written) < 1e-5f) s.orig = old.orig;
                props.Add(s);
                any = true;
            }
            if (any) { liveMats++; ms.live = true; }
            else if (baked) { bakedMats++; ms.baked = true; }
        }

        /// <summary>Drops what we knew about a material, handing back its old property states by name.</summary>
        Dictionary<string, PropState> ForgetMaterial(Material m, MatState ms)
        {
            Dictionary<string, PropState> old = new Dictionary<string, PropState>();
            props.RemoveAll(s =>
            {
                if (s.mat != m) return false;
                old[s.prop] = s;
                return true;
            });
            if (ms.live) liveMats--;
            if (ms.baked) bakedMats--;
            if (ms.flat) flatMats--;
            seenMats.Remove(m);
            return old;
        }

        /// <summary>Distinct part names of the current avatar, in hierarchy order, for the window.</summary>
        public List<string> PartNames()
        {
            List<string> names = new List<string>();
            if (avatar == null) return names;
            foreach (Renderer r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer)) continue;
                if (!names.Contains(r.name)) names.Add(r.name);
            }
            // helper copies made by soft-body plugins follow their base part, so they are not listed
            names.RemoveAll(n => names.Exists(b => Config.IsCopyName(n, b)));
            return names;
        }

        /// <summary>
        /// Visible avatar parts whose shadow amount or softness differs from the main settings,
        /// with (amount, softness in metres), for the overlay.
        /// </summary>
        List<KeyValuePair<Renderer, Vector2>> PartValues()
        {
            List<KeyValuePair<Renderer, Vector2>> list = new List<KeyValuePair<Renderer, Vector2>>();
            if (cfg.parts.Count == 0) return list;
            foreach (KeyValuePair<Renderer, RendState> kv in rends)
            {
                Renderer r = kv.Key;
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                PartConfig pc = cfg.PartFor(r.name);
                if (pc == null || (pc.amount >= 0.999f && !pc.ownSoftness)) continue;
                float soft = pc.ownSoftness ? Mathf.Max(0f, pc.softness) : Mathf.Max(0f, cfg.shadowSoftness);
                list.Add(new KeyValuePair<Renderer, Vector2>(r, new Vector2(Mathf.Clamp01(pc.amount), soft)));
            }
            return list;
        }

        int CastCount()
        {
            int c = 0;
            foreach (KeyValuePair<Renderer, RendState> kv in rends)
                if (kv.Key != null && kv.Key.shadowCastingMode != ShadowCastingMode.Off) c++;
            return c;
        }

        void AvatarShadows()
        {
            foreach (KeyValuePair<Renderer, RendState> kv in rends)
            {
                Renderer r = kv.Key;
                if (r == null) continue;
                ShadowCastingMode want = cfg.avatarCasts ? ShadowCastingMode.On : kv.Value.cast;
                bool recv = cfg.avatarCasts || kv.Value.receive;
                PartConfig pc = cfg.PartFor(r.name);
                if (pc != null && !pc.cast) want = ShadowCastingMode.Off;
                if (pc != null && pc.amount <= 0.001f) recv = false;
                if (r.shadowCastingMode != want) r.shadowCastingMode = want;
                if (r.receiveShadows != recv) r.receiveShadows = recv;
            }
        }

        void MaterialShadows()
        {
            // a material whose shader was swapped since the last scan is looked at again first
            List<Material> swapped = null;
            foreach (PropState s in props)
                if (s.mat != null && s.mat.shader != s.shader)
                {
                    if (swapped == null) swapped = new List<Material>();
                    if (!swapped.Contains(s.mat)) swapped.Add(s.mat);
                }
            if (swapped != null) foreach (Material m in swapped) AddMaterial(m);

            foreach (PropState s in props)
            {
                if (s.mat == null || !s.mat.HasProperty(s.prop)) continue;
                float now = s.mat.GetFloat(s.prop);
                if (Mathf.Abs(now - s.written) > 1e-5f) s.orig = now;   // changed by someone else
                s.written = Mathf.Clamp01(cfg.showOnMaterials);
                if (Mathf.Abs(now - s.written) > 1e-5f) s.mat.SetFloat(s.prop, s.written);
            }
        }

        // ------------------------------------------------------------------ restore

        void RestoreAvatar()
        {
            foreach (KeyValuePair<Renderer, RendState> kv in rends)
                if (kv.Key != null)
                {
                    kv.Key.shadowCastingMode = kv.Value.cast;
                    kv.Key.receiveShadows = kv.Value.receive;
                }
            rends.Clear();
            foreach (PropState s in props)
                if (s.mat != null && s.mat.shader == s.shader && s.mat.HasProperty(s.prop)
                    && Mathf.Abs(s.mat.GetFloat(s.prop) - s.written) < 1e-5f) s.mat.SetFloat(s.prop, s.orig);
            props.Clear();
            seenMats.Clear();
            bakedMats = flatMats = liveMats = 0;
        }

        void RestoreAll()
        {
            if (!applied) return;
            applied = false;
            dumpAt = -1f;
            try
            {
                RemoveOverlay();
                RestoreAvatar();
                avatar = null;
                foreach (KeyValuePair<Light, LightState> kv in others)
                {
                    Light l = kv.Key;
                    if (l == null) continue;
                    if (Mathf.Abs(l.intensity - kv.Value.written) < 1e-5f) l.intensity = kv.Value.orig;
                    if (l.shadows == kv.Value.writtenSh) l.shadows = kv.Value.origSh;
                }
                others.Clear();
                if (haveScene)
                {
                    if (RenderSettings.sun == key) RenderSettings.sun = oldSun;
                    if (RenderSettings.ambientLight == ambWritten)
                    {
                        RenderSettings.ambientMode = ambMode;
                        RenderSettings.ambientLight = ambLight;
                        RenderSettings.ambientIntensity = ambIntensity;
                    }
                    QualitySettings.shadows = qShadows;
                    QualitySettings.shadowDistance = qDistance;
                    QualitySettings.shadowResolution = qRes;
                    QualitySettings.shadowCascades = qCascades;
                    QualitySettings.shadowProjection = qProj;
                }
                if (key != null) key.gameObject.SetActive(false);
                if (fill != null) fill.gameObject.SetActive(false);
                if (rimL != null) rimL.gameObject.SetActive(false);
                if (rimR != null) rimR.gameObject.SetActive(false);
                Debug.Log(TAG + "off, everything put back");
            }
            catch (Exception e) { Debug.LogError(TAG + "restore: " + e); }
        }
    }
}
