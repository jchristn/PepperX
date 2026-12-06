namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for streams (<see cref="IStreamEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryStreamOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryStreamOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamAddResult> StreamAddAsync(DataTypeContext context, StreamAddRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamAddAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamTrimAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamTrimAsync(DataTypeContext context, StreamTrimRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamTrimAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamLengthAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamEntriesResult> StreamRangeAsync(DataTypeContext context, StreamRangeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamRangeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamDeleteAsync(DataTypeContext context, StreamIdsRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamDeleteAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamDeleteExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamCodesResult> StreamDeleteExAsync(DataTypeContext context, StreamDeleteExRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamDeleteExAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamSetIdAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<OkResult> StreamSetIdAsync(DataTypeContext context, StreamSetIdRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamSetIdAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamReadAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamReadResult> StreamReadAsync(DataTypeContext context, StreamReadRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamReadAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupCreateAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<OkResult> StreamGroupCreateAsync(DataTypeContext context, StreamGroupCreateRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamGroupCreateAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupSetIdAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<OkResult> StreamGroupSetIdAsync(DataTypeContext context, StreamGroupSetIdRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamGroupSetIdAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupDestroyAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamGroupDestroyAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamGroupDestroyAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamConsumerCreateAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamConsumerCreateAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamConsumerCreateAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamConsumerDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamConsumerDeleteAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamConsumerDeleteAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamReadGroupAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamReadResult> StreamReadGroupAsync(DataTypeContext context, StreamReadGroupRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamReadGroupAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAcknowledgeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamAcknowledgeAsync(DataTypeContext context, StreamAcknowledgeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamAcknowledgeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAcknowledgeDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamCodesResult> StreamAcknowledgeDeleteAsync(DataTypeContext context, StreamAcknowledgeDeleteRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamAcknowledgeDeleteAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamNegativeAcknowledgeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> StreamNegativeAcknowledgeAsync(DataTypeContext context, StreamNegativeAcknowledgeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamNegativeAcknowledgeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamPendingSummaryAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamPendingSummaryResult> StreamPendingSummaryAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamPendingSummaryAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamPendingRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamPendingRangeResult> StreamPendingRangeAsync(DataTypeContext context, StreamPendingRangeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamPendingRangeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamClaimAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamClaimResult> StreamClaimAsync(DataTypeContext context, StreamClaimRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamClaimAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAutoClaimAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamAutoClaimResult> StreamAutoClaimAsync(DataTypeContext context, StreamAutoClaimRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamAutoClaimAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamInfoAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamInfoResult> StreamInfoAsync(DataTypeContext context, StreamInfoRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamInfoAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupInfoAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamGroupInfoResult> StreamGroupInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamGroupInfoAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamConsumerInfoAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<StreamConsumerInfoResult> StreamConsumerInfoAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token)
        {
            throw new NotImplementedException("StreamConsumerInfoAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
