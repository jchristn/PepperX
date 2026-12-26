namespace PepperX.Core.FileState
{
    using System;

    /// <summary>
    /// An open whose share mode does not allow what another client wants to do.
    /// </summary>
    public sealed class FileShareHolder
    {
        #region Public-Members

        /// <summary>
        /// Protocol of the open: <c>Nfs</c> (which includes opens made through the state routes) or <c>Smb</c>.
        /// </summary>
        public string Protocol { get; }

        /// <summary>
        /// The client that holds the open.
        /// </summary>
        public string ClientId { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="clientId">Client.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public FileShareHolder(string protocol, string clientId)
        {
            Protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
            ClientId = clientId ?? throw new ArgumentNullException(nameof(clientId));
        }

        #endregion
    }
}
