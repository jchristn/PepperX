namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The result of a typed read: a structured value's envelope (<see cref="Value"/>), or a string's bytes
    /// (<see cref="Data"/>), with the value's type, version, and member count.
    /// </summary>
    public class ValueReadResult
    {
        #region Public-Members

        /// <summary>The key when its bytes are valid UTF-8 text (<c>""</c> is the empty key); null for a binary key, which
        /// <see cref="KeyBase64"/> carries.</summary>
        public string? Key { get; set; } = String.Empty;

        /// <summary>Standard base64 of the key bytes when the key is not valid UTF-8; otherwise null.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>The key bytes, from <see cref="KeyBase64"/> when present and otherwise from <see cref="Key"/>;
        /// null when neither is set.</summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return PepperXKey.FromWire(Key, KeyBase64);
            }
        }

        /// <summary>Type of the value.</summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>Version of the value, for a transaction <see cref="TransactionWatch"/>.</summary>
        public long Version { get; set; } = 0;

        /// <summary>Total member count of a structured value, even when this page holds fewer.</summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>True when the server truncated the members at its render limit; page with offset and count.</summary>
        public bool Truncated { get; set; } = false;

        /// <summary>UTC expiry, or null when the value never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Identifier of the backing extent, when reported.</summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>Content type the server reported.</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>The typed envelope of a structured value; null for a string.</summary>
        public ValueEnvelope? Value { get; set; } = null;

        /// <summary>The bytes of a string; null for a structured value.</summary>
        public byte[]? Data { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public ValueReadResult()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The envelope as a specific type.
        /// </summary>
        /// <typeparam name="T">The envelope type, for example <see cref="HashValue"/>.</typeparam>
        /// <returns>The typed envelope.</returns>
        /// <exception cref="InvalidOperationException">The key holds another type.</exception>
        public T As<T>() where T : ValueEnvelope
        {
            if (Value is T typed) return typed;
            throw new InvalidOperationException("The key " + PepperXKey.Display(Key, KeyBase64) + " holds a " + ValueType + ", not a " + typeof(T).Name + ".");
        }

        #endregion
    }
}
