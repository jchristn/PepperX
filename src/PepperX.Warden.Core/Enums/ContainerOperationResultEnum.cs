namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// How a container namespace operation ended (W7). Data planes map it to their protocol's reply.
    /// </summary>
    public enum ContainerOperationResultEnum
    {
        /// <summary>
        /// Done.
        /// </summary>
        Success,

        /// <summary>
        /// The request is not valid: a bad name, an index out of range, or no resolved tenant (400, or 401 without a
        /// tenant).
        /// </summary>
        Invalid,

        /// <summary>
        /// The name is reserved (W7.6, 400).
        /// </summary>
        Reserved,

        /// <summary>
        /// Authorization denied the operation (403, or 404 when the decision hides the resource).
        /// </summary>
        Denied,

        /// <summary>
        /// The container does not exist in the tenant, or the backend container does not exist (404).
        /// </summary>
        NotFound,

        /// <summary>
        /// The name, index, or backend container is taken, or the container is mid-operation (409).
        /// </summary>
        Conflict,

        /// <summary>
        /// The node refused the call definitively; the status code is the node's (for example 409 for a container that
        /// is not empty) or 502.
        /// </summary>
        BackendRejected,

        /// <summary>
        /// The node did not answer and the outcome is unknown; the record is left for the reconciler (503).
        /// </summary>
        BackendUnavailable
    }
}
