namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Compares RESP3 wire text with a step's expectation: exactly, as a whole-text regular expression, or with
    /// every aggregate's elements (and every map's pairs) sorted so order does not matter.
    /// </summary>
    internal static class EngineWire
    {
        #region Public-Methods

        /// <summary>
        /// Null when the wire text meets the step's expectation, otherwise a description of the mismatch.
        /// </summary>
        /// <param name="step">Step.</param>
        /// <param name="actual">Actual RESP3 wire text.</param>
        /// <returns>Null or a message.</returns>
        internal static string? Mismatch(EngineStep step, string actual)
        {
            if (step.IsPattern)
            {
                if (Regex.IsMatch(actual, "\\A(?:" + step.Expected + ")\\z", RegexOptions.Singleline | RegexOptions.CultureInvariant)) return null;
                return "'" + step + "' expected to match /" + CommandReplyWire.Escape(step.Expected) + "/, got " + CommandReplyWire.Escape(actual);
            }
            string expected = step.Expected;
            string got = actual;
            if (step.Unordered)
            {
                expected = Canonical(expected);
                got = Canonical(actual);
            }
            if (String.Equals(expected, got, StringComparison.Ordinal)) return null;
            return "'" + step + "' expected " + CommandReplyWire.Escape(step.Expected) + ", got " + CommandReplyWire.Escape(actual) + (step.Unordered ? " (order ignored)" : "");
        }

        /// <summary>
        /// The wire text with every aggregate's elements sorted (maps by key-value pair), or the text unchanged
        /// when it does not parse as one complete RESP3 reply.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Canonical text.</returns>
        internal static string Canonical(string wire)
        {
            int pos = 0;
            try
            {
                string canonical = Node(wire, ref pos);
                return pos == wire.Length ? canonical : wire;
            }
            catch (FormatException)
            {
                return wire;
            }
            catch (ArgumentOutOfRangeException)
            {
                return wire;
            }
        }

        #endregion

        #region Private-Methods

        private static string Node(string wire, ref int pos)
        {
            int end = wire.IndexOf("\r\n", pos, StringComparison.Ordinal);
            if (end < 0) throw new FormatException("No line end");
            string line = wire.Substring(pos, end - pos);
            pos = end + 2;
            if (line.Length == 0) throw new FormatException("Empty line");
            char type = line[0];
            switch (type)
            {
                case '$':
                case '=':
                case '!':
                {
                    int length = Int32.Parse(line.Substring(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    if (length < 0) return line + "\r\n";
                    string payload = wire.Substring(pos, length + 2);
                    pos += length + 2;
                    return line + "\r\n" + payload;
                }
                case '*':
                case '~':
                case '>':
                {
                    int count = Int32.Parse(line.Substring(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    List<string> items = new List<string>();
                    for (int i = 0; i < count; i++) items.Add(Node(wire, ref pos));
                    return Join(line, items);
                }
                case '%':
                {
                    int count = Int32.Parse(line.Substring(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    List<string> pairs = new List<string>();
                    for (int i = 0; i < count; i++)
                    {
                        string key = Node(wire, ref pos);
                        string value = Node(wire, ref pos);
                        pairs.Add(key + value);
                    }
                    return Join(line, pairs);
                }
                default:
                    return line + "\r\n";
            }
        }

        private static string Join(string header, List<string> items)
        {
            items.Sort(StringComparer.Ordinal);
            StringBuilder sb = new StringBuilder();
            sb.Append(header).Append("\r\n");
            foreach (string item in items) sb.Append(item);
            return sb.ToString();
        }

        #endregion
    }
}
