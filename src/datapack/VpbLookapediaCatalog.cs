using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Valve.Newtonsoft.Json.Linq;

namespace VPB
{
    internal static class VpbLookapediaCatalog
    {
        internal const string Fields = "id,this_looks_like,hub_look_name,creator,category,type,hub_resource_id,hub_link,hub_first_release,hub_last_update,var_file,hub_tags,lap_tags";
        internal const int PageSize = 500;
        internal const int MaxEntries = 50000;
        private static readonly Regex Words = new Regex("[A-Za-z0-9]+");
        private static readonly Regex LeadingGroup = new Regex(@"^\s*(?:\[[^\]]{1,24}\]|\([^)]{1,24}\))\s*");

        internal static int CheckRange(string header, int offset, int expected)
        {
            var match = Regex.Match(header ?? "", @"^(\d+)-(\d+)/(\d+)$");
            int start, end, total;
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out start)
                || !int.TryParse(match.Groups[2].Value, out end) || !int.TryParse(match.Groups[3].Value, out total)
                || total <= offset || total > MaxEntries || start != offset
                || end != Math.Min(offset + PageSize, total) - 1 || (expected > 0 && total != expected))
                throw new InvalidDataException("The catalog size or page range changed. Try updating again.");
            return total;
        }

        private static Dictionary<string, string> ReadInferredVars(string seed)
        {
            var inferred = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(seed) || !File.Exists(seed)) return inferred;
            using (var reader = new VpbDataPackReader())
            {
                string error;
                if (!reader.Open(seed, out error)) return inferred;
                while (reader.ReadEntry())
                {
                    if (reader.ResourceId.Length == 0 || reader.VarKeys.Count == 0) continue;
                    var vars = new List<string>();
                    for (int i = 0; i < reader.VarKeys.Count; i++)
                        if (reader.VarExact[i] == 0) vars.Add(reader.VarKeys[i] + ":" + reader.VarVersions[i] + ":0");
                    if (vars.Count > 0) inferred[reader.SrcId + "/" + reader.ResourceId] = string.Join("|", vars.ToArray());
                }
            }
            return inferred;
        }

        internal static void WriteSnapshot(List<string> pages, int expected, string seed, string path)
        {
            if (expected < 1 || expected > MaxEntries || pages.Count != (expected + PageSize - 1) / PageSize)
                throw new InvalidDataException("Incomplete Look-A-Pedia catalog");
            var inferred = ReadInferredVars(seed);
            var body = new StringBuilder("entry_id\tsrc_id\tsubject\ttitle\tcreator\tcategory\tpay_type\tresource_id\tlink\tfirst_release\tlast_update\tvars\ttags\tident_key\n");
            int written = 0;
            string previousId = "";
            foreach (string page in pages)
            {
                var rows = JArray.Parse(page);
                if (rows.Count != Math.Min(PageSize, expected - written))
                    throw new InvalidDataException("Look-A-Pedia returned a partial page");
                foreach (var token in rows)
                {
                    var row = token as JObject;
                    if (row == null) throw new InvalidDataException("Invalid Look-A-Pedia entry");
                    string id = Field(row, "id");
                    if (id.Length != 36 || string.CompareOrdinal(previousId, id) >= 0)
                        throw new InvalidDataException("Missing, unordered or duplicate Look-A-Pedia ID");
                    previousId = id;
                    string subject = Field(row, "this_looks_like");
                    string title = Field(row, "hub_look_name");
                    string creator = Field(row, "creator");
                    string category = Field(row, "category");
                    string type = Field(row, "type");
                    string link = Field(row, "hub_link");
                    string resource = VpbDataPackReader.NormalizeHubResourceId(Field(row, "hub_resource_id"), link);
                    string vars = VarKeys(Field(row, "var_file", true));
                    if (vars.Length == 0) inferred.TryGetValue(id + "/" + resource, out vars);
                    var tags = new List<string>();
                    AppendTags(tags, row, "hub_tags", "hub:");
                    AppendTags(tags, row, "lap_tags", "lap:");
                    AddTag(tags, "meta:category:", category);
                    AddTag(tags, "meta:looks:", subject);
                    AddTag(tags, "meta:type:", type);
                    if (subject.Length == 0 || (title.Length == 0 && resource.Length == 0 && string.IsNullOrEmpty(vars)))
                        throw new InvalidDataException("Look-A-Pedia returned an entry without a subject or package identity");
                    written++;
                    body.Append(string.Join("\t", new[] { written.ToString(CultureInfo.InvariantCulture), id, subject, title,
                        creator, category, type, resource, link, Field(row, "hub_first_release"), Field(row, "hub_last_update"),
                        vars ?? "", string.Join("|", tags.ToArray()), IdentKeys(creator, title) })).Append('\n');
                }
            }

            byte[] bytes = Encoding.UTF8.GetBytes(body.ToString());
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            string date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            using (var file = File.Create(path))
            {
                byte[] header = Encoding.UTF8.GetBytes("#pack_id=lookapedia\n#pack_format_version=3\n#source_url=" +
                    VpbLookapediaUpdate.Site + "/?tab=database\n#attribution=Look-A-Pedia community database\n#built_date=" + date +
                    "\n#pack_version=" + date + "+" + hash.Substring(0, 8) + "\n#content_hash=" + hash +
                    "\n#entry_count=" + written.ToString(CultureInfo.InvariantCulture) + "\n");
                file.Write(header, 0, header.Length);
                file.Write(bytes, 0, bytes.Length);
            }
        }

        private static string Field(JObject row, string name, bool multiline = false)
        {
            JToken value = row[name];
            if (value == null) throw new InvalidDataException("Missing Look-A-Pedia field " + name);
            if (value.Type == JTokenType.Null) return "";
            if (value.Type != JTokenType.String && value.Type != JTokenType.Integer)
                throw new InvalidDataException("Unexpected Look-A-Pedia field type for " + name);
            string text = value.ToString().Replace('\0', ' ').Trim();
            return multiline ? text : text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string VarKeys(string filenames)
        {
            var vars = new List<string>();
            foreach (string part in filenames.Split(new[] { '\r', '\n', '|', ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim();
                Uri uri;
                if (Uri.TryCreate(name, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http"))
                    name = Uri.UnescapeDataString(uri.AbsolutePath);
                int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
                if (slash >= 0) name = name.Substring(slash + 1);
                name = name.ToLowerInvariant();
                if (name.EndsWith(".var", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 4);
                int dot = name.LastIndexOf('.');
                if (dot <= 0 || name.IndexOfAny(new[] { ':', '|', '\t', '\r', '\n', '\0' }) >= 0) continue;
                string version = "";
                int number;
                if (dot != name.IndexOf('.') && FileManager.TryParseVarVersionSegment(name.Substring(dot + 1), out number))
                {
                    version = number.ToString(CultureInfo.InvariantCulture);
                    name = name.Substring(0, dot);
                }
                else if (dot != name.IndexOf('.') && name.EndsWith(".latest", StringComparison.Ordinal))
                    name = name.Substring(0, dot);
                if (name.IndexOf('.') <= 0) continue;
                vars.Add(name + ":" + version + ":1");
            }
            return string.Join("|", vars.ToArray());
        }

        private static string IdentKeys(string creator, string title)
        {
            string prefix = Regex.Replace(creator.ToLowerInvariant(), "[^a-z0-9]", "");
            if (prefix.Length == 0) return "";
            var keys = new List<string>();
            foreach (string text in new[] { title, LeadingGroup.Replace(title, "") })
            {
                var name = new StringBuilder();
                int count = 0;
                foreach (Match word in Words.Matches(text))
                {
                    name.Append(word.Value.ToLowerInvariant());
                    if (++count <= 5 && name.Length >= 3)
                    {
                        string key = prefix + "|" + name;
                        if (!keys.Contains(key)) keys.Add(key);
                    }
                }
                string full = prefix + "|" + name;
                if (name.Length >= 2 && !keys.Contains(full)) keys.Add(full);
            }
            return string.Join(" ", keys.ToArray());
        }

        private static void AppendTags(List<string> tags, JObject row, string field, string prefix)
        {
            var values = row[field] as JArray;
            if (values == null) throw new InvalidDataException("Invalid Look-A-Pedia tags in " + field);
            foreach (var value in values)
            {
                if (value.Type != JTokenType.String) throw new InvalidDataException("Invalid Look-A-Pedia tag");
                AddTag(tags, prefix, value.ToString());
            }
        }

        private static void AddTag(List<string> tags, string prefix, string value)
        {
            string tag = value.Replace('|', ' ').Replace('\0', ' ').Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim().ToLowerInvariant();
            if (tag.Length > 0) tags.Add(prefix + tag);
        }
    }
}
