using System.Collections.Generic;
using System.Text;

namespace VPB
{
    internal static partial class VpbMcpTagTools
    {
        internal const string SchemaString = "{\"type\":\"string\"}";
        internal const string SchemaInteger = "{\"type\":\"integer\"}";
        internal const string SchemaBoolean = "{\"type\":\"boolean\"}";
        internal const string SchemaAny = "{}";
        internal const string IntOrBool = "{\"type\":[\"integer\",\"boolean\"]}";

        internal static string Obj(params string[] nameAndSchema)
        {
            var sb = new StringBuilder("{\"type\":\"object\",\"properties\":{");
            for (int i = 0; i < nameAndSchema.Length; i += 2)
            {
                if (i > 0) sb.Append(",");
                sb.Append("\"").Append(nameAndSchema[i]).Append("\":").Append(nameAndSchema[i + 1]);
            }
            return sb.Append("}}").ToString();
        }

        internal static string Arr(string items)
        {
            return "{\"type\":\"array\",\"items\":" + items + "}";
        }

        private static string Join(params string[][] groups)
        {
            var all = new List<string>();
            foreach (string[] g in groups) all.AddRange(g);
            return Obj(all.ToArray());
        }

        internal static string StringList { get { return Arr(SchemaString); } }

        private const string SchemaNumber = "{\"type\":\"number\"}";

        /// <summary>One find_content row (<see cref="VpbMcpContentSearch.RowJson"/>).</summary>
        private static string ContentRowSchema
        {
            get
            {
                return Obj("ref", SchemaString, "category", SchemaString, "creator", SchemaString,
                    "name", SchemaString, "rating", SchemaInteger, "tags", StringList, "hidden", SchemaBoolean,
                    "useCount", SchemaInteger, "lastUsed", SchemaString, "date", SchemaString,
                    "loaded", SchemaBoolean, "hub", HubSchema);
            }
        }

        /// <summary>A saved filter as search arguments (<see cref="VpbMcpContentSearch.FilterToSearchArgs"/>),
        /// typed so it can be passed straight back to search.</summary>
        private static string SavedSearchSchema
        {
            get
            {
                return Obj("category", SchemaString, "query", SchemaString, "creator", SchemaString,
                    "tags", StringList, "match", SchemaString, "excludeTags", StringList, "hidden", SchemaString, "loaded", SchemaString,
                    "newestOnly", SchemaBoolean, "used", SchemaString, "by", SchemaString);
            }
        }

        private static string HubSchema
        {
            get
            {
                return Obj("rating", SchemaNumber, "downloads", SchemaInteger, "subject", SchemaString,
                    "hubType", SchemaString);
            }
        }

        private static string CategorySchema
        {
            get { return Obj("id", SchemaInteger, "name", SchemaString, "color", SchemaString); }
        }

        /// <summary>Item counts keyed by the user's own gallery category names.</summary>
        private const string CountMap = "{\"type\":\"object\",\"additionalProperties\":" + SchemaInteger + "}";

        /// <summary>A category object in most modes; just its name where only the name is known.</summary>
        private const string CategoryOrName = "{\"type\":[\"object\",\"string\"],\"properties\":{\"id\":" + SchemaInteger
            + ",\"name\":" + SchemaString + ",\"color\":" + SchemaString + "}}";

        private static string GallerySchema
        {
            get
            {
                return Obj("refreshedPanels", SchemaInteger, "failedPanels", SchemaInteger, "why", SchemaString,
                    "skippedInactivePanels", SchemaInteger,
                    "staleFilters", Arr(Obj("panel", SchemaInteger, "tags", StringList, "excludedTags", StringList)),
                    "staleMeans", SchemaString);
            }
        }

        private static string[] ItemBlock
        {
            get
            {
                return new[]
                {
                    "items", Arr(Obj("category", SchemaString, "item", SchemaString, "note", SchemaString, "alsoInto", SchemaBoolean)),
                    "itemsTotal", SchemaInteger, "itemsOmitted", SchemaInteger, "itemsNotRestorable", SchemaInteger,
                };
            }
        }

        internal static string OutputSchemaOf(string tool)
        {
            string reasons = Arr(Obj("tag", SchemaString, "reason", SchemaString));
            switch (tool)
            {
                case FindTool:
                    return Obj(
                        "tags", Arr(Obj("name", SchemaString, "items", SchemaInteger, "byCategory", CountMap)),
                        "totalAssignments", SchemaInteger,
                        "categories", StringList,
                        "unparsedRows", SchemaInteger,
                        "item", SchemaString,
                        "package", SchemaString,
                        "path", SchemaString,
                        "tagged", Arr(Obj("category", SchemaString, "tags", StringList)),
                        "items", Arr(ContentRowSchema),
                        "total", SchemaInteger,
                        "offset", SchemaInteger,
                        "limit", SchemaInteger,
                        "has_more", SchemaBoolean,
                        "truncated", SchemaBoolean,
                        "dataPack", SchemaString,
                        "ref", SchemaString, "category", SchemaString, "creator", SchemaString,
                        "name", SchemaString, "rating", SchemaInteger, "hidden", SchemaBoolean,
                        "useCount", SchemaInteger, "lastUsed", SchemaString, "date", SchemaString,
                        "loaded", SchemaBoolean, "installed", SchemaBoolean, "hub", HubSchema,
                        "filters", Arr(Obj("name", SchemaString, "search", SavedSearchSchema, "unmapped", StringList,
                            "parts", Arr(Obj("name", SchemaString, "search", SavedSearchSchema, "unmapped", StringList)))),
                        "note", SchemaString,
                        "kind", SchemaString,
                        "tagCategories", Arr(Obj("id", SchemaInteger, "name", SchemaString, "color", SchemaString,
                            "tags", StringList)),
                        "uncategorized", StringList,
                        "danglingTags", Arr(Obj("tag", SchemaString, "categoryId", SchemaInteger)),
                        "means", SchemaString);
                case OrganiseTool:
                    return Obj(
                        "item", SchemaString,
                        // A rating or use count, or a hidden flag: typed so vam-mcp returns 3 / false, not "3" / "false".
                        "previous", IntOrBool,
                        "now", IntOrBool,
                        "creator", SchemaString,
                        "package", SchemaString,
                        "note", SchemaString,
                        "category", SchemaString,
                        "before", SchemaAny,
                        "after", SchemaAny,
                        "knownToVaM", SchemaBoolean,
                        "added", StringList,
                        "removed", StringList,
                        "notApplied", reasons,
                        "notRemoved", reasons,
                        "tag", SchemaString,
                        "newName", SchemaString,
                        "renamed", Arr(Obj("from", SchemaString, "to", SchemaString, "items", SchemaInteger,
                            "itemsAfter", SchemaInteger, "tagCategory", SchemaString)),
                        "itemLinksMoved", SchemaInteger,
                        "vpbCountAgrees", SchemaBoolean,
                        "notRenamed", StringList,
                        "categoryNotKept", StringList,
                        "undo", SchemaString,
                        "means", SchemaString,
                        "gallery", GallerySchema,
                        "complete", SchemaBoolean,
                        "created", SchemaBoolean,
                        "tagCategory", CategoryOrName,
                        "categoriesBefore", SchemaInteger,
                        "categoriesAfter", SchemaInteger,
                        "colorNotApplied", SchemaString,
                        "note", SchemaString,
                        "tags", Arr(Obj("tag", SchemaString, "before", SchemaString, "after", SchemaString)),
                        "changed", StringList,
                        "filter", SchemaString, "search", SavedSearchSchema, "unmapped", StringList,
                        "parts", Arr(Obj("filter", SchemaString, "search", SavedSearchSchema, "unmapped", StringList)),
                        "from", StringList);
                default:
                    return Join(
                        new[]
                        {
                            "tag", SchemaString,
                            "tagCategory", CategorySchema,
                            "rebuild", SchemaString,
                            "rebuildFile", SchemaString,
                            "itemLinksRemoved", SchemaInteger,
                            "vpbCountAgrees", SchemaBoolean,
                            "stillListed", SchemaBoolean,
                            "linksLeft", SchemaInteger,
                            "gallery", GallerySchema,
                            "complete", SchemaBoolean,
                            "deleted", CategorySchema,
                            "tagsCleared", StringList,
                            "notCleared", StringList,
                            "into", SchemaString,
                            "intoExisted", SchemaBoolean,
                            "intoTagCategory", CategorySchema,
                            "intoTagCategoryAfter", CategorySchema,
                            "intoBefore", Obj(ItemBlock),
                            "sources", Arr(Join(new[] { "tag", SchemaString, "tagCategory", CategorySchema }, ItemBlock)),
                            "itemLinksMoved", SchemaInteger,
                            "notRemoved", StringList,
                            "intoItemsAfter", SchemaInteger,
                            "itemsNotMoved", SchemaInteger,
                            "filter", SchemaString, "search", SavedSearchSchema, "unmapped", StringList,
                            "parts", Arr(Obj("filter", SchemaString, "search", SavedSearchSchema, "unmapped", StringList)),
                            "pinned", SchemaBoolean, "gone", SchemaBoolean,
                        },
                        ItemBlock);
            }
        }
    }
}
