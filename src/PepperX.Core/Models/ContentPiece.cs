namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// One piece of an object version's content: a byte range of an immutable extent placed at an offset in the object
    /// (<c>content_pieces</c>). Pieces of one version are ordered by <see cref="ObjectOffset"/> and never overlap; a gap is a
    /// hole. Not thread safe; a piece read from the database is not changed afterwards.
    /// </summary>
    public class ContentPiece
    {
        #region Public-Members

        /// <summary>
        /// Offset of the piece's first byte in the object. Zero or greater.
        /// </summary>
        public long ObjectOffset
        {
            get
            {
                return _ObjectOffset;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(ObjectOffset));
                _ObjectOffset = value;
            }
        }

        /// <summary>
        /// Length of the piece in bytes. Greater than zero.
        /// </summary>
        public long Length
        {
            get
            {
                return _Length;
            }
            set
            {
                if (value <= 0) throw new ArgumentOutOfRangeException(nameof(Length), "A piece holds at least one byte.");
                _Length = value;
            }
        }

        /// <summary>
        /// The extent the bytes are in: a data extent (state <see cref="ExtentStateEnum.Piece"/>) or an earlier version's
        /// single extent. Never null or empty.
        /// </summary>
        public string ExtentId
        {
            get
            {
                return _ExtentId;
            }
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(ExtentId));
                _ExtentId = value;
            }
        }

        /// <summary>
        /// Offset of the piece's first byte in the extent's payload. Zero or greater.
        /// </summary>
        public long ExtentOffset
        {
            get
            {
                return _ExtentOffset;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(ExtentOffset));
                _ExtentOffset = value;
            }
        }

        /// <summary>
        /// CRC32C of the piece's bytes, or null when it is not known (a range of an older extent split by a later write,
        /// OQ7). Verified when the whole piece is read.
        /// </summary>
        public uint? Crc32c { get; set; } = null;

        /// <summary>
        /// Driver of the extent that holds the bytes. Filled when pieces are read for a read; not stored on the piece.
        /// </summary>
        public StorageDriverTypeEnum StorageDriver { get; set; } = StorageDriverTypeEnum.Distributed;

        /// <summary>
        /// Location of the file that holds the bytes (the extent's own, or the one it shares). Filled when pieces are read
        /// for a read; empty otherwise. Not stored on the piece.
        /// </summary>
        public string StorageLocation
        {
            get
            {
                return _StorageLocation;
            }
            set
            {
                _StorageLocation = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Memory mode: the immutable payload that holds the bytes (the piece reads it at <see cref="ExtentOffset"/>). Null in
        /// Durable mode. Copies of the piece share it.
        /// </summary>
        internal PepperX.Core.Memory.MemoryPayload? MemorySource { get; set; } = null;

        /// <summary>
        /// One past the piece's last byte in the object.
        /// </summary>
        public long ObjectEnd
        {
            get
            {
                return _ObjectOffset + _Length;
            }
        }

        #endregion

        #region Private-Members

        private long _ObjectOffset = 0;
        private long _Length = 1;
        private string _ExtentId = "ext_";
        private long _ExtentOffset = 0;
        private string _StorageLocation = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty piece.
        /// </summary>
        public ContentPiece()
        {
        }

        /// <summary>
        /// Instantiate a piece.
        /// </summary>
        /// <param name="objectOffset">Offset in the object.</param>
        /// <param name="length">Length in bytes, greater than zero.</param>
        /// <param name="extentId">Extent that holds the bytes.</param>
        /// <param name="extentOffset">Offset in the extent's payload.</param>
        /// <param name="crc32c">CRC32C of the bytes, or null.</param>
        /// <exception cref="ArgumentOutOfRangeException">An offset is negative or the length is not positive.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="extentId"/> is null or empty.</exception>
        public ContentPiece(long objectOffset, long length, string extentId, long extentOffset, uint? crc32c)
        {
            ObjectOffset = objectOffset;
            Length = length;
            ExtentId = extentId;
            ExtentOffset = extentOffset;
            Crc32c = crc32c;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Copy the piece.
        /// </summary>
        /// <returns>A copy.</returns>
        public ContentPiece Clone()
        {
            return new ContentPiece(_ObjectOffset, _Length, _ExtentId, _ExtentOffset, Crc32c)
            {
                StorageDriver = StorageDriver,
                StorageLocation = _StorageLocation,
                MemorySource = MemorySource
            };
        }

        #endregion
    }
}
