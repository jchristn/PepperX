namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// An open recorded through the filesystem state routes, or the holder of a conflicting one.
    /// </summary>
    public class FileOpen
    {
        #region Public-Members

        /// <summary>
        /// Open identifier, for <c>DELETE .../fs/state/opens/{openId}</c>.
        /// </summary>
        public string OpenId { get; set; } = String.Empty;

        /// <summary>
        /// The file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Client holding the open.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// Open owner within the client.
        /// </summary>
        public string Owner { get; set; } = String.Empty;

        /// <summary>
        /// Access held.
        /// </summary>
        public FileShareModeEnum Access { get; set; } = FileShareModeEnum.Read;

        /// <summary>
        /// Access denied to others.
        /// </summary>
        public FileShareModeEnum Deny { get; set; } = FileShareModeEnum.None;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileOpen()
        {
        }

        #endregion
    }
}
