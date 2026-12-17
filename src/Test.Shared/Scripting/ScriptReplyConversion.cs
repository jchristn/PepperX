namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using Test.Shared;

    /// <summary>
    /// What a direct reply looks like after a script returned it: command reply to Lua value, and Lua value to reply (the
    /// tables under "Conversions" in the plan). The script runs with <c>redis.setresp</c> set to the protocol of its client.
    /// </summary>
    internal static class ScriptReplyConversion
    {
        #region Internal-Methods

        /// <summary>
        /// Convert a direct reply.
        /// </summary>
        /// <param name="wire">The reply to the command sent directly, as raw text.</param>
        /// <param name="protocol">2 or 3, for both the client and <c>redis.setresp</c>.</param>
        /// <returns>The reply to <c>return redis.pcall(...)</c> with the same command, as raw text.</returns>
        internal static string Convert(string wire, int protocol)
        {
            StringBuilder text = new StringBuilder();
            Append(text, RespWireNode.Parse(wire), protocol);
            return text.ToString();
        }

        /// <summary>
        /// Put the fields of every map and the members of every set in one order. A script keeps them in a table, which has none.
        /// </summary>
        /// <param name="wire">A reply, as raw text.</param>
        /// <returns>The reply with sorted maps and sets.</returns>
        internal static string Sort(string wire)
        {
            return wire.Contains('%', StringComparison.Ordinal) || wire.Contains('~', StringComparison.Ordinal) ? Sort(RespWireNode.Parse(wire)) : wire;
        }

        #endregion

        #region Private-Methods

        private static string Sort(RespWireNode node)
        {
            if (!node.IsAggregate || node.Children.Count == 0) return node.Wire;
            int group = node.Type == '%' ? 2 : 1;
            List<string> items = new List<string>();
            for (int i = 0; i < node.Children.Count; i += group) items.Add(Sort(node.Children[i]) + (group == 2 ? Sort(node.Children[i + 1]) : String.Empty));
            if (node.Type == '%' || node.Type == '~') items.Sort(StringComparer.Ordinal);
            return node.Wire.Substring(0, node.Wire.IndexOf('\n', StringComparison.Ordinal) + 1) + String.Concat(items);
        }

        private static void Append(StringBuilder text, RespWireNode node, int protocol)
        {
            if (IsNull(node))
            {
                // Null becomes false or nil, and both are sent as null.
                text.Append(protocol == 3 ? "_\r\n" : "$-1\r\n");
                return;
            }
            switch (node.Type)
            {
                case ':':
                    // A Lua number holds 53 bits, and Redis runs on x86-64, where 2^63 becomes the smallest integer.
                    double number = Int64.Parse(node.Text, CultureInfo.InvariantCulture);
                    text.Append(':').Append((number >= 9223372036854775808.0 ? Int64.MinValue : (long)number).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    return;
                case '*':
                case '>':
                    // The table ends at the first nil. Under RESP2 a null is false, which is a value.
                    List<RespWireNode> items = new List<RespWireNode>();
                    foreach (RespWireNode child in node.Children)
                    {
                        if (protocol == 3 && IsNull(child)) break;
                        items.Add(child);
                    }
                    text.Append('*').Append(items.Count.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    foreach (RespWireNode child in items) Append(text, child, protocol);
                    return;
                case '~':
                    text.Append('~').Append(node.Children.Count.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    foreach (RespWireNode child in node.Children) Append(text, child, protocol);
                    return;
                case '%':
                    int pairs = 0;
                    StringBuilder body = new StringBuilder();
                    for (int i = 0; i + 1 < node.Children.Count; i += 2)
                    {
                        // A field set to nil does not exist.
                        if (IsNull(node.Children[i + 1])) continue;
                        pairs++;
                        Append(body, node.Children[i], protocol);
                        Append(body, node.Children[i + 1], protocol);
                    }
                    text.Append('%').Append(pairs.ToString(CultureInfo.InvariantCulture)).Append("\r\n").Append(body);
                    return;
                default:
                    text.Append(node.Wire);
                    return;
            }
        }

        private static bool IsNull(RespWireNode node)
        {
            return node.Type == '_' || node.Wire == "$-1\r\n" || node.Wire == "*-1\r\n";
        }

        #endregion
    }
}
