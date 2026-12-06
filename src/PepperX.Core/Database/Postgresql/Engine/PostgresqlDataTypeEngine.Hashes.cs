namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Hashes;

    /// <summary>
    /// Hashes operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Hashes

        /// <inheritdoc/>
        public Task<CountResult> HashSetAsync(DataTypeContext context, HashSetRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashValuesResult> HashGetAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashEntriesResult> HashGetAllAsync(DataTypeContext context, HashGetAllRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> HashDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> HashExistsAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> HashLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> HashStringLengthAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashIncrementResult> HashIncrementAsync(DataTypeContext context, HashIncrementRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashIncrementFloatResult> HashIncrementFloatAsync(DataTypeContext context, HashIncrementFloatRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashEntriesResult> HashRandomFieldAsync(DataTypeContext context, HashRandomFieldRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashScanResult> HashScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashValuesResult> HashGetDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashValuesResult> HashGetExAsync(DataTypeContext context, HashGetExRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> HashSetExAsync(DataTypeContext context, HashSetExRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashFieldCodesResult> HashFieldExpireAsync(DataTypeContext context, HashFieldExpireRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashFieldCodesResult> HashFieldPersistAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<HashFieldExpiryResult> HashFieldExpiryAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
