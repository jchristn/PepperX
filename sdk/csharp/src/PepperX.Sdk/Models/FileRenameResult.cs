namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The outcome of a rename.
    /// </summary>
    public class FileRenameResult
    {
        #region Public-Members

        /// <summary>
        /// The object that moved; its ID does not change.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The folder it is in now.
        /// </summary>
        public long ParentId { get; set; } = 0;

        /// <summary>
        /// Its name now.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Its path now.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The object the rename replaced, or null.
        /// </summary>
        public long? ReplacedObjectId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileRenameResult()
        {
        }

        #endregion
    }
}
