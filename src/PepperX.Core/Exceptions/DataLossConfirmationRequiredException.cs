namespace PepperX.Core.Exceptions
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// The operation would discard data and was not confirmed (for example restarting a Memory-mode node
    /// without <c>confirmDataLoss=true</c>). Maps to HTTP 409.
    /// </summary>
    public class DataLossConfirmationRequiredException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message stating what would be lost and how to confirm.</param>
        public DataLossConfirmationRequiredException(string message)
            : base(ApiErrorEnum.DataLossConfirmationRequired, 409, message)
        {
        }

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message stating what would be lost and how to confirm.</param>
        /// <param name="context">What would be lost, in numbers.</param>
        public DataLossConfirmationRequiredException(string message, Dictionary<string, object> context)
            : this(message)
        {
            Context = context;
        }

        #endregion
    }
}
