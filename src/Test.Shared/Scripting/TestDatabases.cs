namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Sixteen databases, each with its own container.
    /// </summary>
    internal sealed class TestDatabases : IDataTypeContainerResolver
    {
        #region Private-Members

        private readonly List<DataTypeContainer> _Containers = new List<DataTypeContainer>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal TestDatabases()
        {
            for (int i = 0; i < 16; i++) _Containers.Add(new DataTypeContainer("con_script" + i, "script-" + i));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
        {
            return Task.FromResult<DataTypeContainer?>(databaseIndex >= 0 && databaseIndex < _Containers.Count ? _Containers[databaseIndex] : null);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<DataTypeContainer>> ListDatabasesAsync(CancellationToken token = default)
        {
            return Task.FromResult<IReadOnlyList<DataTypeContainer>>(_Containers);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A context for a database.
        /// </summary>
        /// <param name="index">Database index.</param>
        /// <returns>Context.</returns>
        internal DataTypeContext Context(int index)
        {
            return new DataTypeContext(_Containers[index]) { ContainerResolver = this };
        }

        #endregion
    }
}
