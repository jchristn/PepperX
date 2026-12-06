namespace PepperX.Core.DataTypes.Json
{
    using System;

    /// <summary>
    /// One <c>JSON.MSET</c> triplet.
    /// </summary>
    public sealed class JsonMSetEntry
    {
        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The path as given.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The JSON text.
        /// </summary>
        public byte[] Value { get; set; } = Array.Empty<byte>();
    }
}
