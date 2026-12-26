namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Net;

    /// <summary>
    /// What reading the start of a relayed connection found: the client address from a PROXY header, or null, and bytes
    /// read that were not a header and must still be forwarded.
    /// </summary>
    internal sealed class ProxyHeaderResult
    {
        #region Internal-Members

        /// <summary>
        /// Client address from the header, or null.
        /// </summary>
        internal IPAddress? Address { get; }

        /// <summary>
        /// Bytes to forward before relaying.
        /// </summary>
        internal byte[] Remainder { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="address">Client address, or null.</param>
        /// <param name="remainder">Bytes to forward.</param>
        internal ProxyHeaderResult(IPAddress? address, byte[] remainder)
        {
            Address = address;
            Remainder = remainder ?? Array.Empty<byte>();
        }

        #endregion
    }
}
