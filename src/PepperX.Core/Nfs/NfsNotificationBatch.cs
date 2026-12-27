namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;

    /// <summary>
    /// A state store whose pending notifications are those one sender claimed. The library sends all that a store has, from every server
    /// that asks it to.
    /// </summary>
    internal sealed class NfsNotificationBatch : NfsStateForwarder
    {
        #region Private-Members

        private static readonly TimeSpan _Retry = TimeSpan.FromSeconds(5);
        private readonly IReadOnlyList<NfsStateClientNotification> _Claimed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The store.</param>
        /// <param name="claimed">What the sender claimed.</param>
        internal NfsNotificationBatch(INfsStateStore inner, IReadOnlyList<NfsStateClientNotification> claimed) : base(inner)
        {
            _Claimed = claimed;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override Task<IReadOnlyList<NfsStateClientNotification>> GetClientNotificationsAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(_Claimed);
        }

        /// <inheritdoc />
        public override async Task CompleteClientNotificationAsync(NfsStateClientNotification notification, CancellationToken cancellationToken)
        {
            while (true)
            {
                try
                {
                    await base.CompleteClientNotificationAsync(notification, cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
                {
                    // The client was told, and must not be told again because the store does not answer now.
                    await Task.Delay(_Retry, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
