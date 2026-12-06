namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Streams;

    /// <summary>
    /// Streams operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Streams

        /// <inheritdoc/>
        public Task<StreamAddResult> StreamAddAsync(DataTypeContext context, StreamAddRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamTrimAsync(DataTypeContext context, StreamTrimRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamEntriesResult> StreamRangeAsync(DataTypeContext context, StreamRangeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamDeleteAsync(DataTypeContext context, StreamIdsRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamCodesResult> StreamDeleteExAsync(DataTypeContext context, StreamDeleteExRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<OkResult> StreamSetIdAsync(DataTypeContext context, StreamSetIdRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamReadResult> StreamReadAsync(DataTypeContext context, StreamReadRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<OkResult> StreamGroupCreateAsync(DataTypeContext context, StreamGroupCreateRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<OkResult> StreamGroupSetIdAsync(DataTypeContext context, StreamGroupSetIdRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamGroupDestroyAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamConsumerCreateAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamConsumerDeleteAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamReadResult> StreamReadGroupAsync(DataTypeContext context, StreamReadGroupRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamAcknowledgeAsync(DataTypeContext context, StreamAcknowledgeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamCodesResult> StreamAcknowledgeDeleteAsync(DataTypeContext context, StreamAcknowledgeDeleteRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamNegativeAcknowledgeAsync(DataTypeContext context, StreamNegativeAcknowledgeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamPendingSummaryResult> StreamPendingSummaryAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamPendingRangeResult> StreamPendingRangeAsync(DataTypeContext context, StreamPendingRangeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamClaimResult> StreamClaimAsync(DataTypeContext context, StreamClaimRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamAutoClaimResult> StreamAutoClaimAsync(DataTypeContext context, StreamAutoClaimRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamInfoResult> StreamInfoAsync(DataTypeContext context, StreamInfoRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamGroupInfoResult> StreamGroupInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StreamConsumerInfoResult> StreamConsumerInfoAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
