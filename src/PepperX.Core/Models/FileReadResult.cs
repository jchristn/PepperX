namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The answer to a file read (archive/FILE_PROTOCOLS_PLAN.md FP2): the bytes, holes as zeros, and whether the read reached the end
    /// of the object.
    /// </summary>
    public class FileReadResult
    {
        #region Public-Members

        /// <summary>
        /// The bytes read; shorter than asked only at the end of the object. Never null.
        /// </summary>
        public byte[] Data
        {
            get
            {
                return _Data;
            }
            set
            {
                _Data = value ?? Array.Empty<byte>();
            }
        }

        /// <summary>
        /// Whether the read reached the end of the object.
        /// </summary>
        public bool Eof { get; set; } = false;

        /// <summary>
        /// The object's size as this controller sees it (with its uncommitted writes).
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        #endregion

        #region Private-Members

        private byte[] _Data = Array.Empty<byte>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileReadResult()
        {
        }

        #endregion
    }
}
