namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// What a release did.
    /// </summary>
    public class FileHoldReleaseResult
    {
        #region Public-Members

        /// <summary>
        /// How many opens and locks were released.
        /// </summary>
        public int Released { get; set; } = 0;

        /// <summary>
        /// How many wait for the server that serves the client.
        /// </summary>
        public int Pending { get; set; } = 0;

        /// <summary>
        /// How many could not be released.
        /// </summary>
        public int Failed { get; set; } = 0;

        /// <summary>
        /// Each open and lock with its outcome.
        /// </summary>
        public List<FileHoldReleaseItem> Items
        {
            get
            {
                return _Items;
            }
            set
            {
                _Items = value ?? new List<FileHoldReleaseItem>();
            }
        }

        #endregion

        #region Private-Members

        private List<FileHoldReleaseItem> _Items = new List<FileHoldReleaseItem>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldReleaseResult()
        {
        }

        #endregion
    }
}
