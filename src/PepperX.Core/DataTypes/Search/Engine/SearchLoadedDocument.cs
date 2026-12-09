namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.Enums;

    /// <summary>
    /// A key's current value as the Query Engine reads it: a hash's live fields in the hash's order, or a JSON
    /// document, plus its expiry and the earliest expiry of a hash field. The engines build these for indexing (the
    /// Memory write path, background builds, Durable cache synchronization) and for the fields a search returns.
    /// </summary>
    internal sealed class SearchLoadedDocument
    {
        #region Internal-Members

        /// <summary>Key.</summary>
        internal string Key { get; }

        /// <summary>Value type (<see cref="ValueTypeEnum.Hash"/> or <see cref="ValueTypeEnum.Json"/>; anything else is not indexable).</summary>
        internal ValueTypeEnum ValueType { get; }

        /// <summary>Hash fields in order (hashes).</summary>
        internal List<KeyValuePair<byte[], byte[]>> Fields { get; }

        /// <summary>The document (JSON).</summary>
        internal JsonValue? Json { get; set; } = null;

        /// <summary>Key expiry in Unix milliseconds, or 0.</summary>
        internal long ExpiresMs { get; set; } = 0;

        /// <summary>Earliest field expiry in Unix milliseconds, or 0.</summary>
        internal long NextFieldExpiryMs { get; set; } = 0;

        /// <summary>When the index must look at this key again (key or field expiry), or 0.</summary>
        internal long DueMs
        {
            get
            {
                if (ExpiresMs > 0 && NextFieldExpiryMs > 0) return Math.Min(ExpiresMs, NextFieldExpiryMs);
                return ExpiresMs > 0 ? ExpiresMs : NextFieldExpiryMs;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="valueType">Value type.</param>
        internal SearchLoadedDocument(string key, ValueTypeEnum valueType) : this(key, valueType, 0)
        {
        }

        /// <summary>
        /// Instantiate with room for a number of hash fields.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="valueType">Value type.</param>
        /// <param name="fieldCapacity">Hash fields expected.</param>
        internal SearchLoadedDocument(string key, ValueTypeEnum valueType, int fieldCapacity)
        {
            Key = key;
            ValueType = valueType;
            Fields = new List<KeyValuePair<byte[], byte[]>>(Math.Max(0, fieldCapacity));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The document as an index reads it (null for a type the index does not cover).
        /// </summary>
        /// <param name="target">Index target.</param>
        /// <returns>Document or null.</returns>
        internal ISearchDocument? ToSearchDocument(SearchIndexTargetEnum target)
        {
            if (target == SearchIndexTargetEnum.Hash && ValueType == ValueTypeEnum.Hash)
            {
                SearchFieldMapDocument doc = new SearchFieldMapDocument(Key);
                foreach (KeyValuePair<byte[], byte[]> f in Fields) doc.Add(Encoding.UTF8.GetString(f.Key), f.Value);
                return doc;
            }
            if (target == SearchIndexTargetEnum.Json && ValueType == ValueTypeEnum.Json && Json != null)
            {
                return new JsonSearchDocument(Key, Json);
            }
            return null;
        }

        /// <summary>
        /// A hash field's value, or null.
        /// </summary>
        /// <param name="name">Field name.</param>
        /// <returns>Bytes or null.</returns>
        internal byte[]? Field(string name)
        {
            // An aggregate looks up a field of each of up to 1,000 documents, so short names encode on the stack.
            int max = Encoding.UTF8.GetMaxByteCount(name.Length);
            Span<byte> buffer = max <= 256 ? stackalloc byte[256] : new byte[max];
            ReadOnlySpan<byte> wanted = buffer.Slice(0, Encoding.UTF8.GetBytes(name, buffer));
            foreach (KeyValuePair<byte[], byte[]> f in Fields)
            {
                if (f.Key.AsSpan().SequenceEqual(wanted)) return f.Value;
            }
            return null;
        }

        #endregion
    }
}
