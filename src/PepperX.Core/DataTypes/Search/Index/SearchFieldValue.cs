namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// One value of a document field as the index reads it: a hash field's bytes, or one JSON value (string,
    /// number, boolean, or null; a JSON array is several values). <see cref="Text"/> is the value as text, which is
    /// what TEXT, TAG, NUMERIC, and GEO fields parse.
    /// </summary>
    public sealed class SearchFieldValue
    {
        #region Public-Members

        /// <summary>
        /// The value as text (UTF-8 decoded for hash bytes; the JSON scalar's text otherwise). Null for JSON null.
        /// </summary>
        public string? Text
        {
            get
            {
                if (_Text == null && Bytes != null) _Text = Encoding.UTF8.GetString(Bytes);
                return _Text;
            }
        }

        /// <summary>
        /// The raw bytes (hash fields; used for vector blobs), or null.
        /// </summary>
        public byte[]? Bytes { get; }

        /// <summary>
        /// The number, when the value is a JSON number.
        /// </summary>
        public double? Number { get; }

        /// <summary>
        /// Whether this is a JSON null.
        /// </summary>
        public bool IsNull => Bytes == null && Text == null && !Number.HasValue;

        /// <summary>
        /// Whether this is a hash field's bytes (<see cref="FromBytes"/>), whose <see cref="Text"/> is their UTF-8
        /// decoding: the index keeps only the bytes of such a value and decodes them again when asked.
        /// </summary>
        public bool IsFromBytes => Bytes != null && !Number.HasValue;

        #endregion

        #region Private-Members

        // Decoded when it is first read: an index that finds a value unchanged never reads it.
        private string? _Text;

        #endregion

        #region Constructors-and-Factories

        private SearchFieldValue(string? text, byte[]? bytes, double? number)
        {
            _Text = text;
            Bytes = bytes;
            Number = number;
        }

        /// <summary>
        /// A hash field value.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Value.</returns>
        public static SearchFieldValue FromBytes(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            return new SearchFieldValue(null, bytes, null);
        }

        /// <summary>
        /// A string value.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Value.</returns>
        public static SearchFieldValue FromString(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            return new SearchFieldValue(text, null, null);
        }

        /// <summary>
        /// A JSON number.
        /// </summary>
        /// <param name="number">Number.</param>
        /// <returns>Value.</returns>
        public static SearchFieldValue FromNumber(double number)
        {
            return new SearchFieldValue(RedisDouble.Format(number), null, number);
        }

        /// <summary>
        /// A JSON null.
        /// </summary>
        /// <returns>Value.</returns>
        public static SearchFieldValue Null()
        {
            return new SearchFieldValue(null, null, null);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override string ToString()
        {
            if (Number.HasValue) return Number.Value.ToString("R", CultureInfo.InvariantCulture);
            return Text ?? "null";
        }

        #endregion
    }
}
