using System;
using System.Collections.Generic;
using System.Text;

namespace GbtTemplates
{
    /// <summary>
    /// CAD-free auto-increment engine for symbol attribute values (V14). Only whole-string ASCII patterns
    /// are recognised: digits ("009"), upper/lower letters (bijective base-26, "Z" -> "AA") and
    /// letter prefix + optional '-' + digits ("PI-009"). Everything else is left untouched.
    /// </summary>
    public static class GbtSequence
    {
        public static bool TryIncrement(string value, out string next)
        {
            next = value;
            if (string.IsNullOrEmpty(value)) return false;

            if (All(value, 0, '0', '9')) { next = IncrementDigits(value); return true; }
            if (All(value, 0, 'A', 'Z')) { next = IncrementLetters(value, 'A', 'Z'); return true; }
            if (All(value, 0, 'a', 'z')) { next = IncrementLetters(value, 'a', 'z'); return true; }

            int i = 0;
            while (i < value.Length && IsAsciiLetter(value[i])) i++;
            if (i == 0 || i == value.Length) return false;
            if (value[i] == '-') i++;
            int digitStart = i;
            if (digitStart == value.Length || !All(value, digitStart, '0', '9')) return false;

            next = value.Substring(0, digitStart) + IncrementDigits(value.Substring(digitStart));
            return true;
        }

        /// <summary>
        /// Fresh tag -> value map holding exactly the definition's attributes. A missing or null override
        /// falls back to DefaultValue; an explicit "" is preserved. Unknown override keys are ignored.
        /// </summary>
        public static Dictionary<string, string> CreateValues(GbtSymbolDefinition definition,
            IReadOnlyDictionary<string, string> overrides = null)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (GbtSymbolAttribute attr in definition.Attributes)
            {
                string value;
                if (overrides == null || !overrides.TryGetValue(attr.Tag, out value) || value == null)
                    value = attr.DefaultValue;
                result[attr.Tag] = value;
            }
            return result;
        }

        /// <summary>Values for the next insertion: incrementable attributes advance when their pattern allows it.</summary>
        public static Dictionary<string, string> NextValues(GbtSymbolDefinition definition,
            IReadOnlyDictionary<string, string> current)
        {
            Dictionary<string, string> result = CreateValues(definition, current);
            foreach (GbtSymbolAttribute attr in definition.Attributes)
            {
                string next;
                if (attr.Incrementable && TryIncrement(result[attr.Tag], out next))
                    result[attr.Tag] = next;
            }
            return result;
        }

        /// <summary>True when at least one incrementable value would change; summary like "DETAIL_NO: 1 → 2".</summary>
        public static bool CanIncrementAny(GbtSymbolDefinition definition, IReadOnlyDictionary<string, string> current,
            out string previewSummary)
        {
            Dictionary<string, string> before = CreateValues(definition, current);
            Dictionary<string, string> after = NextValues(definition, current);
            var sb = new StringBuilder();
            foreach (GbtSymbolAttribute attr in definition.Attributes)
            {
                if (string.Equals(before[attr.Tag], after[attr.Tag], StringComparison.Ordinal)) continue;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(attr.Tag).Append(": ").Append(before[attr.Tag]).Append(" → ").Append(after[attr.Tag]);
            }
            previewSummary = sb.ToString();
            return sb.Length > 0;
        }

        private static bool All(string s, int start, char lo, char hi)
        {
            for (int i = start; i < s.Length; i++)
                if (s[i] < lo || s[i] > hi) return false;
            return start < s.Length;
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        /// <summary>Arbitrary-length decimal +1 keeping zero-padding width ("009" -> "010", "999" -> "1000").</summary>
        private static string IncrementDigits(string digits)
        {
            char[] c = digits.ToCharArray();
            for (int i = c.Length - 1; i >= 0; i--)
            {
                if (c[i] < '9') { c[i]++; return new string(c); }
                c[i] = '0';
            }
            return "1" + new string(c);
        }

        /// <summary>Bijective base-26 +1 (Excel columns): "Z" -> "AA", "AZ" -> "BA", "ZZ" -> "AAA".</summary>
        private static string IncrementLetters(string letters, char first, char last)
        {
            char[] c = letters.ToCharArray();
            for (int i = c.Length - 1; i >= 0; i--)
            {
                if (c[i] < last) { c[i]++; return new string(c); }
                c[i] = first;
            }
            return first + new string(c);
        }
    }
}
