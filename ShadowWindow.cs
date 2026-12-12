using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ShadowStudio
{
    /// <summary>Drag a window by its background.</summary>
    public class WindowDrag : MonoBehaviour, IDragHandler, IPointerDownHandler
    {
        public void OnDrag(PointerEventData e)
        {
            Canvas c = GetComponentInParent<Canvas>();
            float s = c != null ? c.rootCanvas.scaleFactor : 1f;
            ((RectTransform)transform).anchoredPosition += e.delta / Mathf.Max(0.01f, s);
        }
        public void OnPointerDown(PointerEventData e) { transform.SetAsLastSibling(); }
    }

    public partial class ShadowStudioPlugin
    {
        const string REPO = "alienware377/VNyan-Shadow-Studio";
        const float W = 420f, H = 600f, PAD = 12f;
        static readonly Color BG = new Color(0.13f, 0.13f, 0.15f, 1f);
        static readonly Color ROW = new Color(0.22f, 0.22f, 0.26f, 1f);
        static readonly Color INK = new Color(0.05f, 0.05f, 0.07f, 1f);
        static readonly Color GREEN = new Color(0.25f, 0.75f, 0.4f, 1f);
        static readonly Color GREY = new Color(0.45f, 0.45f, 0.48f, 1f);
        static readonly Color CHIP = new Color(0.22f, 0.30f, 0.55f, 0.95f);

        class Section { public string name; public RectTransform head, body; public Text mark; public bool open; public float height; }

        GameObject window;
        RectTransform content, body;
        Font font;
        Text status;
        float rowY;
        bool loading;
        Sprite round;
        readonly List<Action> refresh = new List<Action>();
        readonly List<Section> sections = new List<Section>();
        readonly List<RectTransform> topRows = new List<RectTransform>();
        float topHeight;

        GameObject tip;
        string tipFor;
        float tipLeft;

        readonly List<string> undo = new List<string>();
        readonly List<string> redo = new List<string>();
        string lastKey = "";
        float lastEdit, saveAt;

        void BuildWindow()
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            round = Circle();
            GameObject seed = new GameObject("ShadowStudioWindow", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            window = (GameObject)VNyanInterface.VNyanInterface.VNyanUI.instantiateUIPrefab(seed);
            Destroy(seed);
            if (window == null) return;
            window.name = "ShadowStudioWindow";
            RectTransform rt = (RectTransform)window.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(W, H);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = Vector3.one;
            window.GetComponent<Image>().color = BG;
            window.AddComponent<WindowDrag>();

            Label(rt, "Title", "Shadow Studio", PAD, 10f, W - 90f, 22f, 15, FontStyle.Bold);
            status = Label(rt, "Label_Status", "", PAD, 34f, W - 2f * PAD, 30f, 11, FontStyle.Italic);
            status.horizontalOverflow = HorizontalWrapMode.Wrap;
            status.alignment = TextAnchor.UpperLeft;
            PluginChrome.EnsureCloseX(rt, delegate { window.SetActive(false); }, font);
            PluginChrome.CheckForUpdate(this, rt, REPO, VERSION, TAG, font, 0f);

            RectTransform view = Box(rt, "Viewport", PAD, 68f, W - 2f * PAD, H - 68f - 46f, new Color(0f, 0f, 0f, 0.01f));
            view.gameObject.AddComponent<RectMask2D>();
            content = Box(view, "Content", 0f, 0f, W - 2f * PAD, 100f, Color.clear);
            content.GetComponent<Image>().raycastTarget = false;
            ScrollRect sr = view.gameObject.AddComponent<ScrollRect>();
            sr.content = content; sr.viewport = view; sr.horizontal = false;
            sr.movementType = ScrollRect.MovementType.Clamped; sr.scrollSensitivity = 24f;

            body = content;
            Rows();
            EndSection();
            Layout();

            float bw = (W - 2f * PAD - 12f) / 3f, by = H - 38f;
            Btn(rt, "Button_Undo", "Undo", PAD, by, bw, 26f, Undo);
            Btn(rt, "Button_Redo", "Redo", PAD + bw + 6f, by, bw, 26f, Redo);
            Btn(rt, "Button_Defaults", "Defaults", PAD + 2f * (bw + 6f), by, bw, 26f, delegate
            {
                Touched("defaults");
                bool on = cfg.enabled;
                Config old = cfg;
                cfg = new Config();
                cfg.enabled = on;
                // part settings and groups are hand-made, Defaults leaves them alone
                cfg.parts = old.parts;
                cfg.groups = old.groups;
                PushToUi();
            });
            PushToUi();
            window.SetActive(false);
        }

        void Rows()
        {
            Toggle("On", "Turns the soft shaded look on: the avatar is lit by a key light that throws real shadows (arms on the body, hair on the face, clothes on skin), a faint fill and two rim lights behind the sides, like a soft shaded preview in Blender.\n\nOff puts VNyan's own lighting back exactly as it was.",
                () => cfg.enabled, v => cfg.enabled = v);
            Toggle("Lights turn with the camera", "On: the lights stay put relative to the view, so every camera angle gets the same readable shading, like a fixed studio setup.\n\nOff: the lights stay put relative to the avatar's front instead.",
                () => cfg.followCamera, v => cfg.followCamera = v);

            Fold("Key light");
            Toggle("Key light on", "The main light, from the upper left behind the camera. It is the only light that throws shadows.\n\nWorks together with: everything in Shadows.",
                () => cfg.keyOn, v => cfg.keyOn = v);
            Slide("Brightness", "How bright the main light is. 0.86 is the default.", 0f, 3f, () => cfg.keyStrength, v => cfg.keyStrength = v);
            Slide("Height (deg)", "Tilts the main light up or down. -48 is the default. Further from 0 makes shadows fall lower and longer.",
                -180f, 180f, () => cfg.keyHeight, v => cfg.keyHeight = v);
            Slide("Side (deg)", "Swings the main light left or right. -32 is the default (light from your upper left).",
                -180f, 180f, () => cfg.keySide, v => cfg.keySide = v);

            Fold("Fill and rim");
            Toggle("Fill light on", "A faint light from the lower right that keeps shadowed areas from going fully dark. It throws no shadows.",
                () => cfg.fillOn, v => cfg.fillOn = v);
            Slide("Fill brightness", "How much the shadows are lifted. 0.13 is the default.", 0f, 2f, () => cfg.fillStrength, v => cfg.fillStrength = v);
            Toggle("Rim lights on", "Two lights, one on each side of the avatar and a little behind, shining forwards across the avatar's sides. They draw bright edges down both sides so the avatar stands out from the background, like a photo studio rim setup. They throw no shadows.",
                () => cfg.rimOn, v => cfg.rimOn = v);
            Slide("Rim brightness", "How bright each rim light is.", 0f, 2f, () => cfg.rimStrength, v => cfg.rimStrength = v);
            Slide("Rim out to sides (m)", "How far out to each side of the avatar the two rim lights stand. They always point at the chest, wherever they are.\n\nWorks together with: Rim behind, Rim height.",
                0f, 4f, () => cfg.rimOut, v => cfg.rimOut = v);
            Slide("Rim behind (m)", "How far behind the avatar the rim lights stand. 0 is level with the avatar, so the sides light up wide. Further back makes the lit edge thinner. Below 0 moves them in front of the avatar.",
                -2f, 4f, () => cfg.rimBack, v => cfg.rimBack = v);
            Slide("Rim height (m)", "How high above the chest the rim lights are. Higher lights shoulders and hair edges more, below 0 lights from underneath.",
                -2f, 3f, () => cfg.rimHigh, v => cfg.rimHigh = v);
            Toggle("Rim edge glow", "Paints a glow on the outline edges that face the rim lights. Works on its own or together with the rim lights (then you get both the lit sides and a crisp bright outline).\n\nWorks together with: Glow brightness, Rim width, and the rim light position sliders (the glow faces the same way).",
                () => cfg.rimOverlay, v => cfg.rimOverlay = v);
            Slide("Glow brightness", "How bright the edge glow is, separate from the rim lights' brightness.", 0f, 2f, () => cfg.glowStrength, v => cfg.glowStrength = v);
            Slide("Rim width", "Only for the edge glow: how far in from the outline it reaches. Small is a thin line, big is a wide soft glow.", 0.05f, 1f, () => cfg.rimWidth, v => cfg.rimWidth = v);
            Slide("VNyan's own lights", "How much of VNyan's normal lighting stays on. 0 uses only these lights. 1 keeps VNyan's lights at full strength on top (their shadows stay off so they don't fight the key light's).",
                0f, 1f, () => cfg.vnyanLights, v => cfg.vnyanLights = v);

            Fold("Ambient");
            Toggle("Grey ambient on", "Soft even light from every side, like a grey photo studio. Off keeps VNyan's own ambient colour.",
                () => cfg.ambientOn, v => cfg.ambientOn = v);
            Slide("Ambient brightness", "How bright the even light is. 0.62 is the default. Lower makes shadows deeper.",
                0f, 2f, () => cfg.ambientLevel, v => cfg.ambientLevel = v);

            Fold("Shadows");
            Toggle("Avatar throws shadows", "Every part of the avatar casts shadows onto itself and the floor, and shows shadows cast on it. Off leaves each part as the avatar was made.",
                () => cfg.avatarCasts, v => cfg.avatarCasts = v);
            Toggle("Shadows on every material", "Lays the key light's shadows over the finished picture, so they show even on materials that ignore shadows (like Poiyomi 8). Off leaves it to each material.\n\nWorks together with: Darkness.",
                () => cfg.screenShadows, v => cfg.screenShadows = v);
            Slide("Overlay strength", "How much of that laid-over shadow shows. Lower it if parts that already show shadows look too dark.",
                0f, 1f, () => cfg.screenShadowAmount, v => cfg.screenShadowAmount = v);
            Slide("Show on materials", "How strongly shadows show on Poiyomi, lilToon and MToon materials (Poiyomi's 'Receive Casted Shadows'). Poiyomi starts at 0, which hides every cast shadow.\n\nLocked Poiyomi materials keep the amount they were locked with: set it in Material Studio and lock again.",
                0f, 1f, () => cfg.showOnMaterials, v => cfg.showOnMaterials = v);
            Slide("Darkness", "How dark the shadows are. 1 is full shadow, 0 hides them.", 0f, 1f, () => cfg.shadowDarkness, v => cfg.shadowDarkness = v);
            Toggle("Steady shadows", "Keeps the shadow map one fixed size and position so shadow edges don't flicker or crawl when you move. Off can look a little sharper up close but shimmers.",
                () => cfg.stableShadows, v => cfg.stableShadows = v);
            Toggle("Soft edges", "Blurs shadow edges a little. Off gives crisp, blocky edges.", () => cfg.softEdges, v => cfg.softEdges = v);
            Slide("Softness (m)", "How blurry the edges of cast shadows are, in metres on the avatar, so it looks the same near and far. 0 keeps them crisp. Parts can have their own softness in Parts and groups.\n\nWorks together with: Shadows on every material (the softness shows on the laid-over shadows).",
                0f, 0.1f, () => cfg.shadowSoftness, v => cfg.shadowSoftness = v);
            Slide("Reach past avatar (m)", "How far behind your avatar shadows still get drawn (it follows the camera on its own). Smaller looks sharper and more detailed; bigger also shadows props further back.",
                0.5f, 10f, () => cfg.shadowReach, v => cfg.shadowReach = v);
            Slide("Offset", "Pushes shadows away from the surface that throws them. Raise it if you see striped or speckled shading; lower it if shadows look detached (like a gap under a strap).",
                0f, 0.2f, () => cfg.shadowOffset, v => cfg.shadowOffset = v);
            Slide("Edge offset", "Like Offset, but along the surface direction. Raise it for stripes on curved skin; lower it if thin parts (straps, fingers) stop throwing shadows.",
                0f, 1f, () => cfg.edgeOffset, v => cfg.edgeOffset = v);

            PaintRows();
            PartRows();
            PresetRows();
        }

        // ------------------------------------------------------------------ messages

        string note;
        float noteUntil;

        void Note(string s) { note = s; noteUntil = Time.unscaledTime + 6f; }

        void ButtonRow(string a, string helpA, Action actA, string b, string helpB, Action actB, string c = null, string helpC = null, Action actC = null)
        {
            int n = c == null ? 2 : 3;
            float gap = 6f, total = W - 2f * PAD - 6f;
            float bw = (total - gap * (n - 1)) / n;
            string[] names = { a, b, c };
            string[] helps = { helpA, helpB, helpC };
            Action[] acts = { actA, actB, actC };
            for (int i = 0; i < n; i++)
            {
                Action act = acts[i];
                string label = names[i];
                float x = i * (bw + gap);
                Btn(body, "Button_" + label, label, x, rowY, bw, 26f, delegate
                {
                    try { Touched("button " + label); act(); }
                    catch (Exception e) { Note(label + " failed: " + e.Message); }
                    PushToUi();
                });
                Help(body, label, helps[i], x + bw - 15f, rowY + 2f);
            }
            rowY += 31f;
        }

        InputField NameField(string key, float x, float w, string help)
        {
            RectTransform fr = Box(body, "Input_" + key, x, rowY + 2f, w, 24f, Color.white);
            fr.gameObject.SetActive(false);
            Text ft = Label(fr, "Text", "", 6f, 0f, w - 26f, 24f, 12, FontStyle.Normal);
            ft.color = INK; ft.alignment = TextAnchor.MiddleLeft; ft.supportRichText = false;
            InputField f = fr.gameObject.AddComponent<InputField>();
            f.textComponent = ft;
            fr.gameObject.SetActive(true);
            Help(body, key, help, x + w - 16f, rowY + 7f);
            return f;
        }

        static bool EnterPressed() { return Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter); }

        // ------------------------------------------------------------------ painted shadows

        Text paintInfo;

        void PaintRows()
        {
            Fold("Painted shadows");
            Toggle("Painted shadows on", "Shows the shadows you painted on the avatar. They stay put on the skin and clothes as you move, and show even where nothing throws a shadow (like under a chin strap or inside a fold).\n\nWorks together with: Painted darkness, Painted softness.",
                () => cfg.paintOn, v => cfg.paintOn = v);
            Toggle("Paint mode", "While this is on, hold the left mouse button on the avatar and drag to paint shadow. Hold Shift (or turn on Erase) to wipe it off. Each stroke saves on its own.\n\nTurn it off when you are done so clicks on the avatar do nothing again.\n\nWorks together with: Brush size, Brush strength, Show painted areas.",
                () => paintMode, v => { paintMode = v; if (v) paintShow = true; });
            Toggle("Erase", "The brush wipes painted shadow away instead of adding it. Holding Shift while painting does the same.",
                () => paintErase, v => paintErase = v);
            Toggle("Show painted areas", "Tints the painted areas red so you can see exactly where you painted. Turn it off to see the real shadow.",
                () => paintShow, v => paintShow = v);
            Slide("Brush size (cm)", "How wide the brush is on the avatar, in centimetres. The edge of the brush fades out softly.",
                0.5f, 30f, () => cfg.brushSize, v => cfg.brushSize = v);
            Slide("Brush strength", "How dark one stroke paints, from a light touch (low) to full shadow (1). Painting over a spot never makes it lighter; use Erase for that.",
                0f, 1f, () => cfg.brushStrength, v => cfg.brushStrength = v);
            Slide("Painted darkness", "How dark the painted shadows are. 1 matches the cast shadows at full Darkness.",
                0f, 1f, () => cfg.paintDarkness, v => cfg.paintDarkness = v);
            Slide("Painted softness (m)", "How blurry the edges of the painted shadows are, in metres. Separate from the softness of the cast shadows.",
                0f, 0.1f, () => cfg.paintSoftness, v => cfg.paintSoftness = v);
            ButtonRow("Undo stroke", "Takes back the last brush stroke (or the last Clear). Up to 30 steps.", delegate { UndoStroke(); Note("Took back the last stroke."); },
                      "Clear all paint", "Wipes every painted shadow off this avatar. Undo stroke brings it back; a copy of the last save also stays next to the paint file (.bak).", delegate { ClearPaint(); Note("Cleared the painted shadows. Undo stroke brings them back."); });
            paintInfo = Label(body, "Lbl_PaintInfo", "", 0f, rowY, W - 2f * PAD - 10f, 20f, 11, FontStyle.Italic);
            paintInfo.alignment = TextAnchor.MiddleLeft;
            refresh.Add(delegate { paintInfo.text = PaintSummary(); });
            rowY += 22f;
        }

        // ------------------------------------------------------------------ parts and groups

        const float PartRowH = 24f;
        Section partSec;
        float partTop;
        RectTransform partList;
        Text partTitle;
        InputField groupField;
        List<string> partNames = new List<string>();
        readonly HashSet<string> openFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        float nextPartScan, nextTreeBuild;
        bool treeDirty = true;

        void PartRows()
        {
            Fold("Parts and groups");
            partSec = sections[sections.Count - 1];
            partTitle = Label(body, "Lbl_PartTitle", "", 0f, rowY, W - 2f * PAD - 30f, 22f, 12, FontStyle.Bold);
            partTitle.alignment = TextAnchor.MiddleLeft;
            Help(body, "Parts and groups", "Shadow settings for single parts (meshes) of the avatar, or for groups of them, like the groups in Jiggle Physics and PhysBones.\n\nPick a part or a group folder in the list at the bottom, then change it with the controls here. Parts you never change follow the main settings.\n\nWorks together with: Shadows (the main settings), Presets.",
                W - 2f * PAD - 18f, rowY + 5f);
            rowY += 26f;
            Toggle("Throws shadows", "This part throws shadows onto the rest of the avatar. Turn it off for things like glasses lenses, hair strands or props whose shadows look wrong.",
                () => ShownPart().cast, v => EditParts(p => p.cast = v));
            Slide("Shadow amount", "How much shadow shows on this part. 1 is the same as everywhere else, 0 shows no shadows on it (good for eyes or glowing bits).",
                0f, 1f, () => ShownPart().amount, v => EditParts(p => p.amount = v));
            Toggle("Own softness", "This part uses its own shadow softness instead of the main Softness slider.\n\nWorks together with: Softness (m) just below.",
                () => ShownPart().ownSoftness, v => EditParts(p => p.ownSoftness = v));
            Slide("Softness (m)", "How blurry shadow edges are on this part, in metres. Moving it turns Own softness on.",
                0f, 0.1f, () => ShownPart().softness, v => EditParts(p => { p.softness = v; p.ownSoftness = true; }));
            ButtonRow("Copy", "Copies the shown part's shadow settings.", CopyPart,
                      "Paste", "Puts copied settings on the shown part (and everyone it edits together with).", PastePart,
                      "Undo paste", "Takes back the last change, paste included (same as Undo at the bottom).", Undo);

            groupField = NameField("Group name", 0f, W - 2f * PAD - 6f,
                "The name of the group the buttons below act on. Type a new name and press Enter to rename it.");
            groupField.onEndEdit.AddListener(txt =>
            {
                if (!EnterPressed()) { treeDirty = true; return; }
                Touched("rename group");
                if (!RenameGroup(txt)) Note("That name is empty or already used by another group.");
                PushToUi();
            });
            rowY += 30f;
            ButtonRow("New group", "Makes a new group (with the shown part in it) and opens ticks in the list so you can pick its members.", NewGroup,
                      "Delete group", "Deletes the group. Its parts keep their own settings.", DeleteGroup,
                      "Pick members", "Shows ticks in the list: tick the parts that belong to the group. Press it again (or Done) to finish.", delegate { if (CurGroup() != null) pickMembers = !pickMembers; else Note("Make or pick a group first."); treeDirty = true; });
            ButtonRow("Apply to group", "Gives every member of the group the settings of the shown part.", ApplyToGroup,
                      "Paste to group", "Gives every member of the group the copied settings.", PasteToGroup);
            Toggle("Edit together", "On: changing one member of this group changes every member. Off: members can be set one by one (picking the group's folder still edits them all).",
                () => { PartGroup g = CurGroup(); return g != null && g.linked; }, v => { PartGroup g = CurGroup(); if (g != null) g.linked = v; });
            refresh.Add(delegate
            {
                PartGroup g = CurGroup();
                if (!groupField.isFocused) groupField.text = g != null ? g.name : "";
            });
            partTop = rowY;
            partList = Box(body, "PartList", 0f, rowY, W - 2f * PAD - 6f, 10f, new Color(0f, 0f, 0f, 0.01f));
            partList.GetComponent<Image>().raycastTarget = false;
            rowY += 14f;
        }

        // the list follows the loaded avatar; the section grows and shrinks with it
        void PartTick()
        {
            if (partSec == null) return;
            if (Time.unscaledTime > nextPartScan)
            {
                nextPartScan = Time.unscaledTime + 1f;
                List<string> names = PartNames();
                bool same = names.Count == partNames.Count;
                for (int i = 0; same && i < names.Count; i++) same = names[i] == partNames[i];
                if (!same) { partNames = names; treeDirty = true; }
            }
            if (treeDirty && Time.unscaledTime > nextTreeBuild) { nextTreeBuild = Time.unscaledTime + 0.2f; treeDirty = false; BuildTree(); }
        }

        void BuildTree()
        {
            for (int i = partList.childCount - 1; i >= 0; i--) Destroy(partList.GetChild(i).gameObject);
            float y = 0f, w = W - 2f * PAD - 6f;
            PartGroup cur = CurGroup();
            PartGroup picked = GroupNamed(selGroupName);
            partTitle.text = picked != null ? "Group '" + picked.name + "': " + picked.members.Count + " part(s)"
                : selPart != null ? "Part: " + selPart : "Pick a part or group in the list below.";

            if (pickMembers && cur != null)
            {
                TreeRow(ref y, w, 0f, "Tick the parts that belong to '" + cur.name + "'", "", false, null, true, null);
                Btn(partList, "Button_PickDone", "Done", w - 70f, y - PartRowH, 66f, PartRowH - 2f, delegate { pickMembers = false; treeDirty = true; });
                List<string> all = new List<string>(partNames);
                foreach (string m in cur.members) AddNameTo(all, m);
                foreach (string n in all)
                {
                    string cap = n;
                    PartGroup g = cur;
                    TreeRow(ref y, w, 8f, n, PartSummary(n), false, delegate { Touched("member " + cap); ToggleMember(g, cap); }, false, HasMember(cur, n));
                }
            }
            else
            {
                List<string> grouped = new List<string>();
                foreach (PartGroup g in cfg.groups)
                {
                    PartGroup cap = g;
                    bool open = openFolders.Contains("g:" + g.name);
                    FolderRow(ref y, w, (open ? "[-] " : "[+] ") + g.name + "  (" + g.members.Count + (g.linked ? ", together" : "") + ")",
                        picked == g, "g:" + g.name, delegate { SelectGroup(cap); });
                    foreach (string m in g.members)
                    {
                        AddNameTo(grouped, m);
                        if (!open) continue;
                        string mc = m;
                        bool here = partNames.Exists(x => string.Equals(x, mc, StringComparison.OrdinalIgnoreCase));
                        TreeRow(ref y, w, 18f, m + (here ? "" : "  (not on this avatar)"), PartSummary(m), picked == null && string.Equals(selPart, m, StringComparison.OrdinalIgnoreCase),
                            delegate { SelectPart(mc); }, false, null);
                    }
                }
                bool openRest = !openFolders.Contains("rest-closed");
                FolderRow(ref y, w, (openRest ? "[-] " : "[+] ") + "Not in a group", false, "rest", null);
                if (openRest)
                    foreach (string n in partNames)
                    {
                        if (grouped.Exists(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase))) continue;
                        string cap = n;
                        TreeRow(ref y, w, 18f, n, PartSummary(n), picked == null && string.Equals(selPart, n, StringComparison.OrdinalIgnoreCase),
                            delegate { SelectPart(cap); }, false, null);
                    }
            }
            partList.sizeDelta = new Vector2(w, Mathf.Max(10f, y));
            partSec.height = partTop + y + 10f;
            partSec.body.sizeDelta = new Vector2(W - 2f * PAD, partSec.height);
            loading = true;
            try { foreach (Action a in refresh) a(); }
            finally { loading = false; }
            treeDirty = false;
            Layout();
        }

        static void AddNameTo(List<string> list, string n)
        {
            if (!list.Exists(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase))) list.Add(n);
        }

        void FolderRow(ref float y, float w, string text, bool selected, string key, Action pick)
        {
            RectTransform row = Box(partList, "Folder", 0f, y, w, PartRowH - 2f, selected ? new Color(0.25f, 0.45f, 0.3f, 1f) : ROW);
            Text t = Label(row, "Text", text, 30f, 0f, w - 36f, PartRowH - 2f, 12, FontStyle.Bold);
            t.alignment = TextAnchor.MiddleLeft;
            // the [+]/[-] corner opens and closes, the name picks the whole group
            Btn(row, "Button_Open", "", 0f, 0f, 28f, PartRowH - 2f, delegate
            {
                string k = key == "rest" ? "rest-closed" : key;
                bool isOpen = key == "rest" ? !openFolders.Contains(k) : openFolders.Contains(k);
                if (key == "rest") { if (isOpen) openFolders.Add(k); else openFolders.Remove(k); }
                else { if (isOpen) openFolders.Remove(k); else openFolders.Add(k); }
                treeDirty = true;
            }).GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.04f);
            if (pick != null)
            {
                Button b = row.gameObject.AddComponent<Button>();
                b.transition = Selectable.Transition.None;
                b.onClick.AddListener(delegate { pick(); if (!openFolders.Contains(key)) openFolders.Add(key); PushToUi(); });
            }
            y += PartRowH;
        }

        void TreeRow(ref float y, float w, float indent, string name, string summary, bool selected, Action click, bool header, bool? tick)
        {
            RectTransform row = Box(partList, "Part", indent, y, w - indent, PartRowH - 2f,
                selected ? new Color(0.25f, 0.45f, 0.3f, 1f) : header ? new Color(0f, 0f, 0f, 0.01f) : new Color(1f, 1f, 1f, 0.03f));
            float x = 6f;
            if (tick.HasValue)
            {
                Box(row, "Light", 4f, 4f, 14f, 14f, tick.Value ? GREEN : GREY);
                x = 24f;
            }
            Text t = Label(row, "Name", name, x, 0f, w - indent - x - 120f, PartRowH - 2f, 11, header ? FontStyle.Italic : FontStyle.Normal);
            t.alignment = TextAnchor.MiddleLeft;
            if (!string.IsNullOrEmpty(summary))
            {
                Text s = Label(row, "Summary", summary, w - indent - 120f, 0f, 116f, PartRowH - 2f, 10, FontStyle.Italic);
                s.alignment = TextAnchor.MiddleRight;
                s.color = new Color(0.75f, 0.85f, 1f, 1f);
            }
            if (click != null)
            {
                Button b = row.gameObject.AddComponent<Button>();
                b.transition = Selectable.Transition.None;
                b.onClick.AddListener(delegate { click(); PushToUi(); });
            }
            y += PartRowH;
        }

        // ------------------------------------------------------------------ presets

        Section presetSec;
        float presetTop;
        RectTransform presetList;
        InputField presetField;
        bool presetsDirty = true;

        void PresetRows()
        {
            Fold("Presets");
            presetSec = sections[sections.Count - 1];
            presetField = NameField("Preset name", 0f, W - 2f * PAD - 120f,
                "Type a name, then press Save preset. A preset keeps every setting (lights, shadows, parts and groups). Painted shadows belong to the avatar and are not part of a preset.");
            Btn(body, "Button_SavePreset", "Save preset", W - 2f * PAD - 112f, rowY + 1f, 106f, 26f, delegate
            {
                string name = presetField.text;
                bool exists = PresetNames().Exists(x => string.Equals(x, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                Note(SavePreset(name) + (exists ? " The old one is kept as a .bak file." : ""));
                presetsDirty = true;
            });
            rowY += 31f;
            presetTop = rowY;
            presetList = Box(body, "PresetList", 0f, rowY, W - 2f * PAD - 6f, 10f, new Color(0f, 0f, 0f, 0.01f));
            presetList.GetComponent<Image>().raycastTarget = false;
            rowY += 14f;
        }

        void PresetTick()
        {
            if (presetSec == null || !presetsDirty) return;
            presetsDirty = false;
            for (int i = presetList.childCount - 1; i >= 0; i--) Destroy(presetList.GetChild(i).gameObject);
            float y = 0f, w = W - 2f * PAD - 6f;
            List<string> names = PresetNames();
            if (names.Count == 0)
            {
                Text t = Label(presetList, "None", "No presets yet.", 6f, 0f, w - 12f, PartRowH - 2f, 11, FontStyle.Italic);
                t.alignment = TextAnchor.MiddleLeft;
                y += PartRowH;
            }
            foreach (string n in names)
            {
                string cap = n;
                RectTransform row = Box(presetList, "Preset", 0f, y, w, PartRowH - 2f, new Color(1f, 1f, 1f, 0.03f));
                Text t = Label(row, "Name", n, 6f, 0f, w - 160f, PartRowH - 2f, 12, FontStyle.Normal);
                t.alignment = TextAnchor.MiddleLeft;
                Btn(row, "Button_Load", "Load", w - 150f, 1f, 70f, PartRowH - 4f, delegate
                {
                    Touched("preset " + cap);
                    Note(LoadPreset(cap));
                    presetField.text = cap;
                    PushToUi();
                });
                Btn(row, "Button_Delete", "Delete", w - 74f, 1f, 70f, PartRowH - 4f, delegate { Note(DeletePreset(cap)); presetsDirty = true; });
                Help(row, "Preset_" + n, "Load: every setting switches to this preset (Undo at the bottom takes it back).\n\nDelete: removes the preset; a copy stays in the presets folder as a .deleted file.", w - 168f, 5f);
                y += PartRowH;
            }
            presetList.sizeDelta = new Vector2(w, Mathf.Max(10f, y));
            presetSec.height = presetTop + y + 10f;
            presetSec.body.sizeDelta = new Vector2(W - 2f * PAD, presetSec.height);
            Layout();
        }

        void ToggleWindow()
        {
            if (window == null) return;
            window.SetActive(!window.activeSelf);
            if (window.activeSelf) { PushToUi(); window.transform.SetAsLastSibling(); }
        }

        void WindowTick()
        {
            if (saveAt > 0f && Time.unscaledTime > saveAt) { saveAt = 0f; cfg.Save(); }
            if (window == null || !window.activeSelf) { if (tip != null) CloseTip(); return; }
            string want = Time.unscaledTime < noteUntil ? note : state;
            if (status.text != want) status.text = want;
            PartTick();
            PresetTick();
            if (tip != null)
            {
                bool over = RectTransformUtility.RectangleContainsScreenPoint((RectTransform)tip.transform, Input.mousePosition, TipCam());
                if (over) tipLeft = 5f; else tipLeft -= Time.unscaledDeltaTime;
                if (tipLeft <= 0f) CloseTip();
            }
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.Z) && RectTransformUtility.RectangleContainsScreenPoint((RectTransform)window.transform, Input.mousePosition, TipCam()))
            {
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) Redo(); else Undo();
            }
        }

        Camera TipCam()
        {
            Canvas c = window.GetComponentInParent<Canvas>();
            return c == null || c.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : c.rootCanvas.worldCamera;
        }

        // ------------------------------------------------------------------ undo

        void Touched(string k)
        {
            if (k != lastKey || Time.unscaledTime - lastEdit > 1f)
            {
                undo.Add(cfg.ToJson());
                if (undo.Count > 100) undo.RemoveAt(0);
                redo.Clear();
            }
            lastKey = k;
            lastEdit = Time.unscaledTime;
            saveAt = Time.unscaledTime + 0.5f;
        }

        void Undo() { Step(undo, redo); }
        void Redo() { Step(redo, undo); }

        void Step(List<string> from, List<string> to)
        {
            if (from.Count == 0) return;
            to.Add(cfg.ToJson());
            cfg = Config.FromJson(from[from.Count - 1]);
            from.RemoveAt(from.Count - 1);
            lastKey = "";
            saveAt = Time.unscaledTime + 0.5f;
            PushToUi();
        }

        void PushToUi()
        {
            loading = true;
            try { foreach (Action a in refresh) a(); }
            finally { loading = false; }
            treeDirty = true;
        }

        // ------------------------------------------------------------------ fold-out sections

        void Fold(string name)
        {
            EndSection();
            Section s = new Section();
            s.name = name;
            s.head = Box(content, "Hdr_" + name, 0f, 0f, W - 2f * PAD, 24f, ROW);
            s.mark = Label(s.head, "Text", "", 8f, 0f, W - 2f * PAD - 16f, 24f, 13, FontStyle.Bold);
            Button b = s.head.gameObject.AddComponent<Button>();
            b.transition = Selectable.Transition.None;
            Section me = s;
            b.onClick.AddListener(delegate { me.open = !me.open; CloseTip(); Layout(); });
            s.body = Box(content, "Body_" + name, 0f, 0f, W - 2f * PAD, 10f, Color.clear);
            s.body.GetComponent<Image>().raycastTarget = false;
            sections.Add(s);
            body = s.body;
            rowY = 4f;
        }

        void EndSection()
        {
            if (sections.Count == 0) { topHeight = rowY; return; }
            Section s = sections[sections.Count - 1];
            if (s.height == 0f) { s.height = rowY + 4f; s.body.sizeDelta = new Vector2(W - 2f * PAD, s.height); }
        }

        void Layout()
        {
            float y = topHeight + 6f;
            foreach (Section s in sections)
            {
                s.head.anchoredPosition = new Vector2(0f, -y);
                s.mark.text = (s.open ? "[-] " : "[+] ") + s.name;
                y += 28f;
                s.body.gameObject.SetActive(s.open);
                if (s.open) { s.body.anchoredPosition = new Vector2(0f, -y); y += s.height; }
            }
            content.sizeDelta = new Vector2(W - 2f * PAD, y + 6f);
        }

        // ------------------------------------------------------------------ rows

        void Toggle(string name, string help, Func<bool> get, Action<bool> set)
        {
            RectTransform row = Box(body, "Toggle_" + name, 0f, rowY, W - 2f * PAD - 24f, 26f, new Color(0f, 0f, 0f, 0.01f));
            RectTransform light = Box(row, "Light", 2f, 5f, 16f, 16f, GREY);
            Label(row, "Text", name, 28f, 0f, 300f, 26f, 12, FontStyle.Normal);
            Button b = row.gameObject.AddComponent<Button>();
            b.transition = Selectable.Transition.None;
            b.onClick.AddListener(delegate { Touched(name); set(!get()); PushToUi(); });
            Image img = light.GetComponent<Image>();
            refresh.Add(delegate { img.color = get() ? GREEN : GREY; });
            Help(body, name, help, W - 2f * PAD - 18f, rowY + 6f);
            rowY += 29f;
        }

        void Slide(string name, string help, float min, float max, Func<float> get, Action<float> set)
        {
            Text lab = Label(body, "Lbl_" + name, name, 0f, rowY, 110f, 30f, 12, FontStyle.Normal);
            lab.horizontalOverflow = HorizontalWrapMode.Wrap;
            lab.alignment = TextAnchor.MiddleRight;
            Help(body, name, help, 114f, rowY + 8f);
            float sw = W - 2f * PAD - 136f - 64f;

            RectTransform rt = Box(body, "Slider_" + name, 134f, rowY + 3f, sw, 24f, new Color(0f, 0f, 0f, 0.01f));
            RectTransform track = Stretch(rt, "Track", ROW, new Vector2(0f, 9f), new Vector2(0f, -9f));
            track.GetComponent<Image>().raycastTarget = false;
            RectTransform fillArea = Stretch(rt, "FillArea", Color.clear, new Vector2(8f, 9f), new Vector2(-8f, -9f));
            RectTransform fillRt = Stretch(fillArea, "Fill", GREEN, Vector2.zero, Vector2.zero);
            RectTransform handleArea = Stretch(rt, "HandleArea", Color.clear, new Vector2(8f, 0f), new Vector2(-8f, 0f));
            RectTransform handle = Stretch(handleArea, "Handle", Color.white, Vector2.zero, Vector2.zero);
            handle.sizeDelta = new Vector2(18f, -6f);
            handle.GetComponent<Image>().sprite = round;
            fillArea.GetComponent<Image>().raycastTarget = false;
            handleArea.GetComponent<Image>().raycastTarget = false;
            Slider s = rt.gameObject.AddComponent<Slider>();
            s.fillRect = fillRt; s.handleRect = handle; s.targetGraphic = handle.GetComponent<Image>();
            s.minValue = min; s.maxValue = max;

            RectTransform fr = Box(body, "Value_" + name, 134f + sw + 8f, rowY + 4f, 54f, 22f, Color.white);
            Text ft = Label(fr, "Text", "", 4f, 0f, 46f, 22f, 12, FontStyle.Normal);
            ft.color = INK; ft.alignment = TextAnchor.MiddleRight; ft.supportRichText = false;
            InputField f = fr.gameObject.AddComponent<InputField>();
            f.textComponent = ft;
            f.contentType = InputField.ContentType.DecimalNumber;

            s.onValueChanged.AddListener(v =>
            {
                if (loading) return;
                Touched(name);
                set(v);
                if (!f.isFocused) f.text = Num(v);
            });
            f.onEndEdit.AddListener(txt =>
            {
                float v;
                bool enter = Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter);
                if (enter && float.TryParse(txt.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                {
                    Touched(name);
                    set(Mathf.Clamp(v, min, max));
                }
                loading = true;
                s.value = get();
                loading = false;
                f.text = Num(get());
            });
            refresh.Add(delegate { s.value = get(); if (!f.isFocused) f.text = Num(get()); });
            rowY += 33f;
        }

        static string Num(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ help bubbles

        void Help(RectTransform parent, string k, string text, float x, float y)
        {
            Button b = Btn(parent, "Help_" + k, "?", x, y, 13f, 13f, null);
            b.GetComponent<Image>().color = CHIP;
            Text t = b.GetComponentInChildren<Text>();
            t.fontSize = 10; t.fontStyle = FontStyle.Bold;
            RectTransform at = (RectTransform)b.transform;
            b.onClick.AddListener(delegate
            {
                bool same = tip != null && tipFor == k;
                CloseTip();
                if (!same) OpenTip(k, text, at);
            });
        }

        void OpenTip(string k, string text, RectTransform at)
        {
            RectTransform win = (RectTransform)window.transform;
            RectTransform rt = Box(win, "Tip", 0f, 0f, 280f, 60f, new Color(0.06f, 0.06f, 0.09f, 1f));
            Text t = Label(rt, "Text", text, 10f, 8f, 240f, 20f, 11, FontStyle.Normal);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.alignment = TextAnchor.UpperLeft;
            float h = t.preferredHeight + 18f;
            t.rectTransform.sizeDelta = new Vector2(240f, h - 14f);
            rt.sizeDelta = new Vector2(280f, h);
            Btn(rt, "Close", "x", 258f, 4f, 18f, 18f, CloseTip);
            Vector3 local = win.InverseTransformPoint(at.position);
            float top = win.rect.yMax - local.y;
            float y = top - h - 6f;
            if (y < 4f) y = Mathf.Min(top + 20f, H - h - 4f);
            float x = Mathf.Clamp(local.x - win.rect.xMin - 140f, 4f, W - 284f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.SetAsLastSibling();
            tip = rt.gameObject;
            tipFor = k;
            tipLeft = 5f;
        }

        void CloseTip()
        {
            if (tip != null) Destroy(tip);
            tip = null;
        }

        // ------------------------------------------------------------------ building blocks

        RectTransform Box(Transform parent, string name, float x, float y, float w, float h, Color col)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            go.GetComponent<Image>().color = col;
            return rt;
        }

        RectTransform Stretch(Transform parent, string name, Color col, Vector2 min, Vector2 max)
        {
            RectTransform rt = Box(parent, name, 0f, 0f, 0f, 0f, col);
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = min; rt.offsetMax = max;
            return rt;
        }

        Text Label(Transform parent, string name, string s, float x, float y, float w, float h, int size, FontStyle style)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            Text t = go.GetComponent<Text>();
            t.font = font; t.text = s; t.fontSize = size; t.fontStyle = style; t.color = Color.white;
            t.alignment = TextAnchor.MiddleLeft;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        Button Btn(Transform parent, string name, string s, float x, float y, float w, float h, Action click)
        {
            RectTransform rt = Box(parent, name, x, y, w, h, ROW);
            Button b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = rt.GetComponent<Image>();
            Text t = Label(rt, "Text", s, 0f, 0f, w, h, 12, FontStyle.Normal);
            t.alignment = TextAnchor.MiddleCenter;
            if (click != null)
                b.onClick.AddListener(delegate
                {
                    try { click(); }
                    catch (Exception e) { Debug.LogError(TAG + name + ": " + e); }
                });
            return b;
        }

        static Sprite Circle()
        {
            const int n = 48;
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float r = new Vector2(x - (n - 1) * 0.5f, y - (n - 1) * 0.5f).magnitude;
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(n * 0.5f - 0.5f - r)));
                }
            t.Apply();
            return Sprite.Create(t, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
        }
    }
}
