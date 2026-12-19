namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// A command's reply as a protocol-neutral tree. The engines produce it; the RESP writer frames it for RESP2
    /// or RESP3, and <see cref="CommandReplyJsonMapper"/> maps it to JSON for the command endpoints on REST,
    /// WebSockets, and MCP. Instances are immutable.
    /// </summary>
    public sealed class CommandReply
    {
        #region Public-Members

        /// <summary>Shared <c>+OK</c>.</summary>
        public static readonly CommandReply Ok = new CommandReply(CommandReplyKindEnum.SimpleString, Encoding.ASCII.GetBytes("OK"));

        /// <summary>Shared <c>+QUEUED</c>.</summary>
        public static readonly CommandReply Queued = new CommandReply(CommandReplyKindEnum.SimpleString, Encoding.ASCII.GetBytes("QUEUED"));

        /// <summary>Shared null (RESP2 null bulk string).</summary>
        public static readonly CommandReply Nil = new CommandReply(CommandReplyKindEnum.Null, null);

        /// <summary>Shared null array (RESP2 <c>*-1</c>; RESP3 <c>_</c>).</summary>
        public static readonly CommandReply NilArray = new CommandReply(CommandReplyKindEnum.Null, null) { NullIsArray = true };

        /// <summary>Shared empty array.</summary>
        public static readonly CommandReply EmptyArray = new CommandReply(CommandReplyKindEnum.Array, null) { Items = Array.Empty<CommandReply>() };

        /// <summary>Shared integer 0.</summary>
        public static readonly CommandReply Zero = Int(0);

        /// <summary>Shared integer 1.</summary>
        public static readonly CommandReply One = Int(1);

        /// <summary>Reply kind.</summary>
        public CommandReplyKindEnum Kind { get; }

        /// <summary>Bytes of a simple string, bulk string, error, big number, or verbatim string.</summary>
        public byte[]? Bytes { get; }

        /// <summary>Integer value.</summary>
        public long Integer { get; private set; }

        /// <summary>Double value.</summary>
        public double Double { get; private set; }

        /// <summary>Boolean value.</summary>
        public bool Boolean { get; private set; }

        /// <summary>Whether a null is an array null (RESP2 <c>*-1</c>) rather than a bulk null (<c>$-1</c>).</summary>
        public bool NullIsArray { get; private set; }

        /// <summary>Three-character format of a verbatim string (<c>txt</c> or <c>mkd</c>).</summary>
        public string? VerbatimFormat { get; private set; }

        /// <summary>Items of an array, set, or push.</summary>
        public IReadOnlyList<CommandReply>? Items { get; private set; }

        /// <summary>Entries of a map, in order.</summary>
        public IReadOnlyList<KeyValuePair<CommandReply, CommandReply>>? Entries { get; private set; }

        /// <summary>Whether this is an error reply.</summary>
        public bool IsError => Kind == CommandReplyKindEnum.Error;

        /// <summary>Whether this is a null reply.</summary>
        public bool IsNull => Kind == CommandReplyKindEnum.Null;

        #endregion

        #region Private-Members

        // A reply with its place in a list, and an array of bytes without its content.
        private const int _Size = 96;
        private const int _BytesSize = 32;
        private const int _SmallText = 4096;

        #endregion

        #region Constructors-and-Factories

        private CommandReply(CommandReplyKindEnum kind, byte[]? bytes)
        {
            CommandBudget.Count(_Size);
            Kind = kind;
            Bytes = bytes;
        }

        /// <summary>A simple string. It must not contain CR or LF.</summary>
        /// <param name="text">Text.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Simple(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (text.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new ArgumentException("A simple string cannot contain CR or LF.", nameof(text));
            return new CommandReply(CommandReplyKindEnum.SimpleString, TextBytes(text));
        }

        /// <summary>A bulk string.</summary>
        /// <param name="bytes">Bytes (not copied).</param>
        /// <returns>Reply.</returns>
        public static CommandReply Bulk(byte[] bytes)
        {
            return new CommandReply(CommandReplyKindEnum.BulkString, bytes ?? throw new ArgumentNullException(nameof(bytes)));
        }

        /// <summary>A bulk string from text or a key string: text becomes its UTF-8, and a key string's escaped
        /// bytes (<see cref="RedisKeyCodec"/>) become those bytes.</summary>
        /// <param name="text">Text or key string.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Bulk(string text)
        {
            return Bulk(TextBytes(text ?? throw new ArgumentNullException(nameof(text))));
        }

        /// <summary>A bulk string, or a bulk null when <paramref name="bytes"/> is null.</summary>
        /// <param name="bytes">Bytes or null.</param>
        /// <returns>Reply.</returns>
        public static CommandReply BulkOrNil(byte[]? bytes)
        {
            return bytes == null ? Nil : Bulk(bytes);
        }

        /// <summary>An error. The message starts with its code (<c>ERR</c>, <c>WRONGTYPE</c>, and so on) as Redis sends it.</summary>
        /// <param name="message">Message without the leading <c>-</c>.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Error(string message)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            string clean = message.Replace('\r', ' ').Replace('\n', ' ');
            return new CommandReply(CommandReplyKindEnum.Error, MessageBytes(clean));
        }

        /// <summary>
        /// The bytes of an error message. A key that is not valid UTF-8 appears in a message as codec escapes
        /// (U+DC80..U+DCFF); Redis writes the key's own bytes, so the escapes go back to those bytes.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <returns>Bytes.</returns>
        private static byte[] MessageBytes(string message)
        {
            if (message.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') < 0) return Encoding.UTF8.GetBytes(message);
            try
            {
                return RedisKeyCodec.Encode(message);
            }
            catch (ArgumentException)
            {
                return Encoding.UTF8.GetBytes(message);
            }
        }

        /// <summary>
        /// A reply whose value is bytes that the caller has already checked: a simple string or an error without CR or LF, a bulk
        /// string, or a big number. Scripts can put any bytes in them.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Reply.</returns>
        internal static CommandReply FromBytes(CommandReplyKindEnum kind, byte[] bytes)
        {
            return new CommandReply(kind, bytes ?? throw new ArgumentNullException(nameof(bytes)));
        }

        /// <summary>
        /// A verbatim string from bytes.
        /// </summary>
        /// <param name="format">Format, three characters.</param>
        /// <param name="bytes">Text.</param>
        /// <returns>Reply.</returns>
        internal static CommandReply VerbatimBytes(string format, byte[] bytes)
        {
            if (format == null || format.Length != 3) throw new ArgumentException("A verbatim format has three characters.", nameof(format));
            return new CommandReply(CommandReplyKindEnum.Verbatim, bytes ?? throw new ArgumentNullException(nameof(bytes))) { VerbatimFormat = format };
        }

        /// <summary>An integer.</summary>
        /// <param name="value">Value.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Int(long value)
        {
            return new CommandReply(CommandReplyKindEnum.Integer, null) { Integer = value };
        }

        /// <summary>A double.</summary>
        /// <param name="value">Value.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Dbl(double value)
        {
            return new CommandReply(CommandReplyKindEnum.Double, null) { Double = value };
        }

        /// <summary>A boolean.</summary>
        /// <param name="value">Value.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Bool(bool value)
        {
            return new CommandReply(CommandReplyKindEnum.Boolean, null) { Boolean = value };
        }

        /// <summary>An array.</summary>
        /// <param name="items">Items (not copied).</param>
        /// <returns>Reply.</returns>
        public static CommandReply Arr(IReadOnlyList<CommandReply> items)
        {
            return new CommandReply(CommandReplyKindEnum.Array, null) { Items = items ?? throw new ArgumentNullException(nameof(items)) };
        }

        /// <summary>An array.</summary>
        /// <param name="items">Items.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Arr(params CommandReply[] items)
        {
            return Arr((IReadOnlyList<CommandReply>)items);
        }

        /// <summary>A set.</summary>
        /// <param name="items">Items (not copied).</param>
        /// <returns>Reply.</returns>
        public static CommandReply SetOf(IReadOnlyList<CommandReply> items)
        {
            return new CommandReply(CommandReplyKindEnum.Set, null) { Items = items ?? throw new ArgumentNullException(nameof(items)) };
        }

        /// <summary>A push message.</summary>
        /// <param name="items">Items (not copied).</param>
        /// <returns>Reply.</returns>
        public static CommandReply PushOf(IReadOnlyList<CommandReply> items)
        {
            return new CommandReply(CommandReplyKindEnum.Push, null) { Items = items ?? throw new ArgumentNullException(nameof(items)) };
        }

        /// <summary>A map.</summary>
        /// <param name="entries">Entries in order (not copied).</param>
        /// <returns>Reply.</returns>
        public static CommandReply MapOf(IReadOnlyList<KeyValuePair<CommandReply, CommandReply>> entries)
        {
            return new CommandReply(CommandReplyKindEnum.Map, null) { Entries = entries ?? throw new ArgumentNullException(nameof(entries)) };
        }

        /// <summary>A big number.</summary>
        /// <param name="digits">Decimal digits, optionally signed.</param>
        /// <returns>Reply.</returns>
        public static CommandReply BigNumber(string digits)
        {
            return new CommandReply(CommandReplyKindEnum.BigNumber, Encoding.ASCII.GetBytes(digits ?? throw new ArgumentNullException(nameof(digits))));
        }

        /// <summary>A verbatim string.</summary>
        /// <param name="format">Three-character format, such as <c>txt</c>.</param>
        /// <param name="text">Text.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Verbatim(string format, string text)
        {
            if (format == null || format.Length != 3) throw new ArgumentException("A verbatim format has three characters.", nameof(format));
            return new CommandReply(CommandReplyKindEnum.Verbatim, TextBytes(text ?? throw new ArgumentNullException(nameof(text)))) { VerbatimFormat = format };
        }

        #endregion

        #region Private-Methods

        // Text (the common case, checked in one vectorized pass) keeps Encoding.UTF8's exact bytes; a key string
        // holding escaped bytes goes through the codec so a binary key replies with its own bytes (M24 R1).
        private static byte[] TextBytes(string text)
        {
            if (text.Length < _SmallText) CommandBudget.Count(_BytesSize + text.Length);
            else CommandBudget.Hold(_BytesSize + text.Length);
            if (text.AsSpan().IndexOfAnyInRange(RedisKeyCodec.EscapeFirst, RedisKeyCodec.EscapeLast) < 0) return Encoding.UTF8.GetBytes(text);
            return RedisKeyCodec.Encode(text);
        }

        #endregion

        #region Public-Methods

        /// <summary>The integer value.</summary>
        /// <returns>Integer.</returns>
        /// <exception cref="InvalidOperationException">Not an integer reply.</exception>
        public long AsInteger()
        {
            if (Kind == CommandReplyKindEnum.Integer) return Integer;
            if (Kind == CommandReplyKindEnum.Boolean) return Boolean ? 1 : 0;
            throw new InvalidOperationException("The reply is " + Kind + ", not an integer.");
        }

        /// <summary>The text of a string-like reply (UTF-8 decoded), or null for a null reply.</summary>
        /// <returns>Text or null.</returns>
        public string? AsString()
        {
            if (Kind == CommandReplyKindEnum.Null) return null;
            if (Bytes != null) return Encoding.UTF8.GetString(Bytes);
            if (Kind == CommandReplyKindEnum.Integer) return Integer.ToString(CultureInfo.InvariantCulture);
            if (Kind == CommandReplyKindEnum.Double) return RedisDouble.Format(Double);
            if (Kind == CommandReplyKindEnum.Boolean) return Boolean ? "1" : "0";
            throw new InvalidOperationException("The reply is " + Kind + ", not a string.");
        }

        /// <summary>A short, readable rendering for logs and test messages.</summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            switch (Kind)
            {
                case CommandReplyKindEnum.Error: return "(error) " + AsString();
                case CommandReplyKindEnum.Null: return "(nil)";
                case CommandReplyKindEnum.Integer: return "(integer) " + Integer.ToString(CultureInfo.InvariantCulture);
                case CommandReplyKindEnum.Double: return "(double) " + RedisDouble.Format(Double);
                case CommandReplyKindEnum.Boolean: return Boolean ? "(true)" : "(false)";
                case CommandReplyKindEnum.Array:
                case CommandReplyKindEnum.Set:
                case CommandReplyKindEnum.Push:
                    return "[" + String.Join(", ", ItemsText()) + "]";
                case CommandReplyKindEnum.Map:
                    List<string> parts = new List<string>();
                    foreach (KeyValuePair<CommandReply, CommandReply> e in Entries!) parts.Add(e.Key + ": " + e.Value);
                    return "{" + String.Join(", ", parts) + "}";
                default:
                    return "\"" + AsString() + "\"";
            }
        }

        #endregion

        #region Private-Methods

        private IEnumerable<string> ItemsText()
        {
            foreach (CommandReply r in Items!) yield return r.ToString();
        }

        #endregion
    }
}
