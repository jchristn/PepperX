namespace PepperX.Warden.Server.DataPlane
{
    using System.IO;

    /// <summary>
    /// A node refused a file request, or no node answered it. It is an <see cref="IOException"/>, which is what the NFS server maps to
    /// an I/O error; the status tells telemetry the two apart.
    /// </summary>
    public sealed class NodeRefusedException : IOException
    {
        /// <summary>
        /// The node's HTTP status, or 0 when no node answered.
        /// </summary>
        public int Status { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="status">HTTP status, or 0.</param>
        /// <param name="message">Message.</param>
        public NodeRefusedException(int status, string message) : base(message)
        {
            Status = status;
        }
    }
}
