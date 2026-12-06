namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.SortedSets;

    /// <summary>
    /// SortedSets operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-SortedSets

        /// <inheritdoc/>
        public Task<SortedSetAddResult> SortedSetAddAsync(DataTypeContext context, SortedSetAddRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetRemoveAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetScoresResult> SortedSetScoreAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetRankResult> SortedSetRankAsync(DataTypeContext context, SortedSetRankRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetCountAsync(DataTypeContext context, SortedSetCountRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetLexCountAsync(DataTypeContext context, SortedSetLexCountRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetRangeAsync(DataTypeContext context, SortedSetRangeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetRangeStoreAsync(DataTypeContext context, SortedSetRangeStoreRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetRemoveRangeAsync(DataTypeContext context, SortedSetRemoveRangeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetPopAsync(DataTypeContext context, SortedSetPopRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetMultiPopResult> SortedSetMultiPopAsync(DataTypeContext context, SortedSetMultiPopRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetRandomMemberAsync(DataTypeContext context, SortedSetRandomMemberRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetCombineAsync(DataTypeContext context, SortedSetCombineRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetCombineStoreAsync(DataTypeContext context, SortedSetCombineStoreRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetIntersectCardinalityAsync(DataTypeContext context, SortedSetIntersectCardinalityRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetScanResult> SortedSetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetMoveAsync(DataTypeContext context, SortedSetMoveRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetMoveMembersAsync(DataTypeContext context, SortedSetMoveMembersRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
