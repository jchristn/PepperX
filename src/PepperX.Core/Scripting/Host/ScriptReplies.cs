namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Internal;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Converts command replies to Lua values and Lua values to replies, as Redis does. Both directions copy every string.
    /// </summary>
    internal static class ScriptReplies
    {
        #region Internal-Members

        /// <summary>What Redis puts in place of a table that is nested too deeply.</summary>
        internal const string TooDeep = "ERR reached lua stack limit";

        #endregion

        #region Private-Members

        // A reply object and its places in a list that grows by doubling. A list with its array. An array of bytes without them.
        private const int _ReplySize = 112;
        private const int _ListSize = 64;
        private const int _BytesSize = 32;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Convert the reply of a command for a script.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="resp3">Whether the script chose RESP3 with <c>redis.setresp(3)</c>.</param>
        /// <param name="budget">Pays for the values.</param>
        /// <returns>Lua value.</returns>
        internal static LuaValue ToLua(CommandReply reply, bool resp3, LuaBudget budget)
        {
            budget.Spend(1);
            switch (RespReplyShape.WireKind(reply, resp3))
            {
                case CommandReplyKindEnum.Integer:
                    return (double)reply.AsInteger();
                case CommandReplyKindEnum.BulkString:
                    return Text(RespReplyShape.Text(reply), budget);
                case CommandReplyKindEnum.SimpleString:
                    return Single("ok", Text(reply.Bytes!, budget), budget);
                case CommandReplyKindEnum.Error:
                    return Single("err", Text(reply.Bytes!, budget), budget);
                case CommandReplyKindEnum.Null:
                    return resp3 ? LuaValue.Nil : false;
                case CommandReplyKindEnum.Boolean:
                    return reply.Boolean;
                case CommandReplyKindEnum.Double:
                    return Single("double", reply.Double, budget);
                case CommandReplyKindEnum.BigNumber:
                    return Single("big_number", Text(reply.Bytes!, budget), budget);
                case CommandReplyKindEnum.Verbatim:
                    LuaTable verbatim = new LuaTable(0, 2, budget);
                    verbatim["string"] = Text(reply.Bytes!, budget);
                    verbatim["format"] = reply.VerbatimFormat!;
                    return Single("verbatim_string", verbatim, budget);
                case CommandReplyKindEnum.Map:
                    LuaTable map = new LuaTable(0, reply.Entries!.Count, budget);
                    foreach (KeyValuePair<CommandReply, CommandReply> entry in reply.Entries!) Set(map, ToLua(entry.Key, resp3, budget), ToLua(entry.Value, resp3, budget));
                    return Single("map", map, budget);
                case CommandReplyKindEnum.Set:
                    LuaTable set = new LuaTable(0, reply.Items!.Count, budget);
                    foreach (CommandReply member in reply.Items!) Set(set, ToLua(member, resp3, budget), true);
                    return Single("set", set, budget);
                case CommandReplyKindEnum.Array when reply.Kind == CommandReplyKindEnum.Map:
                    LuaTable pairs = new LuaTable(reply.Entries!.Count * 2, 0, budget);
                    int position = 1;
                    foreach (KeyValuePair<CommandReply, CommandReply> entry in reply.Entries!)
                    {
                        pairs[position++] = ToLua(entry.Key, resp3, budget);
                        pairs[position++] = ToLua(entry.Value, resp3, budget);
                    }
                    return pairs;
                default:
                    return Array(reply.Items!, resp3, budget);
            }
        }

        /// <summary>
        /// Convert what a script returned to the reply for its client. Only values of the table itself count, not what its
        /// metatable gives.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="resp3">Whether the script chose RESP3. A boolean is then a boolean instead of 1 or null.</param>
        /// <param name="maxDepth">Deepest nesting of tables.</param>
        /// <param name="budget">Pays for the reply.</param>
        /// <returns>Reply.</returns>
        internal static CommandReply ToReply(LuaValue value, bool resp3, int maxDepth, LuaBudget budget)
        {
            budget.Spend(1);
            budget.Hold(_ReplySize);
            switch (value.Type)
            {
                case LuaValueType.String:
                    return CommandReply.Bulk(Bytes(value, budget));
                case LuaValueType.Number:
                    return CommandReply.Int(LuaNumber.ToInt64(value.Read<double>()));
                case LuaValueType.Boolean:
                    if (resp3) return CommandReply.Bool(value.Read<bool>());
                    return value.Read<bool>() ? CommandReply.One : CommandReply.Nil;
                case LuaValueType.Table:
                    if (maxDepth < 1) return CommandReply.Error(TooDeep);
                    budget.Hold(_ListSize);
                    return Table(value.Read<LuaTable>(), resp3, maxDepth - 1, budget);
                default:
                    return CommandReply.Nil;
            }
        }

        /// <summary>
        /// Encode an argument of <c>redis.call</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="bytes">The argument.</param>
        /// <returns>False when the value is neither a string nor a number.</returns>
        internal static bool TryEncode(LuaValue value, out byte[] bytes)
        {
            if (value.TryReadString(out string text))
            {
                bytes = Encoding.Latin1.GetBytes(text);
                return true;
            }
            if (value.Type == LuaValueType.Number)
            {
                double number = value.Read<double>();
                // Redis sends whole numbers as integers, which have no negative zero.
                string digits = number == 0 ? "0" : RedisDouble.Format(number);
                if (Double.IsNaN(number) && LuaNumber.IsNegativeNaN(number)) digits = "-nan";
                bytes = Encoding.ASCII.GetBytes(digits);
                return true;
            }
            bytes = System.Array.Empty<byte>();
            return false;
        }

        /// <summary>
        /// A table with one field, such as <c>{err = 'text'}</c>.
        /// </summary>
        /// <param name="name">Field.</param>
        /// <param name="value">Value.</param>
        /// <param name="budget">Pays for the table.</param>
        /// <returns>Table.</returns>
        internal static LuaTable Single(string name, LuaValue value, LuaBudget budget)
        {
            LuaTable table = new LuaTable(0, 1, budget);
            table[name] = value;
            return table;
        }

        /// <summary>
        /// The part of a text before its first NUL. Redis shows no more of an error or a status.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>The part.</returns>
        internal static string UntilNul(string text)
        {
            int end = text.IndexOf('\0');
            return end < 0 ? text : text.Substring(0, end);
        }

        /// <summary>
        /// The text of an error object: up to a NUL, and without line ends at the end.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>The text that counts.</returns>
        internal static string ErrorText(string text)
        {
            return UntilNul(text).TrimEnd('\r', '\n');
        }

        /// <summary>
        /// Encode a text for one line of a reply: a line end becomes a space.
        /// </summary>
        /// <param name="text">Text, one character for each byte.</param>
        /// <returns>Bytes.</returns>
        internal static byte[] Line(string text)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(text);
            foreach (ref byte b in bytes.AsSpan())
            {
                if (b == (byte)'\r' || b == (byte)'\n') b = (byte)' ';
            }
            return bytes;
        }

        #endregion

        #region Private-Methods

        private static LuaValue Text(byte[] bytes, LuaBudget budget)
        {
            budget.ChargeString(bytes.Length);
            return Encoding.Latin1.GetString(bytes);
        }

        private static LuaTable Array(IReadOnlyList<CommandReply> items, bool resp3, LuaBudget budget)
        {
            bool complete = true;
            if (resp3)
            {
                foreach (CommandReply item in items)
                {
                    if (item.Kind == CommandReplyKindEnum.Null) complete = false;
                }
            }
            // Redis adds the items one at a time, so the length of a table that lacks some depends on how it grew.
            LuaTable table = new LuaTable(complete ? items.Count : 0, 0, budget);
            for (int i = 0; i < items.Count; i++)
            {
                LuaValue value = ToLua(items[i], resp3, budget);
                if (value.Type != LuaValueType.Nil) table[i + 1] = value;
            }
            return table;
        }

        private static void Set(LuaTable table, LuaValue key, LuaValue value)
        {
            if (key.Type != LuaValueType.Nil) table[key] = value;
        }

        private static CommandReply Table(LuaTable table, bool resp3, int maxDepth, LuaBudget budget)
        {
            LuaValue value;
            if (table.TryGetValue("err", out value) && value.Type == LuaValueType.String) return CommandReply.FromBytes(CommandReplyKindEnum.Error, HeldLine(ErrorText(value.Read<string>()), budget));
            if (table.TryGetValue("ok", out value) && value.Type == LuaValueType.String) return CommandReply.FromBytes(CommandReplyKindEnum.SimpleString, HeldLine(UntilNul(value.Read<string>()), budget));
            if (table.TryGetValue("double", out value) && value.Type == LuaValueType.Number) return CommandReply.Dbl(value.Read<double>());

            if (table.TryGetValue("big_number", out value) && value.Type == LuaValueType.String) return CommandReply.FromBytes(CommandReplyKindEnum.BigNumber, HeldLine(value.Read<string>(), budget));

            if (table.TryGetValue("verbatim_string", out value) && value.TryRead(out LuaTable verbatim)
                && verbatim.TryGetValue("string", out LuaValue text) && text.Type == LuaValueType.String
                && verbatim.TryGetValue("format", out LuaValue format) && format.Type == LuaValueType.String)
            {
                return CommandReply.VerbatimBytes(format.Read<string>().PadRight(3).Substring(0, 3), Bytes(text, budget));
            }

            if (table.TryGetValue("map", out value) && value.TryRead(out LuaTable map))
            {
                List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
                foreach (KeyValuePair<LuaValue, LuaValue> pair in map)
                {
                    if (pair.Value.Type == LuaValueType.Nil) continue;
                    CommandReply key = ToReply(pair.Key, resp3, maxDepth, budget);
                    entries.Add(new KeyValuePair<CommandReply, CommandReply>(key, ToReply(pair.Value, resp3, maxDepth, budget)));
                }
                return CommandReply.MapOf(entries);
            }

            if (table.TryGetValue("set", out value) && value.TryRead(out LuaTable set))
            {
                List<CommandReply> members = new List<CommandReply>();
                foreach (KeyValuePair<LuaValue, LuaValue> pair in set)
                {
                    if (pair.Value.Type != LuaValueType.Nil) members.Add(ToReply(pair.Key, resp3, maxDepth, budget));
                }
                return CommandReply.SetOf(members);
            }

            List<CommandReply> items = new List<CommandReply>();
            for (int i = 1; table.TryGetValue(i, out value) && value.Type != LuaValueType.Nil; i++) items.Add(ToReply(value, resp3, maxDepth, budget));
            return CommandReply.Arr(items);
        }

        private static byte[] Bytes(LuaValue value, LuaBudget budget)
        {
            // A table can hold the same long string many times, and each time is a copy in the reply.
            string text = value.Read<string>();
            budget.Hold(_BytesSize + text.Length);
            return Encoding.Latin1.GetBytes(text);
        }

        private static byte[] HeldLine(string text, LuaBudget budget)
        {
            budget.Hold(_BytesSize + text.Length);
            return Line(text);
        }

        #endregion
    }
}
