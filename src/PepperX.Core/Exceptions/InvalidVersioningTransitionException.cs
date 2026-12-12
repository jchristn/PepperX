namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a container's versioning state change is not allowed: a container that has been versioned
    /// (<see cref="ContainerVersioningStateEnum.Enabled"/> or <see cref="ContainerVersioningStateEnum.Suspended"/>)
    /// can never return to <see cref="ContainerVersioningStateEnum.Unversioned"/> (D5). Maps to HTTP 400 with error
    /// <see cref="ApiErrorEnum.InvalidVersioningTransition"/>.
    /// </summary>
    public class InvalidVersioningTransitionException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The container's state when the change was requested.
        /// </summary>
        public ContainerVersioningStateEnum CurrentState { get; }

        /// <summary>
        /// The state that was requested.
        /// </summary>
        public ContainerVersioningStateEnum RequestedState { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception for a container.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="currentState">The container's current state.</param>
        /// <param name="requestedState">The requested state.</param>
        public InvalidVersioningTransitionException(string container, ContainerVersioningStateEnum currentState, ContainerVersioningStateEnum requestedState)
            : base(ApiErrorEnum.InvalidVersioningTransition, 400, "Container '" + container + "' is " + currentState + " and cannot be changed to " + requestedState + ": a versioned container can be suspended but never returned to unversioned.")
        {
            CurrentState = currentState;
            RequestedState = requestedState;
        }

        #endregion
    }
}
