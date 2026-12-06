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
    /// Memory-mode operations for sorted sets (<see cref="ISortedSetEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// </summary>
    internal sealed class MemorySortedSetOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemorySortedSetOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetAddResult> SortedSetAddAsync(DataTypeContext context, SortedSetAddRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetAddAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRemoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetRemoveAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetRemoveAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetCardinalityAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetScoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetScoresResult> SortedSetScoreAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetScoreAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRankAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetRankResult> SortedSetRankAsync(DataTypeContext context, SortedSetRankRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetRankAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetCountAsync(DataTypeContext context, SortedSetCountRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetCountAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetLexCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetLexCountAsync(DataTypeContext context, SortedSetLexCountRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetLexCountAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetEntriesResult> SortedSetRangeAsync(DataTypeContext context, SortedSetRangeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetRangeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRangeStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetRangeStoreAsync(DataTypeContext context, SortedSetRangeStoreRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetRangeStoreAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRemoveRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetRemoveRangeAsync(DataTypeContext context, SortedSetRemoveRangeRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetRemoveRangeAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetEntriesResult> SortedSetPopAsync(DataTypeContext context, SortedSetPopRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetPopAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetMultiPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetMultiPopResult> SortedSetMultiPopAsync(DataTypeContext context, SortedSetMultiPopRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetMultiPopAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRandomMemberAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetEntriesResult> SortedSetRandomMemberAsync(DataTypeContext context, SortedSetRandomMemberRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetRandomMemberAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCombineAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetEntriesResult> SortedSetCombineAsync(DataTypeContext context, SortedSetCombineRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetCombineAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCombineStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetCombineStoreAsync(DataTypeContext context, SortedSetCombineStoreRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetCombineStoreAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetIntersectCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<CountResult> SortedSetIntersectCardinalityAsync(DataTypeContext context, SortedSetIntersectCardinalityRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetIntersectCardinalityAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetScanResult> SortedSetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetScanAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetEntriesResult> SortedSetMoveAsync(DataTypeContext context, SortedSetMoveRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetMoveAsync is not implemented in Memory mode yet.");
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetMoveMembersAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetEntriesResult> SortedSetMoveMembersAsync(DataTypeContext context, SortedSetMoveMembersRequest request, CancellationToken token)
        {
            throw new NotImplementedException("SortedSetMoveMembersAsync is not implemented in Memory mode yet.");
        }

        #endregion
    }
}
