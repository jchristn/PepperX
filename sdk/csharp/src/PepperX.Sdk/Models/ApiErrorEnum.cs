namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Machine-readable error classification returned by the server.
    /// </summary>
    public enum ApiErrorEnum
    {
        /// <summary>The request was malformed or failed validation (HTTP 400).</summary>
        BadRequest,

        /// <summary>The requested resource does not exist (HTTP 404).</summary>
        NotFound,

        /// <summary>The resource already exists or a concurrent modification occurred (HTTP 409).</summary>
        Conflict,

        /// <summary>A container could not be deleted because it still holds objects (HTTP 409).</summary>
        NotEmpty,

        /// <summary>A payload or metadata field exceeded a configured limit (HTTP 413).</summary>
        TooLarge,

        /// <summary>The target object is being deleted (HTTP 410).</summary>
        Deleting,

        /// <summary>The operation is not implemented on this surface (HTTP 501).</summary>
        NotImplemented,

        /// <summary>An unexpected server-side error occurred (HTTP 500).</summary>
        InternalError,

        /// <summary>Memory mode: the memory limit is reached and nothing can be evicted (507).</summary>
        InsufficientStorage,

        /// <summary>The operation is not available in the node's mode (409): backups or rehydrate in Memory mode,
        /// or changing memory settings on a Durable node.</summary>
        NotSupportedInMode,

        /// <summary>The operation discards data and needs explicit confirmation (409).</summary>
        DataLossConfirmationRequired,

        /// <summary>A value envelope is malformed; the message names the problem and its JSON path (400).</summary>
        InvalidValueEnvelope,

        /// <summary>A command returned a Redis error; the message is the Redis text verbatim (400).</summary>
        CommandError,

        /// <summary>The command is not allowed on the command interface, for example a blocking command (400).</summary>
        CommandNotAllowed,

        /// <summary>Authentication failed or is missing; returned by PepperX.Warden (401).</summary>
        NotAuthorized,

        /// <summary>Too many failed authentication attempts; returned by PepperX.Warden with Retry-After (429).</summary>
        TooManyRequests,

        /// <summary>The principal is authenticated but not permitted; returned by PepperX.Warden (403).</summary>
        Forbidden
    }
}
