namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Strings;

    /// <summary>
    /// Strings operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Strings

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringSetResult> StringSetAsync(DataTypeContext context, StringSetRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetExAsync(DataTypeContext context, StringGetExRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetDeleteAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringMultiGetResult> StringMultiGetAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringMultiSetResult> StringMultiSetAsync(DataTypeContext context, StringMultiSetRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StringLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StringAppendAsync(DataTypeContext context, StringAppendRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringValueResult> StringGetRangeAsync(DataTypeContext context, StringGetRangeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StringSetRangeAsync(DataTypeContext context, StringSetRangeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringIncrementResult> StringIncrementAsync(DataTypeContext context, StringIncrementRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringIncrementFloatResult> StringIncrementFloatAsync(DataTypeContext context, StringIncrementFloatRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringIncrementExResult> StringIncrementExAsync(DataTypeContext context, StringIncrementExRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringLcsResult> StringLcsAsync(DataTypeContext context, StringLcsRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> StringDeleteIfAsync(DataTypeContext context, StringDeleteIfRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<StringDigestResult> StringDigestAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
