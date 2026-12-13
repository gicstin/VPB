using System;
using System.Collections.Generic;

namespace VPB
{
    internal sealed class DependencySkipRules
    {
        internal static readonly DependencySkipRules Saved = new DependencySkipRules();
        private readonly JsonUidSetStore store = new JsonUidSetStore("skipped_dependencies.json", "DependencySkipRules", StringComparer.OrdinalIgnoreCase, true);
        internal int Revision { get; private set; }

        internal static string RuleFor(string uid, bool allVersions)
        {
            DependencyVersionRequest request;
            if (!ForceLatestDependencyPolicy.TryParse(uid, out request)) return null;
            if (allVersions) return request.Group + ".*";
            return request.Kind == DependencyVersionKind.Exact ? request.Group + "." + request.Version : null;
        }

        internal bool Skips(string uid)
        {
            if (store.Count == 0 || string.IsNullOrEmpty(uid)) return false;
            DependencyVersionRequest request;
            if (!ForceLatestDependencyPolicy.TryParse(uid, out request)) return false;
            return store.Contains(request.Group + ".*") ||
                (request.Kind == DependencyVersionKind.Exact && store.Contains(request.Group + "." + request.Version));
        }

        internal List<string> ListRules()
        {
            var rules = new List<string>(store.Copy());
            rules.Sort(StringComparer.OrdinalIgnoreCase);
            return rules;
        }

        internal void ExcludeSkippedSceneDependencies(HashSet<string> uids, string selectedHostUid)
        {
            if (store.Count == 0) return;
            uids.RemoveWhere(uid => !string.Equals(uid, selectedHostUid, StringComparison.OrdinalIgnoreCase) && Skips(uid));
        }

        internal bool ContainsRule(string rule)
        {
            return store.Contains(rule);
        }

        internal bool SetRule(string rule, bool enabled)
        {
            if (string.IsNullOrEmpty(rule)) return false;
            if (!string.Equals(rule, RuleFor(rule, false), StringComparison.OrdinalIgnoreCase) &&
                !(rule.EndsWith(".*", StringComparison.Ordinal) && ForceLatestDependencyPolicy.IsGroupId(rule.Substring(0, rule.Length - 2)))) return false;
            bool changed;
            if (!store.TrySetAndSave(rule, enabled, out changed)) return false;
            if (changed) Revision++;
            return true;
        }
    }
}
