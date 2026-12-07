namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A key a transaction watches: the transaction runs only if the key still has <see cref="Version"/>.
    /// </summary>
    public class TransactionWatch
    {
        #region Public-Members

        /// <summary>The watched key as text (<c>""</c> is the empty key), or null for a binary key carried in
        /// <see cref="KeyBase64"/>.</summary>
        public string? Key { get; set; } = String.Empty;

        /// <summary>Standard base64 of the key bytes, for a key that is not valid UTF-8; otherwise null.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// The watched key as bytes. Setting fills <see cref="Key"/> for valid UTF-8 and <see cref="KeyBase64"/>
        /// otherwise.
        /// </summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return PepperXKey.FromWire(Key, KeyBase64);
            }
            set
            {
                PepperXKey.ToWire(value, out string? key, out string? keyBase64);
                Key = key;
                KeyBase64 = keyBase64;
            }
        }

        /// <summary>
        /// The version the key must still have, from <see cref="ObjectMetadata.Version"/>,
        /// <see cref="ValueReadResult.Version"/>, or the <c>x-pepperx-version</c> header. Zero means the key must
        /// still not exist.
        /// </summary>
        public long Version { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty watch.
        /// </summary>
        public TransactionWatch()
        {
        }

        /// <summary>
        /// Instantiate a watch.
        /// </summary>
        /// <param name="key">The watched key; <c>""</c> is the empty key.</param>
        /// <param name="version">The version the key must still have; zero for a key that must not exist.</param>
        public TransactionWatch(string key, long version)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Version = version;
        }

        /// <summary>
        /// Instantiate a watch of a key given as bytes.
        /// </summary>
        /// <param name="key">The watched key bytes; an empty array is the empty key.</param>
        /// <param name="version">The version the key must still have; zero for a key that must not exist.</param>
        public TransactionWatch(byte[] key, long version)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            KeyBytes = key;
            Version = version;
        }

        #endregion
    }
}
