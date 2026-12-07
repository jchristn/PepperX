namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// <c>JSON.GET</c> text formatting: the <c>INDENT</c>, <c>NEWLINE</c> and <c>SPACE</c> strings.
    /// </summary>
    public sealed class JsonFormatOptions
    {
        #region Public-Members

        /// <summary>
        /// No formatting (compact JSON).
        /// </summary>
        public static JsonFormatOptions Compact { get; } = new JsonFormatOptions(null, null, null);

        /// <summary>
        /// <c>INDENT</c>, or null.
        /// </summary>
        public string? Indent { get; }

        /// <summary>
        /// <c>NEWLINE</c>, or null.
        /// </summary>
        public string? Newline { get; }

        /// <summary>
        /// <c>SPACE</c>, or null.
        /// </summary>
        public string? Space { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="indent">Indent, or null.</param>
        /// <param name="newline">Newline, or null.</param>
        /// <param name="space">Space, or null.</param>
        public JsonFormatOptions(string? indent, string? newline, string? space)
        {
            Indent = indent;
            Newline = newline;
            Space = space;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Serialize a value with these options.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>JSON text.</returns>
        public string Serialize(JsonValue value)
        {
            return JsonFormatter.Serialize(value, Indent, Newline, Space);
        }

        #endregion
    }
}
