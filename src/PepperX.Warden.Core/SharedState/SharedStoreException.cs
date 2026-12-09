namespace PepperX.Warden.Core.SharedState
{
    using System;

    /// <summary>
    /// The shared state store could not be reached or answered with an error.
    /// </summary>
    public class SharedStoreException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        public SharedStoreException(string message) : base(message)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="inner">Cause.</param>
        public SharedStoreException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
