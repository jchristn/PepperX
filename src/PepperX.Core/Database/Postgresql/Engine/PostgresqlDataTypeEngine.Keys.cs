namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;

    /// <summary>
    /// Keys operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Keys

        /// <inheritdoc/>
        public Task<CountResult> KeyDeleteAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> KeyExistsAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> KeyTouchAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeyTypeResult> KeyTypeAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyRenameAsync(DataTypeContext context, KeyRenameRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyCopyAsync(DataTypeContext context, KeyCopyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyMoveAsync(DataTypeContext context, KeyMoveRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyExpireAsync(DataTypeContext context, KeyExpireRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyPersistAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeyExpiryResult> KeyExpiryAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeyScanResult> KeyScanAsync(DataTypeContext context, KeyScanRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeyListResult> KeyListAsync(DataTypeContext context, KeyPatternRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeyRandomResult> KeyRandomAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> KeyCountAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<OkResult> KeyFlushAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeyObjectResult> KeyObjectAsync(DataTypeContext context, KeyObjectRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeyMemoryUsageResult> KeyMemoryUsageAsync(DataTypeContext context, KeyMemoryUsageRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<KeySortResult> KeySortAsync(DataTypeContext context, KeySortRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
