namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a conditional write or delete (S3_IMPROVEMENTS_PLAN.md S13) finds that its <c>If-Match</c> or
    /// <c>If-None-Match</c> does not hold for the key's current object: <c>If-None-Match: *</c> on a key that has an
    /// object, or an <c>If-Match</c> entity tag that differs from the object's ETag. Nothing is written. Maps to HTTP
    /// 412 (S3 <c>PreconditionFailed</c>).
    /// </summary>
    public class PreconditionFailedException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The header whose condition failed (<c>If-Match</c> or <c>If-None-Match</c>).
        /// </summary>
        public string Condition { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="key">Object key.</param>
        /// <param name="condition">The header whose condition failed.</param>
        /// <exception cref="ArgumentNullException"><paramref name="condition"/> is null.</exception>
        public PreconditionFailedException(string key, string condition)
            : base(ApiErrorEnum.PreconditionFailed, 412, "At least one of the pre-conditions you specified did not hold (" + condition + ") for key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(key ?? String.Empty) + "'.")
        {
            Condition = condition ?? throw new ArgumentNullException(nameof(condition));
        }

        #endregion
    }
}
