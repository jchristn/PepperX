namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.HyperLogLogs;

    /// <summary>
    /// HyperLogLogs operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-HyperLogLogs

        /// <inheritdoc/>
        public Task<BooleanResult> HyperLogLogAddAsync(DataTypeContext context, HyperLogLogAddRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> HyperLogLogCountAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<OkResult> HyperLogLogMergeAsync(DataTypeContext context, HyperLogLogMergeRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
