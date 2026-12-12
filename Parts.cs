using System;
using System.Collections.Generic;

namespace ShadowStudio
{
    // Per-part shadow settings and groups of parts, the way Jiggle Physics and PhysBones do it:
    // groups hold part names, "Edit together" sends an edit on one member to every member, and
    // picking a group's folder edits all of its members at once.
    public partial class ShadowStudioPlugin
    {
        string selPart;          // the part shown in the editor (null when a group is picked)
        string selGroupName;     // the group picked as a whole (null when a part is picked)
        bool pickMembers;        // the list shows ticks to choose the picked group's members
        PartConfig partClip;     // Copy / Paste

        static readonly PartConfig DefaultPart = new PartConfig();

        PartGroup GroupNamed(string n)
        {
            if (n == null) return null;
            foreach (PartGroup g in cfg.groups) if (string.Equals(g.name, n, StringComparison.OrdinalIgnoreCase)) return g;
            return null;
        }

        static bool HasMember(PartGroup g, string part)
        {
            foreach (string m in g.members) if (string.Equals(m, part, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The group the group buttons act on: the picked folder, else the first group the shown part is in.</summary>
        PartGroup CurGroup()
        {
            PartGroup g = GroupNamed(selGroupName);
            if (g != null) return g;
            if (selPart != null) foreach (PartGroup x in cfg.groups) if (HasMember(x, selPart)) return x;
            return null;
        }

        /// <summary>Every part an edit goes to: the picked group's members, or the shown part plus
        /// the members of each linked group it is in.</summary>
        List<string> EditPeers()
        {
            List<string> list = new List<string>();
            PartGroup g = GroupNamed(selGroupName);
            if (g != null) { foreach (string m in g.members) AddName(list, m); return list; }
            if (selPart == null) return list;
            AddName(list, selPart);
            foreach (PartGroup x in cfg.groups)
                if (x.linked && HasMember(x, selPart)) foreach (string m in x.members) AddName(list, m);
            return list;
        }

        static void AddName(List<string> list, string n)
        {
            foreach (string x in list) if (string.Equals(x, n, StringComparison.OrdinalIgnoreCase)) return;
            list.Add(n);
        }

        /// <summary>The settings the editor shows.</summary>
        PartConfig ShownPart()
        {
            PartGroup g = GroupNamed(selGroupName);
            string n = g != null ? (g.members.Count > 0 ? g.members[0] : null) : selPart;
            if (n == null) return DefaultPart;
            PartConfig p = cfg.Part(n, false);
            return p ?? DefaultPart;
        }

        bool HasPartSelection() { return selPart != null || GroupNamed(selGroupName) != null; }

        void EditParts(Action<PartConfig> change)
        {
            foreach (string n in EditPeers()) change(cfg.Part(n, true));
            cfg.parts.RemoveAll(p => p.IsDefault());
            treeDirty = true;
        }

        void SelectPart(string n) { selPart = n; selGroupName = null; pickMembers = false; treeDirty = true; }
        void SelectGroup(PartGroup g) { selGroupName = g != null ? g.name : null; selPart = null; treeDirty = true; }

        // ------------------------------------------------------------------ copy / paste

        void CopyPart()
        {
            partClip = new PartConfig();
            partClip.CopyFrom(ShownPart());
        }

        void PastePart()
        {
            if (partClip == null || !HasPartSelection()) return;
            PartConfig c = partClip;
            EditParts(p => p.CopyFrom(c));
        }

        void PasteToGroup()
        {
            PartGroup g = CurGroup();
            if (partClip == null || g == null) return;
            foreach (string n in g.members) cfg.Part(n, true).CopyFrom(partClip);
            cfg.parts.RemoveAll(p => p.IsDefault());
            treeDirty = true;
        }

        void ApplyToGroup()
        {
            PartGroup g = CurGroup();
            if (g == null) return;
            PartConfig src = new PartConfig();
            src.CopyFrom(ShownPart());
            foreach (string n in g.members) cfg.Part(n, true).CopyFrom(src);
            cfg.parts.RemoveAll(p => p.IsDefault());
            treeDirty = true;
        }

        // ------------------------------------------------------------------ groups

        void NewGroup()
        {
            int k = cfg.groups.Count + 1;
            while (GroupNamed("Group " + k) != null) k++;
            PartGroup g = new PartGroup { name = "Group " + k };
            if (selPart != null) g.members.Add(selPart);
            cfg.groups.Add(g);
            SelectGroup(g);
            pickMembers = true;
        }

        void DeleteGroup()
        {
            PartGroup g = CurGroup();
            if (g == null) return;
            cfg.groups.Remove(g);
            if (selGroupName != null && string.Equals(selGroupName, g.name, StringComparison.OrdinalIgnoreCase)) selGroupName = null;
            pickMembers = false;
            treeDirty = true;
        }

        bool RenameGroup(string name)
        {
            PartGroup g = CurGroup();
            name = (name ?? "").Trim();
            if (g == null || name.Length == 0) return false;
            PartGroup other = GroupNamed(name);
            if (other != null && other != g) return false;
            bool picked = selGroupName != null && string.Equals(selGroupName, g.name, StringComparison.OrdinalIgnoreCase);
            g.name = name;
            if (picked) selGroupName = name;
            treeDirty = true;
            return true;
        }

        void ToggleMember(PartGroup g, string part)
        {
            if (g == null) return;
            int at = -1;
            for (int i = 0; i < g.members.Count; i++) if (string.Equals(g.members[i], part, StringComparison.OrdinalIgnoreCase)) at = i;
            if (at >= 0) g.members.RemoveAt(at); else g.members.Add(part);
            treeDirty = true;
        }

        /// <summary>Short words for what a part changes, for its row in the list.</summary>
        string PartSummary(string n)
        {
            PartConfig p = cfg.Part(n, false);
            if (p == null) return "";
            List<string> s = new List<string>();
            if (!p.cast) s.Add("no throw");
            if (p.amount < 0.999f) s.Add(p.amount <= 0.001f ? "no shadows" : Math.Round(p.amount * 100f) + "%");
            if (p.ownSoftness) s.Add("soft " + Math.Round(p.softness * 100f, 1) + " cm");
            return string.Join(", ", s.ToArray());
        }
    }
}
