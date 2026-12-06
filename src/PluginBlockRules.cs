using System;
using System.Collections.Generic;
using System.IO;

namespace VPB
{
    internal sealed class PluginBlockRules
    {
        private static string cachedText;
        private static PluginBlockRules cachedRules;
        private static string cachedPath;
        private readonly HashSet<string> packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> literals = new List<string>();
        private readonly List<PluginBlockPattern> patterns = new List<PluginBlockPattern>();

        internal static string Text
        {
            get
            {
                string path = GlobalInfo.PluginFile("plugin_load_rules.txt");
                if (path != cachedPath)
                {
                    string text = File.Exists(path) ? File.ReadAllText(path) : "";
                    cachedRules = Parse(text, out string error);
                    cachedText = text;
                    cachedPath = path;
                    if (error != null) LogUtil.LogWarning("[VPB] Invalid plugin blocking rule: " + error);
                }
                return cachedText;
            }
        }

        internal static bool HasActiveRules
        {
            get
            {
                try
                {
                    return !string.IsNullOrEmpty(Text) && (cachedRules.packages.Count > 0
                        || cachedRules.versions.Count > 0 || cachedRules.literals.Count > 0 || cachedRules.patterns.Count > 0);
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        private static PluginBlockRules Parse(string text, out string error)
        {
            error = null;
            var rules = new PluginBlockRules();
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                int split = line.IndexOfAny(new[] { ' ', '\t' });
                string kind = split < 0 ? "" : line.Substring(0, split).ToLowerInvariant();
                string value = split < 0 ? "" : line.Substring(split + 1).Trim();
                try
                {
                    if (value.Length == 0) throw new FormatException("Enter a rule and a value.");
                    switch (kind)
                    {
                        case "package":
                            if (!ForceLatestDependencyPolicy.IsGroupId(value)) throw new FormatException("Use Author.Package.");
                            rules.packages.Add(value);
                            break;
                        case "version":
                            if (!ForceLatestDependencyPolicy.TryParse(value, out DependencyVersionRequest request) || request.Kind != DependencyVersionKind.Exact)
                                throw new FormatException("Use Author.Package.3 with a numeric version.");
                            rules.versions.Add(value);
                            break;
                        case "contains": rules.literals.Add(value); break;
                        case "regex": rules.patterns.Add(new PluginBlockPattern(value)); break;
                        default: throw new FormatException("Use package, version, contains or regex.");
                    }
                }
                catch (Exception ex)
                {
                    if (!(ex is ArgumentException) && !(ex is FormatException)) throw;
                    if (error == null) error = "Line " + (i + 1) + ": " + ex.Message;
                }
            }
            return rules;
        }

        internal static bool TrySave(string text, out string error)
        {
            text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            var parsed = Parse(text, out error);
            if (error != null) return false;
            string path = GlobalInfo.PluginFile("plugin_load_rules.txt");
            if (!VpbAtomicTextFile.TryReplaceWithBackup(path, text))
            {
                error = "Could not save plugin rules: " + path;
                return false;
            }
            cachedRules = parsed;
            cachedText = text;
            cachedPath = path;
            return true;
        }

        internal static bool Matches(string url, string resolvedOwner)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(Text)) return false;
            return cachedRules.MatchesUrl(url.Replace('\\', '/'), resolvedOwner);
        }

        private bool MatchesUrl(string url, string resolvedOwner)
        {
            if (packages.Count > 0 || versions.Count > 0)
            {
                string uid = resolvedOwner ?? VamOnDemandLoader.UidFromEntryPath(url);
                if (!string.IsNullOrEmpty(uid) && (versions.Contains(uid) || packages.Contains(FileManager.PackageIDToPackageGroupID(uid))))
                    return true;
            }
            foreach (string literal in literals)
                if (url.IndexOf(literal, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            foreach (PluginBlockPattern pattern in patterns)
                if (pattern.Matches(url)) return true;
            return false;
        }
    }
}
