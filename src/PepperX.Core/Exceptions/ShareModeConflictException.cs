namespace PepperX.Core.Exceptions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;

    /// <summary>
    /// A file that an NFS or SMB client has open without sharing the access the request needs (archive/FILE_PROTOCOLS_PLAN.md FP6.7,
    /// FP6.8).
    /// </summary>
    public sealed class ShareModeConflictException : FileSystemException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="key">Key or path of the file.</param>
        /// <param name="holder">Who has it open.</param>
        /// <param name="access">The access that is not shared.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ShareModeConflictException(string key, FileShareHolder holder, FileShareAccessEnum access)
            : base(ApiErrorEnum.ShareModeConflict, 409, Text(key, holder, access), new Dictionary<string, object> { ["Holder"] = holder.ClientId })
        {
        }

        #endregion

        #region Private-Methods

        private static string Text(string key, FileShareHolder holder, FileShareAccessEnum access)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(holder);
            return "'" + RedisKeyCodec.Display(key) + "' is open by " + holder.Protocol + " client " + holder.ClientId + ", which does not allow " + access.ToString().ToLowerInvariant() + ". Retry after it is closed.";
        }

        #endregion
    }
}
