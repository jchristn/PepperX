namespace Test.Shared
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Serialization;

    /// <summary>
    /// A model that carries a key the way M24-07 applies <see cref="RedisKeyJsonConverter"/>: <c>Key</c> through
    /// the converter, <c>KeyBase64</c> beside it, and an <see cref="IJsonOnDeserialized"/> hook that resolves the
    /// two after reading. Used by the codec suite (T-BIN-09).
    /// </summary>
    public class RedisKeyJsonSample : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// The key; JSON null for a key that is not valid UTF-8.
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key { get; set; } = "";

        /// <summary>
        /// The key's bytes in base64 when it is not valid UTF-8; absent otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64
        {
            get
            {
                return _KeyBase64 ?? RedisKeyJsonConverter.GetKeyBase64(Key);
            }
            set
            {
                _KeyBase64 = value;
            }
        }

        /// <summary>
        /// An unrelated property, to vary property order in tests.
        /// </summary>
        public int Size { get; set; }

        #endregion

        #region Private-Members

        private string? _KeyBase64;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply <c>KeyBase64</c> in preference to <c>Key</c> once the object is read.
        /// </summary>
        void IJsonOnDeserialized.OnDeserialized()
        {
            Key = RedisKeyJsonConverter.ResolveKey(Key, _KeyBase64) ?? "";
            _KeyBase64 = null;
        }

        #endregion
    }
}
