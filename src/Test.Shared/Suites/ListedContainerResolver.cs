namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A container resolver over a fixed list: database n is the n-th container. With an empty list it maps
    /// nothing and lists nothing (as a resolver that predates <c>FLUSHALL</c>).
    /// </summary>
    internal sealed class ListedContainerResolver : IDataTypeContainerResolver
    {
        #region Private-Members

        private readonly List<DataTypeContainer> _Containers;
        private readonly bool _List;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containers">Containers, in database order.</param>
        /// <param name="list">Whether <see cref="ListDatabasesAsync"/> lists them (false: it lists none).</param>
        internal ListedContainerResolver(List<DataTypeContainer> containers, bool list)
        {
            _Containers = containers;
            _List = list;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
        {
            if (databaseIndex < 0 || databaseIndex >= _Containers.Count) return Task.FromResult<DataTypeContainer?>(null);
            return Task.FromResult<DataTypeContainer?>(_Containers[databaseIndex]);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<DataTypeContainer>> ListDatabasesAsync(CancellationToken token = default)
        {
            IReadOnlyList<DataTypeContainer> listed = _List ? new List<DataTypeContainer>(_Containers) : new List<DataTypeContainer>();
            return Task.FromResult(listed);
        }

        #endregion
    }
}
