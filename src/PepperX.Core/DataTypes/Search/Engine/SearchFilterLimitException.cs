namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;

    /// <summary>
    /// The <c>FILTER</c> of an index needed more memory than <see cref="SearchFilterBudget"/> allows for one document. The document is
    /// not indexed, and counts as an indexing failure.
    /// </summary>
    internal sealed class SearchFilterLimitException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Error text, as <c>FT.INFO</c> shows it.</param>
        internal SearchFilterLimitException(string message) : base(message)
        {
        }

        #endregion
    }
}
