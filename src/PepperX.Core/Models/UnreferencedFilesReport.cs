namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Extent files that no database row names (D37). They are reported and never deleted: a missing row does not
    /// prove a file is garbage (the database may be a restored older copy).
    /// </summary>
    public class UnreferencedFilesReport
    {
        #region Public-Members

        /// <summary>
        /// Files found.
        /// </summary>
        public long Files { get; set; } = 0;

        /// <summary>
        /// Payload bytes of those files (from their headers; 0 for an unreadable header).
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Locations of the files, up to the caller's cap. Never null.
        /// </summary>
        public List<string> Locations
        {
            get
            {
                return _Locations;
            }
            set
            {
                _Locations = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Locations = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty report.
        /// </summary>
        public UnreferencedFilesReport()
        {
        }

        #endregion
    }
}
