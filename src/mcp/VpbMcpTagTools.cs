using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;

namespace VPB
{
    internal static partial class VpbMcpTagTools
    {
        internal const string ReadTool = "read";
        internal const string EditTool = "edit";
        internal const string DeleteTool = "delete";

        private const int MaxTagsPerCall = 8;
        private const int CategoryNameMax = 64;
        private const int TagNameMax = 512;
        private const int FindDefaultLimit = 25;
        private const int FindMaxLimit = 100;
        private const string PackageListCategory = "All";
        private const string DefaultCategoryColor = "#4C6B8C";

        private sealed class ModeSpec
        {
            public readonly string Name;
            public readonly string[] Required;
            public readonly string[] Optional;

            public ModeSpec(string name, string[] required, string[] optional)
            {
                Name = name;
                Required = required;
                Optional = optional;
            }
        }

        private static readonly string[] None = new string[0];

        private static readonly ModeSpec[] ReadModes =
        {
            new ModeSpec("list_tags", None, None),
            new ModeSpec("get_item_tags", new[] { "item" }, None),
            new ModeSpec("find_items", new[] { "tags" }, new[] { "match", "category", "offset", "limit" }),
            new ModeSpec("list_tag_categories", None, None),
        };

        private static readonly ModeSpec[] EditModes =
        {
            new ModeSpec("add_tags", new[] { "item", "category", "tags" }, None),
            new ModeSpec("remove_tags", new[] { "item", "category", "tags" }, None),
            new ModeSpec("rename_tag", new[] { "tag", "newName" }, None),
            new ModeSpec("create_tag_category", new[] { "tagCategory" }, new[] { "color" }),
            new ModeSpec("rename_tag_category", new[] { "tagCategory", "newName" }, None),
            new ModeSpec("set_tag_category_color", new[] { "tagCategory", "color" }, None),
            new ModeSpec("set_tag_category", new[] { "tags", "tagCategory" }, None),
            new ModeSpec("clear_tag_category", new[] { "tags" }, None),
        };

        private static readonly ModeSpec[] DeleteModes =
        {
            new ModeSpec("delete_tag", new[] { "tag" }, None),
            new ModeSpec("delete_tag_category", new[] { "tagCategory" }, None),
            new ModeSpec("merge_tags", new[] { "tags", "into" }, None),
        };

        private static readonly string[] ReadArgs = { "item", "tags", "match", "category", "offset", "limit" };
        private static readonly string[] EditArgs = { "item", "category", "tags", "tag", "newName", "tagCategory", "color" };
        private static readonly string[] DeleteArgs = { "tag", "tagCategory", "tags", "into" };

        internal static void Declare(VamMcpTools tools)
        {
            Declare(tools.Tool(ReadTool)
                .Title("Read gallery tags and tag categories")
                .Description(
                    "Read VPB's gallery user tags and tag categories. list_tags: every tag with its item count "
                    + "per gallery category, and the valid categories. get_item_tags: one package item's tags. "
                    + "find_items: items carrying the given tags (all, or any), paginated. "
                    + "list_tag_categories: each tag category (a named, coloured group) with its tags, and the "
                    + "tags in none.")
                .Read(), ReadModes, ReadArgs, ReadTool);

            Declare(tools.Tool(EditTool)
                .Title("Edit gallery tags and tag categories")
                .Description(
                    "Add, remove or rename VPB tags and tag categories; another mode undoes each; all read "
                    + "back. add_tags/remove_tags: on one item (a new name stays until the delete tool "
                    + "removes it). rename_tag: a tag and its '<tag> ...' children, categories kept; refused "
                    + "onto an existing tag (a merge). Tag categories: create, rename, recolour, set or clear "
                    + "a tag's.")
                .Mutate(), EditModes, EditArgs, EditTool);

            Declare(tools.Tool(DeleteTool)
                .Title("Delete or merge gallery tags and tag categories")
                .Description(
                    "Remove VPB tags or tag categories for good; your MCP client asks you first (its own "
                    + "permission). delete_tag: a tag and every item link. delete_tag_category: a category "
                    + "(its tags stay, with none). merge_tags: tags into another, deleting them. Each returns "
                    + "what rebuilds it (category, colour, items; capped) and reads back that it is gone."),
                DeleteModes, DeleteArgs, DeleteTool);
        }

        private static void Declare(VamMcpTools.ToolBuilder tool, ModeSpec[] modes, string[] args, string name)
        {
            tool.Arg("mode", VamMcpTools.ArgType.String, true, "What to do: one of " + ModeNames(modes)
                + ". Each mode takes only its own arguments and refuses any other.");
            foreach (string arg in args) tool.Arg(arg, ArgTypeOf(arg), false, ArgDescription(arg));
            tool.Output(OutputSchemaOf(name));
            tool.Handler(delegate(VamMcpTools.Args a) { return Run(name, a); });
        }

        private static int ArgTypeOf(string arg)
        {
            switch (arg)
            {
                case "tags": return VamMcpTools.ArgType.Array;
                case "offset":
                case "limit": return VamMcpTools.ArgType.Integer;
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
                        + "'Appearance'); never a tag category. The read tool's list_tags mode reports the valid "
                        + "ones under 'categories'. A tag shows only in the tab it is filed under, so use the "
                        + "item's own type tab ('Scenes' for a scene, 'Appearance' for a look). EVERYTHING is a "
                        + "separate view with its own tags. 'All' lists packages, not items, so the edit tool's "
                        + "add_tags mode refuses it.";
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
                        + "exactly, case included; the read tool's list_tag_categories mode lists them.";
                case "color":
                    return "#RRGGBB. create_tag_category: optional (default VPB's own new-category colour, "
                        + DefaultCategoryColor + "); set_tag_category_color: the new colour.";
                case "into":
                    return "The tag to merge into: created if missing; it keeps its own tag category.";
                case "match":
                    return "find_items: 'all' (default) for items carrying ALL the tags, or 'any' for ANY of them.";
                case "offset":
                    return "find_items: how many matches to skip (0 or more, default 0).";
                case "limit":
                    return "find_items: how many matches to return (1 to " + FindMaxLimit + ", default "
                        + FindDefaultLimit + ").";
                default:
                    return "";
            }
        }

        private static string ModeNames(ModeSpec[] modes)
        {
            var names = new List<string>();
            foreach (ModeSpec m in modes) names.Add(m.Name);
            return string.Join(", ", names.ToArray());
        }

        private static ModeSpec[] ModesOf(string tool)
        {
            switch (tool)
            {
                case ReadTool: return ReadModes;
                case EditTool: return EditModes;
                case DeleteTool: return DeleteModes;
                default: return null;
            }
        }

        private static string[] ArgsOf(string tool)
        {
            switch (tool)
            {
                case ReadTool: return ReadArgs;
                case EditTool: return EditArgs;
                default: return DeleteArgs;
            }
        }

        internal static VamMcpTools.Result Run(string tool, VamMcpTools.Args a)
        {
            ModeSpec[] modes = ModesOf(tool);
            if (modes == null) return VamMcpTools.Error("no tool '" + tool + "' in VPB's tag tools");
            string mode = a.Str("mode");
            ModeSpec spec = null;
            foreach (ModeSpec m in modes) if (string.Equals(m.Name, mode, StringComparison.Ordinal)) spec = m;
            if (spec == null)
                return VamMcpTools.Error(tool + ": 'mode' must be one of: " + ModeNames(modes)
                    + " (got '" + mode + "')");

            string label = tool + " (mode '" + mode + "')";
            string problem = Validate(tool, spec, a);
            if (problem != null) return VamMcpTools.Error(label + ": " + problem);

            VamMcpTools.Result result;
            try
            {
                result = Execute(spec.Name, a);
            }
            catch (InvalidOperationException e)
            {
                return VamMcpTools.Error(label + ": " + e.Message);
            }
            catch (Exception e)
            {
                return VamMcpTools.Error(label + ": VPB threw: " + e.Message);
            }
            if (result == null) return VamMcpTools.Error(label + ": the mode returned no result");
            if (result.Status == "error") return VamMcpTools.Error(label + ": " + result.Message);
            return result;
        }

        private static VamMcpTools.Result Execute(string mode, VamMcpTools.Args a)
        {
            switch (mode)
            {
                case "list_tags": return ListTags();
                case "get_item_tags": return ItemTags(a);
                case "find_items": return FindTagged(a);
                case "list_tag_categories": return ListTagCategories();
                case "add_tags": return WriteTags(a, true);
                case "remove_tags": return WriteTags(a, false);
                case "rename_tag": return RenameTag(a);
                case "create_tag_category": return CreateTagCategory(a);
                case "rename_tag_category": return RenameTagCategory(a);
                case "set_tag_category_color": return SetTagCategoryColor(a);
                case "set_tag_category": return SetTagCategory(a, true);
                case "clear_tag_category": return SetTagCategory(a, false);
                case "delete_tag": return DeleteTag(a);
                case "delete_tag_category": return DeleteTagCategory(a);
                default: return MergeTags(a);
            }
        }

        private static string Validate(string tool, ModeSpec spec, VamMcpTools.Args a)
        {
            foreach (string arg in ArgsOf(tool))
            {
                if (!a.Has(arg)) continue;
                if (Array.IndexOf(spec.Required, arg) >= 0 || Array.IndexOf(spec.Optional, arg) >= 0) continue;
                return "'" + arg + "' is not an argument of this mode; it takes "
                    + TakenArguments(spec);
            }
            foreach (string arg in spec.Required)
                if (!a.Has(arg)) return "'" + arg + "' is required";
            foreach (string arg in ArgsOf(tool))
            {
                if (!a.Has(arg)) continue;
                string bad = ValueProblem(arg, a);
                if (bad != null) return bad;
            }
            return null;
        }

        private static string TakenArguments(ModeSpec spec)
        {
            var parts = new List<string>();
            foreach (string r in spec.Required) parts.Add(r);
            foreach (string o in spec.Optional) parts.Add(o + " (optional)");
            return parts.Count == 0 ? "no arguments besides 'mode'" : string.Join(", ", parts.ToArray());
        }

        private static string ValueProblem(string arg, VamMcpTools.Args a)
        {
            switch (arg)
            {
                case "tags":
                    {
                        JSONArray list = a.Node("tags") as JSONArray;
                        if (list == null || list.Count < 1 || list.Count > MaxTagsPerCall)
                            return "'tags' must hold 1 to " + MaxTagsPerCall + " names";
                        foreach (JSONNode n in list)
                        {
                            if (n == null || n is JSONClass || n is JSONArray || string.IsNullOrEmpty(n.Value))
                                return "'tags' must hold only non-empty strings";
                        }
                        return null;
                    }
                case "tag":
                case "newName":
                case "into":
                    return string.IsNullOrEmpty(a.Str(arg)) ? "'" + arg + "' must not be empty" : null;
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

        internal static VamMcpTools.Result Fail(string message, JSONClass state)
        {
            if (state == null || state.Count == 0) return VamMcpTools.Error(message);
            return VamMcpTools.Error(message + " State: " + state.ToString());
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
