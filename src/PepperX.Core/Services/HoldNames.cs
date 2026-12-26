namespace PepperX.Core.Services
{
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// Containers and paths already read for one answer that lists opens and locks.
    /// </summary>
    internal sealed class HoldNames
    {
        #region Internal-Members

        /// <summary>
        /// Containers by ID, null for one that is gone.
        /// </summary>
        internal Dictionary<string, Container?> Containers { get; } = new Dictionary<string, Container?>(System.StringComparer.Ordinal);

        /// <summary>
        /// Paths by container and object ID, null for a file without one.
        /// </summary>
        internal Dictionary<string, string?> Paths { get; } = new Dictionary<string, string?>(System.StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal HoldNames()
        {
        }

        #endregion
    }
}
