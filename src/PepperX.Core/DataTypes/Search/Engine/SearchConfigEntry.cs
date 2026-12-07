namespace PepperX.Core.DataTypes.Search.Engine
{
    /// <summary>
    /// One <c>FT.CONFIG</c> option: name, description, current value, and whether it can change at runtime.
    /// </summary>
    internal sealed class SearchConfigEntry
    {
        #region Internal-Members

        /// <summary>Option name.</summary>
        internal string Name { get; }

        /// <summary>Description (<c>FT.CONFIG HELP</c>).</summary>
        internal string Description { get; }

        /// <summary>Current value as text.</summary>
        internal string? Value { get; set; }

        /// <summary>Whether <c>FT.CONFIG SET</c> may change it.</summary>
        internal bool Modifiable { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="description">Description.</param>
        /// <param name="value">Value.</param>
        /// <param name="modifiable">Changeable at runtime.</param>
        internal SearchConfigEntry(string name, string description, string? value, bool modifiable)
        {
            Name = name;
            Description = description;
            Value = value;
            Modifiable = modifiable;
        }

        #endregion
    }
}
