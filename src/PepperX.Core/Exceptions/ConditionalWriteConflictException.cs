namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a conditional write or delete (S3_IMPROVEMENTS_PLAN.md S13) loses a race: its condition held when it
    /// was evaluated, but another write or delete changed the key's current object before this one committed. Nothing is
    /// written; the client re-reads the object and retries. Maps to HTTP 409 (S3 <c>ConditionalRequestConflict</c>).
    /// </summary>
    public class ConditionalWriteConflictException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="key">Object key.</param>
        public ConditionalWriteConflictException(string key)
            : base(ApiErrorEnum.Conflict, 409, "A conflicting operation changed key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(key ?? String.Empty) + "' while this conditional request was in progress; retry.")
        {
        }

        #endregion
    }
}
