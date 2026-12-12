using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;

namespace ShadowStudio
{
    // Painted shadows: areas painted on the avatar with the mouse that always show a shadow, even
    // where nothing throws one. The paint is one value per mesh vertex, so it sticks to the skin as
    // the avatar moves. It is drawn into its own screen texture (with its own softness) and
    // multiplied into the picture together with the cast shadows.
    public partial class ShadowStudioPlugin
    {
        [NonSerialized] public bool paintMode, paintErase, paintShow;

        class PaintFile { public Dictionary<string, PaintPart> parts = new Dictionary<string, PaintPart>(); }
        class PaintPart { public int n; public List<int> i = new List<int>(); public List<float> v = new List<float>(); }

        readonly Dictionary<string, float[]> paint = new Dictionary<string, float[]>();
        readonly Dictionary<Renderer, ComputeBuffer> paintBuffers = new Dictionary<Renderer, ComputeBuffer>();
        readonly Dictionary<Renderer, Material> paintMats = new Dictionary<Renderer, Material>();
        readonly HashSet<string> paintDirty = new HashSet<string>();
        readonly List<Dictionary<string, float[]>> paintUndo = new List<Dictionary<string, float[]>>();
        Dictionary<string, float[]> strokeBefore;
        GameObject paintAvatar;
        string paintFile;
        bool stroking;
        Vector3 lastHit;
        static readonly int IdPaintBuf = Shader.PropertyToID("_SSPaintBuf");

        readonly Dictionary<Renderer, Mesh> bakeMeshes = new Dictionary<Renderer, Mesh>();
        readonly Dictionary<Renderer, Vector3[]> frameVerts = new Dictionary<Renderer, Vector3[]>();
        readonly Dictionary<Mesh, int[]> triCache = new Dictionary<Mesh, int[]>();
        int frameVertsFrame = -1;

        bool WantPaint() { return cfg.paintOn && avatar != null && (paint.Count > 0 || paintMode); }

        /// <summary>How much paint there is, for the window.</summary>
        public string PaintSummary()
        {
            int parts = 0, verts = 0;
            foreach (KeyValuePair<string, float[]> kv in paint)
            {
                int n = 0;
                foreach (float x in kv.Value) if (x > 0.002f) n++;
                if (n > 0) { parts++; verts += n; }
            }
            return parts == 0 ? "Nothing painted yet." : verts + " painted points on " + parts + " part(s).";
        }

        // ------------------------------------------------------------------ per frame

        void PaintTick()
        {
            if (avatar != paintAvatar) LoadPaint();
            if (paintMode) PaintInput();
            else if (stroking) EndStroke();
        }

        static Mesh MeshOf(Renderer r)
        {
            SkinnedMeshRenderer s = r as SkinnedMeshRenderer;
            if (s != null) return s.sharedMesh;
            MeshFilter f = r.GetComponent<MeshFilter>();
            return f != null ? f.sharedMesh : null;
        }

        List<Renderer> LiveParts()
        {
            List<Renderer> list = new List<Renderer>();
            if (avatar == null) return list;
            foreach (Renderer r in avatar.GetComponentsInChildren<Renderer>(false))
            {
                if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer)) continue;
                if (!r.enabled || MeshOf(r) == null) continue;
                list.Add(r);
            }
            return list;
        }

        // A helper copy another plugin makes of a part ("Body_FieldProxy" of "Body") shares
        // the part's paint when it has the same vertices.
        static string PaintKey(Renderer r, List<Renderer> all)
        {
            string name = r.name;
            Mesh m = MeshOf(r);
            int n = m != null ? m.vertexCount : -1;
            for (int cut = name.LastIndexOfAny(new[] { '_', ' ' }); cut > 0; cut = name.LastIndexOfAny(new[] { '_', ' ' }, cut - 1))
            {
                string pre = name.Substring(0, cut);
                foreach (Renderer o in all)
                {
                    if (o == r || o.name != pre || !Config.IsCopyName(name, pre)) continue;
                    Mesh om = MeshOf(o);
                    if (om != null && om.vertexCount == n) return pre;
                }
            }
            return name;
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>Records this camera's paint pass. False when nothing painted is in view.</summary>
        bool RecordPaint(CommandBuffer pb, Camera c)
        {
            List<Renderer> all = LiveParts();
            List<KeyValuePair<Renderer, Material>> draw = new List<KeyValuePair<Renderer, Material>>();
            foreach (Renderer r in all)
            {
                float[] data;
                Mesh m = MeshOf(r);
                if (!paint.TryGetValue(PaintKey(r, all), out data) || m == null || data.Length != m.vertexCount) continue;
                Material mat = PaintMaterial(r, data);
                if (mat != null) draw.Add(new KeyValuePair<Renderer, Material>(r, mat));
            }
            if (draw.Count == 0) return false;
            int w = Mathf.Max(64, c.pixelWidth), h = Mathf.Max(64, c.pixelHeight);
            RenderTexture rt = CamRT(paintRTs, c, w, h, RenderTextureFormat.R8, FilterMode.Bilinear);
            pb.SetRenderTarget(rt);
            pb.ClearRenderTarget(false, true, Color.clear);
            foreach (KeyValuePair<Renderer, Material> kv in draw)
            {
                int subs = MeshOf(kv.Key).subMeshCount;
                for (int i = 0; i < subs; i++) pb.DrawRenderer(kv.Key, kv.Value, i, PassPaint);
            }
            if (cfg.paintSoftness > 0.0005f) Blur(pb, rt, w, h, cfg.paintSoftness, false);
            pb.SetGlobalTexture(IdPaint, rt);
            if (paintGrab != null && c == ViewCamera()) pb.Blit(rt, paintGrab);
            return true;
        }

        Material PaintMaterial(Renderer r, float[] data)
        {
            ComputeBuffer buf;
            if (!paintBuffers.TryGetValue(r, out buf) || buf == null || buf.count != data.Length)
            {
                if (buf != null) buf.Release();
                buf = new ComputeBuffer(data.Length, 4);
                buf.SetData(data);
                paintBuffers[r] = buf;
            }
            Material mat;
            if (!paintMats.TryGetValue(r, out mat) || mat == null)
            {
                mat = new Material(overlayShader) { hideFlags = HideFlags.DontSave };
                paintMats[r] = mat;
            }
            mat.SetBuffer(IdPaintBuf, buf);
            return mat;
        }

        void UploadDirty()
        {
            if (paintDirty.Count == 0) return;
            List<Renderer> all = LiveParts();
            foreach (KeyValuePair<Renderer, ComputeBuffer> kv in paintBuffers)
            {
                if (kv.Key == null || kv.Value == null) continue;
                float[] data;
                string k = PaintKey(kv.Key, all);
                if (paintDirty.Contains(k) && paint.TryGetValue(k, out data) && data.Length == kv.Value.count) kv.Value.SetData(data);
            }
            paintDirty.Clear();
        }

        void DropPaintGpu()
        {
            foreach (ComputeBuffer b in paintBuffers.Values) if (b != null) b.Release();
            paintBuffers.Clear();
            foreach (Material m in paintMats.Values) if (m != null) Destroy(m);
            paintMats.Clear();
            foreach (Mesh m in bakeMeshes.Values) if (m != null) Destroy(m);
            bakeMeshes.Clear();
            frameVerts.Clear();
            triCache.Clear();
        }

        // ------------------------------------------------------------------ painting with the mouse

        void PaintInput()
        {
            bool down = Input.GetMouseButton(0);
            if (!down) { if (stroking) EndStroke(); return; }
            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            if (!stroking && (overUi || !Input.GetMouseButtonDown(0))) return;
            Camera cam = ViewCamera();
            if (cam == null) return;
            Ray ray = cam.ScreenPointToRay(Input.mousePosition);
            Vector3 hit;
            if (!Raycast(ray, out hit))
            {
                if (stroking) lastHit = Vector3.positiveInfinity;
                return;
            }
            if (!stroking) { stroking = true; strokeBefore = new Dictionary<string, float[]>(); lastHit = Vector3.positiveInfinity; }
            float rad = Mathf.Max(0.005f, cfg.brushSize * 0.01f);
            bool erase = paintErase || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            // fill the gap to the last dab on fast moves
            int steps = 1;
            if (!float.IsInfinity(lastHit.x)) steps = Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(lastHit, hit) / (rad * 0.4f)), 1, 24);
            for (int s = 1; s <= steps; s++)
                Dab(steps == 1 || float.IsInfinity(lastHit.x) ? hit : Vector3.Lerp(lastHit, hit, s / (float)steps), rad, erase);
            lastHit = hit;
            UploadDirty();
        }

        void Dab(Vector3 p, float rad, bool erase)
        {
            List<Renderer> all = LiveParts();
            float str = Mathf.Clamp01(cfg.brushStrength);
            HashSet<string> done = new HashSet<string>();
            foreach (Renderer r in all)
            {
                Bounds b = r.bounds;
                b.Expand(rad * 2f);
                if (!b.Contains(p)) continue;
                string k = PaintKey(r, all);
                if (done.Contains(k)) continue;
                Vector3[] v = WorldVerts(r);
                if (v == null) continue;
                float[] data;
                if (!paint.TryGetValue(k, out data) || data.Length != v.Length) { data = new float[v.Length]; paint[k] = data; }
                if (!strokeBefore.ContainsKey(k)) strokeBefore[k] = (float[])data.Clone();
                float r2 = rad * rad;
                bool any = false;
                for (int i = 0; i < v.Length; i++)
                {
                    float d2 = (v[i] - p).sqrMagnitude;
                    if (d2 >= r2) continue;
                    float f = 1f - d2 / r2;
                    float a = str * f * f;
                    if (erase) data[i] *= 1f - a;
                    else if (a > data[i]) data[i] = a;
                    any = true;
                }
                if (any) { paintDirty.Add(k); done.Add(k); }
            }
        }

        void EndStroke()
        {
            stroking = false;
            if (strokeBefore != null && strokeBefore.Count > 0)
            {
                paintUndo.Add(strokeBefore);
                if (paintUndo.Count > 30) paintUndo.RemoveAt(0);
                SavePaint();
            }
            strokeBefore = null;
        }

        public void UndoStroke()
        {
            if (paintUndo.Count == 0) return;
            Dictionary<string, float[]> last = paintUndo[paintUndo.Count - 1];
            paintUndo.RemoveAt(paintUndo.Count - 1);
            foreach (KeyValuePair<string, float[]> kv in last) { paint[kv.Key] = kv.Value; paintDirty.Add(kv.Key); }
            UploadDirty();
            SavePaint();
        }

        public void ClearPaint()
        {
            Dictionary<string, float[]> before = new Dictionary<string, float[]>();
            foreach (KeyValuePair<string, float[]> kv in paint) before[kv.Key] = (float[])kv.Value.Clone();
            if (before.Count > 0) paintUndo.Add(before);
            foreach (float[] a in paint.Values) Array.Clear(a, 0, a.Length);
            foreach (string k in paint.Keys) paintDirty.Add(k);
            UploadDirty();
            SavePaint();
        }

        // Vertex positions in world space as the part is posed right now (cached for the frame).
        Vector3[] WorldVerts(Renderer r)
        {
            if (frameVertsFrame != Time.frameCount) { frameVerts.Clear(); frameVertsFrame = Time.frameCount; }
            Vector3[] v;
            if (frameVerts.TryGetValue(r, out v)) return v;
            Matrix4x4 m;
            SkinnedMeshRenderer s = r as SkinnedMeshRenderer;
            if (s != null)
            {
                Mesh bm;
                if (!bakeMeshes.TryGetValue(r, out bm) || bm == null) { bm = new Mesh { hideFlags = HideFlags.DontSave }; bakeMeshes[r] = bm; }
                s.BakeMesh(bm, true);
                v = bm.vertices;
                m = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
            }
            else
            {
                Mesh mesh = MeshOf(r);
                if (mesh == null) return null;
                v = mesh.vertices;
                m = r.transform.localToWorldMatrix;
            }
            for (int i = 0; i < v.Length; i++) v[i] = m.MultiplyPoint3x4(v[i]);
            frameVerts[r] = v;
            return v;
        }

        int[] Tris(Mesh mesh)
        {
            int[] t;
            if (!triCache.TryGetValue(mesh, out t)) { t = mesh.triangles; triCache[mesh] = t; }
            return t;
        }

        bool Raycast(Ray ray, out Vector3 hit)
        {
            hit = Vector3.zero;
            float best = float.MaxValue;
            foreach (Renderer r in LiveParts())
            {
                if (!r.bounds.IntersectRay(ray)) continue;
                Mesh mesh = MeshOf(r);
                Vector3[] v = WorldVerts(r);
                if (v == null || mesh == null) continue;
                int[] t = Tris(mesh);
                Vector3 o = ray.origin, dir = ray.direction;
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    int a = t[i], b = t[i + 1], c = t[i + 2];
                    if (a >= v.Length || b >= v.Length || c >= v.Length) continue;
                    Vector3 e1 = v[b] - v[a], e2 = v[c] - v[a];
                    Vector3 pv = Vector3.Cross(dir, e2);
                    float det = Vector3.Dot(e1, pv);
                    if (det > -1e-9f && det < 1e-9f) continue;
                    float inv = 1f / det;
                    Vector3 tv = o - v[a];
                    float u = Vector3.Dot(tv, pv) * inv;
                    if (u < 0f || u > 1f) continue;
                    Vector3 qv = Vector3.Cross(tv, e1);
                    float w = Vector3.Dot(dir, qv) * inv;
                    if (w < 0f || u + w > 1f) continue;
                    float dist = Vector3.Dot(e2, qv) * inv;
                    if (dist > 0f && dist < best) best = dist;
                }
            }
            if (best == float.MaxValue) return false;
            hit = ray.origin + ray.direction * best;
            return true;
        }

        // ------------------------------------------------------------------ saving

        static string PaintDir { get { return Path.Combine(Application.persistentDataPath, "ShadowStudio_paint"); } }

        static string Safe(string s)
        {
            foreach (char ch in Path.GetInvalidFileNameChars()) s = s.Replace(ch, '_');
            return s.Replace("(Clone)", "").Trim();
        }

        void LoadPaint()
        {
            if (stroking) EndStroke();
            paintAvatar = avatar;
            paint.Clear();
            paintUndo.Clear();
            DropPaintGpu();
            if (avatar == null) { paintFile = null; return; }
            paintFile = Path.Combine(PaintDir, Safe(avatar.name) + ".json");
            try
            {
                if (!File.Exists(paintFile)) return;
                PaintFile f = JsonConvert.DeserializeObject<PaintFile>(File.ReadAllText(paintFile));
                if (f == null || f.parts == null) return;
                foreach (KeyValuePair<string, PaintPart> kv in f.parts)
                {
                    if (kv.Value == null || kv.Value.n <= 0) continue;
                    float[] a = new float[kv.Value.n];
                    for (int j = 0; j < kv.Value.i.Count && j < kv.Value.v.Count; j++)
                        if (kv.Value.i[j] >= 0 && kv.Value.i[j] < a.Length) a[kv.Value.i[j]] = kv.Value.v[j];
                    paint[kv.Key] = a;
                }
                Debug.Log(TAG + "painted shadows loaded: " + PaintSummary());
            }
            catch (Exception e) { Debug.Log(TAG + "painted shadows not read: " + e.Message); }
        }

        void SavePaint()
        {
            if (string.IsNullOrEmpty(paintFile)) return;
            try
            {
                PaintFile f = new PaintFile();
                foreach (KeyValuePair<string, float[]> kv in paint)
                {
                    PaintPart p = new PaintPart { n = kv.Value.Length };
                    for (int j = 0; j < kv.Value.Length; j++)
                        if (kv.Value[j] > 0.002f) { p.i.Add(j); p.v.Add((float)Math.Round(kv.Value[j], 3)); }
                    if (p.i.Count > 0) f.parts[kv.Key] = p;
                }
                Directory.CreateDirectory(PaintDir);
                if (File.Exists(paintFile)) File.Copy(paintFile, paintFile + ".bak", true);
                string tmp = paintFile + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(f));
                if (File.Exists(paintFile)) File.Delete(paintFile);
                File.Move(tmp, paintFile);
            }
            catch (Exception e) { Debug.Log(TAG + "painted shadows not saved: " + e.Message); }
        }
    }
}
