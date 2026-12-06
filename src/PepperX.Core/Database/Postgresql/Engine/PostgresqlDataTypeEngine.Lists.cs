namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Lists;

    /// <summary>
    /// Lists operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Lists

        /// <inheritdoc/>
        public Task<CountResult> ListPushAsync(DataTypeContext context, ListPushRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<ListElementsResult> ListPopAsync(DataTypeContext context, ListPopRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<ListMultiPopResult> ListMultiPopAsync(DataTypeContext context, ListMultiPopRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> ListLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<ListElementsResult> ListRangeAsync(DataTypeContext context, ListRangeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<ListElementResult> ListIndexAsync(DataTypeContext context, ListIndexRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<OkResult> ListSetAsync(DataTypeContext context, ListSetRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> ListInsertAsync(DataTypeContext context, ListInsertRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> ListRemoveAsync(DataTypeContext context, ListRemoveRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<OkResult> ListTrimAsync(DataTypeContext context, ListTrimRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<ListPositionResult> ListPositionAsync(DataTypeContext context, ListPositionRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<ListElementResult> ListMoveAsync(DataTypeContext context, ListMoveRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<ListElementsResult> ListMoveManyAsync(DataTypeContext context, ListMoveManyRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
