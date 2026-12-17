namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The function libraries of a script scope at one moment.
    /// </summary>
    public class FunctionLibrarySet
    {
        #region Public-Members

        /// <summary>
        /// Epoch. It grows with each change.
        /// </summary>
        public long Epoch { get; }

        /// <summary>
        /// Sources by library name.
        /// </summary>
        public IReadOnlyDictionary<string, byte[]> Libraries { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="epoch">Epoch.</param>
        /// <param name="libraries">Sources by library name.</param>
        public FunctionLibrarySet(long epoch, IReadOnlyDictionary<string, byte[]> libraries)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(epoch);
            Epoch = epoch;
            Libraries = libraries ?? throw new ArgumentNullException(nameof(libraries));
        }

        #endregion
    }
}
