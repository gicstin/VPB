using System;
using System.Collections.Generic;
using System.IO;
using ICSharpCode.SharpZipLib.Zip;

namespace VPB
{
    internal enum ContentKind
    {
        Scene, AppearancePreset, ClothingPreset, HairPreset, SkinPreset, MorphPreset, PosePreset,
        BreastPreset, GlutePreset, PluginPreset, GeneralPreset, OtherPreset,
        ClothingItem, HairItem, ClothingItemPreset, HairItemPreset, Texture, MorphFile, Asset, Script, Thumbnail, Other
    }

    internal sealed class ContentEntry
    {
        public string InternalPath;
        public long Size;
        public ContentKind Kind;
    }

    // Full file list of one VAR, read from the zip's central directory; the package index omits textures and morph files.
    internal static class VpbContentCatalog
    {
        private const int CacheCapacity = 8;
        private const string PersonPresetPrefix = "custom/atom/person/";

        private sealed class Cached
        {
            public string Uid;
            public long Size;
            public long MtimeTicks;
            public List<ContentEntry> Entries;
        }

        private static readonly object s_lock = new object();
        private static readonly List<Cached> s_cache = new List<Cached>(CacheCapacity);

        private static readonly string[] OwnerExtensions = { ".vap", ".vam", ".json", ".assetbundle", ".scene", ".vmi", ".cs", ".cslist", ".vac" };
        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".tif", ".tiff" };

        // Worker thread: opens its own handle because the package's shared ZipFile stays open and is not safe to read from two threads.
        internal static List<ContentEntry> Get(string uid, string varPath, int codePage)
        {
            if (string.IsNullOrEmpty(varPath)) return null;
            var fi = new FileInfo(varPath);
            if (!fi.Exists) return null;
            long size = fi.Length, mtime = fi.LastWriteTimeUtc.Ticks;
            lock (s_lock)
            {
                for (int i = 0; i < s_cache.Count; i++)
                {
                    Cached c = s_cache[i];
                    if (!string.Equals(c.Uid, uid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (c.Size != size || c.MtimeTicks != mtime) { s_cache.RemoveAt(i); break; }
                    s_cache.RemoveAt(i);
                    s_cache.Add(c);
                    return c.Entries;
                }
            }
            List<ContentEntry> entries = Read(varPath, codePage);
            lock (s_lock)
            {
                if (s_cache.Count >= CacheCapacity) s_cache.RemoveAt(0);
                s_cache.Add(new Cached { Uid = uid, Size = size, MtimeTicks = mtime, Entries = entries });
            }
            return entries;
        }

        internal static List<ContentEntry> Read(string varPath, int codePage)
        {
            var entries = new List<ContentEntry>(64);
            using (ZipFile zip = VarPackage.OpenZipFileForRead(varPath, codePage))
            {
                foreach (ZipEntry ze in zip)
                {
                    if (ze == null || !ze.IsFile) continue;
                    entries.Add(new ContentEntry { InternalPath = ze.Name.Replace('\\', '/'), Size = ze.Size });
                }
            }
            ClassifyAll(entries);
            return entries;
        }

        internal static void ClassifyAll(List<ContentEntry> entries)
        {
            var owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                string p = entries[i].InternalPath;
                string ext = ExtensionOf(p);
                if (Array.IndexOf(OwnerExtensions, ext.ToLowerInvariant()) >= 0) owners.Add(p.Substring(0, p.Length - ext.Length));
            }
            for (int i = 0; i < entries.Count; i++) entries[i].Kind = Classify(entries[i].InternalPath, owners);
        }

        // owners: paths without extension of every file that can own a sister thumbnail.
        internal static ContentKind Classify(string internalPath, HashSet<string> owners)
        {
            if (string.IsNullOrEmpty(internalPath)) return ContentKind.Other;
            string lower = internalPath.ToLowerInvariant();
            string ext = ExtensionOf(lower);

            if (Array.IndexOf(ImageExtensions, ext) >= 0)
            {
                string stem = internalPath.Substring(0, internalPath.Length - ext.Length);
                return owners != null && owners.Contains(stem) ? ContentKind.Thumbnail : ContentKind.Texture;
            }
            switch (ext)
            {
                case ".json":
                    return lower.StartsWith("saves/scene/", StringComparison.Ordinal) ? ContentKind.Scene : ContentKind.Other;
                case ".vap":
                    // A preset beside a clothing or hair item is one of that item's own looks.
                    if (lower.StartsWith("custom/clothing/", StringComparison.Ordinal)) return ContentKind.ClothingItemPreset;
                    if (lower.StartsWith("custom/hair/", StringComparison.Ordinal)) return ContentKind.HairItemPreset;
                    return ClassifyPreset(lower);
                case ".vam":
                    if (lower.StartsWith("custom/clothing/", StringComparison.Ordinal)) return ContentKind.ClothingItem;
                    if (lower.StartsWith("custom/hair/", StringComparison.Ordinal)) return ContentKind.HairItem;
                    return ContentKind.Other;
                case ".vmi":
                    return ContentKind.MorphFile;
                case ".assetbundle":
                case ".scene":
                    return ContentKind.Asset;
                case ".cs":
                case ".cslist":
                case ".dll":
                    return lower.StartsWith("custom/scripts/", StringComparison.Ordinal) ? ContentKind.Script : ContentKind.Other;
                default:
                    return ContentKind.Other;
            }
        }

        // Zip entry names may hold characters System.IO.Path rejects, so names are split by hand.
        internal static string ExtensionOf(string path)
        {
            int slash = path.LastIndexOf('/');
            int dot = path.LastIndexOf('.');
            return dot > slash + 1 ? path.Substring(dot) : "";
        }

        internal static string LeafOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash >= 0 ? path.Substring(slash + 1) : path;
        }

        internal static string StemOf(string path)
        {
            string leaf = LeafOf(path);
            int dot = leaf.LastIndexOf('.');
            return dot > 0 ? leaf.Substring(0, dot) : leaf;
        }

        internal static VpbResourceType? OwnTypeOf(ContentKind kind)
        {
            switch (kind)
            {
                case ContentKind.AppearancePreset: return VpbResourceType.Appearance;
                case ContentKind.ClothingPreset: return VpbResourceType.Clothing;
                case ContentKind.HairPreset: return VpbResourceType.Hair;
                case ContentKind.SkinPreset: return VpbResourceType.Skin;
                case ContentKind.MorphPreset: return VpbResourceType.Morphs;
                case ContentKind.PosePreset: return VpbResourceType.Pose;
                case ContentKind.BreastPreset: return VpbResourceType.BreastPhysics;
                case ContentKind.GlutePreset: return VpbResourceType.Glute;
                default: return null;
            }
        }

        private static ContentKind ClassifyPreset(string lower)
        {
            if (!lower.StartsWith(PersonPresetPrefix, StringComparison.Ordinal)) return ContentKind.OtherPreset;
            int slash = lower.IndexOf('/', PersonPresetPrefix.Length);
            if (slash < 0) return ContentKind.OtherPreset;
            switch (lower.Substring(PersonPresetPrefix.Length, slash - PersonPresetPrefix.Length))
            {
                case "appearance": return ContentKind.AppearancePreset;
                case "clothing": return ContentKind.ClothingPreset;
                case "hair": return ContentKind.HairPreset;
                case "skin": return ContentKind.SkinPreset;
                case "morphs": return ContentKind.MorphPreset;
                case "pose": return ContentKind.PosePreset;
                case "breastphysics": return ContentKind.BreastPreset;
                case "glutephysics": return ContentKind.GlutePreset;
                case "plugins": return ContentKind.PluginPreset;
                case "general": return ContentKind.GeneralPreset;
                default: return ContentKind.OtherPreset;
            }
        }

        internal static bool IsPreset(ContentKind kind)
        {
            return kind >= ContentKind.AppearancePreset && kind <= ContentKind.OtherPreset;
        }
    }
}
