namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// RESP2 and RESP3 replies for the <c>JSON.*</c> commands. RedisJSON shapes several replies by protocol
    /// (<c>JSON.TYPE</c> and the number commands wrap or retype on RESP3, <c>FORMAT</c> is RESP3-only), so
    /// <see cref="JsonOperations"/> builds the reply with the connection's protocol and these methods pass it on;
    /// the value mappings both protocols share live here.
    /// </summary>
    public static class JsonReplies
    {
        #region Public-Methods

        /// <summary>
        /// The reply of a JSON command (built by the operation for the connection's protocol).
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Reply<TRequest>(TRequest request, JsonCommandResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return result.Reply;
        }

        /// <summary>
        /// A value as RESP3 (<c>FORMAT EXPAND</c> or <c>EXPAND1</c>): null, boolean, integer and double natively;
        /// with <c>EXPAND</c> also strings as bulk strings, arrays as arrays and objects as maps; with
        /// <c>EXPAND1</c> strings and containers as JSON text. Unsigned integers above the signed range are doubles,
        /// as in RedisJSON.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="format">Format.</param>
        /// <param name="options">Text formatting for <c>EXPAND1</c>.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ToResp3(JsonValue value, JsonReplyFormatEnum format, JsonFormatOptions options)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (options == null) throw new ArgumentNullException(nameof(options));
            switch (value.Kind)
            {
                case JsonValueKindEnum.Null: return CommandReply.Nil;
                case JsonValueKindEnum.Boolean: return CommandReply.Bool(value.Boolean);
                case JsonValueKindEnum.Integer: return CommandReply.Int(value.Integer);
                case JsonValueKindEnum.Unsigned: return CommandReply.Dbl(value.Unsigned);
                case JsonValueKindEnum.Double: return CommandReply.Dbl(value.Double);
            }
            if (format != JsonReplyFormatEnum.Expand) return CommandReply.Bulk(options.Serialize(value));
            if (value.Kind == JsonValueKindEnum.String) return CommandReply.Bulk(value.String);
            if (value.Kind == JsonValueKindEnum.Array)
            {
                List<CommandReply> items = new List<CommandReply>();
                for (int i = 0; i < value.Array.Count; i++) items.Add(ToResp3(value.Array[i], format, options));
                return CommandReply.Arr(items);
            }
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            for (int i = 0; i < value.Object.Count; i++)
            {
                entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(value.Object.KeyAt(i)), ToResp3(value.Object.ValueAt(i), format, options)));
            }
            return CommandReply.MapOf(entries);
        }

        /// <summary>
        /// A value as <c>JSON.RESP</c> sends it: null, <c>true</c>/<c>false</c> simple strings, integers, doubles,
        /// bulk strings, arrays led by a <c>[</c> simple string and objects as arrays led by <c>{</c> with key and
        /// value pairs.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Reply.</returns>
        public static CommandReply RespSerialize(JsonValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            switch (value.Kind)
            {
                case JsonValueKindEnum.Null: return CommandReply.Nil;
                case JsonValueKindEnum.Boolean: return CommandReply.Simple(value.Boolean ? "true" : "false");
                case JsonValueKindEnum.Integer: return CommandReply.Int(value.Integer);
                case JsonValueKindEnum.Unsigned: return CommandReply.Dbl(value.Unsigned);
                case JsonValueKindEnum.Double: return CommandReply.Dbl(value.Double);
                case JsonValueKindEnum.String: return CommandReply.Bulk(value.String);
            }
            List<CommandReply> items = new List<CommandReply>();
            if (value.Kind == JsonValueKindEnum.Array)
            {
                items.Add(CommandReply.Simple("["));
                for (int i = 0; i < value.Array.Count; i++) items.Add(RespSerialize(value.Array[i]));
                return CommandReply.Arr(items);
            }
            items.Add(CommandReply.Simple("{"));
            for (int i = 0; i < value.Object.Count; i++)
            {
                items.Add(CommandReply.Bulk(value.Object.KeyAt(i)));
                items.Add(RespSerialize(value.Object.ValueAt(i)));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// The <c>JSON.DEBUG HELP</c> reply.
        /// </summary>
        /// <returns>Reply.</returns>
        public static CommandReply DebugHelp()
        {
            return CommandReply.Arr(
                CommandReply.Bulk("MEMORY <key> [path] - reports memory usage"),
                CommandReply.Bulk("HELP                - this message"));
        }

        /// <summary>
        /// The <c>JSON.DEBUG DEFRAG_INFO</c> reply (PepperX does not defragment, so every counter is 0; the keys are
        /// in RedisJSON's order).
        /// </summary>
        /// <returns>Reply.</returns>
        public static CommandReply DefragInfo()
        {
            return CommandReply.MapOf(new List<KeyValuePair<CommandReply, CommandReply>>
            {
                new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("defrag_ended"), CommandReply.Zero),
                new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("defrag_started"), CommandReply.Zero),
                new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("keys_defrag"), CommandReply.Zero)
            });
        }

        #endregion
    }
}
