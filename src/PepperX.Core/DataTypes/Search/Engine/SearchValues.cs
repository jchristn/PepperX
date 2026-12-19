namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Builders for the reply trees (<see cref="SearchValue"/>) the Query Engine returns.
    /// </summary>
    internal static class SearchValues
    {
        #region Internal-Methods

        /// <summary>A simple string (text or a key string, such as an <c>FT.INFO</c> prefix).</summary>
        /// <param name="text">Text or key string; a key's escaped bytes become those bytes (<see cref="RedisKeyCodec"/>).</param>
        /// <returns>Value.</returns>
        internal static SearchValue Simple(string text)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Simple, Bytes = RedisKeyCodec.Encode(text) };
        }

        /// <summary>A bulk string (text or a key string, such as a document id).</summary>
        /// <param name="text">Text or key string; a key's escaped bytes become those bytes (<see cref="RedisKeyCodec"/>).</param>
        /// <returns>Value.</returns>
        internal static SearchValue Bulk(string text)
        {
            CommandBudget.Hold(text.Length + 32L);
            return new SearchValue { Kind = SearchValueKindEnum.Bulk, Bytes = RedisKeyCodec.Encode(text) };
        }

        /// <summary>A bulk string of bytes.</summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Bulk(byte[] bytes)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Bulk, Bytes = bytes };
        }

        /// <summary>An integer.</summary>
        /// <param name="value">Value.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Int(long value)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Integer, Integer = value };
        }

        /// <summary>A double (RESP3 double, RESP2 bulk).</summary>
        /// <param name="value">Value.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Double(double value)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Double, Number = value };
        }

        /// <summary>A row number (<c>%.12g</c> text, or a typed number under <c>FORMAT EXPAND</c>).</summary>
        /// <param name="value">Value.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Number(double value)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Number, Number = value };
        }

        /// <summary>A null.</summary>
        /// <returns>Value.</returns>
        internal static SearchValue Null()
        {
            return new SearchValue { Kind = SearchValueKindEnum.Null };
        }

        /// <summary>An array.</summary>
        /// <param name="items">Items.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Array(IEnumerable<SearchValue> items)
        {
            SearchValue v = new SearchValue { Kind = SearchValueKindEnum.Array };
            v.Items.AddRange(items);
            return v;
        }

        /// <summary>An array.</summary>
        /// <param name="items">Items.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Arr(params SearchValue[] items)
        {
            return Array(items);
        }

        /// <summary>A set.</summary>
        /// <param name="items">Items.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Set(IEnumerable<SearchValue> items)
        {
            SearchValue v = new SearchValue { Kind = SearchValueKindEnum.Set };
            v.Items.AddRange(items);
            return v;
        }

        /// <summary>A map with simple-string keys.</summary>
        /// <param name="entries">Entries.</param>
        /// <returns>Value.</returns>
        internal static SearchValue Map(List<KeyValuePair<string, SearchValue>> entries)
        {
            SearchValue v = new SearchValue { Kind = SearchValueKindEnum.Map };
            foreach (KeyValuePair<string, SearchValue> e in entries) v.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(Simple(e.Key), e.Value));
            return v;
        }

        /// <summary>A RediSearch double printed as <c>%.17g</c> with a short exponent (<c>4.8e-4</c>), as a bulk string.</summary>
        /// <param name="value">Value.</param>
        /// <returns>Value.</returns>
        internal static SearchValue InfoDouble(double value)
        {
            if (System.Double.IsNaN(value)) return Bulk("nan");
            if (value == Math.Floor(value) && Math.Abs(value) < 1e15) return Bulk(((long)value).ToString(CultureInfo.InvariantCulture));
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            int e = text.IndexOf('E');
            if (e >= 0)
            {
                string mantissa = text.Substring(0, e);
                int exponent = Int32.Parse(text.Substring(e + 1), CultureInfo.InvariantCulture);
                text = mantissa + "e" + exponent.ToString(CultureInfo.InvariantCulture);
            }
            return Bulk(text);
        }

        /// <summary>
        /// An indexed value as text (bytes decoded as UTF-8, numbers in shortest round-trip form).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text, or null for a null value.</returns>
        internal static string? FieldText(PepperX.Core.DataTypes.Search.Index.SearchFieldValue value)
        {
            if (value.Text != null) return value.Text;
            if (value.Bytes != null) return Encoding.UTF8.GetString(value.Bytes);
            if (value.Number.HasValue) return value.Number.Value.ToString("R", CultureInfo.InvariantCulture);
            return null;
        }

        /// <summary>
        /// Convert an aggregate value to a reply value.
        /// </summary>
        /// <param name="value">Aggregate value, or null.</param>
        /// <returns>Reply value.</returns>
        internal static SearchValue FromAggregate(PepperX.Core.DataTypes.Search.Aggregate.SearchValue? value)
        {
            if (value == null) return Null();
            switch (value.Kind)
            {
                case PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.Number:
                    return Number(value.Number);
                case PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.String:
                    return Bulk(value.Text ?? String.Empty);
                case PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.Array:
                    List<SearchValue> items = new List<SearchValue>();
                    if (value.Items != null) foreach (PepperX.Core.DataTypes.Search.Aggregate.SearchValue i in value.Items) items.Add(FromAggregate(i));
                    return Array(items);
                case PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.Map:
                    SearchValue map = new SearchValue { Kind = SearchValueKindEnum.Map };
                    if (value.Entries != null)
                    {
                        foreach (KeyValuePair<PepperX.Core.DataTypes.Search.Aggregate.SearchValue, PepperX.Core.DataTypes.Search.Aggregate.SearchValue> e in value.Entries)
                        {
                            map.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(FromAggregate(e.Key), FromAggregate(e.Value)));
                        }
                    }
                    return map;
                default:
                    return Null();
            }
        }

        #endregion
    }
}
