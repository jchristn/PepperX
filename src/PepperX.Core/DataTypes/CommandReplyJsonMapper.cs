namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using System.Text.Unicode;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Maps a <see cref="CommandReply"/> to JSON for the command interface (REST <c>/command</c> and
    /// <c>/transaction</c>, WebSockets, and MCP). Simple and bulk strings become JSON strings, integers and
    /// doubles numbers (<c>inf</c>, <c>-inf</c>, and <c>nan</c> as strings), nulls <c>null</c>, arrays, sets,
    /// and pushes arrays, booleans booleans, and maps objects (or arrays of <c>[key, value]</c> pairs when a key
    /// is not a string or repeats). When any string in the reply is not valid UTF-8, every string is base64 and
    /// the response says <c>"ReplyEncoding": "Base64"</c>. A top-level error is a
    /// <see cref="CommandException"/> (HTTP 400, Redis message verbatim); an error nested in an array (a
    /// transaction's failed command) becomes <c>{ "Error": "..." }</c>.
    /// </summary>
    public static class CommandReplyJsonMapper
    {
        #region Private-Members

        private static readonly JsonWriterOptions _Options = new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Indented = false
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the command endpoint's response body: <c>{ "Reply": ... }</c>, plus
        /// <c>"ReplyEncoding": "Base64"</c> when needed.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>UTF-8 JSON.</returns>
        /// <exception cref="CommandException">The reply is an error.</exception>
        public static byte[] ToResponseJson(CommandReply reply)
        {
            if (reply == null) throw new ArgumentNullException(nameof(reply));
            if (reply.IsError) throw new CommandException(reply.AsString() ?? "ERR");
            bool base64 = NeedsBase64(reply);
            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms, _Options))
                {
                    w.WriteStartObject();
                    w.WritePropertyName("Reply");
                    WriteValue(w, reply, base64);
                    if (base64) w.WriteString("ReplyEncoding", "Base64");
                    w.WriteEndObject();
                }
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Build the transaction endpoint's response body: <c>{ "Executed": true, "Replies": [...] }</c>, or
        /// <c>{ "Executed": false, "Replies": null }</c> when a watched key changed.
        /// </summary>
        /// <param name="replies">Replies in command order, or null when the transaction did not run.</param>
        /// <returns>UTF-8 JSON.</returns>
        public static byte[] ToTransactionJson(IReadOnlyList<CommandReply>? replies)
        {
            bool base64 = false;
            if (replies != null)
            {
                foreach (CommandReply r in replies) base64 |= NeedsBase64(r);
            }
            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms, _Options))
                {
                    w.WriteStartObject();
                    w.WriteBoolean("Executed", replies != null);
                    if (replies == null)
                    {
                        w.WriteNull("Replies");
                    }
                    else
                    {
                        w.WriteStartArray("Replies");
                        foreach (CommandReply r in replies) WriteValue(w, r, base64);
                        w.WriteEndArray();
                    }
                    if (base64) w.WriteString("ReplyEncoding", "Base64");
                    w.WriteEndObject();
                }
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Whether any string in the reply is not valid UTF-8.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>True when the reply needs base64.</returns>
        public static bool NeedsBase64(CommandReply reply)
        {
            switch (reply.Kind)
            {
                case CommandReplyKindEnum.SimpleString:
                case CommandReplyKindEnum.BulkString:
                case CommandReplyKindEnum.Verbatim:
                    return !Utf8.IsValid(reply.Bytes);
                case CommandReplyKindEnum.Array:
                case CommandReplyKindEnum.Set:
                case CommandReplyKindEnum.Push:
                    foreach (CommandReply r in reply.Items!)
                    {
                        if (NeedsBase64(r)) return true;
                    }
                    return false;
                case CommandReplyKindEnum.Map:
                    foreach (KeyValuePair<CommandReply, CommandReply> e in reply.Entries!)
                    {
                        if (NeedsBase64(e.Key) || NeedsBase64(e.Value)) return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Write one reply value.
        /// </summary>
        /// <param name="w">Writer.</param>
        /// <param name="reply">Reply.</param>
        /// <param name="base64">Whether strings are base64.</param>
        public static void WriteValue(Utf8JsonWriter w, CommandReply reply, bool base64)
        {
            switch (reply.Kind)
            {
                case CommandReplyKindEnum.SimpleString:
                case CommandReplyKindEnum.BulkString:
                case CommandReplyKindEnum.Verbatim:
                    w.WriteStringValue(StringText(reply.Bytes!, base64));
                    break;
                case CommandReplyKindEnum.BigNumber:
                    w.WriteStringValue(Encoding.ASCII.GetString(reply.Bytes!));
                    break;
                case CommandReplyKindEnum.Error:
                    w.WriteStartObject();
                    w.WriteString("Error", Encoding.UTF8.GetString(reply.Bytes!));
                    w.WriteEndObject();
                    break;
                case CommandReplyKindEnum.Integer:
                    w.WriteNumberValue(reply.Integer);
                    break;
                case CommandReplyKindEnum.Double:
                    double d = reply.Double;
                    if (Double.IsPositiveInfinity(d)) w.WriteStringValue("inf");
                    else if (Double.IsNegativeInfinity(d)) w.WriteStringValue("-inf");
                    else if (Double.IsNaN(d)) w.WriteStringValue("nan");
                    else w.WriteRawValue(Envelopes.ValueEnvelopeWriter.ScoreText(d), skipInputValidation: true);
                    break;
                case CommandReplyKindEnum.Null:
                    w.WriteNullValue();
                    break;
                case CommandReplyKindEnum.Boolean:
                    w.WriteBooleanValue(reply.Boolean);
                    break;
                case CommandReplyKindEnum.Array:
                case CommandReplyKindEnum.Set:
                case CommandReplyKindEnum.Push:
                    w.WriteStartArray();
                    foreach (CommandReply r in reply.Items!) WriteValue(w, r, base64);
                    w.WriteEndArray();
                    break;
                case CommandReplyKindEnum.Map:
                    WriteMap(w, reply, base64);
                    break;
                default:
                    throw new NotSupportedException("Unknown reply kind " + reply.Kind + ".");
            }
        }

        #endregion

        #region Private-Methods

        private static void WriteMap(Utf8JsonWriter w, CommandReply reply, bool base64)
        {
            bool asObject = true;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<CommandReply, CommandReply> e in reply.Entries!)
            {
                CommandReplyKindEnum k = e.Key.Kind;
                if ((k != CommandReplyKindEnum.SimpleString && k != CommandReplyKindEnum.BulkString && k != CommandReplyKindEnum.Verbatim)
                    || !seen.Add(StringText(e.Key.Bytes!, base64)))
                {
                    asObject = false;
                    break;
                }
            }

            if (asObject)
            {
                w.WriteStartObject();
                foreach (KeyValuePair<CommandReply, CommandReply> e in reply.Entries!)
                {
                    w.WritePropertyName(StringText(e.Key.Bytes!, base64));
                    WriteValue(w, e.Value, base64);
                }
                w.WriteEndObject();
                return;
            }

            w.WriteStartArray();
            foreach (KeyValuePair<CommandReply, CommandReply> e in reply.Entries!)
            {
                w.WriteStartArray();
                WriteValue(w, e.Key, base64);
                WriteValue(w, e.Value, base64);
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }

        private static string StringText(byte[] bytes, bool base64)
        {
            return base64 ? Convert.ToBase64String(bytes) : Encoding.UTF8.GetString(bytes);
        }

        #endregion
    }
}
