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

        /// <summary>
        /// Instantiate for a delete by name that only a snapshot of an earlier container of that name would match.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="snapshot">Snapshot name.</param>
        /// <param name="earlierId">Identifier of the earlier container's snapshot.</param>
        public SnapshotNotFoundException(string containerName, string snapshot, string earlierId)
            : base(ApiErrorEnum.SnapshotNotFound, 404, EarlierMessageOf(containerName, snapshot, earlierId))
        {
            PlainMessage = EarlierMessageOf(containerName, snapshot, earlierId);
        }

        #endregion

        #region Private-Methods

        private static string EarlierMessageOf(string containerName, string snapshot, string earlierId)
        {
            return MessageOf(containerName, snapshot, false) + " An earlier container of that name has one, which is deleted only by its identifier, '" + earlierId + "'.";
        }

        private static string MessageOf(string containerName, string snapshot, bool hint)
        {
            if (String.IsNullOrEmpty(containerName))
                return "No snapshot has identifier '" + snapshot + "'" + (hint ? "; list snapshots with GET /v1.0/snapshots." : ".");
            return "Container '" + containerName + "' has no snapshot named '" + snapshot + "'." + (hint ? " List its snapshots with GET /v1.0/containers/" + containerName + "/snapshots." : String.Empty);
        }

        #endregion
    }
}
