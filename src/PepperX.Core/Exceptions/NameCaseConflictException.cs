namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a case-insensitive container already holds a name that differs from a new one only in case
    /// (FILE_PROTOCOLS_PLAN.md F14). Maps to HTTP 409.
    /// </summary>
    public class NameCaseConflictException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">The key whose name conflicts.</param>
        /// <param name="inner">Optional inner exception.</param>
        public NameCaseConflictException(string container, string key, Exception? inner = null)
            : base(ApiErrorEnum.NameCaseConflict, 409, "'" + RedisKeyCodec.Display(key) + "' differs only in case from a name that exists in its folder. Container '" + container + "' treats them as the same name.", inner)
        {
        }

        #endregion
    }
}
