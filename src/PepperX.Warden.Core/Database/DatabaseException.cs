namespace PepperX.Warden.Core.Database
{
    using System;

    /// <summary>
    /// Thrown when Warden's database cannot be reached, initialized, or migrated.
    /// </summary>
    public class DatabaseException : Exception
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">What failed.</param>
        public DatabaseException(string message) : base(message)
        {
        }

        /// <summary>
        /// Instantiate the exception with a cause.
        /// </summary>
        /// <param name="message">What failed.</param>
        /// <param name="inner">The cause.</param>
        public DatabaseException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
