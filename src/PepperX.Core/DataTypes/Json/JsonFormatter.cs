namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Writes JSON text byte-identical to RedisJSON's <c>JSON.GET</c>: serde_json's string escaping (only
    /// <c>"</c>, <c>\</c> and control characters are escaped, <c>/</c> and non-ASCII are written as is), ryu
    /// number text, typed-array element text, and RedisJSON's formatter for <c>INDENT</c>, <c>NEWLINE</c> and
    /// <c>SPACE</c> (a newline plus indentation before every element and key, before a closing bracket only when
    /// the container had a value, and <c>SPACE</c> after each colon).
    /// </summary>
    public static class JsonFormatter
    {
        #region Public-Methods

        /// <summary>
        /// Compact text.
        /// </summary>
        /// <param name="value">Node.</param>
        /// <returns>Text.</returns>
        public static string Serialize(JsonValue value)
        {
            return Serialize(value, null, null, null);
        }

        /// <summary>
        /// Text with RedisJSON's formatting options (null options are omitted).
        /// </summary>
        /// <param name="value">Node.</param>
        /// <param name="indent">Indent string, or null.</param>
        /// <param name="newline">Newline string, or null.</param>
        /// <param name="space">Space string written after each colon, or null.</param>
        /// <returns>Text.</returns>
        public static string Serialize(JsonValue value, string? indent, string? newline, string? space)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            Writer w = new Writer(indent, newline, space);
            w.Write(value, JsonArrayTagEnum.Heterogeneous);
            return w.ToString();
        }

        /// <summary>
        /// The canonical text of a document (the Durable <c>json_documents.document</c> encoding and the basis of the
        /// accounting estimate): compact JSON in which every double, including elements of typed float arrays,
        /// prints at full double precision so the stored values survive a reload.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>JSON text.</returns>
        public static string SerializeCanonical(JsonValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            Writer w = new Writer(null, null, null, true);
            w.Write(value, JsonArrayTagEnum.Heterogeneous);
            return w.ToString();
        }

        /// <summary>
        /// A list of values written as a plain JSON array (elements print as standalone values, so an element taken
        /// from a typed array prints at full double precision), with formatting options.
        /// </summary>
        /// <param name="values">Values (a null entry prints <c>null</c>).</param>
        /// <param name="indent">Indent string, or null.</param>
        /// <param name="newline">Newline string, or null.</param>
        /// <param name="space">Space string, or null.</param>
        /// <returns>Text.</returns>
        public static string SerializeList(System.Collections.Generic.IReadOnlyList<JsonValue?> values, string? indent = null, string? newline = null, string? space = null)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            Writer w = new Writer(indent, newline, space);
            w.WriteList(values);
            return w.ToString();
        }

        /// <summary>
        /// An object whose members are lists of values (the multi-path <c>JSON.GET</c> reply), with formatting options.
        /// </summary>
        /// <param name="keys">Member names.</param>
        /// <param name="lists">Member lists, parallel to <paramref name="keys"/>.</param>
        /// <param name="indent">Indent string, or null.</param>
        /// <param name="newline">Newline string, or null.</param>
        /// <param name="space">Space string, or null.</param>
        /// <returns>Text.</returns>
        public static string SerializeListMap(System.Collections.Generic.IReadOnlyList<string> keys, System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<JsonValue?>> lists, string? indent = null, string? newline = null, string? space = null)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            if (lists == null) throw new ArgumentNullException(nameof(lists));
            Writer w = new Writer(indent, newline, space);
            w.WriteListMap(keys, lists);
            return w.ToString();
        }

        /// <summary>
        /// A single value with formatting options, printed as a standalone value (so an element of a typed array
        /// prints at full double precision).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="indent">Indent string, or null.</param>
        /// <param name="newline">Newline string, or null.</param>
        /// <param name="space">Space string, or null.</param>
        /// <returns>Text.</returns>
        public static string SerializeStandalone(JsonValue value, string? indent = null, string? newline = null, string? space = null)
        {
            return Serialize(value, indent, newline, space);
        }

        /// <summary>
        /// The text of a number node (as a standalone value).
        /// </summary>
        /// <param name="value">Number node.</param>
        /// <returns>Text.</returns>
        public static string FormatNumber(JsonValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            switch (value.Kind)
            {
                case JsonValueKindEnum.Integer: return value.Integer.ToString(CultureInfo.InvariantCulture);
                case JsonValueKindEnum.Unsigned: return value.Unsigned.ToString(CultureInfo.InvariantCulture);
                case JsonValueKindEnum.Double: return JsonNumbers.FormatDouble(value.Double);
                default: throw new ArgumentException("Not a number.", nameof(value));
            }
        }

        /// <summary>
        /// Append a JSON string literal with serde_json's escaping.
        /// </summary>
        /// <param name="sb">Output.</param>
        /// <param name="s">String.</param>
        public static void AppendQuoted(StringBuilder sb, string s)
        {
            if (sb == null) throw new ArgumentNullException(nameof(sb));
            if (s == null) throw new ArgumentNullException(nameof(s));
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u00");
                            sb.Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>
        /// A JSON string literal with serde_json's escaping.
        /// </summary>
        /// <param name="s">String.</param>
        /// <returns>Literal.</returns>
        public static string Quote(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length + 2);
            AppendQuoted(sb, s);
            return sb.ToString();
        }

        #endregion

        #region Private-Classes

        private sealed class Writer
        {
            // Less text than this is not worth counting.
            private const int _HoldStep = 16 * 1024;
            private readonly StringBuilder _Sb = new StringBuilder();
            private readonly string? _Indent;
            private readonly string? _Newline;
            private readonly string? _Space;
            private readonly bool _Canonical;
            private int _CurrentIndent = 0;
            private bool _HasValue = false;
            private int _Held = 0;

            public Writer(string? indent, string? newline, string? space, bool canonical = false)
            {
                _Indent = indent;
                _Newline = newline;
                _Space = space;
                _Canonical = canonical;
            }

            public void Write(JsonValue v, JsonArrayTagEnum parentTag)
            {
                Hold(_HoldStep);
                switch (v.Kind)
                {
                    case JsonValueKindEnum.Null: _Sb.Append("null"); break;
                    case JsonValueKindEnum.Boolean: _Sb.Append(v.Boolean ? "true" : "false"); break;
                    case JsonValueKindEnum.Integer: _Sb.Append(v.Integer.ToString(CultureInfo.InvariantCulture)); break;
                    case JsonValueKindEnum.Unsigned: _Sb.Append(v.Unsigned.ToString(CultureInfo.InvariantCulture)); break;
                    case JsonValueKindEnum.Double: _Sb.Append(JsonNumbers.FormatTypedElement(v.Double, _Canonical ? JsonArrayTagEnum.Heterogeneous : parentTag)); break;
                    case JsonValueKindEnum.String: AppendQuoted(_Sb, v.String); break;
                    case JsonValueKindEnum.Array: WriteArray(v.Array); break;
                    default: WriteObject(v.Object); break;
                }
            }

            public void WriteList(System.Collections.Generic.IReadOnlyList<JsonValue?> values)
            {
                _CurrentIndent++;
                _HasValue = false;
                _Sb.Append('[');
                for (int i = 0; i < values.Count; i++)
                {
                    if (i > 0) _Sb.Append(',');
                    NewLine();
                    JsonValue? v = values[i];
                    if (v == null) _Sb.Append("null");
                    else Write(v, JsonArrayTagEnum.Heterogeneous);
                    _HasValue = true;
                }
                _CurrentIndent--;
                if (_HasValue) NewLine();
                _Sb.Append(']');
            }

            public void WriteListMap(System.Collections.Generic.IReadOnlyList<string> keys, System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<JsonValue?>> lists)
            {
                _CurrentIndent++;
                _HasValue = false;
                _Sb.Append('{');
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0) _Sb.Append(',');
                    NewLine();
                    AppendQuoted(_Sb, keys[i]);
                    _Sb.Append(':');
                    if (_Space != null) _Sb.Append(_Space);
                    WriteList(lists[i]);
                    _HasValue = true;
                }
                _CurrentIndent--;
                if (_HasValue) NewLine();
                _Sb.Append('}');
            }

            private void WriteArray(JsonArray a)
            {
                _CurrentIndent++;
                _HasValue = false;
                _Sb.Append('[');
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) _Sb.Append(',');
                    NewLine();
                    Write(a[i], a.Tag);
                    _HasValue = true;
                }
                _CurrentIndent--;
                if (_HasValue) NewLine();
                _Sb.Append(']');
            }

            private void WriteObject(JsonObject o)
            {
                _CurrentIndent++;
                _HasValue = false;
                _Sb.Append('{');
                for (int i = 0; i < o.Count; i++)
                {
                    if (i > 0) _Sb.Append(',');
                    NewLine();
                    AppendQuoted(_Sb, o.KeyAt(i));
                    _Sb.Append(':');
                    if (_Space != null) _Sb.Append(_Space);
                    Write(o.ValueAt(i), JsonArrayTagEnum.Heterogeneous);
                    _HasValue = true;
                }
                _CurrentIndent--;
                if (_HasValue) NewLine();
                _Sb.Append('}');
            }

            // The text here, as a string, and as bytes. The canonical form belongs to a write that may not stop in the middle.
            private void Hold(int step)
            {
                if (_Canonical || _Sb.Length - _Held < step) return;
                CommandBudget.Hold(5L * (_Sb.Length - _Held));
                _Held = _Sb.Length;
            }

            private void NewLine()
            {
                if (_Newline != null) _Sb.Append(_Newline);
                if (_Indent != null)
                {
                    for (int i = 0; i < _CurrentIndent; i++) _Sb.Append(_Indent);
                }
            }

            public override string ToString()
            {
                if (_Held > 0) Hold(1);
                return _Sb.ToString();
            }
        }

        #endregion
    }
}
