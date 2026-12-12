using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShadowStudio
{
    // Poiyomi 8 (and other toon shaders) can ignore Unity's cast shadows completely, and toon
    // shading turns a light from behind into a flat fill. So the shadows are laid over the picture:
    // the key light's screen-space shadow mask (softened, and scaled per part) and the painted
    // shadows multiply it, and a rim glow is added on edges that face the rim lights.
    public partial class ShadowStudioPlugin
    {
        public Shader overlayShader;   // set in the bundle's prefab

        Material overlayMat;
        RenderTexture maskRT;
        CommandBuffer lightBuf;
        Light bufLight;
        readonly Dictionary<Camera, CommandBuffer> camBufs = new Dictionary<Camera, CommandBuffer>();
        readonly Dictionary<Camera, CommandBuffer> preBufs = new Dictionary<Camera, CommandBuffer>();
        readonly Dictionary<Camera, DepthTextureMode> camDepthModes = new Dictionary<Camera, DepthTextureMode>();
        float nextCamScan, rimDebug;
        Vector3 rimTowardL = Vector3.up, rimTowardR = Vector3.up;   // world directions towards the rim lights, set in Apply
        Mesh screenQuad;
        bool partOn;

        const int PassRim = 0, PassMultiply = 1, PassBlur = 2, PassPaint = 3, PassPart = 4;

        static readonly int IdOn = Shader.PropertyToID("_SSShadowOn");
        static readonly int IdColor = Shader.PropertyToID("_SSShadowColor");
        static readonly int IdRimDir = Shader.PropertyToID("_SSRimDir");
        static readonly int IdRimColor = Shader.PropertyToID("_SSRimColor");
        static readonly int IdRimShape = Shader.PropertyToID("_SSRimShape");
        static readonly int IdMask = Shader.PropertyToID("_SSMask");
        static readonly int IdBlur = Shader.PropertyToID("_SSBlur");
        static readonly int IdBlurTmp = Shader.PropertyToID("_SSBlurTmp");
        static readonly int IdPaint = Shader.PropertyToID("_SSPaint");
        static readonly int IdPaintOn = Shader.PropertyToID("_SSPaintOn");
        static readonly int IdPaintColor = Shader.PropertyToID("_SSPaintColor");
        static readonly int IdPaintShow = Shader.PropertyToID("_SSPaintShow");
        static readonly int IdPart = Shader.PropertyToID("_SSPart");
        static readonly int IdPartOn = Shader.PropertyToID("_SSPartOn");
        static readonly int IdPartVal = Shader.PropertyToID("_SSPartVal");

        // a quad that covers the screen in clip space
        Mesh ScreenQuad()
        {
            if (screenQuad != null) return screenQuad;
            screenQuad = new Mesh { name = "ShadowStudio screen quad", hideFlags = HideFlags.DontSave };
            screenQuad.vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f), new Vector3(1f, 1f, 0f), new Vector3(-1f, 1f, 0f) };
            screenQuad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            screenQuad.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            return screenQuad;
        }

        bool WantShadowOverlay()
        {
            return cfg.screenShadows && cfg.keyOn && cfg.keyStrength > 0f && cfg.shadowDarkness > 0f && key != null;
        }

        bool WantRimOverlay() { return cfg.rimOverlay && cfg.glowStrength > 0f; }

        void OverlayTick()
        {
            if (avatar != paintAvatar) LoadPaint();   // saved paint comes back with its avatar
            bool sh = WantShadowOverlay(), rimOv = WantRimOverlay(), paintOn = WantPaint();
            if (overlayShader == null || (!sh && !rimOv && !paintOn)) { RemoveOverlay(); return; }
            if (overlayMat == null) overlayMat = new Material(overlayShader) { hideFlags = HideFlags.DontSave };

            // the shadow mask copy hangs off the key light
            if (sh)
            {
                int w = Mathf.Max(64, Screen.width), h = Mathf.Max(64, Screen.height);
                if (maskRT == null || maskRT.width != w || maskRT.height != h)
                {
                    DropLightBuf();
                    if (maskRT != null) { maskRT.Release(); Destroy(maskRT); }
                    maskRT = new RenderTexture(w, h, 0, RenderTextureFormat.R8) { name = "ShadowStudio mask", filterMode = FilterMode.Bilinear };
                    maskRT.Create();
                }
                if (lightBuf == null) lightBuf = new CommandBuffer { name = "ShadowStudio copy mask" };
                // re-recorded every frame so the softness sliders take effect at once
                lightBuf.Clear();
                lightBuf.Blit(BuiltinRenderTextureType.CurrentActive, maskRT);
                if (cfg.shadowSoftness > 0.0005f || partOn)
                {
                    Blur(lightBuf, maskRT, maskRT.width, maskRT.height, cfg.shadowSoftness, true);
                    // hand the soft mask back to Unity too, so materials that draw their own shadows get soft edges as well
                    lightBuf.Blit(maskRT, BuiltinRenderTextureType.CurrentActive);
                }
                lightBuf.SetGlobalFloat(IdOn, 1f);
                if (bufLight != key)
                {
                    if (bufLight != null) bufLight.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, lightBuf);
                    key.AddCommandBuffer(LightEvent.AfterScreenspaceMask, lightBuf);
                    bufLight = key;
                }
            }
            else DropLightBuf();

            if (Time.unscaledTime > nextCamScan)
            {
                nextCamScan = Time.unscaledTime + 2f;
                Camera main = ViewCamera();
                foreach (Camera c in Camera.allCameras)
                {
                    bool use = c == main || c.name.IndexOf("Spout") >= 0;
                    if (!use || camBufs.ContainsKey(c)) continue;
                    CommandBuffer b = new CommandBuffer { name = "ShadowStudio overlay" };
                    c.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, b);
                    camBufs[c] = b;
                    camDepthModes[c] = c.depthTextureMode;
                    // per-part values and painted shadows go into their own screen textures as soon
                    // as the depth texture exists, before the shadow mask is made
                    CommandBuffer pb = new CommandBuffer { name = "ShadowStudio parts and paint" };
                    c.AddCommandBuffer(CameraEvent.AfterDepthTexture, pb);
                    preBufs[c] = pb;
                }
                List<Camera> gone = null;
                foreach (Camera c in camBufs.Keys) if (c == null) { if (gone == null) gone = new List<Camera>(); gone.Add(c); }
                if (gone != null) foreach (Camera c in gone)
                {
                    camBufs.Remove(c); camDepthModes.Remove(c); preBufs.Remove(c);
                    RenderTexture rt;
                    if (partRTs.TryGetValue(c, out rt)) { if (rt != null) { rt.Release(); Destroy(rt); } partRTs.Remove(c); }
                    if (paintRTs.TryGetValue(c, out rt)) { if (rt != null) { rt.Release(); Destroy(rt); } paintRTs.Remove(c); }
                }
            }

            float d = Mathf.Clamp01(cfg.shadowDarkness) * Mathf.Clamp01(cfg.screenShadowAmount);
            Shader.SetGlobalColor(IdColor, new Color(1f - 0.62f * d, 1f - 0.62f * d, 1f - 0.55f * d, 1f));
            float pd = Mathf.Clamp01(cfg.paintDarkness);
            Shader.SetGlobalColor(IdPaintColor, new Color(1f - 0.62f * pd, 1f - 0.62f * pd, 1f - 0.55f * pd, 1f));
            Shader.SetGlobalFloat(IdPaintShow, paintShow ? 1f : 0f);
            float rs = cfg.glowStrength;
            Shader.SetGlobalColor(IdRimColor, new Color(rs, rs, rs * 1.03f, 1f));
            Shader.SetGlobalVector(IdRimShape, new Vector4(Mathf.Clamp(cfg.rimWidth, 0.02f, 1f), 0.12f, rimDebug, 0f));
            if (!sh) Shader.SetGlobalFloat(IdOn, 0f);
            if (paintOn) PaintTick();

            List<KeyValuePair<Renderer, Vector2>> partVals = sh ? PartValues() : new List<KeyValuePair<Renderer, Vector2>>();
            partOn = partVals.Count > 0;

            foreach (KeyValuePair<Camera, CommandBuffer> kv in camBufs)
            {
                Camera c = kv.Key;
                CommandBuffer b = kv.Value;
                b.Clear();
                CommandBuffer pre;
                preBufs.TryGetValue(c, out pre);
                if (pre != null) pre.Clear();
                bool needDepth = rimOv || paintOn || partOn || cfg.shadowSoftness > 0.0005f;
                if (needDepth && (c.depthTextureMode & DepthTextureMode.Depth) == 0) c.depthTextureMode |= DepthTextureMode.Depth;

                bool parts = pre != null && partOn && RecordParts(pre, c, partVals);
                bool painted = pre != null && paintOn && RecordPaint(pre, c);
                if (pre != null) pre.SetGlobalFloat(IdPartOn, parts ? 1f : 0f);

                if (sh || painted)
                {
                    if (sh) b.SetGlobalTexture(IdMask, maskRT);
                    b.SetGlobalFloat(IdPaintOn, painted ? 1f : 0f);
                    b.DrawMesh(ScreenQuad(), Matrix4x4.identity, overlayMat, 0, PassMultiply);
                    b.SetGlobalFloat(IdOn, 0f);
                    b.SetGlobalFloat(IdPaintOn, 0f);
                    b.SetGlobalFloat(IdPartOn, 0f);
                }
                if (rimOv)
                {
                    // re-recorded every frame: the rim direction is per camera, in its view space
                    for (int side = 0; side < 2; side++)
                    {
                        Vector3 v = c.worldToCameraMatrix.MultiplyVector(side == 0 ? rimTowardL : rimTowardR);
                        b.SetGlobalVector(IdRimDir, new Vector4(v.x, v.y, v.z, 0f));
                        b.Blit(Texture2D.blackTexture, BuiltinRenderTextureType.CurrentActive, overlayMat, PassRim);
                    }
                }
            }
        }

        // Parts with their own shadow amount or softness: R = amount, G = softness. The rest of
        // the screen keeps full amount and the main softness.
        bool RecordParts(CommandBuffer pre, Camera c, List<KeyValuePair<Renderer, Vector2>> vals)
        {
            int w = Mathf.Max(64, c.pixelWidth), h = Mathf.Max(64, c.pixelHeight);
            // kept alive between buffers: a temporary texture is gone again by the time the
            // overlay buffer reads it later in the frame
            RenderTexture rt = CamRT(partRTs, c, w, h, RenderTextureFormat.RGHalf, FilterMode.Point);
            pre.SetRenderTarget(rt);
            pre.ClearRenderTarget(false, true, new Color(1f, Mathf.Max(0f, cfg.shadowSoftness), 0f, 1f));
            foreach (KeyValuePair<Renderer, Vector2> kv in vals)
            {
                Renderer r = kv.Key;
                Mesh m = MeshOf(r);
                if (m == null) continue;
                Material mat = PartMaterial(r);
                mat.SetVector(IdPartVal, new Vector4(kv.Value.x, kv.Value.y, 0f, 0f));
                for (int i = 0; i < m.subMeshCount; i++) pre.DrawRenderer(r, mat, i, PassPart);
            }
            pre.SetGlobalTexture(IdPart, rt);
            return true;
        }

        readonly Dictionary<Camera, RenderTexture> partRTs = new Dictionary<Camera, RenderTexture>();
        readonly Dictionary<Camera, RenderTexture> paintRTs = new Dictionary<Camera, RenderTexture>();

        static RenderTexture CamRT(Dictionary<Camera, RenderTexture> d, Camera c, int w, int h, RenderTextureFormat f, FilterMode fm)
        {
            RenderTexture rt;
            if (d.TryGetValue(c, out rt) && rt != null && rt.width == w && rt.height == h) return rt;
            if (rt != null) { rt.Release(); Destroy(rt); }
            rt = new RenderTexture(w, h, 0, f) { name = "ShadowStudio cam", filterMode = fm, hideFlags = HideFlags.DontSave };
            rt.Create();
            d[c] = rt;
            return rt;
        }

        static void DropCamRTs(Dictionary<Camera, RenderTexture> d)
        {
            foreach (RenderTexture rt in d.Values) if (rt != null) { rt.Release(); Destroy(rt); }
            d.Clear();
        }

        readonly Dictionary<Renderer, Material> partMats = new Dictionary<Renderer, Material>();

        Material PartMaterial(Renderer r)
        {
            Material mat;
            if (!partMats.TryGetValue(r, out mat) || mat == null)
            {
                mat = new Material(overlayShader) { hideFlags = HideFlags.DontSave };
                partMats[r] = mat;
            }
            return mat;
        }

        // Two-pass blur that stops at depth edges, so a soft shadow does not bleed from the body
        // onto the background or between parts far apart. radius is in metres; perPart reads each
        // pixel's own radius from the per-part texture.
        void Blur(CommandBuffer b, RenderTargetIdentifier rt, int w, int h, float radius, bool perPart)
        {
            b.GetTemporaryRT(IdBlurTmp, w, h, 0, FilterMode.Bilinear, RenderTextureFormat.R8);
            b.SetGlobalVector(IdBlur, new Vector4(1f, 0f, radius, perPart ? 1f : 0f));
            b.Blit(rt, IdBlurTmp, overlayMat, PassBlur);
            b.SetGlobalVector(IdBlur, new Vector4(0f, 1f, radius, perPart ? 1f : 0f));
            b.Blit(IdBlurTmp, rt, overlayMat, PassBlur);
            b.ReleaseTemporaryRT(IdBlurTmp);
        }

        void DropLightBuf()
        {
            if (bufLight != null && lightBuf != null) bufLight.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, lightBuf);
            bufLight = null;
            if (lightBuf != null) { lightBuf.Release(); lightBuf = null; }
            Shader.SetGlobalFloat(IdOn, 0f);
        }

        void RemoveOverlay()
        {
            DropLightBuf();
            foreach (KeyValuePair<Camera, CommandBuffer> kv in camBufs)
            {
                if (kv.Key == null) continue;
                kv.Key.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, kv.Value);
                CommandBuffer pb;
                if (preBufs.TryGetValue(kv.Key, out pb)) { kv.Key.RemoveCommandBuffer(CameraEvent.AfterDepthTexture, pb); pb.Release(); }
                DepthTextureMode m;
                if (camDepthModes.TryGetValue(kv.Key, out m) && (m & DepthTextureMode.Depth) == 0)
                    kv.Key.depthTextureMode &= ~DepthTextureMode.Depth;
                kv.Value.Release();
            }
            camBufs.Clear();
            preBufs.Clear();
            camDepthModes.Clear();
            if (maskRT != null) { maskRT.Release(); Destroy(maskRT); maskRT = null; }
            foreach (Material m in partMats.Values) if (m != null) Destroy(m);
            partMats.Clear();
            DropCamRTs(partRTs);
            DropCamRTs(paintRTs);
            Shader.SetGlobalFloat(IdPartOn, 0f);
            Shader.SetGlobalFloat(IdPaintOn, 0f);
        }
    }
}
