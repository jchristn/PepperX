namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An index definition as <c>FT.CREATE</c> declares it and <c>FT.ALTER</c> extends it (<c>IndexSpec</c> plus its
    /// <c>SchemaRule</c> in RediSearch). Built by <see cref="SearchSchemaParser"/>; persisted by the engines (Durable:
    /// <c>search_indexes</c>; Memory: with the container).
    /// </summary>
    public sealed class SearchIndexDefinition
    {
        #region Public-Members

        /// <summary>
        /// Index name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// <c>ON HASH|JSON</c>.
        /// </summary>
        public SearchIndexTargetEnum Target { get; set; } = SearchIndexTargetEnum.Hash;

        /// <summary>
        /// <c>PREFIX</c> list; empty means every key (RediSearch stores a single empty prefix).
        /// </summary>
        public List<string> Prefixes { get; set; } = new List<string>();

        /// <summary>
        /// <c>FILTER</c> expression (aggregate expression language), or null.
        /// </summary>
        public string? Filter { get; set; } = null;

        /// <summary>
        /// <c>LANGUAGE</c> default.
        /// </summary>
        public SearchLanguageEnum Language { get; set; } = SearchLanguageEnum.English;

        /// <summary>
        /// <c>LANGUAGE_FIELD</c>, or null.
        /// </summary>
        public string? LanguageField { get; set; } = null;

        /// <summary>
        /// <c>SCORE</c> default document score (0 to 1, default 1).
        /// </summary>
        public double Score { get; set; } = 1.0;

        /// <summary>
        /// <c>SCORE_FIELD</c>, or null.
        /// </summary>
        public string? ScoreField { get; set; } = null;

        /// <summary>
        /// <c>PAYLOAD_FIELD</c>, or null.
        /// </summary>
        public string? PayloadField { get; set; } = null;

        /// <summary>
        /// <c>MAXTEXTFIELDS</c>.
        /// </summary>
        public bool MaxTextFields { get; set; } = false;

        /// <summary>
        /// <c>TEMPORARY</c> idle seconds, or null for a permanent index.
        /// </summary>
        public long? TemporarySeconds { get; set; } = null;

        /// <summary>
        /// <c>NOOFFSETS</c> (also implies <see cref="NoHighlight"/>).
        /// </summary>
        public bool NoOffsets { get; set; } = false;

        /// <summary>
        /// <c>NOHL</c>.
        /// </summary>
        public bool NoHighlight { get; set; } = false;

        /// <summary>
        /// <c>NOFIELDS</c>.
        /// </summary>
        public bool NoFields { get; set; } = false;

        /// <summary>
        /// <c>NOFREQS</c>.
        /// </summary>
        public bool NoFrequencies { get; set; } = false;

        /// <summary>
        /// <c>SKIPINITIALSCAN</c>.
        /// </summary>
        public bool SkipInitialScan { get; set; } = false;

        /// <summary>
        /// <c>INDEXALL ENABLE</c>.
        /// </summary>
        public bool IndexAll { get; set; } = false;

        /// <summary>
        /// <c>STOPWORDS</c> list, or null for the default list (<see cref="StopWords.Default"/>). An empty list
        /// (<c>STOPWORDS 0</c>) disables stop words.
        /// </summary>
        public List<string>? StopWords { get; set; } = null;

        /// <summary>
        /// The schema, in declaration order (<see cref="SearchFieldDefinition.Index"/> is the position).
        /// </summary>
        public List<SearchFieldDefinition> Fields { get; set; } = new List<SearchFieldDefinition>();

        /// <summary>
        /// Wide schema (<c>Index_WideSchema</c>): set by <c>MAXTEXTFIELDS</c>, or by <c>FT.CREATE</c> itself when a
        /// schema with field flags stored declares more than 32 TEXT fields. Without it <c>FT.ALTER</c> cannot add
        /// a 33rd TEXT field.
        /// </summary>
        public bool WideSchema { get; set; } = false;

        /// <summary>
        /// Some field was declared with <c>AS</c> (<c>Index_HasFieldAlias</c>).
        /// </summary>
        public bool HasFieldAlias { get; set; } = false;

        /// <summary>
        /// <c>ASYNC</c> (accepted for compatibility; no effect).
        /// </summary>
        public bool Asynchronous { get; set; } = false;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a key falls under the index's prefixes (every key when there are none). Prefixes match the key's
        /// bytes (M24 R4), so a prefix ending inside a multi-byte character (<c>caf\xc3</c>) covers <c>café</c>.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <returns>True when covered.</returns>
        public bool CoversKey(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            List<string> prefixes = Prefixes;
            if (prefixes.Count == 0) return true;
            for (int i = 0; i < prefixes.Count; i++)
            {
                string p = prefixes[i];
                if (key.StartsWith(p, StringComparison.Ordinal)) return true;

                // A key string and a text prefix agree with byte order (UTF-8 is self-synchronizing); only a prefix
                // that holds an escaped byte can match bytes inside one of the key's characters.
                if (p.AsSpan().IndexOfAnyInRange(RedisKeyCodec.EscapeFirst, RedisKeyCodec.EscapeLast) >= 0 && RedisKeyCodec.StartsWith(key, p)) return true;
            }
            return false;
        }

        /// <summary>
        /// A deep copy (fields and lists copied).
        /// </summary>
        /// <returns>Copy.</returns>
        public SearchIndexDefinition Clone()
        {
            SearchIndexDefinition c = (SearchIndexDefinition)MemberwiseClone();
            c.Prefixes = new List<string>(Prefixes);
            c.StopWords = StopWords == null ? null : new List<string>(StopWords);
            c.Fields = new List<SearchFieldDefinition>(Fields.Count);
            for (int i = 0; i < Fields.Count; i++) c.Fields.Add(Fields[i].Clone());
            return c;
        }

        /// <summary>
        /// The field with this query name (case-sensitive, as <c>IndexSpec_GetFieldWithLength</c>), or null.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Field or null.</returns>
        public SearchFieldDefinition? GetField(string name)
        {
            for (int i = 0; i < Fields.Count; i++)
            {
                if (String.Equals(Fields[i].Name, name, StringComparison.Ordinal)) return Fields[i];
            }
            return null;
        }

        /// <summary>
        /// The TEXT field whose bit is set in a field mask, or null.
        /// </summary>
        /// <param name="bit">A single bit.</param>
        /// <returns>Field or null.</returns>
        public SearchFieldDefinition? GetFieldByBit(UInt128 bit)
        {
            for (int i = 0; i < Fields.Count; i++)
            {
                SearchFieldDefinition f = Fields[i];
                if (f.Type == SearchFieldTypeEnum.Text && f.TextFieldId >= 0 && f.TextFieldBit() == bit) return f;
            }
            return null;
        }

        /// <summary>
        /// Whether any field is <c>PHONETIC</c> (<c>Index_HasPhonetic</c>).
        /// </summary>
        /// <returns>True when phonetic.</returns>
        public bool HasPhonetic()
        {
            for (int i = 0; i < Fields.Count; i++)
            {
                if (Fields[i].Phonetic != null) return true;
            }
            return false;
        }

        #endregion
    }
}
