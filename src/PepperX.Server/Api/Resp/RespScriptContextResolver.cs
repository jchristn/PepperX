namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// Finds the databases that a <see cref="ScriptContext"/> names. It never creates a container: a name that the proxy sent may
    /// be one that has been deleted since. Thread-safe.
    /// </summary>
    internal sealed class RespScriptContextResolver : IDataTypeContainerResolver
    {
        #region Private-Members

        private readonly RespProtocolHandler _Handler;
        private readonly IReadOnlyDictionary<int, string> _Databases;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">The RESP handler.</param>
        /// <param name="databases">Container names by database number.</param>
        internal RespScriptContextResolver(RespProtocolHandler handler, IReadOnlyDictionary<int, string> databases)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _Databases = databases ?? throw new ArgumentNullException(nameof(databases));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public async Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
        {
            if (!_Databases.TryGetValue(databaseIndex, out string? name)) return null;
            return await _Handler.ResolveContainerAsync(name, false, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public async Task<IReadOnlyList<DataTypeContainer>> ListDatabasesAsync(CancellationToken token = default)
        {
            List<DataTypeContainer> list = new List<DataTypeContainer>(_Databases.Count);
            foreach (string name in _Databases.Values)
            {
                DataTypeContainer? container = await _Handler.ResolveContainerAsync(name, false, token).ConfigureAwait(false);
                if (container != null) list.Add(container);
            }
            return list;
        }

        #endregion
    }
}
