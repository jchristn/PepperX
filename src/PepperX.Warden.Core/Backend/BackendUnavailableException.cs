namespace PepperX.Warden.Core.Backend
{
    using System;

    /// <summary>
    /// A PepperX node could not answer a call whose result has no partial form (a container listing).
    /// </summary>
    public class BackendUnavailableException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        public BackendUnavailableException()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        public BackendUnavailableException(string message) : base(message)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="inner">Inner exception.</param>
        public BackendUnavailableException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
