namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// Thrown when Warden's settings cannot be loaded or do not allow a safe start (for example a missing token key).
    /// </summary>
    public class WardenConfigurationException : Exception
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">What is wrong and how to fix it.</param>
        public WardenConfigurationException(string message) : base(message)
        {
        }

        /// <summary>
        /// Instantiate the exception with a cause.
        /// </summary>
        /// <param name="message">What is wrong and how to fix it.</param>
        /// <param name="inner">The cause.</param>
        public WardenConfigurationException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
