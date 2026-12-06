namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;

    /// <summary>
    /// An APPLY or FILTER expression failed to parse or evaluate; the message is the error text Redis replies with.
    /// </summary>
    public sealed class SearchExpressionException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Error text.</param>
        public SearchExpressionException(string message) : base(message)
        {
        }

        #endregion
    }
}
