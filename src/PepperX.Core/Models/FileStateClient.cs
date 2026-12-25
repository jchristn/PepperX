namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A registered protocol client record.
    /// </summary>
    public class FileStateClient
    {
        #region Public-Members

        /// <summary>
        /// Client identifier.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// Client identity.
        /// </summary>
        public string Owner { get; set; } = String.Empty;

        /// <summary>
        /// Protocol.
        /// </summary>
        public string Protocol { get; set; } = String.Empty;

        /// <summary>
        /// Server instance that holds the client's state (this controller's).
        /// </summary>
        public string InstanceId { get; set; } = String.Empty;

        /// <summary>
        /// When the client's state lapses unless renewed.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileStateClient()
        {
        }

        #endregion
    }
}
