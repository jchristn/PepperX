namespace PepperX.Core.Exceptions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;

    /// <summary>
    /// Thrown when a write names a key that cannot be a file path (archive/FILE_PROTOCOLS_PLAN.md F15). Maps to HTTP 400, S3
    /// <c>InvalidObjectName</c>, and RESP <c>ERR invalid key '{key}': {reason}</c>.
    /// </summary>
    public class InvalidKeyException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// Why the key cannot be a file path.
        /// </summary>
        public InvalidKeyReasonEnum Reason { get; }

        /// <summary>
        /// The reason as text: what is wrong, and what to write instead.
        /// </summary>
        public string ReasonText { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="part">The offending part or path, or null.</param>
        /// <param name="inner">Optional inner exception.</param>
        public InvalidKeyException(string key, InvalidKeyReasonEnum reason, string? part, Exception? inner = null)
            : base(ApiErrorEnum.InvalidKey, 400, "Key '" + RedisKeyCodec.Display(key) + "' cannot be a file path: " + KeyRules.Describe(key, reason, part) + ".", inner)
        {
            Key = key;
            Reason = reason;
            ReasonText = KeyRules.Describe(key, reason, part);
            Context = new Dictionary<string, object>
            {
                { "Key", key },
                { "Reason", reason.ToString() }
            };
            if (part != null) Context["Part"] = part;
        }

        #endregion
    }
}
