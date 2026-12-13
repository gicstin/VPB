using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace VPB
{
    internal sealed class VpbLookPackageNames
    {
        private static readonly Regex Tokens = new Regex(@"\p{Lu}+(?=\p{Lu}\p{Ll})|\p{Lu}?\p{Ll}+|\p{Lu}+|\p{L}+|[0-9]+");
        private static readonly Regex BareNumber = new Regex(@"\A#?\s*[0-9]+\z");
        private static readonly Regex ReleaseNumber = new Regex(@"(?:#\s*|\b(?:model|number|no\.?|release)\s*[-:]?\s*)[0-9]+\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AliasSeparator = new Regex(@"\s+(?:a\.?k\.?a\.?|also known as)\s+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly HashSet<string> CommonWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "and", "for", "of", "by", "with", "look", "looks", "lookalike", "appearance",
            "preset", "presets", "model", "pack", "package", "var", "vam", "edition", "version", "release", "free", "paid"
        };

        private sealed class Name
        {
            internal readonly string Text;
            internal readonly HashSet<string> Words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal readonly string Numbers;
            private readonly bool bareNumber;
            private readonly bool releaseNumber;

            internal Name(string text)
            {
                Text = text;
                var numbers = new List<string>();
                foreach (Match token in Tokens.Matches(text))
                {
                    string word = token.Value;
                    if (word[0] >= '0' && word[0] <= '9') numbers.Add(word);
                    else if (!CommonWords.Contains(word)) Words.Add(word);
                }
                Numbers = string.Join("/", numbers.ToArray());
                bareNumber = numbers.Count == 1 && BareNumber.IsMatch(text);
                releaseNumber = numbers.Count == 1 && ReleaseNumber.IsMatch(text);
            }

            internal bool SameName(Name package)
            {
                return Numbers == package.Numbers && Words.Count > 0 && Words.SetEquals(package.Words);
            }

            internal int Rank(Name package)
            {
                if (Numbers != package.Numbers) return 0;
                if (SameName(package)) return 3;
                if (package.bareNumber && (bareNumber || releaseNumber)) return 4;
                if (bareNumber && package.releaseNumber) return 4;
                int requiredWords = Numbers.Length == 0 ? 2 : 1;
                return package.Words.Count >= requiredWords && package.Words.IsSubsetOf(Words) ? 5 : 0;
            }
        }

        private readonly Dictionary<string, Dictionary<string, Name>> byCreator =
            new Dictionary<string, Dictionary<string, Name>>(StringComparer.OrdinalIgnoreCase);

        internal void Add(string uid, string creator)
        {
            int split = uid.IndexOf('.');
            int version = uid.LastIndexOf('.');
            if (split <= 0 || version <= split) return;
            if (string.IsNullOrEmpty(creator)) creator = uid.Substring(0, split);
            if (version <= creator.Length + 1 || !uid.StartsWith(creator + ".", StringComparison.OrdinalIgnoreCase)) return;
            string familyName = uid.Substring(creator.Length + 1, version - creator.Length - 1);
            Dictionary<string, Name> families;
            if (!byCreator.TryGetValue(creator, out families))
            {
                families = new Dictionary<string, Name>(StringComparer.OrdinalIgnoreCase);
                byCreator.Add(creator, families);
            }
            if (!families.ContainsKey(familyName)) families.Add(familyName, new Name(familyName));
        }

        internal string Find(string creator, string title, out int rank)
        {
            rank = 0;
            Dictionary<string, Name> families;
            if (!byCreator.TryGetValue(creator, out families)) return null;
            var catalog = new Name(title);
            var aliases = new List<Name>();
            string[] alternatives = AliasSeparator.Split(title);
            if (alternatives.Length > 1)
            {
                foreach (string alternative in alternatives)
                {
                    string label = alternative.Split(new[] { " / ", " - " }, StringSplitOptions.None)[0].Trim();
                    if (label.Length > 0) aliases.Add(new Name(label));
                }
            }
            string best = null;
            foreach (Name family in families.Values)
            {
                int score = catalog.Rank(family);
                foreach (Name alias in aliases)
                    if (alias.SameName(family)) { score = 3; break; }
                if (score == 0 || (rank != 0 && score > rank)) continue;
                if (score == rank) best = null;
                else
                {
                    rank = score;
                    best = family.Text;
                }
            }
            return best;
        }
    }
}
