namespace PepperX.Core.Smb
{
    using System;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Maps PepperX errors to the NTSTATUS an SMB client sees (design/files/DX.md "The same errors on other protocols").
    /// </summary>
    public static class SmbErrors
    {
        #region Public-Methods

        /// <summary>
        /// The NTSTATUS for an error.
        /// </summary>
        /// <param name="ex">Error.</param>
        /// <returns>Status.</returns>
        public static NtStatus StatusOf(Exception ex)
        {
            ArgumentNullException.ThrowIfNull(ex);
            switch (ex)
            {
                case OpenCifsFileSystemException fileSystem:
                    return fileSystem.Status;
                case ContainerNotFoundException:
                    return NtStatus.NetworkNameDeleted;
                case InvalidKeyException:
                    return NtStatus.ObjectNameInvalid;
                case ObjectNotFoundException:
                    return NtStatus.ObjectNameNotFound;
                case NotSupportedInModeException:
                    return NtStatus.NotSupported;
                case InsufficientStorageException:
                    return NtStatus.DiskFull;
                case StorageUnavailableException:
                    return NtStatus.InsufficientResources;
                case NameCaseConflictException:
                    return NtStatus.ObjectNameCollision;
                case PepperXException pepperx:
                    return StatusOf(pepperx.ErrorType, pepperx.StatusCode);
                case ArgumentOutOfRangeException:
                case ArgumentException:
                    return NtStatus.InvalidParameter;
                case NotSupportedException:
                    return NtStatus.NotSupported;
                case UnauthorizedAccessException:
                    return NtStatus.AccessDenied;
                default:
                    return NtStatus.InternalError;
            }
        }

        /// <summary>
        /// The exception the file system seam throws for an error.
        /// </summary>
        /// <param name="ex">Error.</param>
        /// <returns>The seam's exception.</returns>
        public static OpenCifsFileSystemException ToSeam(Exception ex)
        {
            ArgumentNullException.ThrowIfNull(ex);
            if (ex is OpenCifsFileSystemException seam) return seam;
            return new OpenCifsFileSystemException(StatusOf(ex), ex.Message);
        }

        #endregion

        #region Private-Methods

        private static NtStatus StatusOf(ApiErrorEnum error, int statusCode)
        {
            switch (error)
            {
                case ApiErrorEnum.InvalidKey:
                    return NtStatus.ObjectNameInvalid;
                case ApiErrorEnum.AlreadyExists:
                case ApiErrorEnum.NameCaseConflict:
                    return NtStatus.ObjectNameCollision;
                case ApiErrorEnum.NotEmpty:
                    return NtStatus.DirectoryNotEmpty;
                case ApiErrorEnum.StaleObject:
                    return NtStatus.FileClosed;
                case ApiErrorEnum.LockConflict:
                    return NtStatus.LockNotGranted;
                case ApiErrorEnum.ShareModeConflict:
                    return NtStatus.SharingViolation;
                case ApiErrorEnum.NotADirectory:
                    return NtStatus.NotADirectory;
                case ApiErrorEnum.IsADirectory:
                    return NtStatus.FileIsADirectory;
                case ApiErrorEnum.NotAFile:
                    return NtStatus.AccessDenied;
                case ApiErrorEnum.RenameCycle:
                    return NtStatus.InvalidParameter;
                case ApiErrorEnum.NotFound:
                    return NtStatus.ObjectNameNotFound;
                case ApiErrorEnum.TooLarge:
                case ApiErrorEnum.InsufficientStorage:
                case ApiErrorEnum.WriteBufferFull:
                    return NtStatus.DiskFull;
                case ApiErrorEnum.StorageUnavailable:
                    return NtStatus.InsufficientResources;
                case ApiErrorEnum.NotImplemented:
                case ApiErrorEnum.NotSupportedInMode:
                    return NtStatus.NotSupported;
                case ApiErrorEnum.BadRequest:
                    return NtStatus.InvalidParameter;
                case ApiErrorEnum.Conflict:
                case ApiErrorEnum.Deleting:
                    return NtStatus.AccessDenied;
                default:
                    return statusCode >= 500 ? NtStatus.InternalError : NtStatus.AccessDenied;
            }
        }

        #endregion
    }
}
