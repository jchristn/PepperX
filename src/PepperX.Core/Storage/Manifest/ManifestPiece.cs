namespace PepperX.Core.Storage.Manifest
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Models;

    /// <summary>
    /// One piece of a manifest record's piece list. Not thread safe.
    /// </summary>
    public class ManifestPiece
    {
        #region Public-Members

        /// <summary>
        /// Offset in the object.
        /// </summary>
        [JsonPropertyName("O")]
        public long ObjectOffset { get; set; } = 0;

        /// <summary>
        /// Length in bytes.
        /// </summary>
        [JsonPropertyName("L")]
        public long Length { get; set; } = 0;

        /// <summary>
        /// Extent holding the bytes.
        /// </summary>
        [JsonPropertyName("E")]
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Offset in the extent's payload.
        /// </summary>
        [JsonPropertyName("X")]
        public long ExtentOffset { get; set; } = 0;

        /// <summary>
        /// CRC32C of the bytes, or null.
        /// </summary>
        [JsonPropertyName("C")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public uint? Crc32c { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty piece.
        /// </summary>
        public ManifestPiece()
        {
        }

        /// <summary>
        /// From a content piece.
        /// </summary>
        /// <param name="piece">Piece.</param>
        /// <returns>Manifest piece.</returns>
        public static ManifestPiece From(ContentPiece piece)
        {
            if (piece == null) throw new ArgumentNullException(nameof(piece));
            return new ManifestPiece
            {
                ObjectOffset = piece.ObjectOffset,
                Length = piece.Length,
                ExtentId = piece.ExtentId,
                ExtentOffset = piece.ExtentOffset,
                Crc32c = piece.Crc32c
            };
        }

        /// <summary>
        /// To a content piece.
        /// </summary>
        /// <returns>Content piece.</returns>
        public ContentPiece ToContentPiece()
        {
            return new ContentPiece(ObjectOffset, Length, ExtentId, ExtentOffset, Crc32c);
        }

        #endregion
    }
}
