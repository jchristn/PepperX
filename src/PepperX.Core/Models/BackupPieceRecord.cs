namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// One piece of a piece-list version in a backup export (format version 2): the object range it covers and the data
    /// extent, offset, and file that hold its bytes, so a database that has never seen the version can still restore it.
    /// </summary>
    public class BackupPieceRecord
    {
        #region Public-Members

        /// <summary>
        /// Offset in the object where the piece starts. 0 or more.
        /// </summary>
        public long ObjectOffset { get; set; } = 0;

        /// <summary>
        /// Length of the piece in bytes. 1 or more.
        /// </summary>
        public long Length { get; set; } = 0;

        /// <summary>
        /// The data extent that holds the piece's bytes.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Offset in the data extent's payload where the piece's bytes start. 0 or more.
        /// </summary>
        public long ExtentOffset { get; set; } = 0;

        /// <summary>
        /// CRC-32C of the piece's bytes, or null (not written) when none was recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public uint? Crc32c { get; set; } = null;

        /// <summary>
        /// Storage driver of the data extent.
        /// </summary>
        public StorageDriverTypeEnum StorageDriver { get; set; } = StorageDriverTypeEnum.Distributed;

        /// <summary>
        /// Location of the data extent's file.
        /// </summary>
        public string StorageLocation { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty record.
        /// </summary>
        public BackupPieceRecord()
        {
        }

        /// <summary>
        /// Build a record from a piece read with its data extent's location.
        /// </summary>
        /// <param name="piece">Piece.</param>
        /// <returns>Record.</returns>
        public static BackupPieceRecord From(ContentPiece piece)
        {
            if (piece == null) throw new ArgumentNullException(nameof(piece));
            return new BackupPieceRecord
            {
                ObjectOffset = piece.ObjectOffset,
                Length = piece.Length,
                ExtentId = piece.ExtentId,
                ExtentOffset = piece.ExtentOffset,
                Crc32c = piece.Crc32c,
                StorageDriver = piece.StorageDriver,
                StorageLocation = piece.StorageLocation
            };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The piece this record describes, with its data extent's location.
        /// </summary>
        /// <returns>Piece.</returns>
        public ContentPiece ToContentPiece()
        {
            ContentPiece piece = new ContentPiece(ObjectOffset, Length, ExtentId, ExtentOffset, Crc32c);
            piece.StorageDriver = StorageDriver;
            piece.StorageLocation = StorageLocation;
            return piece;
        }

        #endregion
    }
}
