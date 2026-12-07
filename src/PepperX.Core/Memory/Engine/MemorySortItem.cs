namespace PepperX.Core.Memory.Engine
{
    using System;

    /// <summary>
    /// One element being sorted by <c>SORT</c>: the element, its numeric score, and its <c>BY</c> value for an
    /// <c>ALPHA</c> sort.
    /// </summary>
    internal sealed class MemorySortItem
    {
        #region Public-Members

        /// <summary>
        /// The element.
        /// </summary>
        internal byte[] Element { get; }

        /// <summary>
        /// Numeric score (numeric sorts).
        /// </summary>
        internal double Score { get; set; }

        /// <summary>
        /// Comparison bytes for an <c>ALPHA</c> sort by pattern, or null when the pattern's key is missing.
        /// </summary>
        internal byte[]? CompareBytes { get; set; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="element">Element.</param>
        internal MemorySortItem(byte[] element)
        {
            Element = element ?? throw new ArgumentNullException(nameof(element));
        }

        #endregion
    }
}
