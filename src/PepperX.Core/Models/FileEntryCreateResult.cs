namespace PepperX.Core.Models
{
    /// <summary>
    /// The result of a create through the filesystem API: the entry, and whether it is new.
    /// </summary>
    public class FileEntryCreateResult
    {
        #region Public-Members

        /// <summary>
        /// The entry.
        /// </summary>
        public FileEntry Entry { get; set; } = new FileEntry();

        /// <summary>
        /// True when the entry was created; false when a request that is not exclusive found it already there.
        /// </summary>
        public bool Created { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileEntryCreateResult()
        {
        }

        #endregion
    }
}
