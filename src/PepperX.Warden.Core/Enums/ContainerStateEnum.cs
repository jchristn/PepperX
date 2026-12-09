namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Lifecycle state of a frontend container record (<c>containers.state</c>, W7). Only <see cref="Active"/>
    /// containers resolve for data access; the other states mark an operation in flight that the reconciler (W7.4)
    /// finishes or rolls back if the replica running it stops.
    /// </summary>
    public enum ContainerStateEnum
    {
        /// <summary>
        /// The record is reserved and the backend container is being created.
        /// </summary>
        Provisioning,

        /// <summary>
        /// The backend container exists and the mapping is in use.
        /// </summary>
        Active,

        /// <summary>
        /// The backend container is being deleted.
        /// </summary>
        Deleting
    }
}
