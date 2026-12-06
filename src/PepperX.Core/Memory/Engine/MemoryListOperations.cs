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
    /// Memory-mode operations for lists (<see cref="IListEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemoryListOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryListOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IListEngine.ListPushAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> ListPushAsync(DataTypeContext context, ListPushRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListPushAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<ListElementsResult> ListPopAsync(DataTypeContext context, ListPopRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListPopAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListMultiPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<ListMultiPopResult> ListMultiPopAsync(DataTypeContext context, ListMultiPopRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListMultiPopAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> ListLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListLengthAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<ListElementsResult> ListRangeAsync(DataTypeContext context, ListRangeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListRangeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListIndexAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<ListElementResult> ListIndexAsync(DataTypeContext context, ListIndexRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListIndexAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<OkResult> ListSetAsync(DataTypeContext context, ListSetRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListSetAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListInsertAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> ListInsertAsync(DataTypeContext context, ListInsertRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListInsertAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListRemoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> ListRemoveAsync(DataTypeContext context, ListRemoveRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListRemoveAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListTrimAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<OkResult> ListTrimAsync(DataTypeContext context, ListTrimRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListTrimAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListPositionAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<ListPositionResult> ListPositionAsync(DataTypeContext context, ListPositionRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListPositionAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<ListElementResult> ListMoveAsync(DataTypeContext context, ListMoveRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListMoveAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="IListEngine.ListMoveManyAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<ListElementsResult> ListMoveManyAsync(DataTypeContext context, ListMoveManyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("ListMoveManyAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
