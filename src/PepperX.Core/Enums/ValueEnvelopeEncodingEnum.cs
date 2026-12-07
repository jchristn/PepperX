namespace PepperX.Core.Enums
{
    /// <summary>
    /// How the strings of a structured-value JSON envelope are written.
    /// </summary>
    public enum ValueEnvelopeEncodingEnum
    {
        /// <summary>
        /// Every field, member, element, and name is valid UTF-8 and written as a JSON string.
        /// </summary>
        Utf8,

        /// <summary>
        /// At least one is not valid UTF-8, so every one is written as base64.
        /// </summary>
        Base64
    }
}
