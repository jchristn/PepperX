namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The result of restoring a version: the source version was copied to a new current version.
    /// </summary>
    public class ObjectVersionRestoreResult
    {
        #region Public-Members

        /// <summary>The key when its bytes are valid UTF-8 text; null for a binary key, which <see cref="KeyBase64"/>
        /// carries.</summary>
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

        /// <summary>The version that was copied.</summary>
        public string SourceVersionId { get; set; } = "null";

        /// <summary>The new current version.</summary>
        public string VersionId { get; set; } = "null";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty restore result.
        /// </summary>
        public ObjectVersionRestoreResult()
        {
        }

        #endregion
    }
}
