namespace PepperX.Sdk
{
    using System;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a PepperX server returns an error response. Carries the server's typed classification and
    /// status code so callers can branch without parsing message text.
    /// </summary>
    public class PepperXException : Exception
    {
        #region Public-Members

        /// <summary>
        /// Machine-readable error classification reported by the server.
        /// </summary>
        public ApiErrorEnum ErrorType { get; }

        /// <summary>
        /// HTTP status code reported by the server.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Raw response body, when available.
        /// </summary>
        public string? Body { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="errorType">Error classification.</param>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public PepperXException(ApiErrorEnum errorType, int statusCode, string message, string? body = null)
            : base(message)
        {
            ErrorType = errorType;
            StatusCode = statusCode;
            Body = body;
        }

        /// <summary>
        /// Create the exception type that matches an error classification: <see cref="InsufficientStorageException"/>,
        /// <see cref="NotSupportedInModeException"/>, <see cref="DataLossConfirmationRequiredException"/>,
        /// <see cref="InvalidValueEnvelopeException"/>, <see cref="CommandErrorException"/>,
        /// <see cref="CommandNotAllowedException"/>, <see cref="InvalidVersioningTransitionException"/>,
        /// <see cref="NoSuchVersionException"/>, <see cref="MethodNotAllowedException"/>,
        /// <see cref="PreconditionFailedException"/>, <see cref="StorageUnavailableException"/>,
        /// <see cref="PolicyUnsatisfiableException"/>, <see cref="CloneFailedException"/>, <see cref="InvalidKeyException"/>,
        /// <see cref="AlreadyExistsException"/>, <see cref="NotADirectoryException"/>, <see cref="IsADirectoryException"/>,
        /// <see cref="NotAFileException"/>, <see cref="RenameCycleException"/>, <see cref="NameCaseConflictException"/>,
        /// <see cref="LockConflictException"/>, <see cref="ShareModeConflictException"/>, <see cref="TooManyLinksException"/>,
        /// <see cref="StaleObjectException"/>, <see cref="WriteBufferFullException"/>, or this base type for the rest.
        /// </summary>
        /// <param name="errorType">Error classification.</param>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        /// <returns>The exception to throw.</returns>
        public static PepperXException Create(ApiErrorEnum errorType, int statusCode, string message, string? body = null)
        {
            switch (errorType)
            {
                case ApiErrorEnum.InsufficientStorage: return new InsufficientStorageException(statusCode, message, body);
                case ApiErrorEnum.NotSupportedInMode: return new NotSupportedInModeException(statusCode, message, body);
                case ApiErrorEnum.DataLossConfirmationRequired: return new DataLossConfirmationRequiredException(statusCode, message, body);
                case ApiErrorEnum.InvalidValueEnvelope: return new InvalidValueEnvelopeException(statusCode, message, body);
                case ApiErrorEnum.CommandError: return new CommandErrorException(statusCode, message, body);
                case ApiErrorEnum.CommandNotAllowed: return new CommandNotAllowedException(statusCode, message, body);
                case ApiErrorEnum.InvalidVersioningTransition: return new InvalidVersioningTransitionException(statusCode, message, body);
                case ApiErrorEnum.NoSuchVersion: return new NoSuchVersionException(statusCode, message, body);
                case ApiErrorEnum.MethodNotAllowed: return new MethodNotAllowedException(statusCode, message, body);
                case ApiErrorEnum.PreconditionFailed: return new PreconditionFailedException(statusCode, message, body);
                case ApiErrorEnum.StorageUnavailable: return new StorageUnavailableException(statusCode, message, body);
                case ApiErrorEnum.PolicyUnsatisfiable: return new PolicyUnsatisfiableException(statusCode, message, body);
                case ApiErrorEnum.CloneFailed: return new CloneFailedException(statusCode, message, body);
                case ApiErrorEnum.InvalidKey: return new InvalidKeyException(statusCode, message, body);
                case ApiErrorEnum.AlreadyExists: return new AlreadyExistsException(statusCode, message, body);
                case ApiErrorEnum.NotADirectory: return new NotADirectoryException(statusCode, message, body);
                case ApiErrorEnum.IsADirectory: return new IsADirectoryException(statusCode, message, body);
                case ApiErrorEnum.NotAFile: return new NotAFileException(statusCode, message, body);
                case ApiErrorEnum.RenameCycle: return new RenameCycleException(statusCode, message, body);
                case ApiErrorEnum.NameCaseConflict: return new NameCaseConflictException(statusCode, message, body);
                case ApiErrorEnum.LockConflict: return new LockConflictException(statusCode, message, body);
                case ApiErrorEnum.ShareModeConflict: return new ShareModeConflictException(statusCode, message, body);
                case ApiErrorEnum.TooManyLinks: return new TooManyLinksException(statusCode, message, body);
                case ApiErrorEnum.StaleObject: return new StaleObjectException(statusCode, message, body);
                case ApiErrorEnum.WriteBufferFull: return new WriteBufferFullException(statusCode, message, body);
                default: return new PepperXException(errorType, statusCode, message, body);
            }
        }

        #endregion
    }
}
