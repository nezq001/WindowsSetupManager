using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Wsm
{
    // Compare emitted journal shapes independent of reflection property order.
    // Scalar tokens remain exact, object keys are unique and case-sensitive,
    // and array order is preserved. The expected document is emitted by the
    // typed JavaScriptSerializer, so coercions cannot pass the comparison.
    internal static class StrictJournalJson
    {
        internal static bool Equivalent(string actual, string expected)
        {
            if (actual == null || expected == null || actual.Length > 65536 || expected.Length > 65536) return false;
            try { return Match(new Reader(actual).Document(), new Reader(expected).Document()); }
            catch (FormatException) { return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private static bool Match(object actual, object expected)
        {
            var token = actual as string;
            if (token != null) return String.Equals(token, expected as string, StringComparison.Ordinal);
            var map = actual as Dictionary<string, object>;
            if (map != null)
            {
                var other = expected as Dictionary<string, object>;
                if (other == null || map.Count != other.Count) return false;
                foreach (var field in map)
                {
                    object value;
                    if (!other.TryGetValue(field.Key, out value) || !Match(field.Value, value)) return false;
                }
                return true;
            }
            var array = actual as List<object>;
            var expectedArray = expected as List<object>;
            if (array == null || expectedArray == null || array.Count != expectedArray.Count) return false;
            for (int index = 0; index < array.Count; index++)
                if (!Match(array[index], expectedArray[index])) return false;
            return true;
        }

        private sealed class Reader
        {
            private readonly string text;
            private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
            private int position;

            internal Reader(string value) { text = value; }

            internal object Document()
            {
                var result = Value(0);
                Space();
                if (position != text.Length) throw new FormatException("Trailing journal data.");
                return result;
            }

            private void Space()
            {
                while (position < text.Length && (text[position] == ' ' || text[position] == '\t' || text[position] == '\r' || text[position] == '\n')) position++;
            }

            private bool Take(char value)
            {
                Space();
                if (position >= text.Length || text[position] != value) return false;
                position++;
                return true;
            }

            private string Quoted()
            {
                Space();
                int start = position;
                if (position >= text.Length || text[position++] != '"') throw new FormatException("Expected JSON string.");
                while (position < text.Length)
                {
                    char value = text[position++];
                    if (value == '"') return text.Substring(start, position - start);
                    if (value < ' ') throw new FormatException("Invalid string character.");
                    if (value == '\\')
                    {
                        if (position >= text.Length) break;
                        char escape = text[position++];
                        if (escape == 'u')
                        {
                            for (int character = 0; character < 4; character++)
                            {
                                if (position >= text.Length || !Uri.IsHexDigit(text[position++]))
                                    throw new FormatException("Invalid JSON Unicode escape.");
                            }
                        }
                        else if ("\"\\/bfnrt".IndexOf(escape) < 0) throw new FormatException("Invalid JSON escape.");
                    }
                }
                throw new FormatException("Unterminated JSON string.");
            }

            private object Value(int depth)
            {
                if (depth > 32) throw new FormatException("Journal nesting exceeds limit.");
                Space();
                if (position >= text.Length) throw new FormatException("Missing JSON value.");
                if (Take('{'))
                {
                    var map = new Dictionary<string, object>(StringComparer.Ordinal);
                    if (Take('}')) return map;
                    do
                    {
                        string key = serializer.Deserialize<string>(Quoted());
                        if (key == null || map.ContainsKey(key) || !Take(':')) throw new FormatException("Duplicate or malformed field.");
                        map.Add(key, Value(depth + 1));
                        if (Take('}')) return map;
                    } while (Take(','));
                    throw new FormatException("Invalid JSON object.");
                }
                if (Take('['))
                {
                    var list = new List<object>();
                    if (Take(']')) return list;
                    do
                    {
                        list.Add(Value(depth + 1));
                        if (Take(']')) return list;
                    } while (Take(','));
                    throw new FormatException("Invalid JSON array.");
                }
                if (text[position] == '"') return Quoted();
                int start = position;
                while (position < text.Length && ",]} \r\n\t".IndexOf(text[position]) < 0) position++;
                if (position == start) throw new FormatException("Missing JSON scalar.");
                return text.Substring(start, position - start);
            }
        }
    }
}
