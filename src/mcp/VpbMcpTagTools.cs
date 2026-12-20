using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    internal static partial class VpbMcpTagTools
    {
        internal const string FindTool = "find_content";
        internal const string OrganiseTool = "organise_content";
        internal const string DeleteTool = "delete_tags";

        private const int MaxTagsPerCall = 8;
        private const int CategoryNameMax = 64;
        private const int TagNameMax = 512;
        private const int FindDefaultLimit = 25;
        private const int FindMaxLimit = 100;
        private const string PackageListCategory = "All";
        private const string DefaultCategoryColor = "#4C6B8C";

        private static readonly string[] None = VpbMcpModeTool.None;

        private static VpbMcpModeTool.Mode M(string name, string[] required, string[] optional,
            Func<VamMcpTools.Args, VamMcpTools.Result> run)
        {
            return new VpbMcpModeTool.Mode(name, required, optional, run);
        }

        private static readonly string[] SearchArgs = { "query", "category", "tags", "match", "excludeTags", "creator", "minRating", "hidden", "loaded", "newestOnly", "used", "by", "offset", "limit" };
        private static readonly string[] FindArgs = { "item", "query", "category", "tags", "match", "excludeTags", "creator", "minRating", "hidden", "loaded", "newestOnly", "used", "by", "offset", "limit", "kind" };
        private static readonly string[] OrganiseArgs = { "item", "category", "tags", "tag", "newName", "tagCategory", "color", "rating", "creator", "package", "filter", "search", "filters" };
        private static readonly string[] DeleteArgs = { "tag", "tagCategory", "tags", "into", "filter", "partialRebuild" };

        private static readonly VpbMcpModeTool Find = new VpbMcpModeTool(FindTool, new[]
        {
            M("list_tags", None, None, a => ListTags()),
            M("get_item", new[] { "item" }, None, GetItem),
            M("search", None, SearchArgs, a => VpbMcpContentSearch.Search(VpbMcpContentSearch.FromArgs(a))),
            M("list_saved_filters", None, None, a => VpbMcpContentSearch.ListSavedFilters()),
            M("history", new[] { "kind" }, new[] { "category", "limit" }, a => VpbMcpContentSearch.History(a.Str("kind"), a.Str("category"), a.Has("limit") ? a.Int("limit") : FindDefaultLimit)),
            M("list_tag_categories", None, None, a => ListTagCategories()),
        }, FindArgs, ValueProblem);

        private static readonly VpbMcpModeTool Organise = new VpbMcpModeTool(OrganiseTool, new[]
        {
            M("add_tags", new[] { "item", "category", "tags" }, None, a => WriteTags(a, true)),
            M("remove_tags", new[] { "item", "category", "tags" }, None, a => WriteTags(a, false)),
            M("rename_tag", new[] { "tag", "newName" }, None, RenameTag),
            M("create_tag_category", new[] { "tagCategory" }, new[] { "color" }, CreateTagCategory),
            M("rename_tag_category", new[] { "tagCategory", "newName" }, None, RenameTagCategory),
            M("set_tag_category_color", new[] { "tagCategory", "color" }, None, SetTagCategoryColor),
            M("set_tag_category", new[] { "tags", "tagCategory" }, None, a => SetTagCategory(a, true)),
            M("clear_tag_category", new[] { "tags" }, None, a => SetTagCategory(a, false)),
            M("set_rating", new[] { "item", "rating" }, None, VpbMcpContentSignals.SetRating),
            M("set_creator_rating", new[] { "creator", "rating" }, None, VpbMcpContentSignals.SetCreatorRating),
            M("hide", None, new[] { "item", "package" }, a => VpbMcpContentSignals.Hide(a, true)),
            M("unhide", None, new[] { "item", "package" }, a => VpbMcpContentSignals.Hide(a, false)),
            M("record_use", new[] { "item" }, None, VpbMcpContentSignals.RecordUse),
            M("save_filter", new[] { "filter", "search" }, None, VpbMcpSavedFilters.Save),
            M("merge_filters", new[] { "filters" }, new[] { "filter" }, VpbMcpSavedFilters.Merge),
            M("rename_filter", new[] { "filter", "newName" }, None, VpbMcpSavedFilters.Rename),
            M("pin_filter", new[] { "filter" }, None, a => VpbMcpSavedFilters.Pin(a, true)),
            M("unpin_filter", new[] { "filter" }, None, a => VpbMcpSavedFilters.Pin(a, false)),
        }, OrganiseArgs, ValueProblem);

        private static readonly VpbMcpModeTool Delete = new VpbMcpModeTool(DeleteTool, new[]
        {
            M("delete_tag", new[] { "tag" }, new[] { "partialRebuild" }, DeleteTag),
            M("delete_tag_category", new[] { "tagCategory" }, None, DeleteTagCategory),
            M("merge_tags", new[] { "tags", "into" }, new[] { "partialRebuild" }, MergeTags),
            M("delete_filter", new[] { "filter" }, None, VpbMcpSavedFilters.Delete),
        }, DeleteArgs, ValueProblem);

        internal static void Declare(VamMcpTools tools)
        {
            Declare(tools.Tool);
        }

        /// <summary>Declares the three tools through any builder source (the headless tests pass bare
        /// builders, since they cannot make the storable a VamMcpTools needs).</summary>
        internal static void Declare(Func<string, VamMcpTools.ToolBuilder> tool)
        {
            Find.Declare(tool(FindTool)
                .Title("Find gallery content and read its tags")
                .Description(
                    "Find gallery content by the user's own signals in VPB. search: a gallery tab's items (or "
                    + "every tab's tagged items) filtered by tags, creator, rating, hidden, loaded and use, sorted "
                    + "and paged. get_item: one item's tags, rating, use and Hub data. list_saved_filters: the "
                    + "user's saved filters as search arguments. history: recently or most used items. "
                    + "list_tags: every tag with its item count per tab, and the valid tabs. list_tag_categories: "
                    + "each tag category (a named, coloured group) with its tags, and the tags in none.")
                .Read(), ArgTypeOf, ArgDescription, OutputSchemaOf(FindTool));

            Organise.Declare(tool(OrganiseTool)
                .Title("Organise gallery content: tags, tag categories, ratings, hiding and use")
                .Description(
                    "Add, remove or rename VPB tags and tag categories; another mode undoes each; all read "
                    + "back. add_tags/remove_tags: on one item (a new name stays until delete_tags "
                    + "removes it). rename_tag: a tag and its '<tag> ...' children, categories kept; refused "
                    + "onto an existing tag (a merge). Tag categories: create, rename, recolour, set or clear "
                    + "a tag's. set_rating / set_creator_rating, hide / unhide (an item or a whole package) and "
                    + "record_use write what VPB's gallery writes and return { previous, now }. record_use counts a "
                    + "use in VPB's history; vam-mcp's own wear and apply tools do not record use themselves. "
                    + "save_filter / rename_filter / pin_filter / unpin_filter: VPB's saved filters, from search "
                    + "arguments (it lists back the same). merge_filters: one merged filter from 2-6 saved ones.")
                .Mutate(), ArgTypeOf, ArgDescription, OutputSchemaOf(OrganiseTool));

            Delete.Declare(tool(DeleteTool)
                .Title("Delete or merge gallery tags and tag categories")
                .Description(
                    "Remove VPB tags or tag categories for good; your MCP client asks you first (its own "
                    + "permission). delete_tag: a tag and every item link. delete_tag_category: a category "
                    + "(its tags stay, with none). merge_tags: tags into another, deleting them. Each returns "
                    + "what rebuilds it (category, colour, items) and reads back that it is gone. "
                    + "delete_filter: a saved filter; returns the search that save_filter rebuilds it from."),
                ArgTypeOf, ArgDescription, OutputSchemaOf(DeleteTool));
        }

        internal static VamMcpTools.Result Run(string tool, VamMcpTools.Args a)
        {
            switch (tool)
            {
                case FindTool: return Find.Run(a);
                case OrganiseTool: return Organise.Run(a);
                case DeleteTool: return Delete.Run(a);
                default: return VamMcpTools.Error("no tool '" + tool + "' in VPB's tag tools");
            }
        }

        private static int ArgTypeOf(string arg)
        {
            switch (arg)
            {
                case "tags":
                case "filters":
                case "excludeTags": return VamMcpTools.ArgType.Array;
                case "offset":
                case "limit":
                case "minRating":
                case "rating": return VamMcpTools.ArgType.Integer;
                case "newestOnly": return VamMcpTools.ArgType.Boolean;
                case "partialRebuild": return VamMcpTools.ArgType.Boolean;
                case "search": return VamMcpTools.ArgType.Object;
                default: return VamMcpTools.ArgType.String;
            }
        }

        private static string ArgDescription(string arg)
        {
            switch (arg)
            {
                case "item":
                    return "A package item address: 'Creator.Package.<version>:/path/inside.ext', as "
                        + "vam_find_content returns it. A concrete version, not .latest; loose files are not "
                        + "supported.";
                case "category":
                    return "A VPB gallery category (tab) title, spelled exactly as VPB shows it (e.g. 'Scenes', "
                        + "'Appearance'); never a tag category. find_content's list_tags mode reports the valid "
                        + "ones under 'categories'. A tag shows only in the tab it is filed under, so use the "
                        + "item's own type tab ('Scenes' for a scene, 'Appearance' for a look). EVERYTHING is a "
                        + "separate view with its own tags. 'All' lists packages, not items, so organise_content's "
                        + "add_tags mode refuses it. The cards VPB extracts from scenes have no file of their own, so "
                        + "a tab can show more cards than search lists.";
                case "tags":
                    return "1 to 8 tag names, each a non-empty string. Case-insensitive, as VPB's own tag sets are.";
                case "tag":
                    return "One tag name (case-insensitive; VPB stores tags lowercase).";
                case "newName":
                    return "The new name: a tag's (rename_tag: lowercased, at most " + TagNameMax
                        + " characters) or a tag category's (rename_tag_category: case kept, at most "
                        + CategoryNameMax + ").";
                case "tagCategory":
                    return "A VPB tag CATEGORY: a named, coloured group of tags (not the gallery tab, which is "
                        + "'category'), 1 to " + CategoryNameMax + " characters. Names keep their case and match "
                        + "exactly, case included; find_content's list_tag_categories mode lists them.";
                case "color":
                    return "#RRGGBB. create_tag_category: optional (default VPB's own new-category colour, "
                        + DefaultCategoryColor + "); set_tag_category_color: the new colour.";
                case "into":
                    return "The tag to merge into: created if missing. It keeps its own tag category; with none, VPB "
                        + "gives it the sources' shared category (when every source with one has the same).";
                case "filter":
                    return "A saved filter's name, exactly as find_content list_saved_filters lists it (save_filter, "
                        + "merge_filters: the new name; merge_filters defaults to VPB's 'A + B').";
                case "filters":
                    return "merge_filters: 2 or more saved filter names. A merged one adds its members; VPB allows at "
                        + "most 6. Members are copies: later edits to a source do not reach the merge.";
                case "search":
                    return "save_filter: find_content search arguments the filter holds: category, query, creator, "
                        + "tags, excludeTags, hidden, loaded, newestOnly, used ('any' or 'never') and by (not "
                        + "'lastUsed'); a list_saved_filters 'search' as listed. VPB combines a filter's tags by one "
                        + "global setting, so 'match' (omitted: 'all') is taken only when it equals that setting.";
                case "match":
                    return "search: 'all' (default) for items carrying ALL the tags, or 'any' for ANY of them.";
                case "offset":
                    return "search: how many matches to skip (0 or more, default 0).";
                case "limit":
                    return "search: how many matches to return (1 to " + FindMaxLimit + ", default "
                        + FindDefaultLimit + ").";
                case "kind":
                    return "history: 'recent' (last used first) or 'most_used'. With 'category' (one of "
                        + string.Join(", ", VpbMcpContentSearch.HistoryCategories) + ") it reads that tab's history. "
                        + "Never-used items: search with used 'never'.";
                case "query":
                    return "search: text in VPB's own gallery search syntax, as typed in its search box. Needs 'category'.";
                case "excludeTags":
                    return "search: drop items carrying ANY of these tags (1 to 8 names).";
                case "creator":
                    return "A creator name, the package name's first part. search: only this creator's items "
                        + "(case-insensitive). set_creator_rating: the creator to rate.";
                case "rating":
                    return "set_rating / set_creator_rating: stars, 0 to 5 (0 clears the rating).";
                case "package":
                    return "hide / unhide: a package uid 'Creator.Package.<version>' (concrete version) to hide "
                        + "whole. Give 'item' instead to hide one entry; never both.";
                case "minRating":
                    return "search: only items the user rated at least this (0 to 5 stars; 0, the default, keeps unrated ones).";
                case "hidden":
                    return "search: 'exclude' (default) drops items the user hid in VPB, 'only' lists just those, 'include' keeps both.";
                case "loaded":
                    return "search: 'any' (default), 'loaded' (the package is in AddonPackages) or 'unloaded'.";
                case "partialRebuild":
                    return "delete_tag, merge_tags: true to go on when the rebuild list (200 items) would be cut; "
                        + "the whole list is then saved to the file named in rebuildFile.";
                case "newestOnly":
                    return "search: true (default) lists only the newest installed version of each package.";
                case "used":
                    return "search: 'any' (default), 'used' (opened or applied from VPB at least once) or 'never'.";
                case "by":
                    return "search: sort by 'date' (default, newest first, as VPB's New sort), 'rating', 'lastUsed', "
                        + "'useCount', 'name' (A to Z), 'hubRating' or 'hubDownloads' (needs the Hub data pack). "
                        + "Ties keep a fixed order, so pages never overlap.";
                default:
                    return "";
            }
        }

        internal static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            switch (arg)
            {
                case "tags":
                case "excludeTags":
                    {
                        JSONArray list = a.Node(arg) as JSONArray;
                        if (list == null || list.Count < 1 || list.Count > MaxTagsPerCall)
                            return "'" + arg + "' must hold 1 to " + MaxTagsPerCall + " names";
                        foreach (JSONNode n in list)
                        {
                            if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                                return "'" + arg + "' must hold only non-empty strings";
                        }
                        return null;
                    }
                case "minRating":
                    {
                        int r;
                        return int.TryParse(a.Node(arg).Value, out r) && r >= 0 && r <= 5
                            ? null : "'minRating' must be 0 to 5";
                    }
                case "rating":
                    {
                        int r;
                        return int.TryParse(a.Node(arg).Value, out r) && r >= 0 && r <= 5
                            ? null : "'rating' must be 0 to 5";
                    }
                case "creator":
                case "package":
                    return string.IsNullOrEmpty(a.Str(arg)) ? "'" + arg + "' must not be empty" : null;
                case "kind": return OneOf(a, arg, VpbMcpContentSearch.HistoryKinds);
                case "hidden": return OneOf(a, arg, VpbMcpContentSearch.HiddenValues);
                case "loaded": return OneOf(a, arg, VpbMcpContentSearch.LoadedValues);
                case "used": return OneOf(a, arg, VpbMcpContentSearch.UsedValues);
                case "by": return OneOf(a, arg, VpbMcpContentSearch.ByValues);
                case "newestOnly":
                case "partialRebuild":
                    {
                        string b = a.Node(arg).Value;
                        return b == "true" || b == "false" ? null : "'" + arg + "' must be true or false";
                    }
                case "tag":
                case "newName":
                case "into":
                case "filter":
                    return string.IsNullOrEmpty((a.Str(arg) ?? "").Trim()) ? "'" + arg + "' must not be empty" : null;
                case "search":
                    return a.Node(arg) is JSONClass ? null : "'search' must be an object of search arguments";
                case "filters":
                    {
                        JSONArray list = a.Node(arg) as JSONArray;
                        if (list == null || list.Count < 2) return "'filters' must name 2 or more saved filters";
                        foreach (JSONNode n in list)
                            if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                                return "'filters' must hold only saved filter names";
                        return null;
                    }
                case "tagCategory":
                    {
                        int len = (a.Str(arg) ?? "").Length;
                        return len < 1 || len > CategoryNameMax
                            ? "'tagCategory' must be 1 to " + CategoryNameMax + " characters"
                            : null;
                    }
                case "color":
                    return IsHexColor(a.Str(arg)) ? null : "'color' must be #RRGGBB (e.g. " + DefaultCategoryColor + ")";
                case "match":
                    {
                        string m = a.Str(arg);
                        return m == "all" || m == "any" ? null : "'match' must be 'all' or 'any'";
                    }
                case "offset":
                    return a.Int(arg) < 0 ? "'offset' must be 0 or more" : null;
                case "limit":
                    {
                        int l = a.Int(arg);
                        return l < 1 || l > FindMaxLimit ? "'limit' must be 1 to " + FindMaxLimit : null;
                    }
                default:
                    return null;
            }
        }

        private static string OneOf(VamMcpTools.Args a, string arg, string[] allowed)
        {
            string v = a.Str(arg);
            if (Array.IndexOf(allowed, v) >= 0) return null;
            return "'" + arg + "' must be one of: " + string.Join(", ", allowed) + " (got '" + v + "')";
        }

        private static bool IsHexColor(string s)
        {
            if (s == null || s.Length != 7 || s[0] != '#') return false;
            for (int i = 1; i < 7; i++)
            {
                char ch = s[i];
                bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private static VamMcpTools.Result Bad(string message)
        {
            return VamMcpTools.Error(message);
        }

        /// <summary>The hub passes on only about 1000 characters of an error message, and VpbMcpModeTool puts
        /// "&lt;tool&gt; (mode '&lt;mode&gt;'): " (about 35) in front, so the text stops short of that.</summary>
        private const int ErrorTextCap = 940;

        /// <summary>
        /// An error that carries what VPB holds now. The hub cuts an error's text at about 1000 characters, so
        /// the message (status and remedy) comes first, then the state's plain values, then its lists as counts.
        /// </summary>
        internal static VamMcpTools.Result Fail(string message, JSONClass state)
        {
            if (state == null || state.Count == 0) return VamMcpTools.Error(message);
            string text = message + " State: " + Compact(state, true).ToString();
            if (text.Length > ErrorTextCap) text = text.Substring(0, ErrorTextCap - 3) + "...";
            return VamMcpTools.Error(text);
        }

        private static JSONClass Compact(JSONClass state, bool top)
        {
            var o = new JSONClass();
            foreach (KeyValuePair<string, JSONNode> kv in state)
                if (!(kv.Value is JSONArray) && !(kv.Value is JSONClass)) o[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, JSONNode> kv in state)
            {
                var arr = kv.Value as JSONArray;
                var obj = kv.Value as JSONClass;
                if (arr != null)
                {
                    bool plain = arr.ToString().Length <= 120;
                    foreach (JSONNode n in arr) if (n is JSONArray || n is JSONClass) plain = false;
                    if (plain) o[kv.Key] = arr;
                    else o[kv.Key] = arr.Count + " entries";
                }
                else if (obj != null)
                {
                    if (top) o[kv.Key] = Compact(obj, false);
                    else o[kv.Key] = "{" + obj.Count + " fields}";
                }
            }
            return o;
        }

        private static JSONArray Strings(IEnumerable<string> items)
        {
            var a = new JSONArray();
            foreach (string s in items) a.Add(s);
            return a;
        }

        private static List<string> Sorted(IEnumerable<string> items)
        {
            var l = new List<string>(items);
            l.Sort(StringComparer.OrdinalIgnoreCase);
            return l;
        }

        private static string ArgText(VamMcpTools.Args a, string name)
        {
            return a.Has(name) ? (a.Str(name) ?? "").Trim() : "";
        }

        private static bool TryReadTags(JSONNode node, out List<string> tags, out string why)
        {
            tags = new List<string>();
            why = null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            JSONArray arr = node as JSONArray;
            if (arr != null)
            {
                foreach (JSONNode n in arr)
                {
                    string t = n != null ? (n.Value ?? "").Trim() : "";
                    if (t.Length > 0 && seen.Add(t)) tags.Add(t);
                }
            }
            if (tags.Count < 1 || (arr != null && arr.Count > MaxTagsPerCall))
            {
                why = "'tags' must hold 1 to " + MaxTagsPerCall + " non-empty names";
                return false;
            }
            return true;
        }
    }
}
