using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// Checks a VPB tool result the way the hub does before it hands it on: an ok status, and a
    /// value that fits the tool's declared output schema. Shared by every VPB tool's tests.
    /// </summary>
    internal static class McpResultCheck
    {
        /// <summary>Calls the tool, asserts it succeeded and that the hub would accept the result.</summary>
        internal static JSONNode Ok(Func<string, string, VamMcpTools.Result> call, Func<string, string> schemaOf,
            string tool, string json)
        {
            VamMcpTools.Result r = call(tool, json);
            Assert.True(r.Status == "ok", tool + " " + json + " failed in the game with: " + r.Message);
            JSONNode schema = JSON.Parse(schemaOf(tool));
            string mismatch = Mismatch(r.Content, schema, tool);
            Assert.True(mismatch == null, tool + " " + json + " returned a result the hub would refuse: " + mismatch);
            return r.Content;
        }

        /// <summary>
        /// The node is an empty JSON array. Never Assert.Empty((JSONArray)x): JSONNode converts to
        /// string implicitly, so that binds to Assert.Empty(string), reads the array's empty Value
        /// and passes whatever the array holds.
        /// </summary>
        internal static void NoItems(JSONNode list)
        {
            Assert.True(list is JSONArray && list.Count == 0, "expected an empty array, got " + (list == null ? "null" : list.ToString()));
        }

        /// <summary>Null when the value fits the schema, else where and why it does not.</summary>
        internal static string Mismatch(JSONNode value, JSONNode schema, string at)
        {
            var types = schema["type"] as JSONArray;
            if (types != null)
            {
                // A type list: the value must fit one of them (object and string, for organise_content's tagCategory).
                string first = null;
                foreach (JSONNode t in types)
                {
                    var one = JSON.Parse(schema.ToString()) as JSONClass;
                    one["type"] = t.Value;
                    string why = Mismatch(value, one, at);
                    if (why == null) return null;
                    if (first == null) first = why;
                }
                return first;
            }
            string type = schema["type"].Value;
            if (string.IsNullOrEmpty(type)) return null;
            if (type == "object")
            {
                var obj = value as JSONClass;
                if (obj == null) return at + " is not an object";
                var props = schema["properties"] as JSONClass;
                JSONNode extra = schema["additionalProperties"];
                // A schema (even {}) or true admits extra keys; false or absent (strict here on purpose) does not.
                bool closed = extra == null || !(extra is JSONClass) && extra.Value != "true";
                if (!closed && !(extra is JSONClass)) extra = new JSONClass();
                if ((props == null || props.Count == 0) && closed) return null;
                foreach (KeyValuePair<string, JSONNode> kv in obj)
                {
                    JSONNode sub = props != null && props.HasKey(kv.Key) ? props[kv.Key] : closed ? null : extra;
                    if (sub == null) return at + "." + kv.Key + " is not in the output schema";
                    string inner = Mismatch(kv.Value, sub, at + "." + kv.Key);
                    if (inner != null) return inner;
                }
                return null;
            }
            if (type == "array")
            {
                var arr = value as JSONArray;
                if (arr == null) return at + " is not an array";
                foreach (JSONNode n in arr)
                {
                    string inner = Mismatch(n, schema["items"], at + "[]");
                    if (inner != null) return inner;
                }
                return null;
            }
            if (value is JSONClass || value is JSONArray) return at + " is a container where the schema has a scalar";
            if (type == "integer")
            {
                long l;
                return long.TryParse(value.Value, out l) ? null : at + " is '" + value.Value + "', not an integer";
            }
            if (type == "boolean")
                return value.Value == "true" || value.Value == "false" ? null : at + " is '" + value.Value + "', not a boolean";
            return null;
        }
    }
}
