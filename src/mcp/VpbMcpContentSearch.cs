using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    /// <summary>One gallery item as find_content reports it: VPB's index row joined with the user's
    /// own signals (rating, tags, hide marker, use history) and, when enabled, the Hub data pack.</summary>
    internal sealed class ContentRow
    {
        public string Ref;
        public string Category;
        public string Creator;
        public string Name;
        public int Rating;
        public List<string> Tags = new List<string>();
        public bool Hidden;
        public int UseCount;
        /// <summary>DateTime.ToBinary of the last use; 0 = never used.</summary>
        public long LastUsedTicks;
        public bool Loaded;
        /// <summary>DateTime.ToBinary of when VPB first indexed the package (its "New" sort); 0 = unknown.</summary>
        public long DateTicks;
        /// <summary>Hub data-pack fields (rating, downloads, subject, hubType); null = pack off or no entry.</summary>
        public JSONClass DataPack;
    }

    internal sealed class ContentQuery
    {
        public string Query;
        public string Category;
        public List<string> Tags = new List<string>();
        public bool MatchAll = true;
        public List<string> ExcludeTags = new List<string>();
        public string Creator;
        public int MinRating;
        public string Hidden = "exclude";
        public string Loaded = "any";
        public bool NewestOnly = true;
        public string Used = "any";
        public string By = "date";
        public int Offset;
        public int Limit = 25;
    }

    internal sealed class ContentSourceResult
    {
        public bool Ok;
        public string RejectReason;
        public List<ContentRow> Rows = new List<ContentRow>();
        public bool Truncated;
        public bool DataPackOn;
    }

    /// <summary>find_content's search: filter, sort and page rows from <see cref="VpbMcpContentSources"/>.
    /// Pure over its rows, so the headless suite tests it with an injected source.</summary>
    internal static class VpbMcpContentSearch
    {
        internal static readonly string[] HiddenValues = { "exclude", "only", "include" };
        internal static readonly string[] LoadedValues = { "any", "loaded", "unloaded" };
        internal static readonly string[] UsedValues = { "any", "used", "never" };
        internal static readonly string[] ByValues = { "date", "rating", "lastUsed", "useCount", "name", "hubRating", "hubDownloads" };

        // Reasons VPB gives while its index catches up; anything else will not fix itself.
        private static readonly string[] TransientReasons = { "rebuild_running", "index_stale_or_empty_sig", "sqlite_unavailable" };

        internal static ContentQuery FromArgs(VamMcpTools.Args a)
        {
            var q = new ContentQuery();
            q.Query = a.Str("query");
            q.Category = a.Str("category");
            q.Tags = LowerList(a.Node("tags"));
            if (a.Has("match")) q.MatchAll = a.Str("match") != "any";
            q.ExcludeTags = LowerList(a.Node("excludeTags"));
            q.Creator = a.Str("creator");
            q.MinRating = a.Int("minRating");
            if (a.Has("hidden")) q.Hidden = a.Str("hidden");
            if (a.Has("loaded")) q.Loaded = a.Str("loaded");
            if (a.Has("newestOnly")) q.NewestOnly = a.Bool("newestOnly");
            if (a.Has("used")) q.Used = a.Str("used");
            if (a.Has("by")) q.By = a.Str("by");
            q.Offset = Math.Max(0, a.Int("offset"));
            if (a.Has("limit")) q.Limit = a.Int("limit");
            return q;
        }

        private static List<string> LowerList(JSONNode node)
        {
            var list = new List<string>();
            JSONArray arr = node as JSONArray;
            if (arr == null) return list;
            foreach (JSONNode n in arr)
            {
                string s = n == null ? null : n.Value;
                if (!string.IsNullOrEmpty(s)) list.Add(s.Trim().ToLowerInvariant());
            }
            return list;
        }

        internal static bool IsTransient(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return false;
            foreach (string t in TransientReasons) if (reason.StartsWith(t, StringComparison.Ordinal)) return true;
            return false;
        }

        internal static VamMcpTools.Result Search(ContentQuery q)
        {
            if (string.IsNullOrEmpty(q.Category) && q.Tags.Count == 0)
                return VamMcpTools.Error("search needs 'category' (a gallery tab) or 'tags' (to search every tab's tagged items)");
            if (!string.IsNullOrEmpty(q.Query) && string.IsNullOrEmpty(q.Category))
                return VamMcpTools.Error("'query' runs VPB's search in one gallery tab: give 'category' too");

            ContentSourceResult src = VpbMcpContentSources.Rows(q);
            if (src == null || !src.Ok)
            {
                string reason = src == null || string.IsNullOrEmpty(src.RejectReason) ? "unknown" : src.RejectReason;
                if (IsTransient(reason))
                    return VamMcpTools.Error("VPB's gallery index is not ready (" + reason + "); retry in a few seconds. "
                        + "This is not an empty result.");
                return VamMcpTools.Error("VPB could not list the category (" + reason + ")");
            }

            var hits = new List<ContentRow>();
            foreach (ContentRow r in src.Rows) if (Passes(r, q)) hits.Add(r);
            hits.Sort(Comparer(q.By));

            bool packOn = src.DataPackOn;
            foreach (ContentRow r in src.Rows) if (r.DataPack != null) { packOn = true; break; }

            var items = new JSONArray();
            for (int i = q.Offset; i < hits.Count && i < q.Offset + q.Limit; i++) items.Add(RowJson(hits[i]));
            var c = new JSONClass();
            c["items"] = items;
            c["total"].AsInt = hits.Count;
            c["offset"].AsInt = q.Offset;
            c["limit"].AsInt = q.Limit;
            c["has_more"].AsBool = q.Offset + q.Limit < hits.Count;
            c["truncated"].AsBool = src.Truncated;
            c["dataPack"] = packOn ? "on" : "off";
            return VamMcpTools.Ok(c);
        }

        private static bool Passes(ContentRow r, ContentQuery q)
        {
            if (q.Hidden == "exclude" && r.Hidden) return false;
            if (q.Hidden == "only" && !r.Hidden) return false;
            if (q.Loaded == "loaded" && !r.Loaded) return false;
            if (q.Loaded == "unloaded" && r.Loaded) return false;
            if (q.Used == "used" && r.UseCount <= 0) return false;
            if (q.Used == "never" && r.UseCount > 0) return false;
            if (r.Rating < q.MinRating) return false;
            if (!string.IsNullOrEmpty(q.Creator) && !string.Equals(r.Creator, q.Creator, StringComparison.OrdinalIgnoreCase))
                return false;
            if (q.Tags.Count > 0)
            {
                int have = 0;
                foreach (string t in q.Tags) if (HasTag(r, t)) have++;
                if (q.MatchAll ? have != q.Tags.Count : have == 0) return false;
            }
            foreach (string t in q.ExcludeTags) if (HasTag(r, t)) return false;
            return true;
        }

        private static bool HasTag(ContentRow r, string tag)
        {
            if (r.Tags == null) return false;
            foreach (string t in r.Tags) if (string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static Comparison<ContentRow> Comparer(string by)
        {
            // Every key ends in the Ref (ordinal), so equal keys never reorder between pages.
            return delegate(ContentRow x, ContentRow y)
            {
                int d = 0;
                switch (by)
                {
                    case "rating": d = y.Rating.CompareTo(x.Rating); break;
                    case "useCount": d = y.UseCount.CompareTo(x.UseCount); break;
                    case "lastUsed": d = y.LastUsedTicks.CompareTo(x.LastUsedTicks); break;
                    case "name": d = string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase); break;
                    case "hubRating": d = HubNumber(y, "rating").CompareTo(HubNumber(x, "rating")); break;
                    case "hubDownloads": d = HubNumber(y, "downloads").CompareTo(HubNumber(x, "downloads")); break;
                    default: d = y.DateTicks.CompareTo(x.DateTicks); break;
                }
                return d != 0 ? d : string.CompareOrdinal(x.Ref, y.Ref);
            };
        }

        private static float HubNumber(ContentRow r, string key)
        {
            if (r.DataPack == null || !r.DataPack.HasKey(key)) return -1f;
            return r.DataPack[key].AsFloat;
        }

        internal static JSONClass RowJson(ContentRow r)
        {
            var o = new JSONClass();
            o["ref"] = r.Ref ?? "";
            o["category"] = r.Category ?? "";
            o["creator"] = r.Creator ?? "";
            o["name"] = r.Name ?? "";
            o["rating"].AsInt = r.Rating;
            var tags = new JSONArray();
            if (r.Tags != null)
            {
                var sorted = new List<string>(r.Tags);
                sorted.Sort(StringComparer.Ordinal);
                foreach (string t in sorted) tags.Add(t);
            }
            o["tags"] = tags;
            o["hidden"].AsBool = r.Hidden;
            o["useCount"].AsInt = r.UseCount;
            string last = Iso(r.LastUsedTicks);
            if (last != null) o["lastUsed"] = last;
            string date = Iso(r.DateTicks);
            if (date != null) o["date"] = date;
            o["loaded"].AsBool = r.Loaded;
            if (r.DataPack != null) o["hub"] = r.DataPack;
            return o;
        }

        /// <summary>ISO-8601 UTC for a DateTime.ToBinary value; null for 0 or an unreadable one.</summary>
        internal static string Iso(long binary)
        {
            if (binary <= 0) return null;
            try
            {
                return DateTime.FromBinary(binary).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ",
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }
        }
    }
}
