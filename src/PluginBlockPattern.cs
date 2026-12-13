using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace VPB
{
    internal sealed class PluginBlockPattern
    {
        private sealed class Atom
        {
            internal char Literal;
            internal bool Wildcard;
            internal Regex Class;
            internal bool[] Ascii;
            internal bool Optional;
            internal bool Repeat;

            internal bool Matches(char value)
            {
                if (Wildcard) return value != '\n';
                if (Class == null) return Literal == char.ToUpperInvariant(value);
                return value < Ascii.Length ? Ascii[value] : Class.IsMatch(value.ToString());
            }
        }

        private sealed class Branch
        {
            internal bool Start;
            internal bool End;
            internal readonly List<Atom> Atoms = new List<Atom>();

            internal bool Matches(string value, bool[] reached)
            {
                reached[0] = true;
                for (int i = 1; i < reached.Length; i++) reached[i] = !Start;
                foreach (Atom atom in Atoms)
                {
                    bool previous = reached[0];
                    reached[0] = previous && atom.Optional;
                    for (int i = 1; i < reached.Length; i++)
                    {
                        bool before = reached[i];
                        bool consume = previous || (atom.Repeat && reached[i - 1]);
                        reached[i] = (atom.Optional && before) || (consume && atom.Matches(value[i - 1]));
                        previous = before;
                    }
                }
                return End ? reached[value.Length] : Array.IndexOf(reached, true) >= 0;
            }
        }

        private readonly List<Branch> branches = new List<Branch>();

        internal PluginBlockPattern(string pattern)
        {
            if (pattern.Length > 128) throw new FormatException("Regex is limited to 128 characters.");
            int pos = 0;
            do
            {
                var branch = new Branch();
                branch.Start = Take(pattern, ref pos, '^');
                while (pos < pattern.Length && pattern[pos] != '|' && pattern[pos] != '$')
                {
                    var atom = ReadAtom(pattern, ref pos);
                    if (pos < pattern.Length && "*+?".IndexOf(pattern[pos]) >= 0)
                    {
                        char repeat = pattern[pos++];
                        atom.Optional = repeat != '+';
                        atom.Repeat = repeat != '?';
                    }
                    branch.Atoms.Add(atom);
                }
                branch.End = Take(pattern, ref pos, '$');
                if (branch.Atoms.Count == 0 || (pos < pattern.Length && pattern[pos] != '|'))
                    throw new FormatException("Empty regex alternative or misplaced anchor.");
                branches.Add(branch);
            } while (Take(pattern, ref pos, '|'));
        }

        private static bool Take(string pattern, ref int pos, char c)
        {
            if (pos == pattern.Length || pattern[pos] != c) return false;
            pos++;
            return true;
        }

        private static Atom ReadAtom(string pattern, ref int pos)
        {
            int start = pos;
            char c = pattern[pos++];
            if (c == '.') return new Atom { Wildcard = true };
            if (c == '[')
            {
                while (pos < pattern.Length && pattern[pos] != ']')
                {
                    if (pattern[pos] == '[') throw new FormatException("Nested character classes are unsupported.");
                    if (pattern[pos++] == '\\' && pos < pattern.Length) pos++;
                }
                if (!Take(pattern, ref pos, ']')) throw new FormatException("Unclosed character class.");
            }
            else if (c == '\\')
            {
                if (pos == pattern.Length) throw new FormatException("Incomplete escape.");
                char escape = pattern[pos++];
                if (!char.IsLetterOrDigit(escape)) return new Atom { Literal = char.ToUpperInvariant(escape) };
                if ("dDsSwW".IndexOf(escape) < 0) throw new FormatException("Unsupported regex escape.");
            }
            else
            {
                if ("(){}*+?^]".IndexOf(c) >= 0)
                    throw new FormatException("Unsupported regex operator or misplaced quantifier.");
                return new Atom { Literal = char.ToUpperInvariant(c) };
            }

            var charClass = new Regex(pattern.Substring(start, pos - start), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var ascii = new bool[128];
            for (int i = 0; i < ascii.Length; i++) ascii[i] = charClass.IsMatch(((char)i).ToString());
            return new Atom { Class = charClass, Ascii = ascii };
        }

        internal bool Matches(string value)
        {
            var reached = new bool[value.Length + 1];
            foreach (Branch branch in branches)
                if (branch.Matches(value, reached)) return true;
            return false;
        }
    }
}
