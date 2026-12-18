using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>
    /// organise_content's rating, hide and use modes. Each writes through the same VPB call the gallery
    /// uses and returns { previous, now }, both read through the gallery's own getter. The refusal of an
    /// unknown ref lives here: RatingsManager.SetRating and the hide markers write any key they are
    /// given, so an unchecked ref would leave a rating or marker for nothing.
    /// </summary>
    internal static class VpbMcpContentSignals
    {
        /// <summary>The ref's entry, or null when VPB has no such package item.</summary>
        internal static Func<string, FileEntry> ResolveEntry = itemRef => FileManager.GetFileEntry(itemRef, true);

        /// <summary>The package's .var path relative to VaM (what SetPackageHidden takes), or null when unknown.</summary>
        internal static Func<string, string> ResolvePackagePath = delegate(string uid)
        {
            VarPackage p = FileManager.GetPackage(uid, false);
            return p == null ? null : p.Path;
        };

        /// <summary>Whether VPB has a package by this creator (the package name's first part).</summary>
        internal static Func<string, bool> KnownCreator = delegate(string name)
        {
            foreach (VarPackageGroup g in FileManager.GetPackageGroups())
                if (g != null && g.Name != null && g.Name.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        };

        /// <summary>
        /// Splits 'Creator.Package.N:/path' at the first ':/'. The package must be a concrete version
        /// (digits, never .latest) and the path non-empty. Anything else is refused before any write.
        /// </summary>
        internal static bool TrySplitRef(string itemRef, out string uid, out string internalPath)
        {
            uid = internalPath = null;
            if (string.IsNullOrEmpty(itemRef)) return false;
            int sep = itemRef.IndexOf(":/", StringComparison.Ordinal);
            if (sep <= 0) return false;
            string u = itemRef.Substring(0, sep);
            string p = itemRef.Substring(sep + 2).TrimStart('/');
            if (p.Length == 0 || !IsConcreteUid(u)) return false;
            uid = u;
            internalPath = p;
            return true;
        }

        internal static bool IsConcreteUid(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return false;
            string[] parts = uid.Split('.');
            if (parts.Length < 3) return false;
            foreach (string part in parts) if (part.Length == 0) return false;
            foreach (char c in parts[parts.Length - 1]) if (c < '0' || c > '9') return false;
            return true;
        }

        private static VamMcpTools.Result Bad(string message) { return VamMcpTools.Error(message); }

        private static string RefProblem(string itemRef)
        {
            return "'" + itemRef + "' is not a package item address: use 'Creator.Package.<version>:/path' with a "
                + "concrete version (not .latest), as find_content returns it. Loose files are not supported.";
        }

        private static FileEntry Known(string itemRef, out string uid, out string path, out VamMcpTools.Result error)
        {
            error = null;
            if (!TrySplitRef(itemRef, out uid, out path)) { error = Bad(RefProblem(itemRef)); return null; }
            FileEntry entry = null;
            try { entry = ResolveEntry(itemRef); } catch { entry = null; }
            if (entry == null)
                error = Bad("VPB does not know '" + itemRef + "': no installed package item has that address. "
                    + "Nothing was written.");
            return entry;
        }

        /// <summary>The address VPB itself keys the entry by (its Uid), or the caller's when it has none.</summary>
        private static string Canonical(FileEntry entry, string itemRef)
        {
            return entry != null && !string.IsNullOrEmpty(entry.Uid) ? entry.Uid : itemRef;
        }

        internal const string ItemRatingChanged = "item_rating", CreatorRatingChanged = "creator_rating",
            HiddenChanged = "hidden", UseRecorded = "use";

        /// <summary>Refreshes the open gallery panels after a write of this kind; returns the gallery block.</summary>
        internal static Func<string, FileEntry, JSONClass> RefreshPanels =
            (kind, entry) => VpbMcpTagStore.RefreshGallery(null, p => p.McpAfterSignal(kind, entry));

        private static JSONClass Change(JSONNode previous, JSONNode now, string kind, FileEntry entry)
        {
            var c = new JSONClass();
            c["previous"] = previous;
            c["now"] = now;
            c["gallery"] = RefreshPanels(kind, entry);
            return c;
        }

        private static JSONNode Int(int v) { var n = new JSONData(0); n.AsInt = v; return n; }

        private static JSONNode Bool(bool v) { var n = new JSONData(false); n.AsBool = v; return n; }

        internal static VamMcpTools.Result SetRating(VamMcpTools.Args a)
        {
            string itemRef = a.Str("item"), uid, path;
            VamMcpTools.Result error;
            FileEntry entry = Known(itemRef, out uid, out path, out error);
            if (entry == null) return error;
            RatingsManager rm = RatingsManager.Instance;
            int previous = rm.GetRating(entry);
            rm.SetRating(entry, a.Int("rating"));
            JSONClass c = Change(Int(previous), Int(rm.GetRating(entry)), ItemRatingChanged, entry);
            c["item"] = Canonical(entry, itemRef);
            return VamMcpTools.Ok(c);
        }

        internal static VamMcpTools.Result SetCreatorRating(VamMcpTools.Args a)
        {
            string creator = a.Str("creator");
            CreatorRatingsManager cm = CreatorRatingsManager.Instance;
            int previous = cm.GetRating(creator);
            // An existing rating can always be changed or cleared; a new one needs a creator VPB has.
            if (previous == 0 && !KnownCreator(creator))
                return Bad("VPB has no package by creator '" + creator + "' (the package name's first part), so "
                    + "a rating would match nothing; check the spelling.");
            cm.SetRating(creator, a.Int("rating"));
            JSONClass c = Change(Int(previous), Int(cm.GetRating(creator)), CreatorRatingChanged, null);
            c["creator"] = creator;
            return VamMcpTools.Ok(c);
        }

        internal static VamMcpTools.Result Hide(VamMcpTools.Args a, bool hide)
        {
            bool hasItem = a.Has("item"), hasPackage = a.Has("package");
            if (hasItem == hasPackage)
                return Bad("give exactly one of 'item' or 'package' (an item hides one entry; a package hides the "
                    + "whole package, its items keep their own markers)");
            if (hasItem)
            {
                string itemRef = a.Str("item"), uid, path;
                VamMcpTools.Result error;
                FileEntry entry = Known(itemRef, out uid, out path, out error);
                if (entry == null) return error;
                // VPB's own hide: the entry keys its marker by its own uid and path, not the caller's spelling.
                bool previous = entry.IsHidden();
                entry.SetHidden(hide);
                VpbHideIndex.Invalidate();
                bool now = entry.IsHidden();
                if (now != hide)
                    return Bad("VPB could not " + (hide ? "write" : "remove") + " the hide marker for '"
                        + Canonical(entry, itemRef) + "'");
                JSONClass c = Change(Bool(previous), Bool(now), HiddenChanged, null);
                c["item"] = Canonical(entry, itemRef);
                return VamMcpTools.Ok(c);
            }
            string pkg = a.Str("package");
            if (!IsConcreteUid(pkg))
                return Bad("'" + pkg + "' is not a package uid: use 'Creator.Package.<version>' with a concrete version");
            string varRelPath = null;
            try { varRelPath = ResolvePackagePath(pkg); } catch { varRelPath = null; }
            if (string.IsNullOrEmpty(varRelPath))
                return Bad("VPB does not know package '" + pkg + "'. Nothing was written.");
            bool before = VpbHideIndex.IsPackageHidden(pkg);
            if (!VpbHideIndex.SetPackageHidden(pkg, varRelPath, hide) && before != hide)
                return Bad("VPB could not " + (hide ? "write" : "remove") + " the hide marker for package '" + pkg + "'");
            VpbHideIndex.Invalidate();
            JSONClass r = Change(Bool(before), Bool(VpbHideIndex.IsPackageHidden(pkg)), HiddenChanged, null);
            r["package"] = pkg;
            return VamMcpTools.Ok(r);
        }

        internal static VamMcpTools.Result RecordUse(VamMcpTools.Args a)
        {
            string itemRef = a.Str("item"), uid, path;
            VamMcpTools.Result error;
            FileEntry entry = Known(itemRef, out uid, out path, out error);
            if (entry == null) return error;
            // VPB's own key for the entry (what its history views read), not the caller's spelling.
            string key = VpbLocalDatabase.BuildUsageKey(entry);
            int previous = UseCount(key);
            VpbLocalDatabase.TryRecordItemUse(key, UsageKind(path));
            int now = UseCount(key);
            JSONClass c = Change(Int(previous), Int(now), UseRecorded, null);
            c["item"] = Canonical(entry, itemRef);
            if (now == previous)
                c["note"] = "VPB did not count this use: it drops a repeat of the same item within a few seconds "
                    + "(one user action can reach it twice), or its database is unavailable.";
            return VamMcpTools.Ok(c);
        }

        private static int UseCount(string key)
        {
            var usage = new Dictionary<string, VpbLocalDatabase.ItemUsage>();
            VpbLocalDatabase.ItemUsage u;
            return VpbLocalDatabase.TryReadItemUsage(new[] { key }, usage) && usage.TryGetValue(key, out u) ? u.UseCount : 0;
        }

        /// <summary>The kind VPB's own apply paths record (GalleryUIUtils.DraggableItem), from the item's path.</summary>
        internal static string UsageKind(string internalPath)
        {
            string p = (internalPath ?? "").Replace('\\', '/').ToLowerInvariant();
            if (p.StartsWith("saves/scene/", StringComparison.Ordinal)) return "scene";
            if (p.Contains("/clothing/")) return "clothing";
            if (p.Contains("/hair/")) return "hair";
            if (p.Contains("/pose/")) return "pose";
            if (p.Contains("/skin/")) return "skin";
            if (p.Contains("/morphs/")) return "morphs";
            if (p.EndsWith(".cs", StringComparison.Ordinal) || p.EndsWith(".cslist", StringComparison.Ordinal)) return "plugins";
            if (p.Contains("/appearance/")) return "appearance";
            return "item"; // VPB's own default kind (KindFromPresetStorableId): the Misc history view
        }
    }
}
