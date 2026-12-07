namespace PepperX.Core.DataTypes.Engine
{
    using System;

    /// <summary>
    /// The container an operation runs in: its id (what Durable rows and lock ids use), its name (what the
    /// services and events use), and the RESP database index mapped to it, if any (for keyspace notifications).
    /// Immutable.
    /// </summary>
    public sealed class DataTypeContainer
    {
        #region Public-Members

        /// <summary>
        /// Container id.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Container name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// RESP database index mapped to the container, or null when it has none.
        /// </summary>
        public int? DatabaseIndex { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="id">Container id.</param>
        /// <param name="name">Container name.</param>
        /// <param name="databaseIndex">RESP database index, or null.</param>
        public DataTypeContainer(string id, string name, int? databaseIndex = null)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            Id = id;
            Name = name;
            DatabaseIndex = databaseIndex;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override string ToString()
        {
            return Name;
        }

        #endregion
    }
}
