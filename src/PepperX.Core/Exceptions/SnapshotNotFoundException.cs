namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// No snapshot of the container has the name or identifier (404 <c>SnapshotNotFound</c>).
    /// </summary>
    public class SnapshotNotFoundException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The message without the REST route hint, for protocols that are not REST (RESP, WebSocket, MCP).
        /// </summary>
        public string PlainMessage { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. With an empty <paramref name="containerName"/> the snapshot was looked up by identifier alone.
        /// </summary>
        /// <param name="containerName">Container name, or empty for a lookup by identifier.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        public SnapshotNotFoundException(string containerName, string snapshot)
            : base(ApiErrorEnum.SnapshotNotFound, 404, MessageOf(containerName, snapshot, true))
        {
            PlainMessage = MessageOf(containerName, snapshot, false);
        }

        #endregion

        #region Private-Methods

        private static string MessageOf(string containerName, string snapshot, bool hint)
        {
            if (String.IsNullOrEmpty(containerName))
                return "No snapshot has identifier '" + snapshot + "'" + (hint ? "; list snapshots with GET /v1.0/snapshots." : ".");
            return "Container '" + containerName + "' has no snapshot named '" + snapshot + "'." + (hint ? " List its snapshots with GET /v1.0/containers/" + containerName + "/snapshots." : String.Empty);
        }

        #endregion
    }
}
