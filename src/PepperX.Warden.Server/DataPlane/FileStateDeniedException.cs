namespace PepperX.Warden.Server.DataPlane
{
    using System;

    /// <summary>
    /// A node refused a call about opens and locks for good, such as one about a container that is gone. Nothing was changed.
    /// </summary>
    internal sealed class FileStateDeniedException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">What the node said.</param>
        public FileStateDeniedException(string message) : base(message)
        {
        }
    }
}
