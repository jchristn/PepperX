namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A caching grant held through the filesystem state routes.
    /// </summary>
    public class FileGrant
    {
        #region Public-Members

        /// <summary>
        /// Grant identifier, for <c>DELETE .../fs/state/grants/{grantId}</c>.
        /// </summary>
        public string GrantId { get; set; } = String.Empty;

        /// <summary>
        /// The file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Client holding the grant.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// Kind of grant.
        /// </summary>
        public FileGrantKindEnum Kind { get; set; } = FileGrantKindEnum.ReadDelegation;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileGrant()
        {
        }

        #endregion
    }
}
