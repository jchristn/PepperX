namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A value in the aggregation pipeline (<c>RSValue</c>): number, string, null, array, or map, with RediSearch
    /// 8.12.1's conversions (<c>to_number</c>, <c>BoolTest</c>), comparisons, and reply formatting.
    /// </summary>
    public sealed class SearchValue
    {
        #region Public-Members

        /// <summary>
        /// The shared null value.
        /// </summary>
        public static SearchValue NullValue { get; } = new SearchValue(SearchValueKindEnum.Null, 0, null, null, null);

        /// <summary>
        /// Kind.
        /// </summary>
        public SearchValueKindEnum Kind { get; }

        /// <summary>
        /// Number (for <see cref="SearchValueKindEnum.Number"/>).
        /// </summary>
        public double Number { get; }

        /// <summary>
        /// Text (for <see cref="SearchValueKindEnum.String"/>).
        /// </summary>
        public string? Text { get; }

        /// <summary>
        /// Elements (for <see cref="SearchValueKindEnum.Array"/>).
        /// </summary>
        public IReadOnlyList<SearchValue>? Items { get; }

        /// <summary>
        /// Entries (for <see cref="SearchValueKindEnum.Map"/>).
        /// </summary>
        public IReadOnlyList<KeyValuePair<SearchValue, SearchValue>>? Entries { get; }

        #endregion

        #region Private-Members

        private const int _Size = 96;

        private static readonly Regex _RustFloat = new Regex(
            @"^[+-]?((\d+\.?\d*|\.\d+)([eE][+-]?\d+)?|inf|infinity|nan)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        #endregion

        #region Constructors-and-Factories

        private SearchValue(SearchValueKindEnum kind, double number, string? text, IReadOnlyList<SearchValue>? items, IReadOnlyList<KeyValuePair<SearchValue, SearchValue>>? entries)
        {
            Kind = kind;
            Number = number;
            Text = text;
            Items = items;
            Entries = entries;
        }

        /// <summary>
        /// A number.
        /// </summary>
        /// <param name="number">Number.</param>
        /// <returns>Value.</returns>
        public static SearchValue FromNumber(double number)
        {
            CommandBudget.Hold(_Size);
            return new SearchValue(SearchValueKindEnum.Number, number, null, null, null);
        }

        /// <summary>
        /// A string.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Value.</returns>
        public static SearchValue FromString(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            CommandBudget.Hold(_Size + 2L * text.Length);
            return new SearchValue(SearchValueKindEnum.String, 0, text, null, null);
        }

        /// <summary>
        /// An array.
        /// </summary>
        /// <param name="items">Items.</param>
        /// <returns>Value.</returns>
        public static SearchValue FromArray(IReadOnlyList<SearchValue> items)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            CommandBudget.Hold(_Size + 8L * items.Count);
            return new SearchValue(SearchValueKindEnum.Array, 0, null, items, null);
        }

        /// <summary>
        /// A map.
        /// </summary>
        /// <param name="entries">Entries.</param>
        /// <returns>Value.</returns>
        public static SearchValue FromMap(IReadOnlyList<KeyValuePair<SearchValue, SearchValue>> entries)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            CommandBudget.Hold(_Size + 16L * entries.Count);
            return new SearchValue(SearchValueKindEnum.Map, 0, null, null, entries);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse text as Rust's <c>f64::from_str</c> does (what RediSearch uses to turn strings into numbers): an
        /// optional sign, digits with an optional fraction and exponent, or inf, infinity, nan; no spaces, no hex.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="value">Number.</param>
        /// <returns>True when parsed.</returns>
        public static bool TryParseNumber(string text, out double value)
        {
            value = 0;
            if (text == null || !_RustFloat.IsMatch(text)) return false;
            string t = text.ToLowerInvariant();
            bool neg = t.StartsWith("-", StringComparison.Ordinal);
            string body = t.TrimStart('+', '-');
            if (body == "inf" || body == "infinity")
            {
                value = neg ? Double.NegativeInfinity : Double.PositiveInfinity;
                return true;
            }
            if (body == "nan")
            {
                value = ApplyExpression.PositiveNaN;
                return true;
            }
            return Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// <c>RSValue_ToNumber</c>: numbers as is, strings parsed, anything else fails.
        /// </summary>
        /// <param name="number">Number.</param>
        /// <returns>True when converted.</returns>
        public bool TryToNumber(out double number)
        {
            number = 0;
            if (Kind == SearchValueKindEnum.Number)
            {
                number = Number;
                return true;
            }
            if (Kind == SearchValueKindEnum.String) return TryParseNumber(Text!, out number);
            return false;
        }

        /// <summary>
        /// <c>RSValue_BoolTest</c>: non-zero numbers, non-empty strings, and non-empty arrays are true.
        /// </summary>
        /// <returns>Truth.</returns>
        public bool BoolTest()
        {
            switch (Kind)
            {
                case SearchValueKindEnum.Number: return Number != 0.0;
                case SearchValueKindEnum.String: return Text!.Length > 0;
                case SearchValueKindEnum.Array: return Items!.Count > 0;
                default: return false;
            }
        }

        /// <summary>
        /// <c>RSValue_NumToString</c>: integral values in range as integers, others as <c>%.12g</c>.
        /// </summary>
        /// <param name="number">Number.</param>
        /// <returns>Text.</returns>
        public static string FormatNumber(double number)
        {
            if (Math.Floor(number) == number && !Double.IsInfinity(number) && number >= -9223372036854775808.0 && number < 9223372036854775807.0)
            {
                return ((long)number).ToString(CultureInfo.InvariantCulture);
            }
            return SearchFormat.General(number, 12);
        }

        /// <summary>
        /// The value as a RESP2 aggregate reply shows it: numbers formatted (<see cref="FormatNumber"/>), strings as is,
        /// null as null.
        /// </summary>
        /// <returns>Text, or null for null and undefined.</returns>
        public string? ToReplyString()
        {
            switch (Kind)
            {
                case SearchValueKindEnum.Number: return FormatNumber(Number);
                case SearchValueKindEnum.String: return Text;
                default: return null;
            }
        }

        /// <summary>
        /// <c>RSValue_Cmp</c> as the expression evaluator calls it (with an error sink): strings compare bytewise,
        /// numbers numerically, a number and a string numerically when the string parses (otherwise an
        /// "Error converting string" error), null sorts first.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <param name="error">Error text, or null.</param>
        /// <returns>Negative, zero, or positive.</returns>
        public static int Compare(SearchValue a, SearchValue b, out string? error)
        {
            error = null;
            if (a.Kind == SearchValueKindEnum.String && b.Kind == SearchValueKindEnum.String) return Math.Sign(CompareBytes(a.Text!, b.Text!));
            int ord;
            int rc = CompareCore(a, b, false, out ord);
            switch (rc)
            {
                case 0: return ord;
                case 4:
                    error = "Error converting string";
                    return 0;
                case 3: return ord;
                default: return 0;
            }
        }

        /// <summary>
        /// <c>RSValue_Cmp</c> without an error sink (falls back to comparing a number's text with the string), as
        /// sorting and FIRST_VALUE use it.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>Negative, zero, or positive.</returns>
        public static int CompareLenient(SearchValue a, SearchValue b)
        {
            if (a.Kind == SearchValueKindEnum.String && b.Kind == SearchValueKindEnum.String) return Math.Sign(CompareBytes(a.Text!, b.Text!));
            int ord;
            int rc = CompareCore(a, b, true, out ord);
            return rc == 0 || rc == 3 ? ord : 0;
        }

        /// <summary>
        /// <c>RSValue_Equal</c> (<c>compare_on_equality_only</c>).
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when equal.</returns>
        public static bool AreEqual(SearchValue a, SearchValue b)
        {
            int ord;
            int rc = CompareCore(a, b, false, out ord);
            switch (rc)
            {
                case 0: return ord == 0;
                case 1:
                case 2:
                case 5: return true;
                case 3: return ord == 0;
                default: return false;
            }
        }

        /// <summary>
        /// A key that identifies the value for distinct counting (type and content).
        /// </summary>
        /// <returns>Key.</returns>
        public string DistinctKey()
        {
            StringBuilder sb = new StringBuilder();
            AppendKey(sb);
            return sb.ToString();
        }

        /// <summary>
        /// Append the value's <see cref="DistinctKey"/> to a builder.
        /// </summary>
        /// <param name="sb">Builder.</param>
        public void AppendDistinctKey(StringBuilder sb)
        {
            if (sb == null) throw new ArgumentNullException(nameof(sb));
            AppendKey(sb);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            switch (Kind)
            {
                case SearchValueKindEnum.Number: return FormatNumber(Number);
                case SearchValueKindEnum.String: return Text!;
                case SearchValueKindEnum.Null: return "(null)";
                case SearchValueKindEnum.Array:
                    {
                        List<string> parts = new List<string>();
                        foreach (SearchValue v in Items!) parts.Add(v.ToString());
                        return "[" + String.Join(",", parts) + "]";
                    }
                case SearchValueKindEnum.Map:
                    {
                        List<string> parts = new List<string>();
                        foreach (KeyValuePair<SearchValue, SearchValue> kv in Entries!) parts.Add(kv.Key.ToString() + ":" + kv.Value.ToString());
                        return "{" + String.Join(",", parts) + "}";
                    }
                default: return "(undefined)";
            }
        }

        #endregion

        #region Private-Methods

        internal static int CompareBytes(string a, string b)
        {
            byte[] x = Encoding.UTF8.GetBytes(a);
            byte[] y = Encoding.UTF8.GetBytes(b);
            int n = Math.Min(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                if (x[i] != y[i]) return x[i] < y[i] ? -1 : 1;
            }
            return x.Length.CompareTo(y.Length);
        }

        // Result codes: 0 ok, 1 NaN, 2 map comparison, 3 incompatible against string (ord set), 4 no number-to-string
        // fallback, 5 incompatible types.
        private static int CompareCore(SearchValue v1, SearchValue v2, bool fallback, out int ord)
        {
            ord = 0;
            SearchValueKindEnum k1 = v1.Kind;
            SearchValueKindEnum k2 = v2.Kind;
            if (k1 == SearchValueKindEnum.Null && k2 == SearchValueKindEnum.Null) return 0;
            if (k1 == SearchValueKindEnum.Null)
            {
                ord = -1;
                return 0;
            }
            if (k2 == SearchValueKindEnum.Null)
            {
                ord = 1;
                return 0;
            }
            if (k1 == SearchValueKindEnum.Number && k2 == SearchValueKindEnum.Number) return NumCmp(v1.Number, v2.Number, out ord);
            if (k1 == SearchValueKindEnum.String && k2 == SearchValueKindEnum.String)
            {
                ord = Math.Sign(CompareBytes(v1.Text!, v2.Text!));
                return 0;
            }
            if (k1 == SearchValueKindEnum.Number && k2 == SearchValueKindEnum.String) return NumStr(v1.Number, v2.Text!, fallback, out ord);
            if (k1 == SearchValueKindEnum.String && k2 == SearchValueKindEnum.Number)
            {
                int rc = NumStr(v2.Number, v1.Text!, fallback, out ord);
                ord = -ord;
                return rc;
            }
            if (k1 == SearchValueKindEnum.Array && k2 == SearchValueKindEnum.Array)
            {
                if (v1.Items!.Count > 0 && v2.Items!.Count > 0) return CompareCore(v1.Items[0], v2.Items[0], fallback, out ord);
                ord = v1.Items!.Count.CompareTo(v2.Items!.Count);
                return 0;
            }
            if (k1 == SearchValueKindEnum.Map && k2 == SearchValueKindEnum.Map) return 2;
            if (k1 == SearchValueKindEnum.Number)
            {
                if (fallback)
                {
                    ord = 1;
                    return 0;
                }
                return 4;
            }
            if (k2 == SearchValueKindEnum.Number)
            {
                if (fallback)
                {
                    ord = -1;
                    return 0;
                }
                return 4;
            }
            if (k1 == SearchValueKindEnum.String)
            {
                ord = v1.Text!.Length == 0 ? 0 : 1;
                return 3;
            }
            if (k2 == SearchValueKindEnum.String)
            {
                ord = v2.Text!.Length == 0 ? 0 : -1;
                return 3;
            }
            return 5;
        }

        private static int NumCmp(double a, double b, out int ord)
        {
            ord = 0;
            if (Double.IsNaN(a) || Double.IsNaN(b)) return 1;
            ord = a < b ? -1 : (a > b ? 1 : 0);
            return 0;
        }

        private static int NumStr(double n, string s, bool fallback, out int ord)
        {
            ord = 0;
            double other;
            if (TryParseNumber(s, out other)) return NumCmp(n, other, out ord);
            if (fallback)
            {
                ord = Math.Sign(CompareBytes(FormatNumber(n), s));
                return 0;
            }
            return 4;
        }

        private void AppendKey(StringBuilder sb)
        {
            switch (Kind)
            {
                case SearchValueKindEnum.Number:
                    sb.Append('n').Append(BitConverter.DoubleToInt64Bits(Number).ToString(CultureInfo.InvariantCulture)).Append(';');
                    break;
                case SearchValueKindEnum.String:
                    sb.Append('s').Append(Text!.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(Text);
                    break;
                case SearchValueKindEnum.Array:
                    sb.Append('a').Append(Items!.Count.ToString(CultureInfo.InvariantCulture)).Append('[');
                    foreach (SearchValue v in Items) v.AppendKey(sb);
                    sb.Append(']');
                    break;
                case SearchValueKindEnum.Map:
                    sb.Append('m').Append(Entries!.Count.ToString(CultureInfo.InvariantCulture)).Append('{');
                    foreach (KeyValuePair<SearchValue, SearchValue> kv in Entries)
                    {
                        kv.Key.AppendKey(sb);
                        kv.Value.AppendKey(sb);
                    }
                    sb.Append('}');
                    break;
                case SearchValueKindEnum.Null:
                    sb.Append("z;");
                    break;
                default:
                    sb.Append("u;");
                    break;
            }
        }

        #endregion
    }
}
