namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Sets;

    /// <summary>
    /// Sets operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Sets

        /// <inheritdoc/>
        public Task<CountResult> SetAddAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SetRemoveAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetMembersAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SetContainsResult> SetContainsAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetPopAsync(DataTypeContext context, SetPopRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetRandomMemberAsync(DataTypeContext context, SetRandomMemberRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> SetMoveAsync(DataTypeContext context, SetMoveRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetCombineAsync(DataTypeContext context, SetCombineRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SetCombineStoreAsync(DataTypeContext context, SetCombineStoreRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> SetCombineCardinalityAsync(DataTypeContext context, SetCombineCardinalityRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<SetScanResult> SetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
