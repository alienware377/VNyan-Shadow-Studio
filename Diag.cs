using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShadowStudio
{
    // Writes what the lights, cameras, shadow settings and avatar materials look like to Player.log.
    // Runs once a few seconds after turning on, and again whenever a file named ShadowStudio.cmd
    // with the word "dump" appears next to the config ("reload" re-reads the config from disk).
    public partial class ShadowStudioPlugin
    {
        float dumpAt = -1f, nextCmd;

        static string CmdPath { get { return Path.Combine(Application.persistentDataPath, "ShadowStudio.cmd"); } }

        void DiagTick()
        {
            if (cfg.enabled && applied && avatar != null && dumpAt < 0f) dumpAt = Time.unscaledTime + 3f;
            if (dumpAt > 0f && Time.unscaledTime > dumpAt) { dumpAt = 0f; Dump(); }
            if (Time.unscaledTime < nextCmd) return;
            nextCmd = Time.unscaledTime + 0.5f;
            try
            {
                if (!File.Exists(CmdPath)) return;
                string cmd = File.ReadAllText(CmdPath).Trim().ToLowerInvariant();
                File.Delete(CmdPath);
                if (cmd.Contains("reload")) { cfg = Config.Load(); PushToUi(); Debug.Log(TAG + "config reloaded"); }
                if (cmd.Contains("dump")) Dump();
                if (cmd.Contains("unprobe")) { foreach (GameObject g in probes) if (g) Destroy(g); probes.Clear(); }
                else if (cmd.Contains("probe")) Probe();
                if (cmd.Contains("mask")) StartCoroutine(GrabMask());
                if (cmd.Contains("rimdebug ")) rimDebug = float.Parse(cmd.Substring(cmd.IndexOf("rimdebug ") + 9).Trim().Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
                if (cmd.Contains("flick")) StartCoroutine(Flicker());
                if (cmd.Contains("pgrab")) StartCoroutine(GrabPaint());
                if (cmd.Contains("unstd"))
                {
                    foreach (var kv in swapped) if (kv.Key) kv.Key.sharedMaterials = kv.Value;
                    swapped.Clear();
                    Debug.Log(TAG + "standard test undone");
                }
                else if (cmd.Contains("std ") && avatar != null)
                {
                    // std <name part>: show matching renderers with a plain Standard material (runtime only)
                    string part = cmd.Substring(cmd.IndexOf("std ") + 4).Trim();
                    Shader st = Shader.Find("Standard");
                    foreach (Renderer r in avatar.GetComponentsInChildren<Renderer>())
                    {
                        if (r.name.ToLowerInvariant().IndexOf(part) < 0 || swapped.ContainsKey(r)) continue;
                        swapped[r] = r.sharedMaterials;
                        Material[] ms = new Material[r.sharedMaterials.Length];
                        for (int i = 0; i < ms.Length; i++) { ms[i] = new Material(st); ms[i].color = new Color(1f, 0.85f, 0.8f); }
                        r.sharedMaterials = ms;
                        Debug.Log(TAG + "standard test on " + r.name);
                    }
                }
                if (cmd.Contains("setf "))
                {
                    // setf <prop> <value>: write a float on every avatar material that has it
                    string[] a = cmd.Substring(cmd.IndexOf("setf ")).Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    int n = 0;
                    foreach (Material m in seenMats.Keys)
                        if (m != null && m.HasProperty(OrigCase(m, a[1]))) { m.SetFloat(OrigCase(m, a[1]), float.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture)); n++; }
                    Debug.Log(TAG + "setf " + a[1] + "=" + a[2] + " on " + n + " materials");
                }
            }
            catch (Exception e) { Debug.LogError(TAG + "cmd: " + e.Message); }
        }

        static string V(Vector3 v) { return v.x.ToString("0.00") + "," + v.y.ToString("0.00") + "," + v.z.ToString("0.00"); }

        void Dump()
        {
            StringBuilder b = new StringBuilder();
            b.AppendLine(TAG + "---- report v" + VERSION + " ----");
            try
            {
                b.AppendLine("quality level " + QualitySettings.GetQualityLevel() + " '" + QualitySettings.names[QualitySettings.GetQualityLevel()]
                    + "' shadows=" + QualitySettings.shadows + " dist=" + QualitySettings.shadowDistance + " res=" + QualitySettings.shadowResolution
                    + " casc=" + QualitySettings.shadowCascades + " proj=" + QualitySettings.shadowProjection + " pixelLights=" + QualitySettings.pixelLightCount
                    + " shadowmask=" + QualitySettings.shadowmaskMode + " nearOffset=" + QualitySettings.shadowNearPlaneOffset);
                b.AppendLine("sun=" + (RenderSettings.sun ? RenderSettings.sun.name : "none") + " ambient=" + RenderSettings.ambientMode + " "
                    + RenderSettings.ambientLight + " x" + RenderSettings.ambientIntensity + " graphics=" + SystemInfo.graphicsDeviceType
                    + " colorSpace=" + QualitySettings.activeColorSpace);
                foreach (Light l in FindObjectsOfType<Light>(true))
                    b.AppendLine("light '" + TPath(l.transform) + "' " + l.type + " active=" + l.isActiveAndEnabled + " I=" + l.intensity.ToString("0.000")
                        + " col=" + l.color + " sh=" + l.shadows + " str=" + l.shadowStrength + " bias=" + l.shadowBias + "/" + l.shadowNormalBias
                        + " mode=" + l.renderMode + " mask=0x" + l.cullingMask.ToString("X") + " layer=" + l.gameObject.layer
                        + " fwd=" + V(l.transform.forward) + " bake=" + l.bakingOutput.lightmapBakeType + " range=" + l.range);
                foreach (Camera c in Camera.allCameras)
                    b.AppendLine("camera '" + TPath(c.transform) + "' depth=" + c.depth + " path=" + c.renderingPath + " actual=" + c.actualRenderingPath
                        + " depthTex=" + c.depthTextureMode + " mask=0x" + c.cullingMask.ToString("X") + " rt=" + (c.targetTexture ? c.targetTexture.name : "screen")
                        + " clip=" + c.nearClipPlane + "-" + c.farClipPlane + " pos=" + V(c.transform.position) + " fwd=" + V(c.transform.forward)
                        + " ortho=" + c.orthographic + " hdr=" + c.allowHDR + " cmdBufs=" + c.commandBufferCount);
                Camera vc = ViewCamera();
                b.AppendLine("view camera = " + (vc ? TPath(vc.transform) : "none"));
                if (avatar != null)
                {
                    b.AppendLine("avatar '" + avatar.name + "' pos=" + V(avatar.transform.position) + " scale=" + V(avatar.transform.lossyScale));
                    foreach (Renderer r in avatar.GetComponentsInChildren<Renderer>(true))
                    {
                        b.AppendLine(" rend '" + r.name + "' path='" + RelPath(avatar.transform, r.transform) + "' mats=[" + MatNames(r) + "] " + r.GetType().Name + " on=" + (r.enabled && r.gameObject.activeInHierarchy) + " layer=" + r.gameObject.layer
                            + " cast=" + r.shadowCastingMode + " recv=" + r.receiveShadows + " bounds=" + V(r.bounds.size)
                            + " probes=" + r.lightProbeUsage + " mats=" + r.sharedMaterials.Length);
                    }
                    int shown = 0;
                    foreach (Material m in seenMats.Keys)
                    {
                        if (m == null || shown >= 40) continue;
                        shown++;
                        Shader sh = m.shader;
                        StringBuilder f = new StringBuilder();
                        int n = sh.GetPropertyCount();
                        for (int i = 0; i < n; i++)
                        {
                            ShaderPropertyType t = sh.GetPropertyType(i);
                            if (t != ShaderPropertyType.Float && t != ShaderPropertyType.Range) continue;
                            string p = sh.GetPropertyName(i);
                            if (!p.StartsWith("_Lighting") && p.IndexOf("Shadow", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            if (p.EndsWith("Animated")) continue;
                            f.Append(" ").Append(p).Append("=").Append(m.GetFloat(p).ToString("0.###"));
                        }
                        int caster = -1;
                        try { caster = m.FindPass("ShadowCaster"); } catch { }
                        b.AppendLine(" mat '" + m.name + "' shader='" + sh.name + "' queue=" + m.renderQueue + " RenderType=" + m.GetTag("RenderType", true, "")
                            + " casterPass=" + caster + " casterOn=" + m.GetShaderPassEnabled("ShadowCaster")
                            + " castedTag=" + m.GetTag("_LightingCastedShadowsAnimated", false, "") + " kw=[" + string.Join(" ", m.shaderKeywords) + "]");
                        b.AppendLine("   " + f);
                        StringBuilder ps = new StringBuilder("   passes:");
                        for (int i = 0; i < sh.passCount; i++)
                        {
                            string lm = "";
                            try { lm = sh.FindPassTagValue(i, new ShaderTagId("LightMode")).name; } catch { }
                            ps.Append(" [").Append(i).Append(" '").Append(m.GetPassName(i)).Append("' ").Append(lm).Append("]");
                        }
                        ps.Append(" subshaders=").Append(sh.subshaderCount).Append(" supported=").Append(sh.isSupported);
                        b.AppendLine(ps.ToString());
                    }
                }
            }
            catch (Exception e) { b.AppendLine("report failed: " + e); }
            b.AppendLine(TAG + "---- end report ----");
            Debug.Log(b.ToString());
        }

        readonly System.Collections.Generic.Dictionary<Renderer, Material[]> swapped = new System.Collections.Generic.Dictionary<Renderer, Material[]>();
        readonly System.Collections.Generic.List<GameObject> probes = new System.Collections.Generic.List<GameObject>();

        // the cmd file is lower-cased, shader property names are not
        static string OrigCase(Material m, string lower)
        {
            Shader sh = m.shader;
            for (int i = 0; i < sh.GetPropertyCount(); i++)
                if (sh.GetPropertyName(i).ToLowerInvariant() == lower) return sh.GetPropertyName(i);
            return lower;
        }

        // A plain Standard cube between the key light and the chest, and a Standard wall behind the
        // avatar. If the cube shadows the avatar, shadows work and the avatar's shader is the issue.
        void Probe()
        {
            if (avatar == null || key == null) { Debug.Log(TAG + "probe: no avatar or key light"); return; }
            Camera cam = ViewCamera();
            Vector3 chest = avatar.transform.position + Vector3.up * 1.0f;
            Animator an = avatar.GetComponentInChildren<Animator>();
            Transform cb = an != null && an.isHuman ? an.GetBoneTransform(HumanBodyBones.UpperChest) ?? an.GetBoneTransform(HumanBodyBones.Chest) : null;
            if (cb != null) chest = cb.position;
            GameObject c = GameObject.CreatePrimitive(PrimitiveType.Cube);
            c.name = "ShadowStudio Probe Cube";
            Vector3 toCam = cam != null ? -cam.transform.forward : avatar.transform.forward;
            c.transform.position = chest - key.transform.forward * 0.3f; if (toCam.y > 9f) c.transform.position += toCam;
            c.transform.localScale = Vector3.one * 0.08f;
            Destroy(c.GetComponent<Collider>());
            probes.Add(c);
            GameObject w = GameObject.CreatePrimitive(PrimitiveType.Quad);
            w.name = "ShadowStudio Probe Floor";
            w.transform.position = avatar.transform.position + Vector3.up * 0.01f;
            w.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            w.transform.localScale = new Vector3(4f, 4f, 1f);
            Destroy(w.GetComponent<Collider>());
            probes.Add(w);
            Debug.Log(TAG + "probe placed: cube " + V(c.transform.position) + " floor " + V(w.transform.position) + " shader " + c.GetComponent<Renderer>().sharedMaterial.shader.name);
        }

        // Copies the key light's screen-space shadow mask (white = lit, black = in shadow) and its
        // shadow map to PNGs next to the config, so we can see whether Unity drew any shadow at all.
        RenderTexture paintGrab;

        // saves what the paint pass drew this frame, plus how much paint each part holds
        System.Collections.IEnumerator GrabPaint()
        {
            foreach (KeyValuePair<string, float[]> kv in paint)
            {
                float mx = 0f; int n = 0;
                foreach (float f in kv.Value) { if (f > mx) mx = f; if (f > 0.003f) n++; }
                Debug.Log(TAG + "paint '" + kv.Key + "' verts=" + kv.Value.Length + " painted=" + n + " max=" + mx);
            }
            foreach (Renderer r in LiveParts())
            {
                Mesh m = MeshOf(r);
                Debug.Log(TAG + "part '" + r.name + "' key='" + PaintKey(r, LiveParts()) + "' verts=" + (m ? m.vertexCount : -1) + " buf=" + paintBuffers.ContainsKey(r));
            }
            paintGrab = new RenderTexture(Screen.width / 2, Screen.height / 2, 0, RenderTextureFormat.ARGB32);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            RenderTexture g = paintGrab; paintGrab = null;
            Save(g, "ShadowStudio_paintgrab.png");
            g.Release();
            Debug.Log(TAG + "paint grab saved");
        }

        System.Collections.IEnumerator GrabMask()
        {
            if (key == null) yield break;
            RenderTexture mask = new RenderTexture(Screen.width / 2, Screen.height / 2, 0, RenderTextureFormat.ARGB32);
            RenderTexture smap = new RenderTexture(1024, 1024, 0, RenderTextureFormat.ARGB32);
            CommandBuffer a = new CommandBuffer { name = "ShadowStudio mask" };
            a.Blit(BuiltinRenderTextureType.CurrentActive, mask);
            CommandBuffer s = new CommandBuffer { name = "ShadowStudio smap" };
            s.SetShadowSamplingMode(BuiltinRenderTextureType.CurrentActive, ShadowSamplingMode.RawDepth);
            s.Blit(BuiltinRenderTextureType.CurrentActive, smap);
            key.AddCommandBuffer(LightEvent.AfterScreenspaceMask, a);
            key.AddCommandBuffer(LightEvent.AfterShadowMap, s);
            yield return null; yield return null; yield return new WaitForEndOfFrame();
            key.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, a);
            key.RemoveCommandBuffer(LightEvent.AfterShadowMap, s);
            Save(mask, "ShadowStudio_mask.png");
            Save(smap, "ShadowStudio_smap.png");
            mask.Release(); smap.Release();
        }

        static void Save(RenderTexture rt, string name)
        {
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = rt;
            Texture2D t = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            t.Apply();
            RenderTexture.active = old;
            Color32[] px = t.GetPixels32();
            int lo = 255, hi = 0;
            foreach (Color32 c in px) { if (c.r < lo) lo = c.r; if (c.r > hi) hi = c.r; }
            string p = System.IO.Path.Combine(Application.persistentDataPath, name);
            File.WriteAllBytes(p, t.EncodeToPNG());
            Destroy(t);
            Debug.Log(TAG + "saved " + p + " red range " + lo + "-" + hi);
        }

        // Reads the copied shadow mask on 30 frames in a row and logs how much it changes from
        // one frame to the next inside the shadowed area (a flicker score; lower is steadier).
        System.Collections.IEnumerator Flicker()
        {
            if (maskRT == null) { Debug.Log(TAG + "flicker: no mask"); yield break; }
            int w = maskRT.width / 4, h = maskRT.height / 4;
            RenderTexture small = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
            Texture2D t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            byte[] prev = null;
            double sum = 0; long cnt = 0; int flips = 0;
            for (int f = 0; f < 31; f++)
            {
                yield return new WaitForEndOfFrame();
                Graphics.Blit(maskRT, small);
                RenderTexture old = RenderTexture.active; RenderTexture.active = small;
                t.ReadPixels(new Rect(0, 0, w, h), 0, 0); t.Apply(); RenderTexture.active = old;
                Color32[] px = t.GetPixels32();
                byte[] cur = new byte[px.Length];
                for (int i = 0; i < px.Length; i++) cur[i] = px[i].r;
                if (prev != null)
                    for (int i = 0; i < cur.Length; i++)
                    {
                        if (cur[i] > 250 && prev[i] > 250) continue;
                        int dd = System.Math.Abs(cur[i] - prev[i]);
                        sum += dd; cnt++;
                        if (dd > 100) flips++;
                    }
                prev = cur;
            }
            Debug.Log(TAG + "flicker score " + (cnt > 0 ? (sum / cnt).ToString("0.00") : "n/a") + " mean change, " + (flips / 30) + " pixels flipping per frame, dist=" + QualitySettings.shadowDistance + " casc=" + QualitySettings.shadowCascades + " proj=" + QualitySettings.shadowProjection);
            small.Release(); Destroy(t);
        }

        static string TPath(Transform t)
        {
            string s = t.name;
            for (Transform p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        static string RelPath(Transform root, Transform t)
        {
            string p = t.name;
            for (Transform x = t.parent; x != null && x != root; x = x.parent) p = x.name + "/" + p;
            return p;
        }

        static string MatNames(Renderer r)
        {
            List<string> n = new List<string>();
            foreach (Material m in r.sharedMaterials) n.Add(m == null ? "-" : m.name);
            return string.Join(", ", n.ToArray());
        }
    }
}
