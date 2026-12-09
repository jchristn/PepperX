namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// How a container call to a PepperX node ended (W7). <see cref="Unavailable"/> is the only indefinite outcome:
    /// the call may or may not have taken effect.
    /// </summary>
    public enum BackendOutcomeEnum
    {
        /// <summary>
        /// The node did what was asked (created, deleted, or, for an existence check, the container exists).
        /// </summary>
        Success,

        /// <summary>
        /// The container does not exist (404).
        /// </summary>
        NotFound,

        /// <summary>
        /// The node refused because of the container's state (409): the name exists on create, or the container is not
        /// empty on delete.
        /// </summary>
        Conflict,

        /// <summary>
        /// The node refused the request for another reason (another 4xx). Definite: nothing changed.
        /// </summary>
        Rejected,

        /// <summary>
        /// No answer, a timeout, or a 5xx. Indefinite: the call may have taken effect.
        /// </summary>
        Unavailable
    }
}
