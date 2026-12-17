namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A command to block in the <see cref="BlockingRegistry"/>: the client, the keys it waits on, the timeout, and
    /// the retry that tries to serve it.
    /// </summary>
    public sealed class BlockingRequest
    {
        #region Public-Members

        /// <summary>
        /// The client id (<c>CLIENT UNBLOCK</c> addresses it).
        /// </summary>
        public long ClientId { get; set; } = 0;

        /// <summary>
        /// The keys whose changes may serve the command.
        /// </summary>
        public List<DataTypeLockKey> Keys { get; set; } = new List<DataTypeLockKey>();

        /// <summary>
        /// Timeout in seconds; 0 waits forever.
        /// </summary>
        public double TimeoutSeconds { get; set; } = 0;

        /// <summary>
        /// The retry: runs the command once without blocking and returns its reply, or null when there is still
        /// nothing to serve.
        /// </summary>
        public Func<CancellationToken, Task<CommandReply?>> Attempt { get; set; } = _ => Task.FromResult<CommandReply?>(null);

        /// <summary>
        /// Whether a change to a key should also be offered to later waiters when an earlier one finds nothing
        /// (stream and time series readers wait for different positions; list and sorted-set pops do not).
        /// </summary>
        public bool ServeAllOnSignal { get; set; } = false;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Place in the order of arrival, given by the registry. A command that blocks again because its container was replaced
        /// passes the value on to keep its place. 0 until the request has blocked.
        /// </summary>
        internal long Arrival { get; set; } = 0;

        #endregion
    }
}
