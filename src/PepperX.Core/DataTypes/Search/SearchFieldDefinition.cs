namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One field of an index schema (<c>FieldSpec</c> in RediSearch): where the value comes from, its name in
    /// queries, its type, and its options. Built by <see cref="SearchSchemaParser"/> from <c>FT.CREATE</c> and
    /// <c>FT.ALTER</c>.
    /// </summary>
    public sealed class SearchFieldDefinition
    {
        #region Public-Members

        /// <summary>
        /// Where the value is read from: the hash field name, or the JSONPath for a JSON index.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The name used in queries (<c>AS</c>), or the path when no alias was given.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The field type.
        /// </summary>
        public SearchFieldTypeEnum Type { get; set; } = SearchFieldTypeEnum.Text;

        /// <summary>
        /// Position of the field in the schema, from 0 (<c>FieldSpec.index</c>).
        /// </summary>
        public int Index { get; set; } = 0;

        /// <summary>
        /// For a <c>TEXT</c> field, its text-field id (<c>ftId</c>), from 0 in schema order; the field's bit in a
        /// query field mask is <c>1 &lt;&lt; TextFieldId</c>. -1 for other types.
        /// </summary>
        public int TextFieldId { get; set; } = -1;

        /// <summary>
        /// <c>WEIGHT</c> for a <c>TEXT</c> field (default 1).
        /// </summary>
        public double Weight { get; set; } = 1.0;

        /// <summary>
        /// <c>NOSTEM</c>.
        /// </summary>
        public bool NoStem { get; set; } = false;

        /// <summary>
        /// <c>PHONETIC</c> matcher (for example <c>dm:en</c>), or null.
        /// </summary>
        public string? Phonetic { get; set; } = null;

        /// <summary>
        /// <c>SORTABLE</c>.
        /// </summary>
        public bool Sortable { get; set; } = false;

        /// <summary>
        /// <c>UNF</c> (only with <c>SORTABLE</c>; numeric and geo sortables are always unnormalized).
        /// </summary>
        public bool Unf { get; set; } = false;

        /// <summary>
        /// <c>NOINDEX</c>.
        /// </summary>
        public bool NoIndex { get; set; } = false;

        /// <summary>
        /// <c>WITHSUFFIXTRIE</c> (TEXT and TAG).
        /// </summary>
        public bool WithSuffixTrie { get; set; } = false;

        /// <summary>
        /// <c>INDEXEMPTY</c> (TEXT and TAG).
        /// </summary>
        public bool IndexEmpty { get; set; } = false;

        /// <summary>
        /// <c>INDEXMISSING</c>.
        /// </summary>
        public bool IndexMissing { get; set; } = false;

        /// <summary>
        /// <c>SEPARATOR</c> for a <c>TAG</c> field: default comma on a HASH index, <c>'\0'</c> (none) on a JSON index
        /// (<c>TAG_FIELD_DEFAULT_JSON_SEP</c>).
        /// </summary>
        public char Separator { get; set; } = ',';

        /// <summary>
        /// <c>CASESENSITIVE</c> for a <c>TAG</c> field.
        /// </summary>
        public bool CaseSensitive { get; set; } = false;

        /// <summary>
        /// For a <c>GEOSHAPE</c> field, the coordinate system: true for <c>FLAT</c>, false for <c>SPHERICAL</c>
        /// (the default).
        /// </summary>
        public bool GeometryFlat { get; set; } = false;

        /// <summary>
        /// For a <c>VECTOR</c> field, the algorithm as given (<c>FLAT</c>, <c>HNSW</c>, <c>SVS-VAMANA</c>), upper case.
        /// </summary>
        public string? VectorAlgorithm { get; set; } = null;

        /// <summary>
        /// For a <c>VECTOR</c> field, the element type (<c>FLOAT32</c>, <c>FLOAT64</c>, <c>FLOAT16</c>,
        /// <c>BFLOAT16</c>, <c>INT8</c>, <c>UINT8</c>), upper case.
        /// </summary>
        public string? VectorType { get; set; } = null;

        /// <summary>
        /// For a <c>VECTOR</c> field, <c>DIM</c>.
        /// </summary>
        public int VectorDimension { get; set; } = 0;

        /// <summary>
        /// For a <c>VECTOR</c> field, <c>DISTANCE_METRIC</c> (<c>L2</c>, <c>IP</c>, <c>COSINE</c>), upper case.
        /// </summary>
        public string? VectorDistanceMetric { get; set; } = null;

        /// <summary>
        /// For a <c>VECTOR</c> field, every attribute as given (name upper case, value verbatim), in order, including
        /// the ones with typed properties above.
        /// </summary>
        public List<KeyValuePair<string, string>> VectorAttributes { get; set; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// The field was declared with <c>AS</c> (its <see cref="Path"/> differs from its <see cref="Name"/> in source).
        /// </summary>
        public bool HasAlias { get; set; } = false;

        /// <summary>
        /// Position among the index's <c>SORTABLE</c> fields (<c>sortIdx</c>), or -1.
        /// </summary>
        public int SortIndex { get; set; } = -1;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A deep copy.
        /// </summary>
        /// <returns>Copy.</returns>
        public SearchFieldDefinition Clone()
        {
            SearchFieldDefinition c = (SearchFieldDefinition)MemberwiseClone();
            c.VectorAttributes = new List<KeyValuePair<string, string>>(VectorAttributes);
            return c;
        }

        /// <summary>
        /// The field's bit in a text field mask, or 0 when it is not an indexed TEXT field.
        /// </summary>
        /// <returns>Bit.</returns>
        public UInt128 TextFieldBit()
        {
            if (Type != SearchFieldTypeEnum.Text || TextFieldId < 0) return UInt128.Zero;
            return UInt128.One << TextFieldId;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Name + " " + Type.ToString().ToUpperInvariant();
        }

        #endregion
    }
}
