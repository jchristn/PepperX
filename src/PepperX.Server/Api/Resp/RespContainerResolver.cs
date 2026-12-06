namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The RESP layer's database resolver for the engine: maps a database index to its container (the container
    /// that claims the index, or the default <c>{prefix}{index}</c> container, created on first use), for
    /// <c>MOVE</c>, <c>COPY ... DB</c>, and <c>FLUSHALL</c>.
    /// </summary>
    public sealed class RespContainerResolver : IDataTypeContainerResolver
    {
        #region Private-Members

        private readonly RespProtocolHandler _Handler;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">The RESP handler.</param>
        internal RespContainerResolver(RespProtocolHandler handler)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public async Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
        {
            if (databaseIndex < 0 || databaseIndex >= _Handler.Settings.Resp.DatabaseCount) return null;
            return await _Handler.ResolveDatabaseAsync(databaseIndex, true, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public async Task<IReadOnlyList<DataTypeContainer>> ListDatabasesAsync(CancellationToken token = default)
        {
            List<DataTypeContainer> list = new List<DataTypeContainer>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _Handler.Settings.Resp.DatabaseCount; i++)
            {
                DataTypeContainer? container = await _Handler.ResolveDatabaseAsync(i, false, token).ConfigureAwait(false);
                if (container != null && seen.Add(container.Id)) list.Add(container);
            }
            return list;
        }

        #endregion
    }
}
