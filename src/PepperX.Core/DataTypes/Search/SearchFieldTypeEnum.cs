namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// The type of an indexed field (<c>FieldType</c> in RediSearch; the values are RediSearch's bits).
    /// </summary>
    public enum SearchFieldTypeEnum
    {
        /// <summary><c>TEXT</c>: full-text, tokenized and stemmed.</summary>
        Text = 0x01,
        /// <summary><c>NUMERIC</c>: a double, searched by range.</summary>
        Numeric = 0x02,
        /// <summary><c>GEO</c>: a longitude,latitude point, searched by radius.</summary>
        Geo = 0x04,
        /// <summary><c>TAG</c>: exact values split on a separator.</summary>
        Tag = 0x08,
        /// <summary><c>VECTOR</c>: a vector for KNN and range queries.</summary>
        Vector = 0x10,
        /// <summary><c>GEOSHAPE</c>: a WKT point or polygon.</summary>
        Geometry = 0x20
    }
}
