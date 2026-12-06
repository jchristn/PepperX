namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Bits;

    /// <summary>
    /// Bits operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Bits

        /// <inheritdoc/>
        public Task<BitValueResult> BitSetAsync(DataTypeContext context, BitSetRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BitValueResult> BitGetAsync(DataTypeContext context, BitGetRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> BitCountAsync(DataTypeContext context, BitCountRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> BitPositionAsync(DataTypeContext context, BitPositionRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<CountResult> BitOperationAsync(DataTypeContext context, BitOperationRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BitFieldResult> BitFieldAsync(DataTypeContext context, BitFieldRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public Task<BitOffsetsResult> BitRangeIntArrayAsync(DataTypeContext context, BitRangeIntArrayRequest request, CancellationToken token = default)
        {
            throw new NotImplementedException();
        }
        #endregion
    }
}
