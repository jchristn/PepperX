namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a referenced object key does not exist in a container. Maps to HTTP 404.
    /// </summary>
    public class ObjectNotFoundException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception for a container and key.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key that was not found.</param>
        public ObjectNotFoundException(string container, string key)
            : base(ApiErrorEnum.NotFound, 404, "Object '" + key + "' was not found in container '" + container + "'.")
        {
        }

        /// <summary>
        /// Instantiate with a message of the caller's (for example, a key a snapshot does not hold).
        /// </summary>
        /// <param name="message">Message.</param>
        protected ObjectNotFoundException(string message)
            : base(ApiErrorEnum.NotFound, 404, message)
        {
        }

        #endregion
    }
}
