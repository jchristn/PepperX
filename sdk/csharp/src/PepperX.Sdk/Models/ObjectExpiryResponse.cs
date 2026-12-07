namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The result of an expiry update.
    /// </summary>
    public class ObjectExpiryResponse
    {
        #region Public-Members

        /// <summary>Owning container name.</summary>
        public string ContainerName { get; set; } = String.Empty;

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

        /// <summary>Identifier of the extent backing the key.</summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>Whether the update was applied; false when its condition was not met.</summary>
        public bool Applied { get; set; } = false;

        /// <summary>Expiry before the update, or null when the object had none.</summary>
        public DateTime? PreviousExpiresUtc { get; set; } = null;

        /// <summary>Expiry after the update, or null when the object now never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty expiry response.
        /// </summary>
        public ObjectExpiryResponse()
        {
        }

        #endregion
    }
}
