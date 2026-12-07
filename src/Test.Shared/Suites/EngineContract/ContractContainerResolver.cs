namespace Test.Shared.Suites.EngineContract
{
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The default T-ENG database map: indexes 0 to 15 are containers <c>teng-db&lt;n&gt;</c>; any other index is
    /// unmapped, so <c>MOVE</c> and <c>COPY ... DB</c> report <c>ERR DB index is out of range</c>.
    /// </summary>
    internal sealed class ContractContainerResolver : IDataTypeContainerResolver
    {
        #region Public-Members

        /// <summary>Databases mapped.</summary>
        internal const int Databases = 16;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The container for a database index.
        /// </summary>
        /// <param name="index">Database index.</param>
        /// <returns>Container.</returns>
        internal static DataTypeContainer Container(int index)
        {
            string id = "teng-db" + index.ToString(CultureInfo.InvariantCulture);
            return new DataTypeContainer(id, id, index);
        }

        /// <inheritdoc/>
        public Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
        {
            if (databaseIndex < 0 || databaseIndex >= Databases) return Task.FromResult<DataTypeContainer?>(null);
            return Task.FromResult<DataTypeContainer?>(Container(databaseIndex));
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<DataTypeContainer>> ListDatabasesAsync(CancellationToken token = default)
        {
            List<DataTypeContainer> all = new List<DataTypeContainer>(Databases);
            for (int i = 0; i < Databases; i++) all.Add(Container(i));
            return Task.FromResult<IReadOnlyList<DataTypeContainer>>(all);
        }

        #endregion
    }
}
