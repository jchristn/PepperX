namespace PepperX.Core.Nfs
{
    using System;
    using System.IO;
    using OpenNFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Translates PepperX errors into the exceptions OpenNFS maps to NFS status codes (design/files/DX.md "Errors"): not
    /// found and stale become NOENT or STALE, a refusal ACCESS, a full write-back buffer JUKEBOX or DELAY, a bad name INVAL or NAMETOOLONG, an unsupported operation
    /// NOTSUPP, and anything else IO.
    /// </summary>
    internal static class NfsErrors
    {
        #region Internal-Methods

        /// <summary>
        /// The exception OpenNFS should see for one PepperX threw.
        /// </summary>
        /// <param name="ex">The exception.</param>
        /// <returns>The translated exception, or null to rethrow it unchanged.</returns>
        internal static Exception? Translate(Exception ex)
        {
            switch (ex)
            {
                case OperationCanceledException:
                case UnauthorizedAccessException:
                case IOException:
                case NotSupportedException:
                case OverflowException:
                    return null;
                case InvalidKeyException key:
                    if (key.Reason == InvalidKeyReasonEnum.LongPart) return new PathTooLongException(key.Message, key);
                    return new ArgumentException(key.Message, key);
                case ObjectTooLargeException large:
                    return large.Limit == SizeLimitEnum.Key ? new PathTooLongException(large.Message, large) : new IOException(large.Message, large);
                case ContainerNotFoundException missing:
                    return new FileNotFoundException(missing.Message, missing);
                case NotSupportedInModeException mode:
                    return new NotSupportedException(mode.Message, mode);
                case PepperXException px:
                    switch (px.ErrorType)
                    {
                        case ApiErrorEnum.NotFound:
                        case ApiErrorEnum.StaleObject:
                            return new FileNotFoundException(px.Message, px);
                        case ApiErrorEnum.RenameCycle:
                        case ApiErrorEnum.BadRequest:
                            return new ArgumentException(px.Message, px);
                        case ApiErrorEnum.WriteBufferFull:
                            return new NfsTryAgainLaterException(px.Message, px);
                        case ApiErrorEnum.TooLarge:
                            return new OverflowException(px.Message, px);
                        default:
                            return new IOException(px.Message, px);
                    }
                case ArgumentException:
                    return null;
                default:
                    return new IOException(ex.Message, ex);
            }
        }

        #endregion
    }
}
