namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;

    /// <summary>
    /// A typed reply from the command interface. Redis replies map to JSON: strings to strings (base64 when the
    /// reply carries binary data, with <see cref="ReplyEncoding"/> <c>Base64</c>), integers and doubles to numbers
    /// (infinities and NaN to the strings <c>inf</c>, <c>-inf</c>, <c>nan</c>), nil to null, arrays and sets to
    /// arrays, maps to objects (or arrays of pairs when keys are not strings), and booleans to booleans. Inside a
    /// transaction, a command's runtime error is an item of the form <c>{ "Error": "..." }</c>
    /// (<see cref="IsError"/>).
    /// </summary>
    public class CommandReply
    {
        #region Public-Members

        /// <summary>The reply as raw JSON.</summary>
        public JsonElement Raw
        {
            get
            {
                return _Raw;
            }
        }

        /// <summary><c>Base64</c> when every string in the reply is base64 of binary data; otherwise null.</summary>
        public string? ReplyEncoding
        {
            get
            {
                return _ReplyEncoding;
            }
        }

        /// <summary>Whether the reply is nil.</summary>
        public bool IsNull
        {
            get
            {
                return _Raw.ValueKind == JsonValueKind.Null || _Raw.ValueKind == JsonValueKind.Undefined;
            }
        }

        /// <summary>Whether the reply is an in-place error item from a transaction.</summary>
        public bool IsError
        {
            get
            {
                return _Raw.ValueKind == JsonValueKind.Object
                    && _Raw.TryGetProperty("Error", out JsonElement error)
                    && error.ValueKind == JsonValueKind.String
                    && CountProperties(_Raw) == 1;
            }
        }

        /// <summary>The Redis error text when <see cref="IsError"/>; otherwise null.</summary>
        public string? ErrorMessage
        {
            get
            {
                return IsError ? _Raw.GetProperty("Error").GetString() : null;
            }
        }

        /// <summary>The JSON kind of the reply.</summary>
        public JsonValueKind ValueKind
        {
            get
            {
                return _Raw.ValueKind;
            }
        }

        #endregion

        #region Private-Members

        private readonly JsonElement _Raw;
        private readonly string? _ReplyEncoding;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Wrap a reply value.
        /// </summary>
        /// <param name="raw">The reply JSON value.</param>
        /// <param name="replyEncoding"><c>Base64</c> when strings in the reply are base64; otherwise null.</param>
        public CommandReply(JsonElement raw, string? replyEncoding = null)
        {
            _Raw = raw.ValueKind == JsonValueKind.Undefined ? raw : raw.Clone();
            _ReplyEncoding = String.IsNullOrEmpty(replyEncoding) ? null : replyEncoding;
        }

        /// <summary>
        /// Parse a command response body, <c>{ "Reply": ..., "ReplyEncoding": ... }</c>.
        /// </summary>
        /// <param name="body">The response body.</param>
        /// <returns>The reply.</returns>
        public static CommandReply FromResponse(JsonElement body)
        {
            string? encoding = null;
            JsonElement reply = default;
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("ReplyEncoding", out JsonElement enc) && enc.ValueKind == JsonValueKind.String) encoding = enc.GetString();
                if (!body.TryGetProperty("Reply", out reply)) reply = default;
            }
            return new CommandReply(reply.ValueKind == JsonValueKind.Undefined ? NullElement() : reply, encoding);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The reply as an integer. Accepts a JSON number or a numeric string, as some commands reply with text.
        /// </summary>
        /// <returns>The integer.</returns>
        /// <exception cref="InvalidOperationException">The reply is nil or not an integer.</exception>
        public long AsInteger()
        {
            if (_Raw.ValueKind == JsonValueKind.Number && _Raw.TryGetInt64(out long value)) return value;
            if (_Raw.ValueKind == JsonValueKind.True) return 1;
            if (_Raw.ValueKind == JsonValueKind.False) return 0;
            string? text = _Raw.ValueKind == JsonValueKind.String ? AsString() : null;
            if (text != null && Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) return parsed;
            throw new InvalidOperationException("The reply is not an integer: " + Describe());
        }

        /// <summary>
        /// The reply as an integer, or null when the reply is nil.
        /// </summary>
        /// <returns>The integer, or null.</returns>
        public long? AsNullableInteger()
        {
            return IsNull ? null : AsInteger();
        }

        /// <summary>
        /// The reply as a double. Accepts a JSON number, the strings <c>inf</c>, <c>-inf</c>, and <c>nan</c>, or a
        /// numeric string.
        /// </summary>
        /// <returns>The double.</returns>
        /// <exception cref="InvalidOperationException">The reply is nil or not a number.</exception>
        public double AsDouble()
        {
            if (_Raw.ValueKind == JsonValueKind.Number) return _Raw.GetDouble();
            string? text = _Raw.ValueKind == JsonValueKind.String ? AsString() : null;
            if (text != null)
            {
                double? parsed = ParseDouble(text);
                if (parsed.HasValue) return parsed.Value;
            }
            throw new InvalidOperationException("The reply is not a number: " + Describe());
        }

        /// <summary>
        /// The reply as a double, or null when the reply is nil.
        /// </summary>
        /// <returns>The double, or null.</returns>
        public double? AsNullableDouble()
        {
            return IsNull ? null : AsDouble();
        }

        /// <summary>
        /// The reply as text: a string (decoded from base64 to UTF-8 when <see cref="ReplyEncoding"/> is
        /// <c>Base64</c>), a number or boolean rendered as text, or null for nil.
        /// </summary>
        /// <returns>The text, or null.</returns>
        /// <exception cref="InvalidOperationException">The reply is an array or map.</exception>
        public string? AsString()
        {
            switch (_Raw.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    return null;
                case JsonValueKind.String:
                    string text = _Raw.GetString() ?? String.Empty;
                    return IsBase64 ? Encoding.UTF8.GetString(Convert.FromBase64String(text)) : text;
                case JsonValueKind.Number:
                    return _Raw.GetRawText();
                case JsonValueKind.True:
                    return "true";
                case JsonValueKind.False:
                    return "false";
                default:
                    throw new InvalidOperationException("The reply is not a string: " + Describe());
            }
        }

        /// <summary>
        /// The reply as bytes: a string decoded from base64 when <see cref="ReplyEncoding"/> is <c>Base64</c>,
        /// otherwise its UTF-8 bytes; null for nil.
        /// </summary>
        /// <returns>The bytes, or null.</returns>
        public byte[]? AsBytes()
        {
            if (IsNull) return null;
            if (_Raw.ValueKind == JsonValueKind.String && IsBase64) return Convert.FromBase64String(_Raw.GetString() ?? String.Empty);
            string? text = AsString();
            return text == null ? null : Encoding.UTF8.GetBytes(text);
        }

        /// <summary>
        /// The reply as a list of byte strings, for replies that hold keys (<c>KEYS</c>, the key list of
        /// <c>SCAN</c>, <c>FT.SEARCH</c> document ids): exact bytes when <see cref="ReplyEncoding"/> is
        /// <c>Base64</c>, which the server uses whenever a key is not valid UTF-8. Nil items stay null.
        /// </summary>
        /// <returns>The items.</returns>
        /// <exception cref="InvalidOperationException">The reply is not an array.</exception>
        public List<byte[]?> AsBytesList()
        {
            List<byte[]?> items = new List<byte[]?>();
            foreach (CommandReply item in AsArray()) items.Add(item.AsBytes());
            return items;
        }

        /// <summary>
        /// The reply as a boolean. Accepts a JSON boolean or the integers 0 and 1.
        /// </summary>
        /// <returns>The boolean.</returns>
        /// <exception cref="InvalidOperationException">The reply is not a boolean or integer.</exception>
        public bool AsBoolean()
        {
            if (_Raw.ValueKind == JsonValueKind.True) return true;
            if (_Raw.ValueKind == JsonValueKind.False) return false;
            if (_Raw.ValueKind == JsonValueKind.Number && _Raw.TryGetInt64(out long value)) return value != 0;
            throw new InvalidOperationException("The reply is not a boolean: " + Describe());
        }

        /// <summary>
        /// The reply as a list of replies (an array or set); empty for nil.
        /// </summary>
        /// <returns>The items.</returns>
        /// <exception cref="InvalidOperationException">The reply is not an array.</exception>
        public List<CommandReply> AsArray()
        {
            List<CommandReply> items = new List<CommandReply>();
            if (IsNull) return items;
            if (_Raw.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("The reply is not an array: " + Describe());
            foreach (JsonElement item in _Raw.EnumerateArray()) items.Add(new CommandReply(item, _ReplyEncoding));
            return items;
        }

        /// <summary>
        /// The reply as a map from text keys to replies. Accepts a JSON object, an array of two-item pairs, or a
        /// flat array of alternating keys and values (the RESP2 shape); empty for nil.
        /// </summary>
        /// <returns>The map, in reply order.</returns>
        /// <exception cref="InvalidOperationException">The reply cannot be read as a map.</exception>
        public Dictionary<string, CommandReply> AsMap()
        {
            Dictionary<string, CommandReply> map = new Dictionary<string, CommandReply>(StringComparer.Ordinal);
            if (IsNull) return map;

            if (_Raw.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in _Raw.EnumerateObject())
                {
                    string key = IsBase64 ? Encoding.UTF8.GetString(Convert.FromBase64String(property.Name)) : property.Name;
                    map[key] = new CommandReply(property.Value, _ReplyEncoding);
                }
                return map;
            }

            if (_Raw.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("The reply is not a map: " + Describe());

            List<CommandReply> items = AsArray();
            bool pairs = items.Count > 0;
            foreach (CommandReply item in items)
            {
                if (item.ValueKind != JsonValueKind.Array || item.Raw.GetArrayLength() != 2)
                {
                    pairs = false;
                    break;
                }
            }

            if (pairs)
            {
                foreach (CommandReply item in items)
                {
                    List<CommandReply> pair = item.AsArray();
                    map[pair[0].AsString() ?? String.Empty] = pair[1];
                }
                return map;
            }

            if (items.Count % 2 != 0) throw new InvalidOperationException("The reply is not a map: " + Describe());
            for (int i = 0; i < items.Count; i += 2) map[items[i].AsString() ?? String.Empty] = items[i + 1];
            return map;
        }

        /// <summary>
        /// Deserialize the reply into a type.
        /// </summary>
        /// <typeparam name="T">Target type.</typeparam>
        /// <returns>The value.</returns>
        public T? As<T>()
        {
            return JsonSerializer.Deserialize<T>(_Raw.GetRawText(), SdkJson.Options);
        }

        /// <summary>
        /// The reply as raw JSON text.
        /// </summary>
        /// <returns>JSON text.</returns>
        public override string ToString()
        {
            return Describe();
        }

        #endregion

        #region Internal-Methods

        internal static double? ParseDouble(string text)
        {
            if (String.Equals(text, "inf", StringComparison.OrdinalIgnoreCase) || String.Equals(text, "+inf", StringComparison.OrdinalIgnoreCase)) return Double.PositiveInfinity;
            if (String.Equals(text, "-inf", StringComparison.OrdinalIgnoreCase)) return Double.NegativeInfinity;
            if (String.Equals(text, "nan", StringComparison.OrdinalIgnoreCase)) return Double.NaN;
            if (Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return value;
            return null;
        }

        internal static JsonElement NullElement()
        {
            using (JsonDocument doc = JsonDocument.Parse("null"))
            {
                return doc.RootElement.Clone();
            }
        }

        #endregion

        #region Private-Methods

        private bool IsBase64
        {
            get
            {
                return String.Equals(_ReplyEncoding, "Base64", StringComparison.OrdinalIgnoreCase);
            }
        }

        private string Describe()
        {
            return _Raw.ValueKind == JsonValueKind.Undefined ? "null" : _Raw.GetRawText();
        }

        private static int CountProperties(JsonElement obj)
        {
            int count = 0;
            foreach (JsonProperty _ in obj.EnumerateObject()) count++;
            return count;
        }

        #endregion
    }
}
