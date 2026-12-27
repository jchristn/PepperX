namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A byte range of a lock.
    /// </summary>
    public class FileStateRange
    {
        #region Public-Members

        /// <summary>
        /// First byte.
        /// </summary>
        public ulong Offset { get; set; } = 0;

        /// <summary>
        /// Bytes; for NFS, 0 is to the end of the file and beyond.
        /// </summary>
        public ulong Length { get; set; } = 0;

        /// <summary>
        /// No other lock may overlap it.
        /// </summary>
        public bool Exclusive { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileStateRange()
        {
        }

        #endregion
    }
}
