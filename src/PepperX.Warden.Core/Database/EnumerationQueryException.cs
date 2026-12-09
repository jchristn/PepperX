namespace PepperX.Warden.Core.Database
{
    using System;

    /// <summary>
    /// Thrown when an enumeration query cannot be run as given (an unknown continuation token, or an ordering the
    /// resource does not support). Routes answer it with 400.
    /// </summary>
    public class EnumerationQueryException : Exception
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">What is wrong with the query.</param>
        public EnumerationQueryException(string message) : base(message)
        {
        }
    }
}
